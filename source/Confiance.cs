// Clear Mail - authenticite des expediteurs, indice de fiabilite, menage apres desabonnement, controle antivirus, mises a jour.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace TriMail
{
    public enum Genuine { Unknown, Real, Fake }

    /// <summary>Vrai expediteur, faux, ou non confirme. L'image est fournie par l'interface.</summary>
    public static class Look
    {
        public static Func<string, string, Genuine, object> For;
        /// <summary>Ce que la derniere analyse sait de chaque message, pour l'espace Courrier.</summary>
        public static readonly ConcurrentDictionary<string, Genuine> Known = new ConcurrentDictionary<string, Genuine>(StringComparer.OrdinalIgnoreCase);

        public static object Of(string email, string name, Genuine g) { return For == null ? null : For(email ?? "", name ?? "", g); }

        public static Genuine Judge(MailItem i)
        {
            var v = i.Auto; if (v == null) return Genuine.Unknown;
            if (v.Category == Category.Phishing || v.AuthFail && v.Phish >= 4) return Genuine.Fake;
            return v.AuthPass && v.Phish < 4 ? Genuine.Real : Genuine.Unknown;
        }

        /// <summary>Un seul faux message suffit pour alerter sur toute la ligne.</summary>
        public static Genuine Judge(IEnumerable<MailItem> l)
        {
            bool real = false; foreach (var i in l) { var g = Judge(i); if (g == Genuine.Fake) return g; real |= g == Genuine.Real; }
            return real ? Genuine.Real : Genuine.Unknown;
        }

        public static void Learn(ScanResult scan)
        {
            Known.Clear(); foreach (var i in scan.Whole) if (i.MessageId.Length > 0) Known[i.MessageId] = Judge(i);
        }
        public static Genuine Recall(string id) { Genuine g; return Known.TryGetValue(id ?? "", out g) ? g : Genuine.Unknown; }
    }

    /// <summary>
    /// Indice de fiabilite d'un classement, d'apres les preuves trouvees dans chaque message. C'est un indice, pas une
    /// probabilite mesuree : il ne vaut jamais 100.
    /// </summary>
    public static class Trust
    {
        static int Clamp(int n) { return Math.Max(20, Math.Min(99, n)); }

        public static int Of(MailItem i)
        {
            var v = i.Verdict; if (v == null) return 20; if (v.ByRule) return 99;
            switch (v.Category)
            {
                case Category.Phishing: return Clamp(52 + Math.Min(v.Phish, 12) * 3 + (v.AuthFail ? 8 : 0) - (v.AuthPass ? 8 : 0) - (v.Contact ? 25 : 0));
                case Category.Promo: return Clamp(58 + (i.HasUnsub ? 16 : 0) + Math.Min(Math.Max(v.Promo, 0), 8) * 2 + (v.AuthPass ? 6 : 0) - (v.AuthFail ? 12 : 0) - (v.Transactional ? 15 : 0) - (v.Contact || i.Answered || i.Flagged ? 25 : 0));
                case Category.Expired: return Clamp(v.AuthPass ? 92 : v.AuthFail ? 55 : 76);
                case Category.Purchase: return Clamp(v.Official && v.AuthPass ? 96 : v.AuthPass ? 88 : v.AuthFail ? 45 : 68);
                case Category.Essential: return Clamp((v.Contact ? 96 : v.Official && v.AuthPass ? 95 : v.AuthPass ? 84 : 66) - Math.Max(v.Promo, 0) * 3 - v.Phish * 4 - (v.AuthFail ? 15 : 0));
                default: return 45;
            }
        }

        /// <summary>Moyenne d'une famille. Un expediteur dont tous les messages vont dans le meme sens rend le classement plus sur.</summary>
        public static int Family(IEnumerable<MailItem> items, ILookup<string, Category> by)
        {
            double sum = 0; int n = 0;
            foreach (var g in items.GroupBy(i => i.From.Email, StringComparer.OrdinalIgnoreCase))
            {
                var all = by[g.Key].GroupBy(c => c).ToDictionary(c => c.Key, c => c.Count()); int total = all.Values.Sum();
                foreach (var i in g)
                {
                    int t = Of(i); if (total >= 3 && !i.Verdict.ByRule) { int k; all.TryGetValue(i.Category, out k); double same = k / (double)total; t = Clamp(t + (same >= 0.8 ? 3 : same < 0.5 ? -8 : 0)); }
                    sum += t; n++;
                }
            }
            return n == 0 ? 0 : (int)Math.Round(sum / n);
        }
    }

    /// <summary>Ce qui encombre la boite juste apres un desabonnement : confirmations, retours d'erreur, derniers envois.</summary>
    public static class Leftover
    {
        const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        static readonly Regex Words = new Regex(@"d[eé]s(abonn|inscri)|unsubscri|ne recevrez plus|no longer (receive|subscribed)|opt(ed)?[- ]?out|removed from .{0,30}list", Rx);
        static readonly Regex Robot = new Regex(@"^(mailer-daemon|postmaster|microsoftexchange[^@]*)@", Rx);

        /// <summary>date en heure locale.</summary>
        public static bool Confirms(string email, string subject, DateTime date, Dictionary<string, DateTime> gone)
        {
            if (string.IsNullOrEmpty(email) || date == DateTime.MinValue || !Words.IsMatch(subject ?? "")) return false;
            Func<DateTime, bool> near = w => { var t = w.ToLocalTime(); return date >= t.AddMinutes(-10) && date <= t.AddDays(Followed.Grace); };
            if (Robot.IsMatch(email)) return gone.Values.Any(near);
            var dom = email.Substring(email.LastIndexOf('@') + 1); bool free = Classifier.IsFreeMail(dom); var org = Classifier.OrgDomain(dom);
            return gone.Any(g => near(g.Value) && (string.Equals(g.Key, email, StringComparison.OrdinalIgnoreCase) || !free && string.Equals(Classifier.OrgDomain(g.Key.Substring(g.Key.LastIndexOf('@') + 1)), org, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>A ecarter sans question : confirmation, ou pub encore envoyee par une liste quittee.</summary>
        public static bool Sweep(MailItem i, Store.Data d)
        {
            if (i.Flagged || i.Answered || i.Folder.IsShelter || i.Folder.Role == FolderRole.Trash || i.Folder.Role == FolderRole.Sent || i.Folder.Role == FolderRole.Drafts) return false;
            if (d.Rules.Any(r => r.Category == Category.Essential && r.Matches(i.From.Email))) return false;
            if (Confirms(i.From.Email, i.Subject, i.Date, d.Unsubscribed)) return true;
            DateTime when; return i.Category == Category.Promo && !i.Verdict.Transactional && d.Unsubscribed.TryGetValue(i.From.Email, out when) && i.Date > when.ToLocalTime() && i.Date <= when.ToLocalTime().AddDays(Followed.Grace);
        }
    }

    public enum Checkup { Clean, Threat, Unavailable }

    /// <summary>Controle d'un message avant l'envoi, par l'antivirus de Windows. Rien n'est supprime ni mis en quarantaine.</summary>
    public static class Shield
    {
        public static string Tool = Find();

        static string Find()
        {
            try
            {
                var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows Defender\Platform");
                if (Directory.Exists(d)) { var x = new DirectoryInfo(d).GetDirectories().OrderByDescending(f => f.LastWriteTimeUtc).Select(f => Path.Combine(f.FullName, "MpCmdRun.exe")).FirstOrDefault(File.Exists); if (x != null) return x; }
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            var p = Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe"); return File.Exists(p) ? p : null;
        }

        public static Checkup Run(string html, IEnumerable<Attachment> files, out string why)
        {
            why = null; var list = files.ToList(); if (Tool == null) { why = "L'antivirus de Windows est introuvable sur ce PC."; return Checkup.Unavailable; }
            var lost = list.FirstOrDefault(f => f.Data == null && f.Path == null); if (lost != null) { why = "« " + lost.Name + " » vient du message d'origine et ne peut pas être vérifié d'ici. Enregistre-le, puis joins-le toi-même."; return Checkup.Unavailable; }
            var dir = Path.Combine(Path.GetTempPath(), "clearmail-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "message.html"), html ?? "", Encoding.UTF8); int k = 0;
                foreach (var f in list) { var to = Path.Combine(dir, ++k + "-" + Attachment.Clean(f.Name)); if (f.Data != null) File.WriteAllBytes(to, f.Data); else File.Copy(f.Path, to); }
                var info = new ProcessStartInfo(Tool, "-Scan -ScanType 3 -File \"" + dir + "\" -DisableRemediation") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                using (var p = Process.Start(info))
                {
                    var read = p.StandardOutput.ReadToEndAsync(); if (!p.WaitForExit(120000)) { try { p.Kill(); } catch (InvalidOperationException) { } why = "L'antivirus met trop de temps à répondre."; return Checkup.Unavailable; }
                    var text = read.Result; if (p.ExitCode == 0 && text.IndexOf("skipped", StringComparison.OrdinalIgnoreCase) < 0) return Checkup.Clean;
                    if (p.ExitCode == 2 && Regex.IsMatch(text, "threat", Rx) && !Regex.IsMatch(text, "found no threat|failed|error", Rx)) { why = "L'antivirus de Windows a repéré une menace dans ce message ou ses pièces jointes."; return Checkup.Threat; }
                    why = "L'antivirus de Windows n'a pas pu faire la vérification."; return Checkup.Unavailable;
                }
            }
            catch (IOException e) { if ((e.HResult & 0xFFFF) == 225 || (e.HResult & 0xFFFF) == 226) { why = "Windows a bloqué une pièce jointe : elle contient une menace."; return Checkup.Threat; } why = "Une pièce jointe est illisible : " + e.Message; return Checkup.Unavailable; }
            catch (UnauthorizedAccessException e) { why = e.Message; return Checkup.Unavailable; } catch (System.ComponentModel.Win32Exception e) { why = e.Message; return Checkup.Unavailable; }
            finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
        const RegexOptions Rx = RegexOptions.IgnoreCase;

        /// <summary>Phrase ajoutee au message. Elle dit ce qui a ete fait, quand, et par quoi.</summary>
        public static string Seal(int files, DateTime now) { return "<div style=\"margin-top:16px;padding-top:8px;border-top:1px solid #ddd;font-size:12px;color:#5b6b5f\">&#10003; Message" + (files == 0 ? "" : files == 1 ? " et pièce jointe" : " et " + files + " pièces jointes") + " analysé" + (files == 0 ? "" : "s") + " par Microsoft Defender le " + now.ToString("dd/MM/yyyy") + " à " + now.ToString("HH:mm") + " : aucun virus détecté.</div>"; }
    }

    public class Release { public Version Version; public string Url, Hash, Page; }

    /// <summary>Mises a jour publiees sur GitHub. Seul un fichier du projet, a l'empreinte annoncee par GitHub, est installe.</summary>
    public static class Updater
    {
        public const string Repo = "GabiWare/Clear-Mail";
        const string Exe = "Clear Mail.exe";
        public const string Old = ".ancien";

        /// <summary>Nul si la version publiee n'est pas plus recente, ou si l'annonce est anormale.</summary>
        public static Release Parse(string json, Version now)
        {
            var d = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>; if (d == null) return null;
            Func<Dictionary<string, object>, string, string> s = (x, k) => { object o; return x.TryGetValue(k, out o) ? o as string ?? "" : ""; };
            object pre; if (d.TryGetValue("prerelease", out pre) && Equals(pre, true) || d.TryGetValue("draft", out pre) && Equals(pre, true)) return null;
            Version v; if (!Version.TryParse(s(d, "tag_name").TrimStart('v', 'V'), out v) || Full(v) <= Full(now)) return null;
            object list; d.TryGetValue("assets", out list);
            foreach (var a in (list as object[] ?? new object[0]).OfType<Dictionary<string, object>>())
            {
                var hash = Regex.Match(s(a, "digest"), "^sha256:([0-9a-fA-F]{64})$");
                if (s(a, "name") == "Clear-Mail.zip" && hash.Success && s(a, "browser_download_url").StartsWith("https://github.com/" + Repo + "/releases/download/", StringComparison.Ordinal))
                    return new Release { Version = v, Url = s(a, "browser_download_url"), Hash = hash.Groups[1].Value, Page = "https://github.com/" + Repo + "/releases/latest" };
            }
            return null;
        }
        static Version Full(Version v) { return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)); }

        static HttpClient Client(int seconds) { var h = new HttpClient { Timeout = TimeSpan.FromSeconds(seconds), MaxResponseContentBufferSize = 50 * 1024 * 1024 }; h.DefaultRequestHeaders.UserAgent.ParseAdd("ClearMail"); return h; }

        public static async Task<Release> Check(Version now)
        {
            try { using (var h = Client(15)) return Parse(await h.GetStringAsync("https://api.github.com/repos/" + Repo + "/releases/latest").ConfigureAwait(false), now); }
            catch (HttpRequestException) { throw new MailException("GitHub est injoignable pour le moment."); } catch (TaskCanceledException) { throw new MailException("GitHub ne répond pas."); }
            catch (ArgumentException) { throw new MailException("La réponse de GitHub est illisible."); } catch (InvalidOperationException) { throw new MailException("La réponse de GitHub est illisible."); }
        }

        public static async Task Install(Release r, string exe)
        {
            byte[] zip;
            try { using (var h = Client(180)) zip = await h.GetByteArrayAsync(r.Url).ConfigureAwait(false); }
            catch (HttpRequestException) { throw new MailException("Le téléchargement a échoué. Réessaie plus tard."); } catch (TaskCanceledException) { throw new MailException("Le téléchargement est trop long. Réessaie plus tard."); }
            Install(zip, r.Hash, exe);
        }

        /// <summary>Remplace le programme, jamais tes donnees. En cas d'echec, l'ancienne version est remise.</summary>
        public static void Install(byte[] zip, string hash, string exe)
        {
            using (var sha = SHA256.Create()) if (!string.Equals(BitConverter.ToString(sha.ComputeHash(zip)).Replace("-", ""), hash, StringComparison.OrdinalIgnoreCase)) throw new MailException("Le fichier téléchargé ne correspond pas à celui publié. Rien n'a été changé.");
            var dir = Path.GetDirectoryName(exe); string next = exe + ".nouveau", old = exe + Old;
            try
            {
                byte[] help = null;
                using (var z = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                {
                    var e = z.Entries.FirstOrDefault(x => x.Name == Exe); if (e == null) throw new MailException("La mise à jour est incomplète. Rien n'a été changé.");
                    using (var i = e.Open()) using (var o = File.Create(next)) i.CopyTo(o);
                    e = z.Entries.FirstOrDefault(x => x.Name == "LISEZ-MOI.txt"); if (e != null) using (var i = e.Open()) using (var o = new MemoryStream()) { i.CopyTo(o); help = o.ToArray(); }
                }
                if (File.Exists(old)) File.Delete(old); File.Move(exe, old);
                try { File.Move(next, exe); } catch { File.Move(old, exe); throw; }
                try { if (help != null) File.WriteAllBytes(Path.Combine(dir, "LISEZ-MOI.txt"), help); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            catch (InvalidDataException) { throw new MailException("La mise à jour est illisible. Rien n'a été changé."); }
            catch (IOException e) { throw new MailException("La mise à jour n'a pas pu s'installer : " + e.Message); } catch (UnauthorizedAccessException) { throw new MailException("Windows refuse d'écrire dans le dossier de Clear Mail. Déplace-le, par exemple sur le Bureau."); }
            finally { try { File.Delete(next); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        public static void Tidy(string exe) { try { File.Delete(exe + Old); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}