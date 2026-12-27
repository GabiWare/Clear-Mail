// Clear Mail - lecture des en-tetes et du texte des messages.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace TriMail
{
    public class Address
    {
        public string Name = "", Email = "";
        public string Domain { get { return Email.Substring(Email.LastIndexOf('@') + 1); } }
        public string Local { get { int i = Email.LastIndexOf('@'); return i < 0 ? Email : Email.Substring(0, i); } }
    }

    public class Headers
    {
        readonly List<KeyValuePair<string, string>> all = new List<KeyValuePair<string, string>>();

        public static Headers Parse(string raw)
        {
            var h = new Headers();
            string name = null; var val = new StringBuilder();
            foreach (var line in raw.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.Length == 0) break;
                if (line[0] == ' ' || line[0] == '\t') { val.Append(' ').Append(line.Trim()); continue; }
                if (name != null) h.all.Add(new KeyValuePair<string, string>(name, val.ToString()));
                int c = line.IndexOf(':');
                name = c > 0 ? line.Substring(0, c).Trim() : null;
                val.Clear();
                if (c > 0) val.Append(line.Substring(c + 1).Trim());
            }
            if (name != null) h.all.Add(new KeyValuePair<string, string>(name, val.ToString()));
            return h;
        }

        /// <summary>Premiere occurrence (la plus recente, ajoutee par le serveur de reception).</summary>
        public string this[string name]
        {
            get
            {
                foreach (var kv in all) if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)) return kv.Value;
                return "";
            }
        }

        public bool Has(string name) { return this[name].Length > 0; }
    }

    public static class Mime
    {
        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        static readonly Regex Word = new Regex(@"=\?([^?\s]+)\?([bBqQ])\?([^?]*)\?=", RegexOptions.Compiled);

        static Encoding Charset(string name)
        {
            name = (name ?? "").Trim().Trim('"');
            int star = name.IndexOf('*');
            if (star > 0) name = name.Substring(0, star);
            if (name.Length == 0) return Encoding.UTF8;
            try { return Encoding.GetEncoding(name); } catch (ArgumentException) { return Encoding.UTF8; }
        }

        /// <summary>Texte brut Latin-1 vers texte, en UTF-8 quand c'est valide.</summary>
        static string FromRaw(string raw)
        {
            if (raw.All(c => c < 128)) return raw;
            try { return new UTF8Encoding(false, true).GetString(Latin1.GetBytes(raw)); }
            catch (ArgumentException) { return raw; }
        }

        public static string Decode(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            raw = Regex.Replace(raw, @"(\?=)\s+(=\?)", "$1$2");
            var sb = new StringBuilder(); int last = 0;
            var pending = new List<byte>(); string pendingCs = null;
            Action flush = () => { if (pendingCs != null) { sb.Append(Charset(pendingCs).GetString(pending.ToArray())); pending.Clear(); pendingCs = null; } };
            foreach (Match m in Word.Matches(raw))
            {
                if (m.Index > last) { flush(); sb.Append(FromRaw(raw.Substring(last, m.Index - last))); }
                var cs = m.Groups[1].Value;
                if (pendingCs != null && !string.Equals(pendingCs, cs, StringComparison.OrdinalIgnoreCase)) flush();
                pendingCs = cs;     // un caractere peut etre coupe entre deux mots encodes
                pending.AddRange(m.Groups[2].Value.ToUpperInvariant() == "B" ? Base64(m.Groups[3].Value) : Quoted(m.Groups[3].Value.Replace('_', ' ')));
                last = m.Index + m.Length;
            }
            flush();
            sb.Append(FromRaw(raw.Substring(last)));
            return Clean(sb.ToString());
        }

        /// <summary>Retire les caracteres de controle et les marques invisibles qui servent a tromper l'oeil.</summary>
        static string Clean(string s)
        {
            return Regex.Replace(Regex.Replace(s, @"[\u200B-\u200F\u202A-\u202E\u2060-\u2069\uFEFF\u00AD]", ""), @"[\x00-\x1F\x7F]+", " ").Trim();
        }

        static byte[] Base64(string s)
        {
            s = Regex.Replace(s, @"[^A-Za-z0-9+/]", "");
            if (s.Length % 4 == 1) s = s.Substring(0, s.Length - 1);
            return Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='));
        }

        static byte[] Quoted(string s)
        {
            var o = new List<byte>(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '=' && i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]))
                { o.Add(Convert.ToByte(s.Substring(i + 1, 2), 16)); i += 2; }
                else o.Add((byte)s[i]);
            }
            return o.ToArray();
        }

        public static List<Address> Addresses(string raw)
        {
            var list = new List<Address>();
            if (string.IsNullOrEmpty(raw)) return list;
            // Decoupe sur les virgules hors guillemets et hors chevrons, avant tout decodage.
            var parts = new List<string>(); var sb = new StringBuilder(); bool q = false; int angle = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '\\' && q && i + 1 < raw.Length) { sb.Append(c).Append(raw[++i]); continue; }
                if (c == '"') q = !q;
                else if (!q && c == '<') angle++;
                else if (!q && c == '>') angle = 0;
                if (c == ',' && !q && angle == 0) { parts.Add(sb.ToString()); sb.Clear(); } else sb.Append(c);
            }
            parts.Add(sb.ToString());
            foreach (var p in parts)
            {
                var a = new Address();
                int lt = p.LastIndexOf('<'), gt = p.LastIndexOf('>');
                if (lt >= 0 && gt > lt)
                {
                    a.Email = p.Substring(lt + 1, gt - lt - 1);
                    a.Name = Decode(p.Substring(0, lt).Trim().Trim('"').Replace("\\\"", "\""));
                }
                else a.Email = p;
                a.Email = Clean(a.Email).Trim('"', '\'').ToLowerInvariant();
                if (a.Email.Contains("@")) list.Add(a);
            }
            return list;
        }

        public class Content { public string Text = "", Html = ""; public List<string> Files = new List<string>(); public List<Attachment> Parts; }

        /// <summary>full : garde aussi le contenu des pieces jointes et des images.</summary>
        public static Content Body(string raw, bool full = false)
        {
            var c = new Content(); if (full) c.Parts = new List<Attachment>();
            Walk(raw, c, 0);
            return c;
        }

        static string Param(string header, string name)
        {
            var m = Regex.Match(header, @"(?:^|;)\s*" + name + @"\*?\s*=\s*(?:""([^""]*)""|([^;\s]+))", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value + m.Groups[2].Value : "";
        }

        /// <summary>Nom de fichier, y compris accentue ou decoupe en morceaux (RFC 2231).</summary>
        static string Named(string header, string name)
        {
            var bits = Regex.Matches(header, @"(?:^|;)\s*" + name + @"(?:\*(\d+))?(\*)?\s*=\s*(?:""((?:[^""\\]|\\.)*)""|([^;\s]+))", RegexOptions.IgnoreCase).Cast<Match>().ToList();
            var star = bits.Where(m => m.Groups[2].Success || m.Groups[1].Success).OrderBy(m => m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0).ToList();
            if (star.Count == 0) return bits.Count == 0 ? "" : Decode(Regex.Replace(bits[0].Groups[3].Value, @"\\(.)", "$1") + bits[0].Groups[4].Value);
            var bytes = new List<byte>(); string cs = null;
            foreach (var m in star)
            {
                var v = m.Groups[3].Value + m.Groups[4].Value;
                if (!m.Groups[2].Success) { bytes.AddRange(Latin1.GetBytes(v)); continue; }
                var p = v.Split(new[] { '\'' }, 3); if (cs == null && p.Length == 3) { cs = p[0]; v = p[2]; }
                bytes.AddRange(Quoted(v.Replace("=", "=3D").Replace('%', '=')));
            }
            return Clean(Charset(cs).GetString(bytes.ToArray()));
        }

        static void Keep(Content c, Headers h, string body, string name, string type)
        {
            var enc = h["Content-Transfer-Encoding"].Trim().ToLowerInvariant(); var a = new Attachment { Name = name, Type = Regex.Match(type, @"^[\w.+-]+/[\w.+-]+").Value.ToLowerInvariant(), Cid = h["Content-ID"].Trim().Trim('<', '>') };
            if (a.Type.Length == 0) a.Type = Attachment.TypeOf(name);
            a.Data = enc == "base64" ? Base64(body) : enc == "quoted-printable" ? Quoted(Regex.Replace(body, @"=[ \t]*\n", "")) : Latin1.GetBytes(body); a.Size = a.Data.Length; c.Parts.Add(a);
        }

        static void Walk(string raw, Content c, int depth)
        {
            if (depth > 8) return;
            raw = raw.Replace("\r\n", "\n");
            int cut = raw.StartsWith("\n") ? 0 : raw.IndexOf("\n\n", StringComparison.Ordinal);
            var h = Headers.Parse(cut <= 0 ? (cut == 0 ? "" : raw) : raw.Substring(0, cut));
            var body = cut < 0 ? "" : raw.Substring(cut == 0 ? 1 : cut + 2);
            var type = h["Content-Type"];
            var file = Named(h["Content-Disposition"], "filename");
            if (file.Length == 0) file = Named(type, "name");
            bool multi = type.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase);
            if (file.Length == 0 && c.Parts != null && !multi && type.Length > 0 && !Regex.IsMatch(type, @"^text/(plain|html)\b", RegexOptions.IgnoreCase))
                file = type.StartsWith("message/rfc822", StringComparison.OrdinalIgnoreCase) ? "message.eml" : type.StartsWith("text/calendar", StringComparison.OrdinalIgnoreCase) ? "invitation.ics" : type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "image." + Regex.Match(type, @"/(\w+)").Groups[1].Value : "piece-jointe";
            if (file.Length > 0 && !multi) { c.Files.Add(file); if (c.Parts != null) Keep(c, h, body, file, type); return; }
            if (type.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase))
            {
                var b = Param(type, "boundary");
                if (b.Length == 0) return;
                var parts = ("\n" + body).Split(new[] { "\n--" + b }, StringSplitOptions.None);
                for (int i = 1; i < parts.Length; i++)
                {
                    if (parts[i].StartsWith("--")) break;
                    int nl = parts[i].IndexOf('\n');
                    if (nl >= 0) Walk(parts[i].Substring(nl + 1), c, depth + 1);
                }
                return;
            }
            if (type.StartsWith("message/rfc822", StringComparison.OrdinalIgnoreCase)) { Walk(body, c, depth + 1); return; }
            if (type.Length > 0 && !type.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) return;
            var enc = h["Content-Transfer-Encoding"].Trim().ToLowerInvariant();
            byte[] bytes = enc == "base64" ? Base64(body)
                : enc == "quoted-printable" ? Quoted(Regex.Replace(body, @"=[ \t]*\n", ""))
                : Latin1.GetBytes(body);
            var cs = Param(type, "charset");
            var text = cs.Length == 0 ? FromRaw(Latin1.GetString(bytes)) : Charset(cs).GetString(bytes);
            if (type.StartsWith("text/html", StringComparison.OrdinalIgnoreCase)) c.Html += text; else c.Text += text;
        }

        public static string HtmlToText(string html)
        {
            html = Regex.Replace(html, @"<(style|script|head|title)\b.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"\s+", " ");
            html = Regex.Replace(html, @"<(br|/p|/div|/tr|/h\d|/li)\b[^>]*>", "\n", RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<!--.*?-->|<[^>]*>", " ", RegexOptions.Singleline);
            return WebUtility.HtmlDecode(html);
        }

        public static string Preview(Content c, int max)
        {
            var t = c.Text.Trim().Length > 0 ? c.Text : HtmlToText(c.Html);
            t = Regex.Replace(t, @"[\u200B-\u200F\u202A-\u202E\u2060-\u2069\uFEFF\u00AD\u034F]", "");
            t = Regex.Replace(t, @"[ \t\u00A0]+", " ");
            t = string.Join("\n", t.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0));
            return t.Length > max ? t.Substring(0, max) + "…" : t;
        }
    }
}
