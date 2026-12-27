// Clear Mail - espace Courrier, sans interface : lire, ecrire, envoyer et gerer les messages.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TriMail
{
    /// <summary>Une ligne de la liste des messages.</summary>
    public class Note : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public override string ToString() { return Subject; }
        public uint Uid; public string MessageId = "", ToLabel = ""; public Address From = new Address(); public DateTime Date;
        /// <summary>Dossier d'envoi : on montre le destinataire plutot que toi.</summary>
        public bool Outbound;
        public string Subject { get; set; }
        public bool HasFile { get; set; }
        public bool Answered { get; set; }
        bool seen, flagged;
        public bool Seen { get { return seen; } set { seen = value; Changed("Seen"); } }
        public bool Flagged { get { return flagged; } set { flagged = value; Changed("Flagged"); } }
        void Changed(string n) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(n)); }
        public string Who { get { return Outbound ? "À : " + (ToLabel.Length > 0 ? ToLabel : "(personne)") : From.Name.Length > 0 ? From.Name : From.Email.Length > 0 ? From.Email : "(inconnu)"; } }
        public object Face { get { return Look.Of(Outbound ? "" : From.Email, Outbound ? ToLabel : From.Name, Outbound ? Genuine.Unknown : Look.Recall(MessageId)); } }
        public string Title { get { return Subject.Length > 0 ? Subject : "(sans objet)"; } }
        public string DateLabel { get { return Date == DateTime.MinValue ? "" : Date.Date == DateTime.Today ? Date.ToString("HH:mm") : Date.Year == DateTime.Now.Year ? Date.ToString("d MMM") : Date.ToString("d MMM yyyy"); } }
    }

    public class Attachment
    {
        public override string ToString() { return Name; }
        public string Name { get; set; }
        public string Type = "application/octet-stream", Cid = "", Path;
        public byte[] Data;
        public long Size;
        public int Index;           // rang dans le message d'origine, pour Outlook
        public bool Inline;         // image du texte, pas une piece jointe
        public string SizeLabel { get { return Size < 1024 ? Size + " o" : Size < 1048576 ? (Size / 1024) + " Ko" : (Size / 1048576.0).ToString("0.0") + " Mo"; } }

        /// <summary>Nom sans danger pour le disque.</summary>
        public static string Clean(string name)
        {
            name = Regex.Replace(name ?? "", @"[\u200B-\u200F\u202A-\u202E\u2060-\u2069\uFEFF]", ""); name = name.Substring(name.LastIndexOfAny(new[] { '/', '\\' }) + 1);
            foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.', ' '); if (name.Length > 120) name = name.Substring(0, 100) + System.IO.Path.GetExtension(name);
            return name.Length == 0 ? "piece-jointe" : Regex.IsMatch(name, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase) ? "_" + name : name;
        }

        public static bool IsRisky(string name) { return Regex.IsMatch(name, @"\.(exe|scr|com|pif|bat|cmd|ps1|vbs?|vbe|jse?|wsf|wsh|hta|msi|msix|appx|lnk|reg|jar|iso|img|vhdx?|chm|cpl|url|scf|xll|docm|xlsm|pptm|one)$", RegexOptions.IgnoreCase); }

        public static string TypeOf(string name)
        {
            switch (System.IO.Path.GetExtension(name).ToLowerInvariant())
            {
                case ".pdf": return "application/pdf"; case ".png": return "image/png"; case ".jpg": case ".jpeg": return "image/jpeg"; case ".gif": return "image/gif"; case ".webp": return "image/webp";
                case ".txt": return "text/plain"; case ".csv": return "text/csv"; case ".zip": return "application/zip"; case ".mp3": return "audio/mpeg"; case ".mp4": return "video/mp4"; case ".ics": return "text/calendar";
                case ".docx": return "application/vnd.openxmlformats-officedocument.wordprocessingml.document"; case ".xlsx": return "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"; case ".pptx": return "application/vnd.openxmlformats-officedocument.presentationml.presentation";
                default: return "application/octet-stream";
            }
        }
    }

    /// <summary>Un message ouvert, en entier.</summary>
    public class Letter
    {
        public uint Uid; public Address From = new Address(); public DateTime Date;
        public List<Address> To = new List<Address>(), Cc = new List<Address>(), Bcc = new List<Address>(), ReplyTo = new List<Address>();
        public string Subject = "", MessageId = "", References = "", InReplyTo = "", Html = "", Text = "";
        public List<Attachment> Files = new List<Attachment>();
        public IEnumerable<Attachment> Joined { get { return Files.Where(f => !f.Inline); } }

        public static Letter Parse(string raw)
        {
            var h = Headers.Parse(raw); var c = Mime.Body(raw, true); DateTimeOffset d;
            var l = new Letter
            {
                From = Mime.Addresses(h["From"]).FirstOrDefault() ?? new Address(), To = Mime.Addresses(h["To"]), Cc = Mime.Addresses(h["Cc"]), Bcc = Mime.Addresses(h["Bcc"]), ReplyTo = Mime.Addresses(h["Reply-To"]),
                Subject = Mime.Decode(h["Subject"]), MessageId = h["Message-ID"].Trim(), References = h["References"], InReplyTo = h["In-Reply-To"], Html = c.Html, Text = c.Text, Files = c.Parts
            };
            if (DateTimeOffset.TryParse(Regex.Replace(h["Date"], @"\s*\([^)]*\)\s*$", ""), CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) l.Date = d.LocalDateTime;
            l.Sort(); return l;
        }

        /// <summary>Une image citee dans le texte n'est pas montree comme piece jointe.</summary>
        public void Sort() { foreach (var f in Files) f.Inline = f.Cid.Length > 0 && Html.IndexOf("cid:" + f.Cid, StringComparison.OrdinalIgnoreCase) >= 0; }
    }

    public enum LetterKind { New, Reply, Forward, Draft }

    /// <summary>Un message a envoyer ou a garder en brouillon.</summary>
    public class Outgoing
    {
        public LetterKind Kind; public uint SourceUid; public string SourceRaw;
        public List<Address> To = new List<Address>(), Cc = new List<Address>(), Bcc = new List<Address>();
        public string Subject = "", Html = "", InReplyTo = "", References = "";
        public List<Attachment> Files = new List<Attachment>();
        public IEnumerable<Address> Everyone { get { return To.Concat(Cc).Concat(Bcc); } }
    }

    public class Signature
    {
        public override string ToString() { return Name; }
        public string Id { get; set; }
        public string Name { get; set; }
        public string Html { get; set; }
    }

    // -------------------------------------------------------------------- Ce que chaque connexion doit savoir faire

    public abstract partial class MailClient
    {
        /// <summary>Montrer aussi les invitations et les avis de non-remise (espace Courrier).</summary>
        public bool Everything;
        public abstract List<Note> Notes(IList<uint> ids);
        public abstract List<uint> Find(string text);
        public abstract Letter Read(uint uid);
        public abstract void Mark(IList<uint> uids, string flag, bool on);
        public abstract int Unread(string raw);
        public abstract void SaveFile(uint uid, Attachment f, string path);
        /// <summary>Du plus recent au plus ancien.</summary>
        public virtual List<uint> Newest(List<uint> ids) { return ids.OrderByDescending(i => i).ToList(); }
    }

    public partial class ImapClient
    {
        static string Bytes(string s) { return Encoding.GetEncoding(28591).GetString(Encoding.UTF8.GetBytes(s)); }

        public override List<Note> Notes(IList<uint> ids)
        {
            var l = new List<Note>();
            foreach (var m in Fetch(ids, "BODY.PEEK[HEADER.FIELDS (FROM TO SUBJECT MESSAGE-ID CONTENT-TYPE)]"))
            {
                var h = Headers.Parse(m.Data); var to = Mime.Addresses(h["To"]);
                l.Add(new Note
                {
                    Uid = m.Uid, From = Mime.Addresses(h["From"]).FirstOrDefault() ?? new Address(), ToLabel = string.Join(", ", to.Select(a => a.Name.Length > 0 ? a.Name : a.Email)), Subject = Mime.Decode(h["Subject"]), Date = m.Date, MessageId = h["Message-ID"].Trim(),
                    Seen = HasFlag(m.Flags, "\\Seen"), Flagged = HasFlag(m.Flags, "\\Flagged"), Answered = HasFlag(m.Flags, "\\Answered"), HasFile = h["Content-Type"].StartsWith("multipart/mixed", StringComparison.OrdinalIgnoreCase)
                });
            }
            return l;
        }

        public override List<uint> Find(string text)
        {
            text = Regex.Replace(text, @"[\r\n\0]+", " ").Trim();
            if (text.All(c => c >= 32 && c < 127)) { var q = Quote(text); return Search("OR FROM " + q + " OR TO " + q + " SUBJECT " + q); }
            // Accents : le texte part tel quel, en UTF-8, annonce par sa longueur.
            var b = Bytes(text); var size = "{" + b.Length + "}"; int n = 0;
            return Ids(Run("UID SEARCH CHARSET UTF-8 OR FROM " + size, r => ++n == 1 ? b + " OR TO " + size : n == 2 ? b + " SUBJECT " + size : b));
        }

        public override Letter Read(uint uid)
        {
            var m = Fetch(new[] { uid }, "BODY.PEEK[]").FirstOrDefault(); if (m == null) throw new MailException("Ce message n'est plus dans ce dossier. Actualise la liste.");
            var l = Letter.Parse(m.Data); l.Uid = uid; if (m.Date != DateTime.MinValue) l.Date = m.Date; return l;
        }

        public override void Mark(IList<uint> uids, string flag, bool on)
        {
            if (selected == null || selectedReadOnly) throw new InvalidOperationException("Dossier non ouvert en écriture.");
            Run("UID STORE " + ToSet(uids) + " " + (on ? "+" : "-") + "FLAGS.SILENT (" + flag + ")");
        }

        public override int Unread(string raw)
        {
            foreach (var l in Run("STATUS " + Quote(raw) + " (UNSEEN)").Lines) { var m = Regex.Match(l, @"UNSEEN (\d+)", RegexOptions.IgnoreCase); if (m.Success) return int.Parse(m.Groups[1].Value); }
            return 0;
        }

        public override void SaveFile(uint uid, Attachment f, string path) { File.WriteAllBytes(path, f.Data ?? new byte[0]); }

        public void Append(string raw, string flags, string data) { Run("APPEND " + Quote(raw) + " (" + flags + ") {" + data.Length + "}", r => data); }

        /// <summary>Remplace un brouillon : efface l'ancien si le serveur le permet, sinon le met a la corbeille.</summary>
        public void Drop(string raw, uint uid, List<Folder> folders)
        {
            Open(raw, false); if (Search("UID " + uid).Count == 0) return;
            if (Has("UIDPLUS")) { Erase(new[] { uid }); return; }
            var bin = folders.FirstOrDefault(f => f.Role == FolderRole.Trash); if (bin != null) Move(new[] { uid }, bin.Raw);
        }
    }

    public partial class OutlookClient
    {
        const string PrTo = Tag + "0E04001F", PrHasFile = Tag + "0E1B000B", PrCid = Tag + "3712001F", PrFile = Tag + "37010102", PrSender = Tag + "5D01001F";

        static DateTime When(Row r) { return r.Date == DateTime.MinValue ? r.Touched : r.Date; }

        public override List<uint> Newest(List<uint> ids) { return ids.OrderByDescending(i => When(Get(i))).ToList(); }

        public override List<Note> Notes(IList<uint> ids)
        {
            return ids.Select(i => new { i, r = Get(i) }).Where(x => x.r != null).Select(x => new Note
            {
                Uid = x.i, From = new Address { Name = x.r.Name, Email = x.r.Address.Contains("@") ? x.r.Address.ToLowerInvariant() : "" }, ToLabel = x.r.To, Subject = x.r.Subject, Date = When(x.r), MessageId = x.r.MessageId,
                Seen = x.r.Seen, Flagged = x.r.Flagged, Answered = x.r.Answered, HasFile = x.r.HasFile
            }).ToList();
        }

        public override List<uint> Find(string text)
        {
            var ci = CultureInfo.CurrentCulture.CompareInfo; const CompareOptions soft = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            return Guard(() => List().Where(i => { var r = Get(i); return new[] { r.Name, r.Address, r.To, r.Subject }.Any(s => ci.IndexOf(s, text, soft) >= 0); }).ToList());
        }

        public override int Unread(string raw) { return Guard(() => (int)Call(() => ns.GetFolderFromID(raw, store.StoreID).UnReadItemCount)); }

        static object Prop(dynamic o, string name)
        {
            dynamic pa = Call(() => o.PropertyAccessor);
            try { return Call(() => pa.GetProperty(name)); }
            catch (COMException e) { if (IsLost(e.ErrorCode)) throw; return null; }
            finally { Free((object)pa); }
        }

        /// <summary>Une invitation ou un avis n'a pas toutes les proprietes d'un message.</summary>
        static string Maybe(Func<object> get)
        {
            try { return Call(get) as string ?? ""; }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return ""; }
            catch (COMException e) { if (IsLost(e.ErrorCode)) throw; return ""; }
        }

        public override Letter Read(uint uid)
        {
            return Guard(() =>
            {
                var r = Get(uid); dynamic item = r == null ? null : Item(r); if (item == null) throw new MailException("Ce message n'est plus dans ce dossier. Actualise la liste.");
                try
                {
                    var l = new Letter { Uid = uid, Subject = r.Subject, Date = When(r), MessageId = r.MessageId, From = new Address { Name = r.Name, Email = r.Address.ToLowerInvariant() } };
                    if (!l.From.Email.Contains("@")) l.From.Email = (Prop(item, PrSender) as string ?? "").ToLowerInvariant();
                    var h = Headers.Parse(Keep((Prop(item, PrHeaders) as string ?? "").Trim(), new HashSet<string>(new[] { "Reply-To", "References" }, StringComparer.OrdinalIgnoreCase)));
                    l.ReplyTo = Mime.Addresses(h["Reply-To"]); l.References = h["References"];
                    l.Html = Maybe(() => item.HTMLBody); if (l.Html.Length == 0) l.Text = Maybe(() => item.Body);
                    dynamic all = null; try { all = Call(() => item.Recipients); } catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                    int n = all == null ? 0 : Math.Min(200, (int)Call(() => all.Count));
                    for (int i = 1; i <= n; i++)
                    {
                        int k = i; dynamic one = Call(() => all.Item(k)); var mail = Maybe(() => one.Address); if (!mail.Contains("@")) mail = Prop(one, PrSmtp) as string ?? "";
                        var a = new Address { Name = Text(Maybe(() => one.Name)), Email = Text(mail).ToLowerInvariant() }; int type = (int)Call(() => one.Type); (type == 2 ? l.Cc : type == 3 ? l.Bcc : l.To).Add(a); Free((object)one);
                    }
                    Free((object)all);
                    dynamic files = Call(() => item.Attachments); n = Math.Min(100, (int)Call(() => files.Count));
                    for (int i = 1; i <= n; i++)
                    {
                        int k = i; dynamic f = Call(() => files.Item(k)); var name = Text(Maybe(() => f.FileName));
                        if (name.Length > 0)
                        {
                            var x = new Attachment { Name = name, Index = k, Size = (int)Call(() => f.Size), Cid = Prop(f, PrCid) as string ?? "", Type = Attachment.TypeOf(name) };
                            if (x.Cid.Length > 0 && x.Size < 5000000 && l.Html.IndexOf("cid:" + x.Cid, StringComparison.OrdinalIgnoreCase) >= 0) x.Data = Prop(f, PrFile) as byte[];
                            l.Files.Add(x);
                        }
                        Free((object)f);
                    }
                    Free((object)files); l.Sort(); return l;
                }
                finally { Free((object)item); }
            });
        }

        public override void SaveFile(uint uid, Attachment f, string path)
        {
            Guard(() =>
            {
                var r = Get(uid); dynamic item = r == null ? null : Item(r); if (item == null) throw new MailException("Ce message n'est plus dans ce dossier.");
                try { Call(() => { item.Attachments.Item(f.Index).SaveAsFile(path); return null; }); } finally { Free((object)item); }
                return 0;
            });
        }

        public override void Mark(IList<uint> uids, string flag, bool on)
        {
            Guard(() =>
            {
                foreach (var id in uids)
                {
                    var r = Get(id); dynamic item = r == null ? null : Item(r); if (item == null) continue;
                    try
                    {
                        changed = true;
                        if (flag == "\\Seen") { Call(() => { item.UnRead = !on; item.Save(); return null; }); r.Seen = on; }
                        else if (flag == "\\Flagged") { Call(() => { if (on) item.MarkAsTask(4); else item.ClearTaskFlag(); item.Save(); return null; }); r.Flagged = on; }
                    }
                    finally { Free((object)item); }
                }
                return 0;
            });
        }

        /// <summary>Envoie ou garde en brouillon. Repondre et transferer partent du message d'origine : Outlook conserve la conversation et ses pieces jointes.</summary>
        public void Post(Outgoing m, bool send)
        {
            Guard(() =>
            {
                dynamic acc = FindAccount(); if (acc == null) throw new MailException("Envoi impossible : ce compte n'est plus dans Outlook.");
                var r = m.SourceUid == 0 ? null : Get(m.SourceUid); dynamic src = r == null ? null : Item(r), mail = null;
                if (src == null && m.Files.Any(f => f.Path == null && !f.Inline)) throw new MailException("Le message d'origine n'est plus là : ses pièces jointes sont introuvables. Retire-les, puis réessaie.");
                try
                {
                    mail = src == null || m.Kind == LetterKind.New ? Call(() => app.CreateItem(0)) : m.Kind == LetterKind.Draft ? src : m.Kind == LetterKind.Forward ? Call(() => src.Forward()) : Call(() => src.Reply());
                    Func<List<Address>, string> line = l => string.Join("; ", l.Select(a => a.Email));
                    mail.To = line(m.To); mail.CC = line(m.Cc); mail.BCC = line(m.Bcc); mail.Subject = m.Subject; mail.HTMLBody = m.Html;
                    // Pieces jointes reprises du message d'origine : on enleve celles que tu as retirees.
                    dynamic files = Call(() => mail.Attachments); var kept = m.Files.Where(f => f.Path == null && !f.Inline).Select(f => f.Name).ToList(); var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = (int)Call(() => files.Count); i >= 1; i--)
                    {
                        int k = i; dynamic f = Call(() => files.Item(k)); var name = Text(Maybe(() => f.FileName)); var cid = Prop(f, PrCid) as string ?? "";
                        bool inText = cid.Length > 0 && m.Html.IndexOf("cid:" + cid, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (inText) have.Add(cid); if (!inText && !kept.Remove(name)) Call(() => { f.Delete(); return null; });
                        Free((object)f);
                    }
                    if (kept.Count > 0) throw new MailException("Outlook n'a pas repris « " + kept[0] + " ». Enregistre ce fichier, puis joins-le toi-même.");
                    foreach (var f in m.Files.Where(x => x.Path != null)) Free((object)Call(() => files.Add(f.Path)));
                    foreach (var f in m.Files.Where(x => x.Inline && x.Data != null && x.Path == null && !have.Contains(x.Cid)))
                    {
                        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "clearmail-" + Guid.NewGuid().ToString("N")); System.IO.Directory.CreateDirectory(dir);
                        try
                        {
                            var at = System.IO.Path.Combine(dir, Attachment.Clean(f.Name)); System.IO.File.WriteAllBytes(at, f.Data); dynamic pic = Call(() => files.Add(at)), pa = Call(() => pic.PropertyAccessor);
                            Call(() => { pa.SetProperty(PrCid, f.Cid); pa.SetProperty(Tag + "7FFE000B", true); return null; }); Free((object)pa); Free((object)pic);
                        }
                        finally { try { System.IO.Directory.Delete(dir, true); } catch (System.IO.IOException) { } }
                    }
                    Free((object)files);
                    ((object)mail).GetType().InvokeMember("SendUsingAccount", System.Reflection.BindingFlags.SetProperty, null, (object)mail, new object[] { (object)acc });
                    dynamic used = Call(() => mail.SendUsingAccount);
                    if (used == null || !string.Equals((string)used.SmtpAddress, email, StringComparison.OrdinalIgnoreCase)) throw new MailException("Envoi annulé : Outlook aurait utilisé une autre adresse.");
                    changed = true;
                    if (send) Call(() => { mail.Send(); return null; });
                    else
                    {
                        Call(() => { mail.Save(); return null; }); dynamic parent = Call(() => mail.Parent);
                        // Outlook range par defaut dans la boite principale : on ramene le brouillon dans la bonne.
                        if ((string)Call(() => parent.StoreID) != (string)Call(() => store.StoreID)) Free((object)Call(() => mail.Move(store.GetDefaultFolder(16))));
                    }
                }
                finally { if (!ReferenceEquals((object)mail, (object)src)) Free((object)mail); Free((object)src); }
                if (hidden && send) { Sync(20000); changed = false; }
                return 0;
            });
        }
    }

    // -------------------------------------------------------------------- Connexion gardee ouverte

    /// <summary>Une seule connexion pour l'espace Courrier, une demande a la fois. Elle se retablit seule.</summary>
    public class Desk : IDisposable
    {
        public readonly Account Account; public List<Folder> Folders = new List<Folder>();
        readonly SemaphoreSlim gate = new SemaphoreSlim(1); MailClient client; bool closed;
        public bool Busy { get { return gate.CurrentCount == 0; } }

        public Desk(Account a) { Account = a; }

        public async Task<T> Do<T>(Func<MailClient, T> work, bool again = true)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(() =>
                {
                    for (int n = 1; ; n++)
                    {
                        if (closed) throw new OperationCanceledException();
                        try { if (client == null) { client = Engine.Connect(Account); client.Everything = true; } return work(client); }
                        catch (LostException) { if (client != null) client.Dispose(); client = null; if (!again || n == 2) throw; }
                    }
                }).ConfigureAwait(false);
            }
            finally { gate.Release(); }
        }

        /// <summary>Deplace, et renvoie de quoi annuler.</summary>
        public Task<Journal> Move(List<Note> notes, Folder from, Folder to)
        {
            return Do(c =>
            {
                uint validity = c.Open(to.Raw, true); Engine.CheckValidity(c.Open(from.Raw, false), from.UidValidity);
                var j = new Journal { Date = DateTime.UtcNow, AccountId = Account.Id, AccountEmail = Account.Email, Kind = "courrier" };
                for (int i = 0; i < notes.Count; i += 500)
                {
                    Shift(c, j, notes.OrderBy(x => x.Uid).Skip(i).Take(500).ToList(), from, to, validity);
                }
                return j;
            });
        }

        /// <summary>Deplace un lot du dossier ouvert. Note avant d'agir : une coupure en plein deplacement reste annulable.</summary>
        public static int Shift(MailClient c, Journal j, List<Note> part, Folder from, Folder to, uint validity)
        {
            var mv = new Move { From = from.Raw, To = to.Raw, FromLabel = from.Label, ToLabel = to.Label, ToValidity = validity, Count = part.Count, MessageIds = part.Select(x => x.MessageId).Where(x => x.Length > 0).ToList() }; j.Moves.Add(mv);
            try { mv.Uids = c.Move(part.Select(x => x.Uid).ToList(), to.Raw); } catch (LostException) { throw; } catch (MailException) { j.Moves.Remove(mv); throw; }
            if (mv.Uids != null) mv.MessageIds = null;
            if (c.NotMoved.Count > 0 || c.ArrivedAs.Count > 0) { var went = part.Where(x => !c.NotMoved.Contains(x.Uid)).ToList(); mv.Count = went.Count; mv.MessageIds = went.Select(x => x.MessageId).Where(x => x.Length > 0).Concat(c.ArrivedAs).ToList(); }
            if (mv.Count == 0) j.Moves.Remove(mv); return mv.Count;
        }

        public void Dispose() { closed = true; if (!gate.Wait(20000)) return; try { if (client != null) client.Dispose(); } catch (MailException) { } client = null; gate.Release(); }
    }

    // -------------------------------------------------------------------- Ecriture et envoi

    public static class Courier
    {
        public const long MaxFiles = 25 * 1024 * 1024;
        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        static readonly Regex Valid = new Regex(@"^[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)+$");

        /// <summary>Lit "Nom &lt;adresse&gt;; autre@site.fr". Une adresse fausse est signalee, jamais ignoree.</summary>
        public static List<Address> Parse(string text)
        {
            var l = new List<Address>();
            foreach (var part in Regex.Split(text ?? "", @"[;,\r\n]+(?=(?:[^""]*""[^""]*"")*[^""]*$)"))
            {
                var p = part.Trim(); if (p.Length == 0) continue;
                var m = Regex.Match(p, @"^""?(.*?)""?\s*<\s*([^<>\s]+)\s*>$"); var a = new Address { Name = m.Success ? Line(m.Groups[1].Value) : "", Email = m.Success ? m.Groups[2].Value : p };
                if (!Valid.IsMatch(a.Email)) throw new MailException("Cette adresse n'est pas valide : " + p);
                if (!l.Any(x => string.Equals(x.Email, a.Email, StringComparison.OrdinalIgnoreCase))) l.Add(a);
            }
            return l;
        }

        public static string Show(IEnumerable<Address> l) { return string.Join("; ", l.Where(a => a.Email.Length > 0).Select(a => a.Name.Length > 0 && a.Name != a.Email ? "\"" + a.Name.Replace("\"", "") + "\" <" + a.Email + ">" : a.Email)); }

        static string Line(string s) { return Regex.Replace(s ?? "", @"[\x00-\x1F\x7F]+", " ").Trim(); }
        static string B64(byte[] b) { return Convert.ToBase64String(b, Base64FormattingOptions.InsertLineBreaks); }

        /// <summary>Texte accentue dans un en-tete : morceaux courts, sans couper un caractere.</summary>
        static string Words(string s)
        {
            s = Line(s); if (s.All(c => c >= 32 && c < 127) && !s.Contains("=?") && s.Length < 200) return s;
            var parts = new List<string>(); var sb = new StringBuilder(); var e = StringInfo.GetTextElementEnumerator(s);
            while (e.MoveNext()) { var t = (string)e.Current; if (sb.Length > 0 && Encoding.UTF8.GetByteCount(sb + t) > 42) { parts.Add(sb.ToString()); sb.Clear(); } sb.Append(t); }
            parts.Add(sb.ToString()); return string.Join("\r\n ", parts.Select(p => "=?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(p)) + "?="));
        }

        static string Line(IEnumerable<Address> l) { return string.Join(",\r\n ", l.Select(a => a.Name.Length == 0 ? "<" + a.Email + ">" : (a.Name.All(c => c >= 32 && c < 127) ? "\"" + a.Name.Replace("\\", "").Replace("\"", "") + "\"" : Words(a.Name)) + " <" + a.Email + ">")); }

        static string Ids(string s) { return string.Join("\r\n ", Regex.Matches(s ?? "", @"<[^<>\s]{1,250}>").Cast<Match>().Select(m => m.Value).Reverse().Take(20).Reverse()); }

        static string Part(string type, byte[] data, string extra = "") { return "Content-Type: " + type + "\r\nContent-Transfer-Encoding: base64\r\n" + extra + "\r\n" + B64(data) + "\r\n"; }

        static string Multi(string kind, IEnumerable<string> parts)
        {
            var b = "=_" + Guid.NewGuid().ToString("N"); return "Content-Type: multipart/" + kind + "; boundary=\"" + b + "\"\r\n\r\n" + string.Concat(parts.Select(p => "--" + b + "\r\n" + p)) + "--" + b + "--\r\n";
        }

        static string FilePart(Attachment f)
        {
            var name = Attachment.Clean(f.Name); var plain = Regex.Replace(name, @"[^\x20-\x7E]|[""\\]", "_"); var data = f.Data ?? File.ReadAllBytes(f.Path); var type = Regex.IsMatch(f.Type, @"^[\w.+-]+/[\w.+-]+$") ? f.Type : "application/octet-stream";
            return Part(type + "; name=\"" + plain + "\"", data, "Content-Disposition: " + (f.Inline ? "inline" : "attachment") + "; filename=\"" + plain + "\"" + (plain == name ? "" : ";\r\n filename*=UTF-8''" + Uri.EscapeDataString(name)) + "\r\n" + (f.Inline ? "Content-ID: <" + Line(f.Cid).Trim('<', '>') + ">\r\n" : ""));
        }

        /// <summary>Le message complet, tel qu'il voyage. Les destinataires caches n'y figurent que dans un brouillon ou la copie d'envoi.</summary>
        public static string Build(Account a, Outgoing m, string id, bool bcc)
        {
            var now = DateTimeOffset.Now; var sb = new StringBuilder();
            sb.Append("From: ").Append(Line(new[] { new Address { Name = Line(a.DisplayName), Email = a.Email } })).Append("\r\n");
            if (m.To.Count > 0) sb.Append("To: ").Append(Line(m.To)).Append("\r\n"); if (m.Cc.Count > 0) sb.Append("Cc: ").Append(Line(m.Cc)).Append("\r\n"); if (bcc && m.Bcc.Count > 0) sb.Append("Bcc: ").Append(Line(m.Bcc)).Append("\r\n");
            sb.Append("Subject: ").Append(Words(m.Subject)).Append("\r\nDate: ").Append(now.ToString("ddd, dd MMM yyyy HH:mm:ss ", CultureInfo.InvariantCulture)).Append(now.ToString("zzz", CultureInfo.InvariantCulture).Replace(":", "")).Append("\r\nMessage-ID: ").Append(id).Append("\r\n");
            var re = Ids(m.InReplyTo); if (re.Length > 0) sb.Append("In-Reply-To: ").Append(re).Append("\r\nReferences: ").Append(Ids(m.References + " " + m.InReplyTo)).Append("\r\n");
            sb.Append("MIME-Version: 1.0\r\n");
            var body = Multi("alternative", new[] { Part("text/plain; charset=utf-8", Encoding.UTF8.GetBytes(Mime.Preview(new Mime.Content { Html = m.Html }, 200000).Replace("\n", "\r\n"))), Part("text/html; charset=utf-8", Encoding.UTF8.GetBytes(m.Html)) });
            var pics = m.Files.Where(f => f.Inline).ToList(); var files = m.Files.Where(f => !f.Inline).ToList();
            if (pics.Count > 0) body = Multi("related", new[] { body }.Concat(pics.Select(FilePart)));
            if (files.Count > 0) body = Multi("mixed", new[] { body }.Concat(files.Select(FilePart)));
            return sb.Append(body).ToString();
        }

        /// <summary>Une image posee dans le texte voyage avec le message, au lieu d'etre ecrite dedans : la plupart des messageries bloquent la seconde forme.</summary>
        public static void Embed(Outgoing m)
        {
            var seen = new Dictionary<string, string>();
            m.Html = Regex.Replace(m.Html, "src=\"data:(image/(?:png|jpeg|gif));base64,([A-Za-z0-9+/=]+)\"", x =>
            {
                string cid; var key = x.Groups[2].Value;
                if (!seen.TryGetValue(key, out cid))
                {
                    byte[] b; try { b = Convert.FromBase64String(key); } catch (FormatException) { return x.Value; }
                    seen[key] = cid = Guid.NewGuid().ToString("N") + "@clearmail"; var type = x.Groups[1].Value;
                    m.Files.Add(new Attachment { Name = "image" + seen.Count + (type == "image/jpeg" ? ".jpg" : type == "image/gif" ? ".gif" : ".png"), Type = type, Cid = cid, Data = b, Size = b.Length, Inline = true });
                }
                return "src=\"cid:" + cid + "\"";
            });
        }

        static string NewId(Account a) { return "<" + Guid.NewGuid().ToString("N") + "@" + a.Email.Split('@').Last() + ">"; }

        /// <summary>Envoie. Le message part une seule fois ; une erreur sur la copie ou le brouillon revient comme simple avertissement.</summary>
        public static string Send(Desk desk, Outgoing m, IProgress<double> progress)
        {
            if (!m.Everyone.Any()) throw new MailException("Ajoute au moins un destinataire.");
            var a = desk.Account; if (a.Outlook) { desk.Do(c => { ((OutlookClient)c).Post(m, true); return 0; }, false).GetAwaiter().GetResult(); return null; }
            var id = NewId(a); Smtp.Send(a, m.Everyone.Select(x => x.Email).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), Build(a, m, id, false), progress);
            try
            {
                using (var c = (ImapClient)Engine.Connect(a))
                {
                    var sent = desk.Folders.FirstOrDefault(f => f.Role == FolderRole.Sent);
                    // Gmail et Microsoft gardent eux-memes une copie.
                    if (sent != null && !Regex.IsMatch(a.SmtpHost ?? "", @"(gmail|googlemail|outlook|office365)\.com$", RegexOptions.IgnoreCase))
                    {
                        c.Open(sent.Raw, true); if (c.Search("HEADER Message-ID " + ImapClient.Quote(id)).Count == 0) c.Append(sent.Raw, "\\Seen", Build(a, m, id, true));
                    }
                    if (m.Kind == LetterKind.Draft && m.SourceUid != 0) c.Drop(m.SourceRaw, m.SourceUid, desk.Folders);
                    if (m.Kind == LetterKind.Reply && m.SourceUid != 0) { c.Open(m.SourceRaw, false); c.Mark(new[] { m.SourceUid }, "\\Answered", true); }
                }
                return null;
            }
            catch (MailException e) { return "Ton message est bien parti, mais sa copie dans « Envoyés » ou le rangement du brouillon n'a pas pu se faire. Ne le renvoie pas.\n\n" + e.Message; }
        }

        public static void Draft(Desk desk, Outgoing m)
        {
            var a = desk.Account; if (a.Outlook) { desk.Do(c => { ((OutlookClient)c).Post(m, false); return 0; }, false).GetAwaiter().GetResult(); return; }
            var box = Drafts(desk.Folders); if (box == null) throw new MailException("Cette boîte n'a pas de dossier Brouillons.");
            using (var c = (ImapClient)Engine.Connect(a))
            {
                c.Append(box.Raw, "\\Draft \\Seen", Build(a, m, NewId(a), true));
                // L'ancien ne part qu'une fois le nouveau enregistre.
                if (m.Kind == LetterKind.Draft && m.SourceUid != 0) c.Drop(m.SourceRaw, m.SourceUid, desk.Folders);
            }
        }

        public static bool IsOutbox(Folder f) { return Regex.IsMatch(f.Name ?? "", @"(outbox|bo[iî]te d['’]envoi)$", RegexOptions.IgnoreCase); }
        public static Folder Drafts(List<Folder> l) { return l.FirstOrDefault(f => f.Role == FolderRole.Drafts && !IsOutbox(f)); }

        /// <summary>Enleve d'un message cite tout ce qui peut agir : scripts, cadres, formulaires. La mise en page reste.</summary>
        public static string Safe(string html)
        {
            html = Regex.Replace(html, @"<!--.*?-->", "", RegexOptions.Singleline);
            html = Regex.Replace(html, @"<(script|iframe|object|embed|noscript|title|applet|svg|math|template)\b.*?</\1\s*>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"</?(!doctype|html|head|body|meta|link|base|form|input|button|select|textarea|script|iframe|object|embed|noscript|title|applet|svg|math|template|frame|frameset)\b[^>]*>", "", RegexOptions.IgnoreCase);
            return Regex.Replace(html, @"<[a-zA-Z][^>]*>", m => Regex.Replace(Regex.Replace(m.Value, @"[\s/""']on[a-z]+\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", " ", RegexOptions.IgnoreCase), @"(href|src|action|background)\s*=\s*([""']?)\s*(javascript|vbscript|data:text)[^""'\s>]*", "$1=$2#", RegexOptions.IgnoreCase));
        }

        public static string FromText(string text)
        {
            var h = WebUtility.HtmlEncode((text ?? "").Replace("\r\n", "\n"));
            h = Regex.Replace(h, @"https?://[^\s<>""']+?(?=&gt;|&quot;|&#39;|[).,;:!?]*(?:\s|$))", m => "<a href=\"" + m.Value + "\">" + m.Value + "</a>");
            return h.Replace("\n", "<br>");
        }

        public static string Quote(Letter l, bool forward)
        {
            Func<string, string> e = WebUtility.HtmlEncode; var who = e(Show(new[] { l.From }).Replace("\"", "")); var body = l.Html.Trim().Length > 0 ? Safe(l.Html) : FromText(l.Text); var date = e(l.Date.ToString("d MMMM yyyy à HH:mm", CultureInfo.GetCultureInfo("fr-FR")));
            if (forward) return "<br><div style=\"border-top:1px solid #ccc;padding-top:10px\">---------- Message transféré ----------<br>De : " + who + "<br>Date : " + date + "<br>Objet : " + e(l.Subject) + "<br>À : " + e(Show(l.To).Replace("\"", "")) + "</div><br><div>" + body + "</div>";
            return "<br><div>Le " + date + ", " + who + " a écrit :</div><blockquote style=\"margin:8px 0 0 0;padding-left:12px;border-left:2px solid #ccc\">" + body + "</blockquote>";
        }

        public static string Prefix(string p, string subject) { return Regex.IsMatch(subject, p == "Re: " ? @"^\s*(re|ré|aw)\s*:" : @"^\s*(fwd?|tr)\s*:", RegexOptions.IgnoreCase) ? subject : p + subject; }
    }
}
