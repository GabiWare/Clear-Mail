// Clear Mail - boite fictive. Un petit serveur local (IMAP, SMTP, HTTP) sert au mode
// demonstration et aux tests : le vrai code tourne, sans toucher a un vrai compte.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace TriMail
{
    public class DemoServer : IDisposable
    {
        public class Msg { public uint Uid; public string Raw; public HashSet<string> Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase); public DateTime Date; }
        public class Box { public string Name, Attr; public uint Next = 1, Validity = 7; public List<Msg> Msgs = new List<Msg>(); }

        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        public const string Me = "demo@exemple.fr", Password = "démo \"pass\"";
        public readonly List<Box> Boxes = new List<Box>();
        public readonly List<string> Posts = new List<string>(), Mails = new List<string>(), Rcpts = new List<string>(), Commands = new List<string>();
        public bool SupportsMove = true, Gmail;
        public int Delay, KoPerSecond, MaxClients = 99;    // reseau simule (tests)
        int clients;
        public int DropEvery;       // coupe la connexion toutes les N lectures (tests)
        int reads;
        public bool DropMove, NoDelete;       // coupe juste apres un deplacement, avant la reponse (tests)
        public long HeaderBytes;    // volume telecharge (tests)
        readonly TcpListener imap, smtp;
        readonly HttpListener http = new HttpListener();
        public readonly int HttpPort;
        volatile bool stop;
        readonly object gate = new object();

        public DemoServer()
        {
            imap = new TcpListener(IPAddress.Loopback, 0); imap.Start();
            smtp = new TcpListener(IPAddress.Loopback, 0); smtp.Start();
            HttpPort = MicrosoftLogin.FreePort();
            http.Prefixes.Add("http://localhost:" + HttpPort + "/"); http.Start();
            Task.Factory.StartNew(() => Accept(imap, Imap), TaskCreationOptions.LongRunning);
            Task.Factory.StartNew(() => Accept(smtp, SmtpSession), TaskCreationOptions.LongRunning);
            Task.Factory.StartNew(Http, TaskCreationOptions.LongRunning);
            foreach (var b in new[] { "INBOX|", "Envoy&AOk-s|\\Sent", "Brouillons|\\Drafts", "Ind&AOk-sirables|\\Junk", "Corbeille|\\Trash", "Voyages|" })
                Boxes.Add(new Box { Name = b.Split('|')[0], Attr = b.Split('|')[1] });
            Fill();
        }

        public Account Account()
        {
            var a = new Account
            {
                Id = "demo", Email = Me, User = Me, IsDemo = true, ImapHost = "127.0.0.1", ImapPort = ((IPEndPoint)imap.LocalEndpoint).Port, ImapSecurity = Security.None,
                SmtpHost = "127.0.0.1", SmtpPort = ((IPEndPoint)smtp.LocalEndpoint).Port, SmtpSecurity = Security.None
            };
            a.SetSecret(Password);
            return a;
        }

        public Box this[string attrOrName] { get { return Boxes.First(b => b.Name == attrOrName || b.Attr == attrOrName); } }

        // ------------------------------------------------------------ Contenu

        static string Enc(string s) { return s.All(c => c < 128) ? s : "=?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(s)) + "?="; }

        public Msg Add(string box, string name, string email, string subject, int daysAgo, string extra = "", string flags = "", string body = "Bonjour,\r\n\r\nCeci est un message fictif.", string auth = "pass", string type = "text/plain")
        {
            var b = this[box];
            var date = DateTime.Now.Date.AddDays(-daysAgo).AddHours(8 + (b.Next * 7) % 12).AddMinutes((b.Next * 13) % 60);
            var results = auth == null ? "" : "Authentication-Results: mx.exemple.fr; dkim=" + auth + "; spf=" + auth + "; dmarc=" + auth + "\r\n";
            var m = new Msg
            {
                Uid = b.Next++, Date = date,
                Raw = results + "From: " + Enc(name) + " <" + email + ">\r\nTo: <" + Me + ">\r\nSubject: " + Enc(subject) + "\r\nMessage-ID: <" + Guid.NewGuid().ToString("N") + "@test>\r\n"
                    + (extra.Length > 0 ? extra.Trim() + "\r\n" : "") + "MIME-Version: 1.0\r\nContent-Type: " + type + "; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n"
                    + Regex.Replace(Convert.ToBase64String(Encoding.UTF8.GetBytes(body)), ".{1,76}", "$0\r\n")
            };
            foreach (var f in flags.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) m.Flags.Add(f);
            b.Msgs.Add(m);
            return m;
        }

        void Fill()
        {
            string junk = "Ind&AOk-sirables", trash = "Corbeille";
            Func<string, string> oneClick = id => "List-Unsubscribe: <http://localhost:" + HttpPort + "/u/" + id + ">\r\nList-Unsubscribe-Post: List-Unsubscribe=One-Click\r\nList-Id: <" + id + ".liste>";
            Func<string, string> byMail = id => "List-Unsubscribe: <mailto:unsubscribe@" + id + "?subject=stop-" + id + ">\r\nPrecedence: bulk";
            Func<string, string> web = id => "List-Unsubscribe: <https://" + id + "/desabonnement>\r\nPrecedence: bulk";

            var promos = new[]
            {
                new[] { "Maison Verlaine", "news@maison-verlaine.example", "one", "Nouvelle collection : la maille d'hiver|-30 % sur les manteaux, ce week-end seulement|Dernière chance avant minuit|Vos pièces préférées sont de retour|Livraison offerte dès 40 €" },
                new[] { "Volt & Co", "offres@voltco.example", "one", "Black Friday prolongé : jusqu'à -50 %|Le casque du moment à prix cassé|Bon plan : écrans 27 pouces|Vente flash, 6 heures pour en profiter" },
                new[] { "Atelier Pain Doré", "bonjour@paindore.example", "mail", "Notre recette du dimanche|La newsletter de décembre|Découvrez la brioche feuilletée" },
                new[] { "Kilomètre Zéro", "newsletter@kmzero.example", "mail", "5 idées de week-ends en train|Offres de voyage : cap sur la Bretagne" },
                new[] { "Forme Club", "club@formeclub.example", "web", "Profitez de 2 mois offerts|Votre sélection de cours|Offre exclusive réservée aux membres" },
                new[] { "Le Brief Tech", "hello@brieftech.example", "one", "L'actu tech du lundi|L'actu tech du mardi|L'actu tech du mercredi|L'actu tech du jeudi|L'actu tech du vendredi|Le récap de la semaine" },
            };
            int d = 1;
            foreach (var p in promos)
            {
                var id = p[1].Split('@')[1];
                var x = p[2] == "one" ? oneClick(id) : p[2] == "mail" ? byMail(id) : web(id);
                foreach (var s in p[3].Split('|')) { Add("INBOX", p[0], p[1], s, d, x, d % 3 == 0 ? "\\Seen" : ""); d = d % 40 + 3; }
            }

            Add("INBOX", "Service Colissimo", "suivi@colis-livraison-fr.top", "Votre colis est en attente : frais de livraison à régler", 1, "", "", "<p>Votre colis est bloqué.</p><a href=\"http://203.0.113.9/payer\">www.laposte.fr</a>", null, "text/html");
            Add("INBOX", "PayPal", "securite@paypa1-verification.com", "Votre compte a été suspendu, vérifiez vos informations", 2, "", "", "Confirmez votre compte sous 24h.", "fail");
            Add("INBOX", "Assurance Maladie", "contact@carte-renouvellement.info", "Renouvelez votre carte vitale", 4, "Reply-To: <dossier.vitale@gmail.com>", "", "Merci de mettre à jour vos coordonnées.", null);
            Add("INBOX", "Netflix", "no-reply@mail-abonnement.click", "Votre paiement a échoué : action requise", 6, "", "\\Seen", "Mettez à jour votre moyen de paiement.", "fail");
            Add("INBOX", "Service client", "support@espace-securise.example", "Mise à jour de votre espace", 7, "Reply-To: <aide.espace@gmail.com>", "", "<p>Connectez-vous :</p><a href=\"https://autre-site.example/login\">www.ma-banque.example</a>", null, "text/html");
            Add("INBOX", "Livraison Express", "notif@livraison-express.example", "Dernier rappel : votre colis sera retourné", 5, "Reply-To: <colis.express@gmail.com>", "", "Bonjour, contactez-nous.", null);

            var photo = Add("INBOX", "Camille Roux", "camille.roux@exemple.org", "Photos du week-end", 1, "", "\\Seen");
            Func<byte[], string> b64 = x => Convert.ToBase64String(x, Base64FormattingOptions.InsertLineBreaks) + "\r\n"; Func<string, byte[]> utf = x => Encoding.UTF8.GetBytes(x);
            photo.Raw = photo.Raw.Substring(0, photo.Raw.IndexOf("Content-Type:", StringComparison.Ordinal)) + "Content-Type: multipart/mixed; boundary=\"photos\"\r\n\r\n--photos\r\nContent-Type: multipart/related; boundary=\"texte\"\r\n\r\n--texte\r\nContent-Type: text/html; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n"
                + b64(utf("<p>Coucou !</p><p>Voici un aperçu, <b>dis-moi lesquelles</b> tu veux imprimer. Je dois les déposer avant vendredi.</p><p><img src=\"cid:vue@demo\" width=\"420\" alt=\"Le lac au lever du jour\"></p><p>À samedi,<br>Camille</p>")) + "--texte\r\nContent-Type: image/jpeg; name=\"vue.jpg\"\r\nContent-ID: <vue@demo>\r\nContent-Disposition: inline; filename=\"vue.jpg\"\r\nContent-Transfer-Encoding: base64\r\n\r\n"
                + b64(Landscape()) + "--texte--\r\n--photos\r\nContent-Type: text/plain; name=\"liste.txt\"\r\nContent-Disposition: attachment; filename=\"liste.txt\";\r\n filename*=UTF-8''liste%20des%20photos%20%C3%A0%20imprimer.txt\r\nContent-Transfer-Encoding: base64\r\n\r\n" + b64(utf("1. Le lac\r\n2. La cabane\r\n3. Le sentier")) + "--photos--\r\n";
            Add("INBOX", "Volt & Co", "commande@voltco.example", "Confirmation de votre commande n° 48213", 3, oneClick("voltco-commandes.example"), "\\Seen");
            Add("INBOX", "Cabinet Dentaire Lemoine", "rdv@cabinet-lemoine.example", "Rappel : rendez-vous le 6 janvier à 9 h 30", 2);
            Add("INBOX", "Impôts", "ne-pas-repondre@dgfip.finances.gouv.fr", "Votre avis d'impôt est disponible", 12, "", "\\Seen");
            Add("INBOX", "Énergie Claire", "factures@energieclaire.example", "Votre facture de décembre", 8, "", "\\Seen");
            Add("INBOX", "Thomas Girard", "t.girard@exemple.org", "Re: devis pour la terrasse", 9, "", "\\Seen \\Answered");
            Add("INBOX", "Banque du Centre", "alertes@banqueducentre.example", "Votre relevé de compte est disponible", 15, "", "\\Seen");
            Add("Voyages", "Hôtel des Alpes", "reservation@hoteldesalpes.example", "Confirmation de réservation, 14 au 17 février", 20, "", "\\Seen");
            Add("Voyages", "Kilomètre Zéro", "newsletter@kmzero.example", "Où partir en janvier ?", 33, byMail("kmzero.example"), "\\Seen");

            Add(junk, "Thomas Girard", "t.girard@exemple.org", "Nouvelle version du devis", 4);
            Add(junk, "Mairie de Valmont", "etat-civil@valmont.example", "Votre rendez-vous passeport est confirmé", 6);
            Add(junk, "Casino Royal", "win@jackpot-now.xyz", "Vous avez gagné 5 000 € !", 3, "", "", "Cliquez ici", null);
            Add(junk, "Crypto Gains", "vip@gains-rapides.top", "Bitcoin : argent facile garanti", 5, "", "", "Cliquez ici", "fail");
            Add(trash, "Camille Roux", "camille.roux@exemple.org", "Adresse pour samedi", 10);
            Add(trash, "Maison Verlaine", "news@maison-verlaine.example", "Soldes privés", 21, oneClick("maison-verlaine.example"), "\\Seen");
            Add(trash, "Thomas Girard", "t.girard@exemple.org", "Ancien plan", 60, "", "\\Seen");

            foreach (var to in new[] { "Camille Roux|camille.roux@exemple.org", "Thomas Girard|t.girard@exemple.org" })
            {
                var m = Add("Envoy&AOk-s", "Moi", Me, "Message envoyé", 14, "", "\\Seen");
                m.Raw = m.Raw.Replace("To: <" + Me + ">", "To: \"" + to.Split('|')[0] + "\" <" + to.Split('|')[1] + ">");
            }
        }

        static byte[] Landscape()
        {
            using (var b = new System.Drawing.Bitmap(840, 420)) using (var g = System.Drawing.Graphics.FromImage(b)) using (var o = new System.IO.MemoryStream())
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; Func<int, System.Drawing.Color> c = x => System.Drawing.Color.FromArgb(unchecked((int)0xFF000000) | x);
                using (var sky = new System.Drawing.Drawing2D.LinearGradientBrush(new System.Drawing.Rectangle(0, 0, 840, 280), c(0x2B3A67), c(0xF7B267), 90f)) g.FillRectangle(sky, 0, 0, 840, 280);
                using (var sun = new System.Drawing.SolidBrush(c(0xFFE3A3))) g.FillEllipse(sun, 560, 150, 90, 90);
                using (var m = new System.Drawing.SolidBrush(c(0x3D4E6C))) g.FillPolygon(m, new[] { new System.Drawing.Point(0, 280), new System.Drawing.Point(170, 110), new System.Drawing.Point(300, 230), new System.Drawing.Point(430, 90), new System.Drawing.Point(640, 280) });
                using (var w = new System.Drawing.Drawing2D.LinearGradientBrush(new System.Drawing.Rectangle(0, 279, 840, 142), c(0xD98F5C), c(0x24345A), 90f)) g.FillRectangle(w, 0, 280, 840, 140);
                b.Save(o, System.Drawing.Imaging.ImageFormat.Jpeg); return o.ToArray();
            }
        }

        // ------------------------------------------------------------ Serveurs

        void Accept(TcpListener l, Action<NetworkStream> session)
        {
            while (!stop)
            {
                TcpClient c;
                try { c = l.AcceptTcpClient(); } catch (SocketException) { return; } catch (ObjectDisposedException) { return; }
                Task.Factory.StartNew(() => { try { using (c) session(c.GetStream()); } catch (System.IO.IOException) { } }, TaskCreationOptions.LongRunning);
            }
        }

        static string Line(NetworkStream s)
        {
            var sb = new StringBuilder(); int b;
            while ((b = s.ReadByte()) >= 0) { if (b == '\n') return sb.ToString().TrimEnd('\r'); sb.Append((char)b); }
            return null;
        }

        /// <summary>Une commande, avec ses blocs annonces par leur longueur ({12}).</summary>
        static string Full(NetworkStream s)
        {
            var line = Line(s); if (line == null) return null;
            while (true)
            {
                var m = Regex.Match(line, @"\{(\d+)\}$"); if (!m.Success) return line;
                Send(s, "+ vas-y\r\n"); var b = new byte[int.Parse(m.Groups[1].Value)]; int at = 0, n; while (at < b.Length) { if ((n = s.Read(b, at, b.Length - at)) <= 0) return null; at += n; }
                line += "\r\n" + Latin1.GetString(b) + Line(s);
            }
        }

        static void Send(NetworkStream s, string t) { var b = Latin1.GetBytes(t); s.Write(b, 0, b.Length); }

        void Imap(NetworkStream s)
        {
            if (System.Threading.Interlocked.Increment(ref clients) > MaxClients) { System.Threading.Interlocked.Decrement(ref clients); Send(s, "* BYE trop de connexions\r\n"); return; }
            try { ImapSession(s); } finally { System.Threading.Interlocked.Decrement(ref clients); }
        }

        void ImapSession(NetworkStream s)
        {
            Send(s, "* OK Demo pret\r\n");
            Box box = null; bool ro = true; string line;
            while ((line = Full(s)) != null)
            {
                var sp = line.IndexOf(' '); var tag = line.Substring(0, sp); var cmd = line.Substring(sp + 1);
                var up = cmd.ToUpperInvariant(); string ok = "OK fait", no = null, late = "";
                lock (gate)
                {
                    Commands.Add(up.StartsWith("LOGIN") || up.StartsWith("AUTH") ? "(connexion)" : cmd);
                    var args = Tokens.Parse(cmd);
                    if (up == "CAPABILITY") Send(s, "* CAPABILITY IMAP4rev1 AUTH=PLAIN SPECIAL-USE UIDPLUS" + (SupportsMove ? " MOVE" : "") + (Gmail ? " X-GM-EXT-1" : "") + "\r\n");
                    else if (up.StartsWith("AUTHENTICATE PLAIN"))
                    {
                        Send(s, "+ \r\n");
                        if (Encoding.UTF8.GetString(Convert.FromBase64String(Line(s))) != "\0" + Me + "\0" + Password) no = "NO identifiants invalides";
                    }
                    else if (up.StartsWith("LOGIN")) no = "NO identifiants invalides";
                    else if (up.StartsWith("LIST")) foreach (var b in Boxes) Send(s, "* LIST (\\HasNoChildren" + (b.Attr.Length > 0 ? " " + b.Attr : "") + ") \"/\" \"" + b.Name + "\"\r\n");
                    else if (up.StartsWith("SELECT") || up.StartsWith("EXAMINE"))
                    {
                        box = Boxes.FirstOrDefault(b => b.Name == (string)args[1]); ro = up[0] == 'E';
                        if (box == null) no = "NO dossier inconnu";
                        else Send(s, "* " + box.Msgs.Count + " EXISTS\r\n* OK [UIDVALIDITY " + box.Validity + "] ok\r\n");
                    }
                    else if (up.StartsWith("UID SEARCH")) Send(s, "* SEARCH " + string.Join(" ", Search(box, args).Select(m => m.Uid)) + "\r\n");
                    else if (up.StartsWith("UID FETCH"))
                    {
                        if (DropEvery > 0 && ++reads % DropEvery == 0) return;
                        var ids = new HashSet<uint>(ImapClient.FromSet((string)args[2])); int n = 0; var sb = new StringBuilder();
                        foreach (var m in box.Msgs) { n++; if (ids.Contains(m.Uid)) sb.Append(Fetch(n, m, cmd)); }
                        if (cmd.Contains("BODY")) HeaderBytes += sb.Length;
                        late = sb.ToString();
                    }
                    else if (up.StartsWith("UID MOVE") || up.StartsWith("UID COPY"))
                    {
                        var move = up.StartsWith("UID MOVE");
                        var ids = new HashSet<uint>(ImapClient.FromSet((string)args[2])); var dest = this[(string)args[3]];
                        if (ro && move) no = "NO lecture seule";
                        else
                        {
                            var hit = box.Msgs.Where(m => ids.Contains(m.Uid)).ToList(); var first = dest.Next;
                            if (move) box.Msgs.RemoveAll(m => ids.Contains(m.Uid));
                            foreach (var m in hit)
                            {
                                dest.Msgs.Add(new Msg { Uid = dest.Next++, Raw = m.Raw, Date = m.Date, Flags = new HashSet<string>(m.Flags, StringComparer.OrdinalIgnoreCase) });
                            }
                            if (DropMove) { DropMove = false; return; }
                            var code = hit.Count == 0 ? "" : "[COPYUID " + dest.Validity + " " + ImapClient.ToSet(hit.Select(m => m.Uid)) + " " + first + ":" + (dest.Next - 1) + "] ";
                            if (move) Send(s, "* OK " + code + "ok\r\n"); else ok = "OK " + code + "fait";
                        }
                    }
                    else if (up.StartsWith("UID STORE")) { if (ro) no = "NO lecture seule"; else { var ids = ImapClient.FromSet((string)args[2]); foreach (var m in box.Msgs.Where(m => ids.Contains(m.Uid))) foreach (string f in (List<object>)args[4]) if (((string)args[3])[0] == '-') m.Flags.Remove(f); else m.Flags.Add(f); } }
                    else if (up.StartsWith("STATUS")) Send(s, "* STATUS \"" + args[1] + "\" (UNSEEN " + this[(string)args[1]].Msgs.Count(m => !m.Flags.Contains("\\Seen")) + ")\r\n");
                    else if (up.StartsWith("APPEND")) { var to = this[(string)args[1]]; to.Msgs.Add(new Msg { Uid = to.Next++, Raw = (string)args[3], Date = DateTime.Now, Flags = new HashSet<string>(((List<object>)args[2]).Cast<string>(), StringComparer.OrdinalIgnoreCase) }); }
                    else if (up.StartsWith("UID EXPUNGE")) { var ids = ImapClient.FromSet((string)args[2]); box.Msgs.RemoveAll(m => ids.Contains(m.Uid) && m.Flags.Contains("\\Deleted")); }
                    else if (up.StartsWith("CREATE")) { if (Boxes.Any(b => b.Name == (string)args[1])) no = "NO existe deja"; else Boxes.Add(new Box { Name = (string)args[1], Attr = "" }); }
                    else if (up.StartsWith("RENAME"))
                    {
                        string was = (string)args[1], now = (string)args[2]; if (Boxes.All(b => b.Name != was) || Boxes.Any(b => b.Name == now)) no = "NO impossible";
                        else foreach (var b in Boxes) if (b.Name == was || b.Name.StartsWith(was + "/")) b.Name = now + b.Name.Substring(was.Length);
                    }
                    else if (up.StartsWith("DELETE")) { if (NoDelete || Boxes.RemoveAll(b => b.Name == (string)args[1] && b.Attr.Length == 0) == 0) no = "NO dossier protege"; }
                    else if (up.StartsWith("SUBSCRIBE") || up.StartsWith("UNSUBSCRIBE")) { }
                    else if (up == "LOGOUT") return;
                    else no = "BAD commande inconnue";
                }
                if (Delay > 0) System.Threading.Thread.Sleep(Delay + (KoPerSecond > 0 ? late.Length / KoPerSecond : 0));
                Send(s, late + tag + " " + (no ?? ok) + "\r\n");
            }
        }

        static IEnumerable<Msg> Search(Box b, List<object> a)
        {
            var key = ((string)a[2]).ToUpperInvariant(); bool utf = key == "CHARSET"; if (utf) key = "OR";
            if (key == "OR")
            {
                var q = (string)a[utf ? 6 : 4]; if (utf) q = Encoding.UTF8.GetString(Latin1.GetBytes(q));
                return b.Msgs.Where(m => { var h = Headers.Parse(m.Raw); return new[] { "From", "To", "Subject" }.Any(n => Mime.Decode(h[n]).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0); });
            }
            if (key == "SINCE") { var d = DateTime.ParseExact((string)a[3], "d-MMM-yyyy", CultureInfo.InvariantCulture); return b.Msgs.Where(m => m.Date >= d); }
            if (key == "UID") { var ids = ImapClient.FromSet((string)a[3]); return b.Msgs.Where(m => ids.Contains(m.Uid)); }
            if (key == "UNSEEN") return b.Msgs.Where(m => !m.Flags.Contains("\\Seen")); if (key == "UNDELETED") return b.Msgs.Where(m => !m.Flags.Contains("\\Deleted"));
            if (key == "HEADER") return b.Msgs.Where(m => m.Raw.Contains((string)a[4]));
            return b.Msgs;
        }

        static string Fetch(int n, Msg m, string cmd)
        {
            if (cmd.Contains("X-GM-MSGID")) return "* " + n + " FETCH (X-GM-MSGID " + (uint)m.Raw.GetHashCode() + " UID " + m.Uid + ")\r\n";
            if (!cmd.Contains("BODY")) return "* " + n + " FETCH (UID " + m.Uid + " FLAGS (" + string.Join(" ", m.Flags) + "))\r\n";
            string data, label;
            var f = Regex.Match(cmd, @"HEADER\.FIELDS \(([^)]*)\)");
            if (f.Success)
            {
                var want = new HashSet<string>(f.Groups[1].Value.Split(' '), StringComparer.OrdinalIgnoreCase);
                var head = m.Raw.Substring(0, m.Raw.IndexOf("\r\n\r\n", StringComparison.Ordinal));
                data = string.Concat(head.Split(new[] { "\r\n" }, StringSplitOptions.None).Where(l => want.Contains(l.Split(':')[0])).Select(l => l + "\r\n")) + "\r\n";
                label = "BODY[HEADER.FIELDS (" + f.Groups[1].Value + ")]";
            }
            else { data = m.Raw; label = cmd.Contains("[]<") ? "BODY[]<0>" : "BODY[]"; }
            return "* " + n + " FETCH (UID " + m.Uid + " FLAGS (" + string.Join(" ", m.Flags) + ") INTERNALDATE \"" + m.Date.ToString("dd-MMM-yyyy HH:mm:ss ", CultureInfo.InvariantCulture)
                + new DateTimeOffset(m.Date).ToString("zzz", CultureInfo.InvariantCulture).Replace(":", "") + "\" " + label + " {" + data.Length + "}\r\n" + data + ")\r\n";
        }

        void SmtpSession(NetworkStream s)
        {
            Send(s, "220 demo\r\n"); string line;
            while ((line = Line(s)) != null)
            {
                if (line.StartsWith("EHLO")) Send(s, "250-demo\r\n250 AUTH PLAIN LOGIN\r\n");
                else if (line.StartsWith("AUTH")) Send(s, "235 ok\r\n");
                else if (line == "DATA")
                {
                    Send(s, "354 vas-y\r\n"); var sb = new StringBuilder(); string l;
                    while ((l = Line(s)) != null && l != ".") sb.AppendLine(l);
                    lock (gate) Mails.Add(sb.ToString());
                    Send(s, "250 ok\r\n");
                }
                else if (line == "QUIT") return;
                else if (line.StartsWith("RCPT") && line.Contains("refuse@")) Send(s, "550 adresse inconnue\r\n");
                else if (line.StartsWith("RCPT")) { lock (gate) Rcpts.Add(line.Substring(8).Trim('<', '>')); Send(s, "250 ok\r\n"); }
                else Send(s, "250 ok\r\n");
            }
        }

        void Http()
        {
            while (!stop)
            {
                HttpListenerContext c;
                try { c = http.GetContext(); } catch (HttpListenerException) { return; } catch (ObjectDisposedException) { return; } catch (InvalidOperationException) { return; }
                string body; using (var r = new System.IO.StreamReader(c.Request.InputStream)) body = r.ReadToEnd();
                lock (gate) Posts.Add(c.Request.HttpMethod + " " + c.Request.Url.AbsolutePath + " " + body);
                c.Response.StatusCode = 200; c.Response.Close();
            }
        }

        public void Dispose() { stop = true; imap.Stop(); smtp.Stop(); http.Close(); }
    }
}
