// Clear Mail - comptes, reglages chiffres et connexion Microsoft.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TriMail
{
    public class Account
    {
        public string Id { get; set; }
        public string Email { get; set; }
        public string User { get; set; }
        public string DisplayName { get; set; }  // nom vu par tes correspondants
        public string ImapHost { get; set; }
        public int ImapPort { get; set; }
        public Security ImapSecurity { get; set; }
        public string SmtpHost { get; set; }
        public int SmtpPort { get; set; }
        public Security SmtpSecurity { get; set; }
        public bool OAuth { get; set; }
        public bool Outlook { get; set; }       // passe par Outlook classique installe sur ce PC
        public string ClientId { get; set; }
        public string Secret { get; set; }      // mot de passe ou jeton, chiffre par Windows (DPAPI)
        public DateTime LastScan { get; set; }

        [ScriptIgnore] public bool IsDemo { get; set; }
        [ScriptIgnore] public string AccessToken { get; set; }
        [ScriptIgnore] public DateTime AccessExpires { get; set; }
        [ScriptIgnore] public string ServerLabel { get { return IsDemo ? "Boîte fictive" : Outlook ? "Par Outlook de ce PC" : ImapHost + " : " + ImapPort; } }

        public override string ToString() { return Email; }

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TriMail.v1");

        public void SetSecret(string s)
        {
            Secret = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), Entropy, DataProtectionScope.CurrentUser));
        }

        public string GetSecret()
        {
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Secret), Entropy, DataProtectionScope.CurrentUser)); }
            catch (Exception e)
            {
                if (e is CryptographicException || e is FormatException || e is ArgumentNullException)
                    throw new AuthException("Le mot de passe enregistré n'est lisible que sur le PC et la session Windows d'origine. Reconnecte ce compte.");
                throw;
            }
        }
    }

    public class Provider
    {
        public string Name, Domains, Imap, Smtp, Help, Url;
        public int ImapPort = 993, SmtpPort = 465;
        public Security ImapSec = Security.Ssl, SmtpSec = Security.Ssl;
        public bool OAuth;

        const string AppPwd = "Crée un « mot de passe d'application » puis colle-le ici. Ton mot de passe habituel ne fonctionnera pas.";
        const string Normal = "Utilise le mot de passe de ta messagerie. L'accès IMAP doit être activé dans ses réglages.";

        public static readonly List<Provider> All = new List<Provider>
        {
            new Provider { Name = "Gmail", Domains = "gmail.com googlemail.com", Imap = "imap.gmail.com", Smtp = "smtp.gmail.com", Url = "https://myaccount.google.com/apppasswords", Help = AppPwd + " La validation en deux étapes doit être active." },
            new Provider { Name = "Outlook / Hotmail", Domains = "outlook.com outlook.fr hotmail.com hotmail.fr live.com live.fr msn.com", Imap = "outlook.office365.com", Smtp = "smtp-mail.outlook.com", SmtpPort = 587, SmtpSec = Security.StartTls, OAuth = true, Url = "https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade", Help = "Ouvre Outlook classique, ajoute-y ton adresse, puis clique sur « Connecter ». Rien d'autre à créer." },
            new Provider { Name = "iCloud", Domains = "icloud.com me.com mac.com", Imap = "imap.mail.me.com", Smtp = "smtp.mail.me.com", SmtpPort = 587, SmtpSec = Security.StartTls, Url = "https://account.apple.com/account/manage", Help = AppPwd },
            new Provider { Name = "Proton Mail", Domains = "proton.me protonmail.com pm.me", Imap = "127.0.0.1", ImapPort = 1143, ImapSec = Security.StartTls, Smtp = "127.0.0.1", SmtpPort = 1025, SmtpSec = Security.StartTls, Url = "https://proton.me/mail/bridge", Help = "Proton chiffre tes mails : installe Proton Mail Bridge (offre payante), laisse-le ouvert, puis colle le mot de passe affiché par Bridge." },
            new Provider { Name = "Yahoo", Domains = "yahoo.com yahoo.fr ymail.com", Imap = "imap.mail.yahoo.com", Smtp = "smtp.mail.yahoo.com", Url = "https://login.yahoo.com/account/security", Help = AppPwd },
            new Provider { Name = "Orange", Domains = "orange.fr wanadoo.fr", Imap = "imap.orange.fr", Smtp = "smtp.orange.fr", Help = Normal },
            new Provider { Name = "Free", Domains = "free.fr", Imap = "imap.free.fr", Smtp = "smtp.free.fr", Help = Normal },
            new Provider { Name = "SFR", Domains = "sfr.fr neuf.fr", Imap = "imap.sfr.fr", Smtp = "smtp.sfr.fr", Help = Normal },
            new Provider { Name = "La Poste", Domains = "laposte.net", Imap = "imap.laposte.net", Smtp = "smtp.laposte.net", Help = Normal },
            new Provider { Name = "Bouygues", Domains = "bbox.fr", Imap = "imap4.bbox.fr", Smtp = "smtp.bbox.fr", Help = Normal },
            new Provider { Name = "GMX", Domains = "gmx.com gmx.fr", Imap = "imap.gmx.com", Smtp = "mail.gmx.com", Help = Normal },
            new Provider { Name = "AOL", Domains = "aol.com", Imap = "imap.aol.com", Smtp = "smtp.aol.com", Url = "https://login.aol.com/account/security", Help = AppPwd },
            new Provider { Name = "Fastmail", Domains = "fastmail.com", Imap = "imap.fastmail.com", Smtp = "smtp.fastmail.com", Help = AppPwd },
            new Provider { Name = "Autre", Domains = "", Imap = "", Smtp = "", Help = "Vérifie les serveurs proposés ci-dessous : ton hébergeur les indique dans son aide." },
        };

        public static Provider For(string email)
        {
            int at = (email ?? "").LastIndexOf('@');
            var d = at < 0 ? "" : email.Substring(at + 1).Trim().ToLowerInvariant();
            var p = All.FirstOrDefault(x => d.Length > 0 && x.Domains.Split(' ').Contains(d));
            if (p != null) return p;
            var other = All[All.Count - 1];
            return new Provider { Name = other.Name, Help = other.Help, Imap = d.Contains(".") ? "imap." + d : "", Smtp = d.Contains(".") ? "smtp." + d : "" };
        }
    }

    public class Move
    {
        public string From { get; set; }
        public string To { get; set; }
        public string FromLabel { get; set; }
        public string ToLabel { get; set; }
        public uint ToValidity { get; set; }
        public string Uids { get; set; }                // UID d'arrivee
        public List<string> MessageIds { get; set; }    // secours si le serveur ne donne pas les UID
        public int Count { get; set; }
        public bool Undone { get; set; }
        /// <summary>Messages encore la, donc annulables. Nul tant qu'aucune analyse complete ne l'a verifie.</summary>
        public int? Left { get; set; }
        [ScriptIgnore] public bool CanUndo { get { return !Undone && Left != 0; } }
    }

    public class Journal
    {
        public override string ToString() { return Detail; }
        public DateTime Date { get; set; }
        public string AccountId { get; set; }
        public string AccountEmail { get; set; }
        public string Kind { get; set; }                // "tri", "auto" ou "desabonnement"
        public string Detail { get; set; }
        public List<Move> Moves { get; set; }
        /// <summary>Dossiers supprimes, a recreer en cas d'annulation.</summary>
        public List<LostFolder> Lost { get; set; }
        public Journal() { Moves = new List<Move>(); Lost = new List<LostFolder>(); }
        [ScriptIgnore] public string DateLabel { get { return Date.ToLocalTime().ToString("d MMMM yyyy · HH:mm"); } }
        [ScriptIgnore] public bool CanUndo { get { return Moves.Any(m => m.CanUndo); } }
        [ScriptIgnore] public string State { get { return Moves.Count == 0 || CanUndo ? "" : Moves.Any(m => m.Undone) ? "Annulé" : "Corbeille vidée"; } }
    }

    /// <summary>Corrections faites a la main sur un expediteur. A la deuxieme dans le meme sens, le logiciel propose une regle.</summary>
    public class Lesson
    {
        public string Email { get; set; }
        /// <summary>Un message (ou un jour, pour une decision sur tout l'expediteur), et la categorie voulue.</summary>
        public Dictionary<string, int> Votes { get; set; }
        public List<int> Refused { get; set; }
        public DateTime Last { get; set; }
        public Lesson() { Votes = new Dictionary<string, int>(); Refused = new List<int>(); }
    }

    /// <summary>Preferences de la page Parametres.</summary>
    public class Prefs
    {
        public int Months { get; set; }          // periode proposee, 0 = toute la boite
        public bool ScanAtStart { get; set; }
        public int TextSize { get; set; }        // en pour cent
        public bool ByMail { get; set; }         // page Tri : une ligne par message
        public bool Suggest { get; set; }        // proposer une regle apres deux corrections
        public bool Chase { get; set; }          // jeter les expediteurs bloques a chaque analyse
        public bool Quiet { get; set; }          // jeter les confirmations et derniers envois des listes quittees
        public bool Logos { get; set; }          // chercher le logo des expediteurs verifies sur leur site
        public bool Updates { get; set; }        // chercher une nouvelle version au lancement
        public bool Seal { get; set; }           // mention antivirus cochee dans le dernier message
        public Prefs() { TextSize = 100; Suggest = true; Chase = true; Quiet = true; Logos = true; Updates = true; }
    }

    public class Store
    {
        public class Data
        {
            public List<Account> Accounts { get; set; }
            public List<Rule> Rules { get; set; }
            public List<Journal> History { get; set; }
            Dictionary<string, DateTime> gone = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            /// <summary>Une adresse s'ecrit parfois avec des majuscules : c'est la meme liste.</summary>
            public Dictionary<string, DateTime> Unsubscribed { get { return gone; } set { gone = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase); if (value != null) foreach (var kv in value) { DateTime t; if (!gone.TryGetValue(kv.Key, out t) || t < kv.Value) gone[kv.Key] = kv.Value; } } }
            /// <summary>Listes quittees dont l'adresse envoie aussi des messages utiles : jamais bloquees d'office.</summary>
            [System.Web.Script.Serialization.ScriptIgnore] public HashSet<string> Mixed = new HashSet<string>();
            public List<string> MixedKeys { get { return Mixed.ToList(); } set { Mixed = new HashSet<string>(value ?? new List<string>()); } }
            /// <summary>Derniere version dont les nouveautes ont ete montrees.</summary>
            public string SeenVersion { get; set; }
            /// <summary>Messages recents deja ranges ou laisses par choix : le nettoyage automatique n'y revient pas.</summary>
            public Dictionary<string, DateTime> Handled { get; set; }
            /// <summary>Messages utiles que l'utilisateur a choisi de jeter : ne plus proposer de les rendre.</summary>
            [System.Web.Script.Serialization.ScriptIgnore] public HashSet<string> Tossed = new HashSet<string>();
            public List<string> TossedKeys { get { return Tossed.ToList(); } set { Tossed = new HashSet<string>(value ?? new List<string>()); } }
            public AutoSettings Auto { get; set; }
            public List<Lesson> Lessons { get; set; }
            public Prefs Prefs { get; set; }
            public List<Signature> Signatures { get; set; }
            /// <summary>Signature ajoutee d'office, par adresse.</summary>
            public Dictionary<string, string> SignOf { get; set; }
            public Data() { Prefs = new Prefs(); Signatures = new List<Signature>(); SignOf = new Dictionary<string, string>(); Lessons = new List<Lesson>(); Accounts = new List<Account>(); Rules = new List<Rule>(); History = new List<Journal>(); Handled = new Dictionary<string, DateTime>(); Auto = new AutoSettings(); }
        }

        readonly string path; readonly object gate = new object();
        public Data D = new Data();
        public string Warning;

        /// <summary>path nul : tout reste en memoire (mode demonstration).</summary>
        public Store(string path)
        {
            this.path = path;
            if (path == null || !File.Exists(path)) return;
            try { D = Json().Deserialize<Data>(File.ReadAllText(path, Encoding.UTF8)) ?? new Data(); }
            catch (Exception e)
            {
                if (!(e is ArgumentException || e is InvalidOperationException)) throw;
                var bak = path + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".illisible";
                File.Copy(path, bak);
                Warning = "Les réglages étaient illisibles. Une copie a été gardée : " + Path.GetFileName(bak);
            }
        }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        public void Save()
        {
            if (path == null) return;
            if (D.History.Count > 200) D.History.RemoveRange(200, D.History.Count - 200);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            lock (gate)
            {
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, Json().Serialize(D), Encoding.UTF8);
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
        }

        /// <summary>Ce qui empeche de creer une regle sur cette adresse, ou nul.</summary>
        public static string RuleError(string t)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(t, @"^[^@\s]*@[^@\s]+\.[^@\s.]+$")) return "Écris une adresse complète, ou un domaine comme @boutique.fr.";
            return t.StartsWith("@") && Classifier.IsFreeMail(t.Substring(1)) ? "Ce domaine regroupe des particuliers : indique plutôt une adresse précise." : null;
        }

        public string ExportRules() { return Json().Serialize(D.Rules.Select(r => new Dictionary<string, string> { { "Adresse", r.Pattern }, { "Categorie", r.Category.ToString() } })); }

        /// <summary>Ajoute les regles d'un fichier exporte. Celles que tu as deja ne changent pas. Tout ou rien si le fichier est mauvais.</summary>
        public List<Rule> ImportRules(string text)
        {
            var add = new List<Rule>();
            try
            {
                if (!text.TrimStart().StartsWith("[")) throw new FormatException();
                foreach (var d in Json().Deserialize<List<Dictionary<string, string>>>(text) ?? new List<Dictionary<string, string>>())
                {
                    var p = d["Adresse"].Trim().ToLowerInvariant(); Category c;
                    if (RuleError(p) != null || !Enum.TryParse(d["Categorie"], out c) || !Enum.IsDefined(typeof(Category), c)) throw new FormatException();
                    if (!D.Rules.Concat(add).Any(r => string.Equals(r.Pattern, p, StringComparison.OrdinalIgnoreCase))) add.Add(new Rule { Pattern = p, Category = c });
                }
            }
            catch (Exception e)
            {
                if (e is ArgumentException || e is InvalidOperationException || e is KeyNotFoundException || e is FormatException || e is NullReferenceException) throw new MailException("Ce fichier ne contient pas de règles exportées par Clear Mail. Rien n'a été ajouté.");
                throw;
            }
            D.Rules.AddRange(add); if (add.Count > 0) Save(); return add;
        }

        public static string Key(Account a, MailItem i)
        {
            var id = i.MessageId.Length > 0 ? i.MessageId : i.From.Email + i.Date.Ticks + i.Subject;
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(a.Id + "\n" + id)), 0, 12);
        }

        /// <summary>Le passage quotidien ne regarde qu'un mois : inutile de retenir plus vieux.</summary>
        public void Remember(Account a, IEnumerable<MailItem> items)
        {
            foreach (var i in items) if (i.Date > DateTime.Now.AddDays(-45)) D.Handled[Key(a, i)] = i.Date.ToUniversalTime();
        }

        public void Toss(Account a, IEnumerable<MailItem> items) { foreach (var i in items) if (i.Category == Category.Essential || i.Category == Category.Purchase) D.Tossed.Add(Key(a, i)); }

        /// <summary>Note une correction, ou l'oublie si wanted est nul. Renvoie la categorie a proposer en regle, s'il y a lieu.</summary>
        public Category? Learn(string email, string key, Category? wanted)
        {
            if (string.IsNullOrEmpty(email)) return null;
            email = email.ToLowerInvariant(); var l = D.Lessons.FirstOrDefault(x => x.Email == email);
            if (wanted == null) { if (l != null && l.Votes.Remove(key)) Save(); return null; }
            if (l == null) D.Lessons.Add(l = new Lesson { Email = email });
            int c = (int)wanted.Value; l.Votes[key] = c; l.Last = DateTime.UtcNow;
            if (D.Lessons.Count > 300) D.Lessons.Remove(D.Lessons.OrderBy(x => x.Last).First());
            Save();
            var rule = D.Rules.FirstOrDefault(r => r.Matches(email));
            return l.Votes.Values.Count(v => v == c) >= 2 && !l.Refused.Contains(c) && (rule == null || rule.Category != wanted.Value) ? wanted : null;
        }

        public void Refuse(string email, Category c) { email = email.ToLowerInvariant(); var l = D.Lessons.FirstOrDefault(x => x.Email == email); if (l == null) D.Lessons.Add(l = new Lesson { Email = email, Last = DateTime.UtcNow }); l.Refused.Add((int)c); Save(); }

        public void Forget()
        {
            foreach (var k in D.Handled.Where(h => h.Value < DateTime.UtcNow.AddDays(-45)).Select(h => h.Key).ToList()) D.Handled.Remove(k);
        }

        public void SetRule(string pattern, Category c)
        {
            pattern = pattern.Trim().ToLowerInvariant();
            D.Rules.RemoveAll(r => r.Pattern == pattern); D.Lessons.RemoveAll(l => l.Email == pattern);
            D.Rules.Insert(0, new Rule { Pattern = pattern, Category = c, Created = DateTime.UtcNow });
            Save();
        }
    }

    /// <summary>Connexion Microsoft par le navigateur (OAuth 2.0 + PKCE). Le mot de passe ne passe jamais par Clear Mail.</summary>
    public static class MicrosoftLogin
    {
        const string Base = "https://login.microsoftonline.com/common/oauth2/v2.0/";
        const string Scope = "https://outlook.office.com/IMAP.AccessAsUser.All https://outlook.office.com/SMTP.Send offline_access";

        static string Url64(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
        static string Rand(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return Url64(b); }

        public static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
        }

        public static async Task SignIn(Account a, CancellationToken ct)
        {
            string verifier = Rand(48), state = Rand(16), redirect = "http://localhost:" + FreePort() + "/";
            string challenge;
            using (var sha = SHA256.Create()) challenge = Url64(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            using (var http = new HttpListener())
            {
                http.Prefixes.Add(redirect); http.Start();
                Process.Start(Base + "authorize?client_id=" + Uri.EscapeDataString(a.ClientId) + "&response_type=code&redirect_uri=" + Uri.EscapeDataString(redirect)
                    + "&scope=" + Uri.EscapeDataString(Scope) + "&state=" + state + "&code_challenge=" + challenge + "&code_challenge_method=S256&prompt=select_account");
                string code = null, error = null;
                while (code == null && error == null)
                {
                    var wait = http.GetContextAsync();
                    if (await Task.WhenAny(wait, Task.Delay(TimeSpan.FromMinutes(5), ct)) != wait)
                    {
                        var ignored = wait.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        ct.ThrowIfCancellationRequested();
                        throw new AuthException("Connexion Microsoft abandonnée : aucune réponse en 5 minutes.");
                    }
                    var c = wait.Result; var q = c.Request.QueryString;
                    if (q["state"] == state) { code = q["code"]; error = q["error_description"] ?? q["error"]; }
                    var html = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><body style='font:16px Segoe UI;background:#1B1B1D;color:#F0F0F2;padding:60px'>"
                        + (code != null ? "Connexion réussie. Tu peux fermer cette page et revenir dans Clear Mail." : "Connexion non aboutie. Reviens dans Clear Mail."));
                    c.Response.ContentType = "text/html; charset=utf-8";
                    c.Response.OutputStream.Write(html, 0, html.Length); c.Response.Close();
                }
                if (code == null) throw new AuthException("Microsoft a refusé la connexion : " + error);
                await Token(a, new Dictionary<string, string> { { "client_id", a.ClientId }, { "grant_type", "authorization_code" }, { "code", code }, { "redirect_uri", redirect }, { "code_verifier", verifier }, { "scope", Scope } });
            }
        }

        static async Task Token(Account a, Dictionary<string, string> form)
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
            {
                var r = await http.PostAsync(Base + "token", new FormUrlEncodedContent(form)).ConfigureAwait(false);
                var j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(await r.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (!j.ContainsKey("access_token"))
                    throw new AuthException("Microsoft demande de te reconnecter. " + (j.ContainsKey("error_description") ? ((string)j["error_description"]).Split('\r', '\n')[0] : ""));
                a.AccessToken = (string)j["access_token"];
                a.AccessExpires = DateTime.UtcNow.AddSeconds(Convert.ToInt32(j["expires_in"]) - 120);
                if (j.ContainsKey("refresh_token")) a.SetSecret((string)j["refresh_token"]);
            }
        }

        public static string AccessToken(Account a)
        {
            if (a.AccessToken == null || DateTime.UtcNow > a.AccessExpires)
                Task.Run(() => Token(a, new Dictionary<string, string> { { "client_id", a.ClientId }, { "grant_type", "refresh_token" }, { "refresh_token", a.GetSecret() }, { "scope", Scope } })).GetAwaiter().GetResult();
            return a.AccessToken;
        }
    }
}
