// Clear Mail - client IMAP minimal, sans dependance externe.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;

namespace TriMail
{
    public class MailException : Exception
    {
        public MailException(string message) : base(message) { }
        public MailException(string message, Exception inner) : base(message, inner) { }
    }

    public class AuthException : MailException
    {
        public AuthException(string message) : base(message) { }
    }

    /// <summary>Connexion coupee : l'operation peut etre retentee.</summary>
    public class LostException : MailException
    {
        public LostException(string message, Exception inner = null) : base(message, inner) { }
    }

    public enum Security { Ssl, StartTls, None }

    public enum FolderRole { Normal, Inbox, Junk, Trash, Sent, Drafts, All, Skip }

    public class Folder
    {
        public string Raw;          // nom exact cote serveur
        public string Name;         // nom lisible
        public FolderRole Role;
        public uint UidValidity;
        public string Leaf, Parent, Path, Sep;   // nom court, dossier parent (nul : racine), chemin complet, separateur
        public bool Under(Folder top) { return !string.IsNullOrEmpty(top.Sep) && (Path ?? Raw).StartsWith((top.Path ?? top.Raw) + top.Sep, StringComparison.Ordinal); }

        /// <summary>Dossier ou Clear Mail met les messages utiles avant de vider la corbeille.</summary>
        public const string Shelter = "Clear Mail - Utiles";
        public bool IsShelter { get { return Role == FolderRole.Normal && Name != null && Regex.IsMatch(Name, @"(^|[/.\\])" + Regex.Escape(Shelter) + "$"); } }

        public string Label
        {
            get
            {
                switch (Role)
                {
                    case FolderRole.Inbox: return "Réception";
                    case FolderRole.Junk: return "Indésirables";
                    case FolderRole.Trash: return "Corbeille";
                    case FolderRole.All: return "Archives";
                    default: return Name;
                }
            }
        }
    }

    public class FetchedMessage
    {
        public uint Uid;
        public List<string> Flags = new List<string>();
        public DateTime Date;
        public string GmailId;      // numero unique Gmail, commun a tous les libelles
        public string Data = "";    // en-tetes ou corps, en Latin-1 (octets bruts)
    }

    /// <summary>Connexion TCP/TLS partagee par IMAP et SMTP.</summary>
    public class LineStream : IDisposable
    {
        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        const int MaxLiteral = 64 * 1024 * 1024;
        readonly TcpClient tcp;
        readonly string host;
        Stream stream;
        readonly byte[] buffer = new byte[65536];
        int pos, len;

        public LineStream(string host, int port, Security security)
        {
            this.host = host;
            // Sans chiffrement, le mot de passe circulerait en clair : autorise uniquement en local.
            if (security == Security.None && !IsLoopback(host))
                throw new MailException("Connexion non chiffrée refusée : elle exposerait ton mot de passe.");
            tcp = new TcpClient();
            try
            {
                var ar = tcp.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(15000)) throw new LostException("Le serveur " + host + " ne répond pas.");
                tcp.EndConnect(ar);
                stream = tcp.GetStream();
                stream.ReadTimeout = 90000;
                stream.WriteTimeout = 30000;
                if (security == Security.Ssl) StartTls();
            }
            catch (SocketException e)
            {
                tcp.Close();
                throw new LostException("Impossible de joindre " + host + ". Vérifie ta connexion et l'adresse du serveur.", e);
            }
            catch { tcp.Close(); throw; }
        }

        public static bool IsLoopback(string host)
        {
            IPAddress ip;
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
            return IPAddress.TryParse(host, out ip) && IPAddress.IsLoopback(ip);
        }

        public void StartTls()
        {
            // Rien ne doit rester du dialogue en clair (injection de commandes STARTTLS).
            if (pos < len) throw new MailException("Réponse inattendue du serveur avant le chiffrement.");
            var ssl = new SslStream(stream, false, (s, cert, chain, errors) =>
                // Proton Mail Bridge tourne sur ce PC avec un certificat auto-signe.
                errors == SslPolicyErrors.None || IsLoopback(host));
            try { ssl.AuthenticateAsClient(host, null, SslProtocols.None, true); }
            catch (AuthenticationException e)
            {
                throw new MailException("Le certificat de sécurité de " + host + " n'est pas valide. Connexion refusée.", e);
            }
            stream = ssl;
            stream.ReadTimeout = 90000;
        }

        void Fill()
        {
            try { len = stream.Read(buffer, 0, buffer.Length); }
            catch (IOException e) { throw new LostException("La connexion au serveur a été coupée.", e); }
            pos = 0;
            if (len <= 0) { len = 0; throw new LostException("Le serveur a fermé la connexion."); }
        }

        public string ReadLine()
        {
            var sb = new StringBuilder();
            while (true)
            {
                if (pos >= len) Fill();
                int nl = Array.IndexOf(buffer, (byte)'\n', pos, len - pos);
                int end = nl < 0 ? len : nl + 1;
                sb.Append(Latin1.GetString(buffer, pos, end - pos));
                pos = end;
                if (nl >= 0) return sb.ToString();
                if (sb.Length > MaxLiteral) throw new MailException("Réponse du serveur trop longue.");
            }
        }

        public void ReadExact(int count, StringBuilder into)
        {
            if (count > MaxLiteral) throw new MailException("Message trop volumineux.");
            while (count > 0)
            {
                if (pos >= len) Fill();
                int n = Math.Min(count, len - pos);
                into.Append(Latin1.GetString(buffer, pos, n));
                pos += n; count -= n;
            }
        }

        /// <summary>Par morceaux : un gros envoi sur une connexion lente ne depasse pas le delai.</summary>
        public void Write(string text, Action<double> progress = null)
        {
            var b = Latin1.GetBytes(text);
            try
            {
                for (int i = 0; i < b.Length; i += 32768) { stream.Write(b, i, Math.Min(32768, b.Length - i)); if (progress != null) progress(100.0 * i / b.Length); }
                stream.Flush();
            }
            catch (IOException e) { throw new LostException("La connexion au serveur a été coupée.", e); }
        }

        public void Dispose()
        {
            try { if (stream != null) stream.Dispose(); } catch { }
            tcp.Close();
        }
    }

    /// <summary>Acces a une boite, par Internet (IMAP) ou par Outlook installe sur le PC.</summary>
    public abstract partial class MailClient : IDisposable
    {
        public abstract bool Has(string cap);
        public abstract List<Folder> ListFolders();
        public abstract uint Open(string rawFolder, bool readOnly);
        public abstract List<uint> Search(string criteria);
        public abstract List<FetchedMessage> Fetch(IEnumerable<uint> uids, string bodyItem);
        public abstract List<FetchedMessage> FetchLight(uint first, uint last, string item);
        public abstract string Move(IList<uint> uids, string destination);
        /// <summary>Efface pour de bon. Reserve a la corbeille ouverte, sur demande explicite.</summary>
        public abstract void Erase(IList<uint> uids);
        /// <summary>Cree un dossier et renvoie son nom exact.</summary>
        public abstract string Create(string raw);
        public abstract void Dispose();
        /// <summary>Repere durable d'un message, valable apres redemarrage. En IMAP, c'est son numero.</summary>
        public virtual uint Stamp(uint uid) { return uid; }

        // Outlook deplace les messages un par un : certains peuvent rester en place.
        public readonly HashSet<uint> NotMoved = new HashSet<uint>();
        public readonly List<string> ArrivedAs = new List<string>();
        public System.Threading.CancellationToken Stop;
        public Action<int> Moved;
    }

    public partial class ImapClient : MailClient
    {
        static readonly Regex LiteralEnd = new Regex(@"\{(\d+)\}\r?\n$", RegexOptions.Compiled);
        readonly LineStream io;
        int tagNo;
        HashSet<string> caps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string selected;
        bool selectedReadOnly;

        public class Reply { public List<string> Lines = new List<string>(); public string Final = ""; }

        public ImapClient(string host, int port, Security security)
        {
            io = new LineStream(host, port, security);
            try
            {
                var hello = ReadResponse();
                if (!hello.StartsWith("* OK", StringComparison.OrdinalIgnoreCase))
                    throw new MailException("Le serveur a refusé la connexion.");
                if (security == Security.StartTls)
                {
                    Run("STARTTLS");
                    io.StartTls();
                }
                LoadCapabilities();
            }
            catch { io.Dispose(); throw; }
        }

        public override bool Has(string cap) { return caps.Contains(cap); }

        void LoadCapabilities()
        {
            caps.Clear();
            foreach (var l in Run("CAPABILITY").Lines)
                if (l.StartsWith("* CAPABILITY", StringComparison.OrdinalIgnoreCase))
                    foreach (var c in l.Substring(12).Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        caps.Add(c);
        }

        string ReadResponse()
        {
            var sb = new StringBuilder();
            while (true)
            {
                var line = io.ReadLine();
                sb.Append(line);
                var m = LiteralEnd.Match(line);
                if (!m.Success) return sb.ToString();
                io.ReadExact(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), sb);
            }
        }

        public Reply Run(string command, Func<string, string> onContinue = null)
        {
            var tag = "T" + (++tagNo).ToString("0000", CultureInfo.InvariantCulture);
            io.Write(tag + " " + command + "\r\n");
            var reply = new Reply();
            while (true)
            {
                var r = ReadResponse();
                if (r.StartsWith("+"))
                {
                    io.Write((onContinue == null ? "" : onContinue(r)) + "\r\n");
                }
                else if (r.StartsWith(tag + " "))
                {
                    reply.Final = r.Substring(tag.Length + 1).Trim();
                    if (reply.Final.StartsWith("OK", StringComparison.OrdinalIgnoreCase)) return reply;
                    throw new MailException("Le serveur a refusé l'opération : " + Regex.Replace(reply.Final, @"^(NO|BAD)\s*", "", RegexOptions.IgnoreCase));
                }
                else reply.Lines.Add(r);
            }
        }

        public void Login(string user, string password)
        {
            try
            {
                bool ascii = (user + password).All(c => c >= 32 && c < 127);
                if (!ascii || Has("LOGINDISABLED"))
                {
                    var token = Convert.ToBase64String(Encoding.UTF8.GetBytes("\0" + user + "\0" + password));
                    Run("AUTHENTICATE PLAIN", r => token);
                }
                else Run("LOGIN " + Quote(user) + " " + Quote(password));
            }
            catch (MailException e)
            {
                if (e is LostException) throw;
                throw new AuthException("Identifiants refusés par le serveur. " + e.Message);
            }
            LoadCapabilities();
        }

        public void LoginOAuth(string user, string accessToken)
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes("user=" + user + "\x01" + "auth=Bearer " + accessToken + "\x01\x01"));
            bool sent = false;
            try
            {
                // Apres un refus, le serveur envoie un second "+" auquel on repond par une ligne vide.
                Run("AUTHENTICATE XOAUTH2", r => { if (sent) return ""; sent = true; return token; });
            }
            catch (MailException e)
            {
                if (e is LostException) throw;
                throw new AuthException("Connexion refusée. " + e.Message);
            }
            LoadCapabilities();
        }

        public static string Quote(string s)
        {
            if (s.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) throw new MailException("Caractère interdit.");
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        public override List<Folder> ListFolders()
        {
            var cmd = Has("SPECIAL-USE") && Has("LIST-EXTENDED") ? "LIST \"\" \"*\" RETURN (SPECIAL-USE)" : "LIST \"\" \"*\"";
            var found = new List<Folder>();
            foreach (var l in Run(cmd).Lines)
            {
                if (!l.StartsWith("* LIST ", StringComparison.OrdinalIgnoreCase)) continue;
                var t = Tokens.Parse(l.Substring(7));
                if (t.Count < 3) continue;
                var flags = (t[0] as List<object> ?? new List<object>()).OfType<string>().ToList();
                if (HasFlag(flags, "\\Noselect") || HasFlag(flags, "\\NonExistent")) continue;
                var raw = t[2] as string;
                if (string.IsNullOrEmpty(raw)) continue;
                var name = DecodeUtf7(raw);
                var sep = t[1] as string; if (sep == null || sep.Length != 1) sep = ""; int cut = sep.Length == 0 ? -1 : raw.LastIndexOf(sep, StringComparison.Ordinal);
                found.Add(new Folder { Raw = raw, Name = name, Role = RoleOf(flags, name, t[1] as string), Path = raw, Sep = sep, Parent = cut > 0 ? raw.Substring(0, cut) : null, Leaf = DecodeUtf7(raw.Substring(cut + 1)) });
            }
            // Un seul dossier par role : celui annonce par le serveur est liste en premier si doublon.
            foreach (var role in new[] { FolderRole.Junk, FolderRole.Trash, FolderRole.Sent })
                foreach (var extra in found.Where(f => f.Role == role).Skip(1).ToList())
                    extra.Role = role == FolderRole.Sent ? FolderRole.Skip : FolderRole.Normal;
            return found;
        }

        static bool HasFlag(List<string> flags, string f)
        {
            return flags.Any(x => string.Equals(x, f, StringComparison.OrdinalIgnoreCase));
        }

        internal static FolderRole RoleOf(List<string> flags, string name, string sep)
        {
            if (string.Equals(name, "INBOX", StringComparison.OrdinalIgnoreCase)) return FolderRole.Inbox;
            if (HasFlag(flags, "\\Junk")) return FolderRole.Junk;
            if (HasFlag(flags, "\\Trash")) return FolderRole.Trash;
            if (HasFlag(flags, "\\Sent")) return FolderRole.Sent;
            if (HasFlag(flags, "\\Drafts")) return FolderRole.Drafts;
            if (HasFlag(flags, "\\All")) return FolderRole.All;
            // Vues Gmail / Proton qui repetent des messages presents ailleurs.
            if (HasFlag(flags, "\\Flagged") || HasFlag(flags, "\\Important")) return FolderRole.Skip;
            var leaf = name;
            if (!string.IsNullOrEmpty(sep)) leaf = name.Substring(name.LastIndexOf(sep, StringComparison.Ordinal) + sep.Length);
            leaf = leaf.Trim().ToLowerInvariant();
            switch (leaf)
            {
                case "junk": case "spam": case "junk e-mail": case "junk email": case "courrier indésirable":
                case "indésirables": case "indesirables": case "bulk mail": case "bulk": case "pourriel":
                    return FolderRole.Junk;
                case "trash": case "deleted": case "deleted items": case "deleted messages": case "corbeille":
                case "éléments supprimés": case "messages supprimés": case "bin":
                    return FolderRole.Trash;
                case "sent": case "sent items": case "sent messages": case "sent mail": case "envoyés":
                case "messages envoyés": case "éléments envoyés":
                    return FolderRole.Sent;
                case "drafts": case "draft": case "brouillons": case "outbox": case "boîte d'envoi":
                    return FolderRole.Drafts;
                case "all mail": case "tous les messages": return FolderRole.All;
                case "starred": case "suivis": return FolderRole.Skip;
            }
            return FolderRole.Normal;
        }

        /// <summary>Ouvre un dossier. En lecture seule, aucun drapeau (lu/non lu) ne peut changer.</summary>
        public override uint Open(string rawFolder, bool readOnly)
        {
            uint validity = 0;
            selected = null;
            var r = Run((readOnly ? "EXAMINE " : "SELECT ") + Quote(rawFolder));
            foreach (var l in r.Lines)
            {
                var m = Regex.Match(l, @"\[UIDVALIDITY (\d+)\]", RegexOptions.IgnoreCase);
                if (m.Success) validity = uint.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            selected = rawFolder; selectedReadOnly = readOnly;
            return validity;
        }

        public override List<uint> Search(string criteria) { return Ids(Run("UID SEARCH " + criteria)); }

        static List<uint> Ids(Reply r)
        {
            var ids = new List<uint>();
            foreach (var l in r.Lines)
                if (l.StartsWith("* SEARCH", StringComparison.OrdinalIgnoreCase))
                    foreach (var p in l.Substring(8).Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        uint id;
                        if (uint.TryParse(p, out id)) ids.Add(id);
                    }
            ids.Sort();
            return ids;
        }

        public override List<FetchedMessage> Fetch(IEnumerable<uint> uids, string bodyItem)
        {
            var result = new List<FetchedMessage>();
            var set = ToSet(uids);
            if (set.Length == 0) return result;
            foreach (var l in Run("UID FETCH " + set + " (UID FLAGS INTERNALDATE " + bodyItem + ")").Lines)
            {
                var m = Regex.Match(l, @"^\* \d+ FETCH ", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                var t = Tokens.Parse(l.Substring(m.Length));
                var kv = t.Count > 0 ? t[0] as List<object> : null;
                if (kv == null) continue;
                var msg = new FetchedMessage();
                for (int i = 0; i + 1 < kv.Count; i += 2)
                {
                    var key = (kv[i] as string ?? "").ToUpperInvariant();
                    if (key == "UID") uint.TryParse(kv[i + 1] as string, out msg.Uid);
                    else if (key == "FLAGS") msg.Flags = (kv[i + 1] as List<object> ?? new List<object>()).OfType<string>().ToList();
                    else if (key == "INTERNALDATE") msg.Date = ParseInternalDate(kv[i + 1] as string);
                    else if (key.StartsWith("BODY[")) msg.Data = kv[i + 1] as string ?? "";
                }
                if (msg.Uid != 0) result.Add(msg);
            }
            return result;
        }

        /// <summary>Information legere (etats ou numero Gmail) d'une plage de messages.</summary>
        public override List<FetchedMessage> FetchLight(uint first, uint last, string item)
        {
            var result = new List<FetchedMessage>();
            foreach (var l in Run("UID FETCH " + first + ":" + last + " (UID " + item + ")").Lines)
            {
                int i = l.IndexOf(" FETCH (", StringComparison.OrdinalIgnoreCase);
                if (i < 0) continue;
                var kv = Tokens.Parse(l.Substring(i + 7))[0] as List<object>;
                var msg = new FetchedMessage();
                for (int k = 0; kv != null && k + 1 < kv.Count; k += 2)
                {
                    var key = kv[k] as string;
                    if (string.Equals(key, "UID", StringComparison.OrdinalIgnoreCase)) uint.TryParse(kv[k + 1] as string, out msg.Uid);
                    else if (string.Equals(key, "X-GM-MSGID", StringComparison.OrdinalIgnoreCase)) msg.GmailId = kv[k + 1] as string;
                    else if (string.Equals(key, "FLAGS", StringComparison.OrdinalIgnoreCase)) msg.Flags = (kv[k + 1] as List<object> ?? new List<object>()).OfType<string>().ToList();
                }
                if (msg.Uid != 0) result.Add(msg);
            }
            return result;
        }

        static DateTime ParseInternalDate(string s)
        {
            DateTimeOffset d;
            if (s != null && DateTimeOffset.TryParseExact(s.Trim(), "d-MMM-yyyy HH:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                return d.LocalDateTime;
            return DateTime.MinValue;
        }

        /// <summary>Deplace des messages. Renvoie l'ensemble des UID d'arrivee si le serveur l'indique.</summary>
        public override string Move(IList<uint> uids, string destination)
        {
            if (selected == null || selectedReadOnly) throw new InvalidOperationException("Dossier non ouvert en écriture.");
            var set = ToSet(uids);
            if (Has("MOVE")) return CopyUid(Run("UID MOVE " + set + " " + Quote(destination)));
            var copied = CopyUid(Run("UID COPY " + set + " " + Quote(destination)));
            Run("UID STORE " + set + " +FLAGS.SILENT (\\Deleted)");
            // EXPUNGE simple effacerait aussi d'autres messages marques : on ne l'utilise jamais.
            if (Has("UIDPLUS")) Run("UID EXPUNGE " + set);
            return copied;
        }

        public override void Erase(IList<uint> uids)
        {
            if (selected == null || selectedReadOnly) throw new InvalidOperationException("Dossier non ouvert en écriture.");
            // Sans UIDPLUS, il faudrait un EXPUNGE simple, qui effacerait aussi d'autres messages.
            if (!Has("UIDPLUS")) throw new MailException("Ton fournisseur ne permet pas de vider la corbeille d'ici. Fais-le depuis son site.");
            var set = ToSet(uids);
            Run("UID STORE " + set + " +FLAGS.SILENT (\\Deleted)"); Run("UID EXPUNGE " + set);
        }

        static string CopyUid(Reply r)
        {
            foreach (var l in r.Lines.Concat(new[] { r.Final }))
            {
                var m = Regex.Match(l, @"\[COPYUID \d+ [\d:,]+ ([\d:,]+)\]", RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value;
            }
            return null;
        }

        public override string Create(string raw) { Run("CREATE " + Quote(raw)); return raw; }

        public static string ToSet(IEnumerable<uint> uids)
        {
            var sb = new StringBuilder();
            uint start = 0, prev = 0; bool open = false;
            Action flush = () =>
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(start);
                if (prev != start) sb.Append(':').Append(prev);
            };
            foreach (var u in uids.Distinct().OrderBy(x => x))
            {
                if (open && u == prev + 1) { prev = u; continue; }
                if (open) flush();
                start = prev = u; open = true;
            }
            if (open) flush();
            return sb.ToString();
        }

        public static List<uint> FromSet(string set)
        {
            var r = new List<uint>();
            foreach (var p in (set ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var ab = p.Split(':');
                uint a = uint.Parse(ab[0]), b = ab.Length > 1 ? uint.Parse(ab[1]) : a;
                if (b < a) { var t = a; a = b; b = t; }
                for (uint i = a; i <= b && r.Count < 100000; i++) r.Add(i);
            }
            return r;
        }

        public static string DecodeUtf7(string s)
        {
            return Regex.Replace(s, "&([^-]*)-", m =>
            {
                if (m.Groups[1].Length == 0) return "&";
                var b64 = m.Groups[1].Value.Replace(',', '/');
                b64 = b64.PadRight((b64.Length + 3) / 4 * 4, '=');
                try { return Encoding.BigEndianUnicode.GetString(Convert.FromBase64String(b64)); }
                catch (FormatException) { return m.Value; }
            });
        }

        public override void Dispose()
        {
            try { io.Write("T9999 LOGOUT\r\n"); } catch { }
            io.Dispose();
        }
    }

    /// <summary>Decoupe une reponse IMAP en chaines et listes imbriquees.</summary>
    public static class Tokens
    {
        public static List<object> Parse(string s) { int i = 0; return ParseList(s, ref i, 0); }

        static List<object> ParseList(string s, ref int i, int depth)
        {
            var list = new List<object>();
            if (depth > 50) throw new MailException("Réponse du serveur illisible.");
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\r' || c == '\n') { i++; }
                else if (c == '(') { i++; list.Add(ParseList(s, ref i, depth + 1)); }
                else if (c == ')') { i++; return list; }
                else if (c == '"')
                {
                    var sb = new StringBuilder(); i++;
                    while (i < s.Length && s[i] != '"') { if (s[i] == '\\' && i + 1 < s.Length) i++; sb.Append(s[i++]); }
                    i++; list.Add(sb.ToString());
                }
                else if (c == '{')
                {
                    int end = s.IndexOf('}', i), n;
                    if (end < 0 || !int.TryParse(s.Substring(i + 1, end - i - 1), out n)) throw new MailException("Réponse du serveur illisible.");
                    i = s.IndexOf('\n', end) + 1;
                    n = Math.Min(n, s.Length - i);
                    list.Add(s.Substring(i, n)); i += n;
                }
                else
                {
                    int start = i;
                    while (i < s.Length && " ()\r\n\"".IndexOf(s[i]) < 0)
                    {
                        if (s[i] == '[') { int e = s.IndexOf(']', i); i = e < 0 ? s.Length : e + 1; }
                        else i++;
                    }
                    var atom = s.Substring(start, i - start);
                    if (i == start) i++;
                    list.Add(string.Equals(atom, "NIL", StringComparison.OrdinalIgnoreCase) ? null : atom);
                }
            }
            return list;
        }
    }
}
