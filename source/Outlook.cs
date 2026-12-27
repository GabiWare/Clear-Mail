// Clear Mail - passerelle vers Outlook classique installe sur ce PC. Aucun mot de passe : Outlook est deja connecte.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TriMail
{
    public partial class OutlookClient : MailClient
    {
        /// <summary>Un message vu dans Outlook. Son numero n'est valable que tant que Clear Mail est ouvert, et n'est jamais reutilise.</summary>
        class Row { public string Entry, MessageId = "", Name = "", Address = "", Subject = "", To = ""; public DateTime Date, Touched; public bool Seen, Flagged, Answered, HasFile; }

        static readonly object Gate = new object();
        static readonly List<Row> Rows = new List<Row> { null };
        static readonly Dictionary<string, uint> Numbers = new Dictionary<string, uint>();
        static bool synced;

        const string Tag = "http://schemas.microsoft.com/mapi/proptag/0x";
        const string PrHeaders = Tag + "007D001F", PrMessageId = Tag + "1035001F", PrFlag = Tag + "10900003", PrVerb = Tag + "10810003", PrSmtp = Tag + "39FE001F";
        static readonly string[] Columns = { "EntryID", "MessageClass", "ReceivedTime", "UnRead", "SenderName", "SenderEmailAddress", "Subject", PrMessageId, PrFlag, PrVerb }, More = { PrTo, PrHasFile, "LastModificationTime" };

        readonly string email;
        dynamic app, ns, store, folder;
        string folderId; bool readOnly, hidden, changed;
        List<uint> listed; HashSet<uint> given;
        /// <summary>Messages du dossier ouvert par identifiant, du plus recent au plus ancien.</summary>
        Dictionary<string, List<uint>> byId;

        public static bool Installed { get { return Type.GetTypeFromProgID("Outlook.Application") != null; } }

        public OutlookClient(string email)
        {
            this.email = email;
            Guard(() =>
            {
                app = Start(); ns = Call(() => app.Session);
                store = FindStore();
                if (store == null) throw new MailException("Le compte " + email + " n'est plus dans Outlook classique. Ajoute-le dans Outlook, puis réessaie.");
                hidden = (int)Call(() => app.Explorers.Count) == 0;
                // Outlook vient d'etre lance pour nous : il lui faut le temps de recevoir les nouveaux messages.
                if (hidden && !synced) { synced = true; Sync(20000); }
                return 0;
            });
        }

        /// <summary>Adresses configurees dans Outlook classique.</summary>
        public static List<string> Accounts()
        {
            return Guard(() =>
            {
                dynamic session = Call(() => Start().Session), all = Call(() => session.Accounts); var l = new List<string>();
                int n = (int)Call(() => all.Count);
                for (int i = 1; i <= n; i++) { int k = i; var mail = Call(() => all.Item(k).SmtpAddress) as string; if (!string.IsNullOrEmpty(mail)) l.Add(mail); }
                return l.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            });
        }

        static dynamic Start()
        {
            var t = Type.GetTypeFromProgID("Outlook.Application");
            if (t == null) throw new MailException("Outlook classique n'est pas installé sur ce PC.");
            return Call(() => Activator.CreateInstance(t));
        }

        dynamic FindStore()
        {
            dynamic acc = FindAccount();
            if (acc != null) return Call(() => acc.DeliveryStore);
            // Boite partagee ou fichier de donnees : reconnu par son nom.
            dynamic all = Call(() => ns.Stores); int n = (int)Call(() => all.Count);
            for (int i = 1; i <= n; i++) { int k = i; dynamic s = Call(() => all.Item(k)); if (string.Equals(Call(() => s.DisplayName) as string, email, StringComparison.OrdinalIgnoreCase)) return s; }
            return null;
        }

        dynamic FindAccount()
        {
            dynamic all = Call(() => ns.Accounts); int n = (int)Call(() => all.Count);
            for (int i = 1; i <= n; i++) { int k = i; dynamic a = Call(() => all.Item(k)); if (string.Equals(Call(() => a.SmtpAddress) as string, email, StringComparison.OrdinalIgnoreCase)) return a; }
            return null;
        }

        /// <summary>Attend la fin des echanges : boite d'envoi vide, et plus rien qui change depuis cinq secondes.</summary>
        void Sync(int max) { Sync(ns, store, max); }

        static void Sync(dynamic ns, dynamic store, int max)
        {
            try
            {
                ns.SendAndReceive(false); dynamic inbox = Call(() => store.GetDefaultFolder(6)), outbox = null; int last = -1; var clock = System.Diagnostics.Stopwatch.StartNew(); long since = 0;
                try { outbox = Call(() => store.GetDefaultFolder(4)); } catch (COMException e) { if (IsLost(e.ErrorCode)) return; }
                while (clock.ElapsedMilliseconds < max)
                {
                    Thread.Sleep(500);
                    int waiting = outbox == null ? 0 : (int)Call(() => outbox.Items.Count), now = (int)Call(() => inbox.Items.Count) + waiting;
                    if (now != last) { last = now; since = clock.ElapsedMilliseconds; }
                    if (waiting == 0 && clock.ElapsedMilliseconds - since >= 5000) break;
                }
            }
            catch (COMException) { }
        }

        // ---------------------------------------------------------------- Appels

        /// <summary>Outlook refuse les appels quand il est occupe : on patiente. Un appel refuse n'a pas ete execute.</summary>
        static dynamic Call(Func<object> work)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return work(); }
                catch (COMException e)
                {
                    if ((e.ErrorCode != unchecked((int)0x80010001) && e.ErrorCode != unchecked((int)0x8001010A)) || attempt == 120) throw;
                    Thread.Sleep(250);
                }
                // .NET traduit certains refus d'Outlook en erreurs a lui : on les ramene au cas general.
                catch (OutOfMemoryException e)
                {
                    // Outlook limite le nombre d'elements ouverts : on rend tout ce qui ne sert plus, puis on reessaie.
                    if (attempt >= 4) throw new COMException(e.Message, Full);
                    Release(); Thread.Sleep(attempt * 1500);
                }
                catch (UnauthorizedAccessException e) { throw new COMException(e.Message, e.HResult); }
                catch (ArgumentException e) { throw new COMException(e.Message, e.HResult); }
                catch (System.IO.IOException e) { throw new COMException(e.Message, e.HResult); }
            }
        }

        const int Full = unchecked((int)0x8007000E);
        static void Release() { GC.Collect(); GC.WaitForPendingFinalizers(); }

        static bool IsLost(int code) { return code == unchecked((int)0x800706BA) || code == unchecked((int)0x800706BE) || code == unchecked((int)0x80010108) || code == unchecked((int)0x80010007); }

        static T Guard<T>(Func<T> work)
        {
            try { return work(); }
            catch (COMException e)
            {
                if (IsLost(e.ErrorCode)) throw new LostException("Outlook s'est fermé pendant l'opération.", e);
                if (e.ErrorCode == unchecked((int)0x80010001) || e.ErrorCode == unchecked((int)0x8001010A)) throw new MailException("Outlook est occupé. Ferme ses fenêtres de question, puis réessaie.", e);
                if (e.ErrorCode == Full) throw new MailException("Outlook est saturé. Ferme-le, rouvre-le, puis réessaie.", e);
                if (e.ErrorCode == unchecked((int)0x80080005) || e.ErrorCode == unchecked((int)0x800401E3)) throw new MailException("Outlook ne répond pas. Ouvre Outlook classique normalement, sans droits administrateur, puis réessaie.", e);
                throw new MailException("Outlook a refusé l'opération : " + e.Message.Trim(), e);
            }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException e) { throw new MailException("Cette version d'Outlook n'est pas prise en charge.", e); }
        }

        static void Free(object o) { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }

        // ---------------------------------------------------------------- Dossiers

        public override bool Has(string cap) { return false; }

        public override List<Folder> ListFolders()
        {
            return Guard(() =>
            {
                var roles = new Dictionary<string, FolderRole>();
                var known = new[] { Tuple.Create(6, FolderRole.Inbox), Tuple.Create(23, FolderRole.Junk), Tuple.Create(3, FolderRole.Trash), Tuple.Create(5, FolderRole.Sent), Tuple.Create(16, FolderRole.Drafts), Tuple.Create(4, FolderRole.Drafts), Tuple.Create(20, FolderRole.Skip), Tuple.Create(25, FolderRole.Skip) };
                foreach (var k in known) { var t = k; try { roles[(string)Call(() => store.GetDefaultFolder(t.Item1).EntryID)] = t.Item2; } catch (COMException e) { if (IsLost(e.ErrorCode)) throw; } }
                var found = new List<Folder>();
                Walk(Call(() => store.GetRootFolder()), "", FolderRole.Normal, roles, found, 0, null);
                // Role qu'Outlook n'annonce pas (fichier de donnees, compte IMAP) : on le reconnait a son nom.
                foreach (var f in found.Where(x => x.Role == FolderRole.Normal))
                {
                    var role = ImapClient.RoleOf(new List<string>(), f.Name, "/");
                    if (role != FolderRole.All && role != FolderRole.Skip && found.All(x => x.Role != role)) f.Role = role;
                }
                if (found.All(f => f.Role != FolderRole.Inbox)) throw new MailException("Boîte de réception introuvable dans Outlook.");
                return found;
            });
        }

        static void Walk(dynamic parent, string path, FolderRole above, Dictionary<string, FolderRole> roles, List<Folder> found, int depth, Folder up)
        {
            if (depth > 20) return;
            dynamic subs = Call(() => parent.Folders); int n = (int)Call(() => subs.Count);
            for (int i = 1; i <= n; i++)
            {
                int k = i; dynamic f = Call(() => subs.Item(k));
                string id = (string)Call(() => f.EntryID), leaf = (string)Call(() => f.Name), name = path + leaf; FolderRole role;
                if (!roles.TryGetValue(id, out role))
                    // Le contenu d'un dossier jete, ou des brouillons, ne se trie pas.
                    role = above == FolderRole.Trash || above == FolderRole.Skip || above == FolderRole.Drafts ? FolderRole.Skip : FolderRole.Normal;
                // Calendrier, contacts et taches ne contiennent pas de mails.
                if ((int)Call(() => f.DefaultItemType) == 0) { var one = new Folder { Raw = id, Name = name, Role = role, Leaf = leaf, Sep = "/", Parent = up == null ? null : up.Raw, Path = (up == null ? "" : up.Path + "/") + id }; found.Add(one); Walk(f, name + "/", role, roles, found, depth + 1, one); }
            }
        }

        public override uint Open(string raw, bool readOnly)
        {
            folder = null; listed = null; byId = null; given = new HashSet<uint>();
            return Guard(() =>
            {
                try { folder = Call(() => ns.GetFolderFromID(raw, store.StoreID)); }
                catch (COMException e) { if (IsLost(e.ErrorCode)) throw; throw new MailException("Ce dossier n'existe plus dans Outlook.", e); }
                folderId = raw; this.readOnly = readOnly;
                uint h = 2166136261; foreach (char c in raw) h = unchecked((h ^ c) * 16777619);
                return h | 1;
            });
        }

        public override string Create(string name) { return Guard(() => (string)Call(() => store.GetRootFolder().Folders.Add(name).EntryID)); }

        // ---------------------------------------------------------------- Lecture

        static string Text(object o) { return Regex.Replace(o as string ?? "", @"[\r\n\0]+", " ").Trim(); }

        List<uint> List()
        {
            if (listed != null) return listed;
            var rows = new List<Row>();
            dynamic table = Call(() => folder.GetTable());
            if ((int)Call(() => table.GetRowCount()) == 0) { Free((object)table); return listed = new List<uint>(); }     // dossier vide : rien a preparer
            dynamic cols = Call(() => table.Columns);
            Call(() => { cols.RemoveAll(); return null; });
            foreach (var c in Everything ? Columns.Concat(More) : Columns) { var name = c; Free(Call(() => cols.Add(name))); }
            while (!(bool)Call(() => table.EndOfTable))
            {
                var a = Call(() => table.GetArray(500)) as object[,];
                if (a == null || a.GetLength(0) == 0) break;
                int c = a.GetLowerBound(1);
                for (int r = a.GetLowerBound(0); r <= a.GetUpperBound(0); r++)
                {
                    // Invitations, accuses et rapports restent hors du tri.
                    if (!Regex.IsMatch(Text(a[r, c + 1]), Everything ? @"^(IPM\.Note|IPM\.Schedule\.Meeting|REPORT\.)" : @"^IPM\.Note", RegexOptions.IgnoreCase)) continue;
                    int verb = a[r, c + 9] is int ? (int)a[r, c + 9] : 0;
                    rows.Add(new Row
                    {
                        Entry = (string)a[r, c], Date = a[r, c + 2] is DateTime && ((DateTime)a[r, c + 2]).Year < 4500 ? (DateTime)a[r, c + 2] : DateTime.MinValue, Seen = !(a[r, c + 3] is bool && (bool)a[r, c + 3]),
                        Name = string.Intern(Text(a[r, c + 4])), Address = string.Intern(Text(a[r, c + 5])), Subject = Text(a[r, c + 6]), MessageId = Text(a[r, c + 7]),
                        Flagged = a[r, c + 8] is int && (int)a[r, c + 8] == 2, Answered = verb == 102 || verb == 103,
                        To = Everything ? Text(a[r, c + 10]) : "", HasFile = Everything && a[r, c + 11] is bool && (bool)a[r, c + 11], Touched = Everything && a[r, c + 12] is DateTime ? (DateTime)a[r, c + 12] : DateTime.MinValue
                    });
                }
            }
            Free((object)cols); Free((object)table);
            var ids = new List<uint>(rows.Count);
            lock (Gate)
                foreach (var r in rows.OrderBy(x => x.Date))
                {
                    uint n;
                    if (Numbers.TryGetValue(r.Entry, out n)) { var old = Rows[(int)n]; if (!Everything) { r.To = old.To; r.HasFile = old.HasFile; r.Touched = old.Touched; } Rows[(int)n] = r; } else { n = (uint)Rows.Count; Rows.Add(r); Numbers[r.Entry] = n; }
                    ids.Add(n);
                }
            ids.Sort(); return listed = ids;
        }

        public override uint Stamp(uint id)
        {
            var r = Get(id); if (r == null) return 0;
            uint h = 2166136261; foreach (char c in (r.MessageId.Length > 0 ? r.MessageId : r.Entry) + "\n" + r.Address + "\n" + r.Subject) h = unchecked((h ^ c) * 16777619);
            return h;
        }

        static Row Get(uint id) { lock (Gate) return id > 0 && id < Rows.Count ? Rows[(int)id] : null; }

        public override List<uint> Search(string criteria)
        {
            return Guard(() =>
            {
                var all = List();
                if (criteria == "ALL") return all.ToList();
                if (criteria.StartsWith("SINCE "))
                {
                    var from = DateTime.ParseExact(criteria.Substring(6), "d-MMM-yyyy", CultureInfo.InvariantCulture);
                    return all.Where(i => Get(i).Date >= from).ToList();
                }
                const string ById = "HEADER Message-ID ";
                if (!criteria.StartsWith(ById)) throw new NotSupportedException(criteria);
                var id = Regex.Replace(criteria.Substring(ById.Length + 1, criteria.Length - ById.Length - 2), @"\\(.)", "$1");
                // Un seul message a chaque appel : une copie plus ancienne deja jetee ne doit pas ressortir.
                if (byId == null)
                {
                    byId = new Dictionary<string, List<uint>>(all.Count);
                    foreach (var i in Enumerable.Reverse(all))
                    {
                        var r = Get(i);
                        foreach (var k in new[] { "outlook:" + r.Entry, r.MessageId, Raw(r.MessageId) }.Distinct())
                        { List<uint> l; if (k.Length == 0) continue; if (!byId.TryGetValue(k, out l)) byId[k] = l = new List<uint>(1); l.Add(i); }
                    }
                }
                List<uint> hits; if (!byId.TryGetValue(id, out hits)) return new List<uint>();
                return hits.Where(i => given.Add(i)).Take(1).ToList();
            });
        }

        public override List<FetchedMessage> FetchLight(uint first, uint last, string item)
        {
            return Guard(() => List().Where(i => i >= first && i <= last).Select(i => Message(i, Get(i), "")).ToList());
        }

        static FetchedMessage Message(uint id, Row r, string data)
        {
            var m = new FetchedMessage { Uid = id, Date = r.Date, Data = data };
            if (r.Seen) m.Flags.Add("\\Seen"); if (r.Flagged) m.Flags.Add("\\Flagged"); if (r.Answered) m.Flags.Add("\\Answered");
            return m;
        }

        public override List<FetchedMessage> Fetch(IEnumerable<uint> uids, string bodyItem)
        {
            return Guard(() =>
            {
                var result = new List<FetchedMessage>(); var list = Regex.Match(bodyItem, @"HEADER\.FIELDS \(([^)]*)\)");
                var wanted = list.Success ? new HashSet<string>(list.Groups[1].Value.Split(' '), StringComparer.OrdinalIgnoreCase) : null;
                foreach (var id in uids)
                {
                    var r = Get(id); if (r == null) continue;
                    object item = Item(r); if (item == null) continue;
                    try { result.Add(Message(id, r, bodyItem.Contains("BODY.PEEK[]") ? Body(item, bodyItem) : bodyItem.Contains("(TO CC") ? Recipients(item, r) : Head(item, r, wanted))); }
                    finally { Free(item); }
                }
                return result;
            });
        }

        object Item(Row r)
        {
            try { return Call(() => ns.GetItemFromID(r.Entry, store.StoreID)); }
            catch (COMException e) { if (IsLost(e.ErrorCode)) throw; return null; }     // supprime entre-temps
        }

        static string Raw(string s) { return Encoding.GetEncoding(28591).GetString(Encoding.UTF8.GetBytes(s)); }
        static string Word(string s) { return "=?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(s)) + "?="; }

        /// <summary>Ne garde que les lignes utiles au tri, suites comprises.</summary>
        static string Keep(string head, HashSet<string> wanted)
        {
            if (wanted == null) return head;
            var sb = new StringBuilder(); bool on = false;
            foreach (var line in head.Split('\n'))
            {
                if (line.Length == 0 || (line[0] != ' ' && line[0] != '\t')) { int k = line.IndexOf(':'); on = k > 0 && wanted.Contains(line.Substring(0, k).Trim()); }
                if (on) sb.Append(line.TrimEnd('\r')).Append("\r\n");
            }
            return sb.ToString();
        }

        static string Head(dynamic item, Row r, HashSet<string> wanted)
        {
            dynamic pa = Call(() => item.PropertyAccessor); string h = null;
            try { h = Call(() => pa.GetProperty(PrHeaders)) as string; }
            catch (COMException e) { if (IsLost(e.ErrorCode)) throw; }
            finally { Free((object)pa); }
            var own = r.MessageId.Length > 0 ? "Message-ID: " + r.MessageId + "\r\n" : "";
            // Sans en-tetes d'origine, on garde au moins ce qu'Outlook affiche.
            if (string.IsNullOrWhiteSpace(h)) return Raw(own + "From: " + Word(r.Name) + " <" + r.Address + ">\r\nSubject: " + Word(r.Subject) + "\r\n\r\n");
            return Raw(own + Keep(h.Trim(), wanted) + "\r\n");
        }

        static string Recipients(dynamic item, Row r)
        {
            dynamic all = Call(() => item.Recipients); int n = Math.Min(50, (int)Call(() => all.Count)); var l = new List<string>();
            for (int i = 1; i <= n; i++)
            {
                int k = i; dynamic one = Call(() => all.Item(k)); var mail = Call(() => one.Address) as string ?? "";
                if (!mail.Contains("@")) try { mail = Call(() => one.PropertyAccessor.GetProperty(PrSmtp)) as string ?? ""; } catch (COMException e) { if (IsLost(e.ErrorCode)) throw; }
                if (mail.Contains("@")) l.Add("<" + Text(mail) + ">");
                Free((object)one);
            }
            Free((object)all);
            return Raw("To: " + string.Join(", ", l) + "\r\nSubject: " + Word(r.Subject) + "\r\n\r\n");
        }

        /// <summary>Reconstruit un message simple : le texte et le nom des pieces jointes, jamais leur contenu.</summary>
        static string Body(dynamic item, string bodyItem)
        {
            int max = int.Parse(Regex.Match(bodyItem, @"\.(\d+)>").Groups[1].Value);
            var html = Call(() => item.HTMLBody) as string ?? ""; bool plain = html.Length == 0;
            if (plain) html = Call(() => item.Body) as string ?? "";
            if (html.Length > max) html = html.Substring(0, max);
            var sb = new StringBuilder("Content-Type: multipart/mixed; boundary=\"trimail-partie\"\r\n\r\n--trimail-partie\r\nContent-Type: text/" + (plain ? "plain" : "html") + "; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n");
            sb.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(html), Base64FormattingOptions.InsertLineBreaks)).Append("\r\n");
            dynamic files = Call(() => item.Attachments); int n = Math.Min(50, (int)Call(() => files.Count));
            for (int i = 1; i <= n; i++)
            {
                int k = i; string name;
                dynamic file = null;
                try { file = Call(() => files.Item(k)); name = Text(Call(() => file.FileName)); } catch (COMException e) { if (IsLost(e.ErrorCode)) throw; continue; }
                finally { Free((object)file); }
                sb.Append("--trimail-partie\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=\"" + Word(name) + "\"\r\n\r\n\r\n");
            }
            Free((object)files);
            return sb.Append("--trimail-partie--\r\n").ToString();
        }

        // ---------------------------------------------------------------- Deplacement et envoi

        public override string Move(IList<uint> uids, string destination)
        {
            if (folder == null || readOnly) throw new InvalidOperationException("Dossier non ouvert en écriture.");
            NotMoved.Clear(); ArrivedAs.Clear();
            return Guard(() =>
            {
                dynamic dest = Call(() => ns.GetFolderFromID(destination, store.StoreID)); int ok = 0; COMException last = null;
                foreach (var id in uids)
                {
                    if (Stop.IsCancellationRequested) { NotMoved.Add(id); continue; }
                    var r = Get(id); dynamic item = r == null ? null : Item(r), moved = null, parent = null;
                    try
                    {
                        // Deplace entre-temps dans Outlook : on n'y touche pas.
                        if (item != null) parent = Call(() => item.Parent);
                        if (item == null || !(bool)Call(() => ns.CompareEntryIDs(parent.EntryID, folderId))) { NotMoved.Add(id); continue; }
                        changed = true;
                        moved = Call(() => item.Move(dest)); ok++;
                        if (r.MessageId.Length == 0) ArrivedAs.Add("outlook:" + (string)Call(() => moved.EntryID));
                        var h = Moved; if (h != null) h(ok);
                    }
                    catch (COMException e) { if (IsLost(e.ErrorCode)) throw; NotMoved.Add(id); last = e; }
                    finally { Free((object)parent); Free((object)moved); Free((object)item); }
                }
                listed = null; byId = null;
                if (ok == 0 && last != null) throw last;
                return (string)null;
            });
        }

        public override void Erase(IList<uint> uids)
        {
            if (folder == null || readOnly) throw new InvalidOperationException("Dossier non ouvert en écriture.");
            NotMoved.Clear(); ArrivedAs.Clear();
            Guard(() =>
            {
                // Hors de la vraie corbeille, Delete ne ferait que deplacer : on refuse.
                dynamic bin = Call(() => store.GetDefaultFolder(3)); int ok = 0; COMException last = null;
                try { if (!(bool)Call(() => ns.CompareEntryIDs(bin.EntryID, folderId))) throw new MailException("Ce dossier n'est pas la corbeille d'Outlook. Vide-le depuis Outlook."); }
                finally { Free((object)bin); }
                foreach (var id in uids)
                {
                    if (Stop.IsCancellationRequested) { NotMoved.Add(id); continue; }
                    var r = Get(id); dynamic item = r == null ? null : Item(r), parent = null;
                    try
                    {
                        if (item != null) parent = Call(() => item.Parent);
                        if (item == null || !(bool)Call(() => ns.CompareEntryIDs(parent.EntryID, folderId))) { NotMoved.Add(id); continue; }
                        changed = true; Call(() => { item.Delete(); return null; }); ok++;
                        var h = Moved; if (h != null) h(ok);
                    }
                    catch (COMException e) { if (IsLost(e.ErrorCode)) throw; NotMoved.Add(id); last = e; }
                    finally { Free((object)parent); Free((object)item); }
                }
                listed = null; byId = null;
                if (ok == 0 && last != null) throw last;
                return 0;
            });
        }

        /// <summary>Demande de desabonnement par mail, depuis la bonne adresse uniquement.</summary>
        public void Send(string to, string subject, string text, bool really = true)
        {
            Guard(() =>
            {
                dynamic acc = FindAccount();
                if (acc == null) throw new MailException("Envoi impossible : ce compte n'est plus dans Outlook.");
                dynamic mail = Call(() => app.CreateItem(0));
                try
                {
                    mail.To = to; mail.Subject = subject; mail.Body = text; mail.DeleteAfterSubmit = true;    // pas de trace inutile dans Envoyes
                    ((object)mail).GetType().InvokeMember("SendUsingAccount", System.Reflection.BindingFlags.SetProperty, null, (object)mail, new object[] { (object)acc });
                    dynamic used = Call(() => mail.SendUsingAccount);
                    if (used == null || !string.Equals((string)used.SmtpAddress, email, StringComparison.OrdinalIgnoreCase)) throw new MailException("Envoi annulé : Outlook aurait utilisé une autre adresse.");
                    if (really) { Call(() => { mail.Send(); return null; }); changed = true; } else mail.Close(1);
                }
                finally { Free((object)mail); }
                return 0;
            });
        }

        public override void Dispose()
        {
            // Outlook invisible se fermera avec nous : on lui laisse le temps d'envoyer les changements.
            // En arriere-plan : le rangement est fini, inutile de faire patienter. Si on quitte, le programme attend la fin.
            if (hidden && changed)
            {
                object a = app, n = ns, s = store;
                new Thread(() => { try { Sync(n, s, 15000); } catch (Exception) { } GC.KeepAlive(a); a = n = s = null; Release(); }) { IsBackground = false }.Start();
            }
            changed = false; folder = store = ns = app = null; Release();
        }
    }
}
