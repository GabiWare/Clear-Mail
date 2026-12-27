// Clear Mail - lecture des grosses boites : reprise apres coupure et memoire locale chiffree.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TriMail
{
    /// <summary>Connexion en lecture seule qui se retablit seule si le serveur coupe.</summary>
    public class ReadSession : IDisposable
    {
        readonly Account account; readonly CancellationToken ct; readonly int attempts;
        List<ReadSession> helpers;
        MailClient client; Folder folder;

        /// <summary>Outlook traite une demande a la fois : plusieurs connexions n'apporteraient rien.</summary>
        public bool Single { get { return account.Outlook; } }

        public ReadSession(Account a, CancellationToken ct, int attempts = 4) { account = a; this.ct = ct; this.attempts = attempts; client = Engine.Connect(a); }

        /// <summary>
        /// Lit plusieurs lots en meme temps sur trois connexions au plus. Si le fournisseur
        /// en refuse, ou en coupe une, la connexion principale fait le travail seule.
        /// </summary>
        public List<FetchedMessage>[] FetchMany(List<List<uint>> parts, string fields)
        {
            if (helpers == null)
            {
                helpers = new List<ReadSession>();
                for (int i = 0; i < 2; i++)
                    try { helpers.Add(new ReadSession(account, ct, 1)); } catch (MailException) { break; }
            }
            var result = new List<FetchedMessage>[parts.Count]; var f = folder; var dead = new ConcurrentBag<ReadSession>();
            var jobs = new List<Task>();
            for (int i = 1; i < parts.Count && i <= helpers.Count; i++)
            {
                int k = i; var h = helpers[i - 1];
                jobs.Add(Task.Run(() =>
                {
                    try
                    {
                        if (h.folder != f) { h.folder = null; Engine.CheckValidity(h.Do(c => c.Open(f.Raw, true)), f.UidValidity); h.folder = f; }
                        result[k] = h.Do(c => c.Fetch(parts[k], fields));
                    }
                    catch (MailException) { dead.Add(h); }
                }));
            }
            try { result[0] = Do(c => c.Fetch(parts[0], fields)); }
            finally { try { Task.WaitAll(jobs.ToArray()); } catch (AggregateException) { } }
            ct.ThrowIfCancellationRequested();
            foreach (var h in dead) { helpers.Remove(h); h.Dispose(); }
            for (int i = 1; i < parts.Count; i++) { int k = i; if (result[k] == null) result[k] = Do(c => c.Fetch(parts[k], fields)); }
            return result;
        }

        public T Do<T>(Func<MailClient, T> work)
        {
            for (int attempt = 1; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (client == null)
                    {
                        client = Engine.Connect(account);
                        if (folder != null) Engine.CheckValidity(client.Open(folder.Raw, true), folder.UidValidity);
                    }
                    return work(client);
                }
                catch (LostException)
                {
                    if (client != null) client.Dispose();
                    client = null;
                    if (attempt >= attempts) throw;
                    ct.WaitHandle.WaitOne(attempt * attempt * 1000);
                }
            }
        }

        public void Open(Folder f)
        {
            folder = null;
            f.UidValidity = Do(c => c.Open(f.Raw, true));
            folder = f;
        }

        public void Dispose()
        {
            if (helpers != null) foreach (var h in helpers) h.Dispose();
            if (client != null) client.Dispose();
        }
    }

    /// <summary>
    /// En-tetes deja lus, gardes sur ce PC par blocs compresses puis chiffres par Windows.
    /// Une nouvelle analyse, ou une analyse interrompue, ne telecharge que ce qui manque.
    /// </summary>
    public class HeaderCache
    {
        const uint Magic = 0x314D5454;
        const int Batch = 500, FlagRange = 5000;
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TriMail.cache.v1");
        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        readonly string dir; readonly bool stamped;

        /// <summary>root nul : aucune memoire sur disque. Outlook n'a pas de numero durable : on range ses messages par repere et date.</summary>
        public HeaderCache(string root, Account a) { dir = root == null ? null : Path.Combine(root, a.Id); stamped = a.Outlook; }

        /// <summary>Repere et date sur le disque, vers numero du moment. Nul en IMAP.</summary>
        Dictionary<Tuple<uint, long>, uint> Map(ReadSession s, List<uint> ids)
        {
            if (!stamped) return null;
            var d = new Dictionary<Tuple<uint, long>, uint>(ids.Count); if (ids.Count == 0) return d;
            var dates = s.Do(c => c.FetchLight(ids.Min(), ids.Max(), "FLAGS")).ToDictionary(m => m.Uid, m => m.Date.Ticks); long t;
            foreach (var id in ids) if (dates.TryGetValue(id, out t)) d[Tuple.Create(s.Do(c => c.Stamp(id)), t)] = id;
            return d;
        }

        static bool Rename(Dictionary<Tuple<uint, long>, uint> map, FetchedMessage m) { uint id; if (map == null) return true; if (!map.TryGetValue(Tuple.Create(m.Uid, m.Date.Ticks), out id)) return false; m.Uid = id; return true; }

        List<FetchedMessage> Stamped(ReadSession s, List<FetchedMessage> l) { return stamped ? l.Select(m => new FetchedMessage { Uid = s.Do(c => c.Stamp(m.Uid)), Date = m.Date, Data = m.Data }).ToList() : l; }

        public static void Forget(string root, Account a)
        {
            if (root == null || string.IsNullOrEmpty(a.Id)) return;
            var d = Path.Combine(root, a.Id);
            if (Directory.Exists(d)) Directory.Delete(d, true);
        }

        string FileFor(Folder f, string fields)
        {
            using (var sha = SHA256.Create())
                return Path.Combine(dir, BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(f.Raw + "\n" + fields)), 0, 12).Replace("-", "") + ".bin");
        }

        /// <summary>Parcourt par lots les messages d'un dossier deja ouvert. Le lot suivant se prepare pendant qu'on traite l'actuel.</summary>
        public IEnumerable<List<FetchedMessage>> Read(ReadSession s, Folder f, List<uint> ids, string fields, bool complete) { return Ahead(ReadBlocks(s, f, ids, fields, complete)); }

        static IEnumerable<T> Ahead<T>(IEnumerable<T> source) where T : class
        {
            using (var e = source.GetEnumerator())
            {
                Func<T> step = () => e.MoveNext() ? e.Current : null;
                var next = Task.Run(step);
                try
                {
                    while (true)
                    {
                        var item = next.GetAwaiter().GetResult();
                        if (item == null) yield break;
                        next = Task.Run(step);
                        yield return item;
                    }
                }
                finally { try { next.Wait(); } catch (AggregateException) { } }
            }
        }

        /// <summary>Resumes de controle deja faits, pour ne pas retelecharger le contenu des messages.</summary>
        public Dictionary<uint, string> Notes(ReadSession s, Folder f, string kind, List<uint> ids)
        {
            var d = new Dictionary<uint, string>(); var path = dir == null ? null : FileFor(f, kind);
            if (path == null || !Usable(path, f.UidValidity)) return d;
            if (stamped) s.Open(f);
            var map = Map(s, ids);
            foreach (var b in Blocks(path)) foreach (var m in b) if (Rename(map, m)) d[m.Uid] = m.Data;
            return d;
        }

        public void AddNotes(ReadSession s, Folder f, string kind, List<FetchedMessage> notes) { if (dir != null && notes.Count > 0) Append(FileFor(f, kind), f.UidValidity, Stamped(s, notes)); }

        IEnumerable<List<FetchedMessage>> ReadBlocks(ReadSession s, Folder f, List<uint> ids, string fields, bool complete)
        {
            var missing = new HashSet<uint>(ids);
            var path = dir == null ? null : FileFor(f, fields);
            if (path != null && ids.Count > 0 && Usable(path, f.UidValidity))
            {
                // Lu, suivi, repondu : ces etats changent, on les redemande (tres leger).
                var flags = new Dictionary<uint, List<string>>(ids.Count);
                for (int i = 0; i < ids.Count; i += FlagRange)
                {
                    uint a = ids[i], b = ids[Math.Min(i + FlagRange, ids.Count) - 1];
                    foreach (var m in s.Do(c => c.FetchLight(a, b, "FLAGS"))) flags[m.Uid] = m.Flags;
                }
                int dead = 0; var map = Map(s, ids);
                foreach (var block in Blocks(path))
                {
                    var alive = new List<FetchedMessage>(block.Count);
                    foreach (var m in block)
                    {
                        List<string> fl;
                        if (!Rename(map, m) || !missing.Contains(m.Uid)) { dead++; continue; }
                        if (!flags.TryGetValue(m.Uid, out fl)) continue;
                        missing.Remove(m.Uid); m.Flags = fl;
                        alive.Add(m);
                    }
                    if (alive.Count > 0) yield return alive;
                }
                if (complete && dead > 2000 && dead > ids.Count / 2) Compact(path, f.UidValidity, new HashSet<uint>(stamped ? ids.Select(i => s.Do(c => c.Stamp(i))) : ids));
            }
            // Du plus recent au plus ancien : une analyse arretee a deja vu l'essentiel.
            var todo = missing.OrderByDescending(x => x).ToList();
            for (int i = 0; i < todo.Count; )
            {
                // Trois connexions seulement quand le volume le justifie.
                var parts = new List<List<uint>>(); int width = !s.Single && todo.Count > 4 * Batch ? 3 : 1, size = s.Single ? 100 : Batch;
                for (; parts.Count < width && i < todo.Count; i += size) parts.Add(todo.GetRange(i, Math.Min(size, todo.Count - i)));
                var got = width == 1 ? new[] { s.Do(c => c.Fetch(parts[0], fields)) } : s.FetchMany(parts, fields);
                foreach (var g in got)
                {
                    if (path != null && g.Count > 0) Append(path, f.UidValidity, Stamped(s, g));
                    yield return g;
                }
            }
        }

        static bool Usable(string path, uint validity)
        {
            if (!File.Exists(path)) return false;
            using (var r = new BinaryReader(File.OpenRead(path)))
                if (r.BaseStream.Length >= 8 && r.ReadUInt32() == Magic && r.ReadUInt32() == validity) return true;
            File.Delete(path);      // dossier recree sur le serveur : les anciens numeros ne valent plus rien
            return false;
        }

        static IEnumerable<List<FetchedMessage>> Blocks(string path)
        {
            long good = 8; bool broken = false;
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                r.BaseStream.Position = 8;
                while (r.BaseStream.Position < r.BaseStream.Length)
                {
                    List<FetchedMessage> block = null;
                    try
                    {
                        int n = r.ReadInt32();
                        if (n > 0 && n <= r.BaseStream.Length - r.BaseStream.Position) block = Unpack(r.ReadBytes(n));
                    }
                    catch (EndOfStreamException) { }
                    catch (CryptographicException) { }
                    catch (InvalidDataException) { }
                    if (block == null) { broken = true; break; }
                    good = r.BaseStream.Position;
                    yield return block;
                }
            }
            // Bloc abime (PC coupe en pleine ecriture) : on garde ce qui precede, le reste sera relu.
            if (broken) using (var w = File.OpenWrite(path)) w.SetLength(good);
        }

        static void Append(string path, uint validity, List<FetchedMessage> msgs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var data = Pack(msgs);
            using (var w = new BinaryWriter(new FileStream(path, FileMode.Append, FileAccess.Write)))
            {
                if (w.BaseStream.Length == 0) { w.Write(Magic); w.Write(validity); }
                w.Write(data.Length); w.Write(data);
            }
        }

        static void Compact(string path, uint validity, HashSet<uint> live)
        {
            var tmp = path + ".tmp"; File.Delete(tmp);
            foreach (var b in Blocks(path)) { var keep = b.Where(m => live.Contains(m.Uid)).ToList(); if (keep.Count > 0) Append(tmp, validity, keep); }
            if (File.Exists(tmp)) File.Replace(tmp, path, null);
        }

        static byte[] Pack(List<FetchedMessage> msgs)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(new DeflateStream(ms, CompressionLevel.Fastest)))
            {
                w.Write(msgs.Count);
                foreach (var m in msgs) { var d = Latin1.GetBytes(m.Data); w.Write(m.Uid); w.Write(m.Date.Ticks); w.Write(d.Length); w.Write(d); }
            }
            return ProtectedData.Protect(ms.ToArray(), Entropy, DataProtectionScope.CurrentUser);
        }

        static List<FetchedMessage> Unpack(byte[] data)
        {
            data = ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
            using (var r = new BinaryReader(new DeflateStream(new MemoryStream(data), CompressionMode.Decompress)))
            {
                int n = r.ReadInt32(); var l = new List<FetchedMessage>(n);
                for (int i = 0; i < n; i++) l.Add(new FetchedMessage { Uid = r.ReadUInt32(), Date = new DateTime(r.ReadInt64()), Data = Latin1.GetString(r.ReadBytes(r.ReadInt32())) });
                return l;
            }
        }
    }
}
