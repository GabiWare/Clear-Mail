// Clear Mail - journal technique et rapport a transmettre en cas de souci.
// Rien de personnel n'y entre : adresses, objets, noms de dossiers et liens sont masques avant l'ecriture.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TriMail
{
    public static class Log
    {
        const int Max = 300 * 1024, Keep = 150 * 1024, Lines = 600;
        static readonly object gate = new object();
        static readonly Queue<string> recent = new Queue<string>();
        /// <summary>Nul : le journal reste en memoire (tests).</summary>
        public static string FilePath;
        /// <summary>Mots a masquer en plus, comme un nom de domaine personnel.</summary>
        public static string[] Secrets = new string[0];

        static readonly Regex Quoted = new Regex("«[^»\r\n]*»|\"[^\"\r\n]*\"|“[^”\r\n]*”"), Link = new Regex(@"\b(?:https?|mailto|ftp):\S+", RegexOptions.IgnoreCase), Mail = new Regex(@"[^\s<>()\[\],;:]*@[^\s<>()\[\],;:]+");

        public static string Mask(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = Quoted.Replace(s, "«…»"); s = Link.Replace(s, "‹lien›"); s = Mail.Replace(s, "‹adresse›");
            s = Swap(s, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "‹dossier utilisateur›");
            foreach (var w in Secrets.Concat(new[] { Environment.UserName, Environment.MachineName })) if (w != null && w.Length >= 3) s = Swap(s, w, "‹masqué›");
            return s;
        }
        static string Swap(string s, string word, string by) { return string.IsNullOrEmpty(word) ? s : Regex.Replace(s, Regex.Escape(word), by.Replace("$", "$$"), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); }

        public static void Hide(IEnumerable<Account> accounts)
        {
            Secrets = accounts.SelectMany(a => new[] { a.DisplayName, After(a.Email) }).Where(d => !string.IsNullOrWhiteSpace(d) && !Classifier.IsFreeMail(d.ToLowerInvariant())).Distinct().ToArray();
        }
        static string After(string mail) { return mail == null ? "" : mail.Substring(mail.IndexOf('@') + 1); }

        public static void Note(string text)
        {
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + Mask(text);
            lock (gate)
            {
                recent.Enqueue(line); if (recent.Count > Lines) recent.Dequeue(); if (FilePath == null) return;
                // Un journal impossible a ecrire ne doit jamais gener le logiciel.
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)); var f = new FileInfo(FilePath);
                    if (f.Exists && f.Length > Max) { var b = File.ReadAllBytes(FilePath); int from = b.Length - Keep; while (from < b.Length && b[from] != (byte)'\n') from++; File.WriteAllBytes(FilePath, b.Skip(from + 1).ToArray()); }
                    File.AppendAllText(FilePath, line + "\r\n", Encoding.UTF8);
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        public static void Error(string where, Exception e)
        {
            var s = new StringBuilder("ERREUR  " + where);
            for (int n = 0; e != null && n < 4; n++, e = e.InnerException)
            {
                s.Append("\r\n      ").Append(n > 0 ? "cause : " : "").Append(e.GetType().Name).Append(" (0x").Append(e.HResult.ToString("X8")).Append(") ").Append((e.Message ?? "").Replace("\r", " ").Replace("\n", " "));
                foreach (var l in (e.StackTrace ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Contains("TriMail.")).Take(8)) s.Append("\r\n        ").Append(l);
            }
            Note(s.ToString());
        }

        public static string Tail()
        {
            lock (gate)
            {
                try { if (FilePath != null && File.Exists(FilePath)) { var l = File.ReadAllLines(FilePath, Encoding.UTF8); return string.Join("\r\n", l.Skip(Math.Max(0, l.Length - Lines))); } }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
                return string.Join("\r\n", recent);
            }
        }
    }

    public static class Report
    {
        public static string Folder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        static object Reg(string key, string name) { try { return Microsoft.Win32.Registry.GetValue(key, name, null); } catch (System.Security.SecurityException) { return null; } catch (IOException) { return null; } }
        static string When(DateTime utc) { return utc == DateTime.MinValue ? "jamais" : utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", Fr); }
        static string Size(string path) { try { var f = new FileInfo(path); return f.Exists ? (f.Length / 1024.0).ToString("0", Fr) + " Ko" : "absent"; } catch (IOException) { return "illisible"; } catch (UnauthorizedAccessException) { return "illisible"; } }
        static string Values(object o, params string[] skip) { return string.Join(", ", o.GetType().GetProperties().Where(p => p.CanWrite && !skip.Contains(p.Name) && (p.PropertyType == typeof(bool) || p.PropertyType == typeof(int))).Select(p => p.Name + "=" + (p.PropertyType == typeof(bool) ? (bool)p.GetValue(o, null) ? "oui" : "non" : p.GetValue(o, null)))); }

        public static string Build(Store.Data d, string dir, ScanResult scan, string screen)
        {
            Log.Hide(d.Accounts); var s = new StringBuilder(); Action<string, string> row = (k, v) => s.Append((k + " ").PadRight(24, '.')).Append(' ').AppendLine(v); Action<string> head = t => s.AppendLine().AppendLine(t).AppendLine(new string('-', t.Length));
            s.AppendLine("RAPPORT CLEAR MAIL").AppendLine("==================").AppendLine("Les adresses, objets, noms de dossiers et liens sont masqués. Aucun mot de passe, aucun texte de mail.");
            var exe = System.Reflection.Assembly.GetExecutingAssembly();
            head("Logiciel et PC"); row("Rapport du", DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", Fr)); row("Clear Mail", exe.GetName().Version + ", construit le " + File.GetLastWriteTime(exe.Location).ToString("dd/MM/yyyy HH:mm", Fr)); row("Emplacement", Path.GetDirectoryName(exe.Location));
            const string nt = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion"; row("Windows", "version " + Reg(nt, "DisplayVersion") + ", build " + Reg(nt, "CurrentBuildNumber") + "." + Reg(nt, "UBR") + (Environment.Is64BitOperatingSystem ? ", 64 bits" : ", 32 bits")); row(".NET Framework", "" + Reg(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Release"));
            using (var p = Process.GetCurrentProcess()) row("Ressources", (p.PrivateMemorySize64 >> 20) + " Mo, " + Environment.ProcessorCount + " cœurs, ouvert depuis " + (DateTime.Now - p.StartTime).ToString(@"d\j\ hh\:mm\:ss")); if (screen != null) row("Écran", screen);
            row("Outlook classique", "" + (Reg(@"HKEY_CLASSES_ROOT\Outlook.Application\CurVer", "") ?? "absent")); row("Antivirus de Windows", Shield.Tool != null ? "trouvé" : "absent");

            head("Réglages"); int n = 0; foreach (var a in d.Accounts) row("Compte " + ++n, (a.Outlook ? "Outlook de ce PC" : a.OAuth ? "Microsoft" : "IMAP " + a.ImapHost + ":" + a.ImapPort + " " + a.ImapSecurity + ", SMTP " + a.SmtpHost + ":" + a.SmtpPort + " " + a.SmtpSecurity) + ", analysé " + When(a.LastScan)); if (n == 0) row("Comptes", "aucun");
            row("Préférences", Values(d.Prefs)); row("Nettoyage quotidien", Values(d.Auto) + ", dernier passage " + When(d.Auto.LastRun) + (string.IsNullOrEmpty(d.Auto.LastText) ? "" : " : " + d.Auto.LastText.Replace("\r", "").Replace("\n", " / ")));
            row("Règles", d.Rules.Count + (d.Rules.Count == 0 ? "" : " : " + string.Join(", ", d.Rules.GroupBy(r => r.Category).Select(g => g.Key + " " + g.Count())))); var late = DateTime.UtcNow.AddDays(-Followed.Grace); row("Listes quittées", d.Unsubscribed.Count + ", dont " + d.Unsubscribed.Count(x => x.Value > late) + " depuis moins de " + Followed.Grace + " jours"); row("Signatures", "" + d.Signatures.Count);
            if (dir != null) row("Fichiers", "réglages " + Size(Path.Combine(dir, "reglages.json")) + ", journal " + Size(Path.Combine(dir, "journal.txt")));

            if (scan != null)
            {
                head("Analyse affichée"); row("Messages", scan.Items.Count + (scan.Only != null ? " (un seul dossier)" : "") + ", dossiers " + scan.Folders.Count + ", illisibles " + scan.Skipped.Count);
                foreach (var g in scan.Items.GroupBy(i => i.Category)) row(Labels.Of(g.Key), g.Count() + ", cochés " + g.Count(i => i.Selected)); foreach (var g in scan.Items.GroupBy(i => i.Folder.Role)) row("Dossiers " + g.Key, g.Count() + " messages"); row("Listes à quitter", "" + scan.Subscriptions.Count(x => !x.Done && !x.Blocked));
            }
            head("Dernières actions"); foreach (var j in d.History.Take(40)) s.AppendLine(When(j.Date) + "  " + j.Kind + ", " + j.Moves.Sum(m => m.Count) + " messages" + (j.State.Length > 0 ? ", " + j.State : "")); if (d.History.Count == 0) s.AppendLine("Aucune.");
            head("Journal"); var tail = Log.Tail(); s.AppendLine(tail.Length > 0 ? tail : "Vide.");
            return Log.Mask(s.ToString());
        }

        public static string Save(string text)
        {
            var path = Path.Combine(Folder, "Clear Mail - rapport " + DateTime.Now.ToString("yyyy-MM-dd HH'h'mm'm'ss", CultureInfo.InvariantCulture) + ".txt"); File.WriteAllText(path, text, new UTF8Encoding(true)); return path;
        }
    }
}
