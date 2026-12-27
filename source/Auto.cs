// Clear Mail - nettoyage automatique quotidien.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace TriMail
{
    public class AutoSettings
    {
        public bool Enabled { get; set; }
        public int Minute { get; set; }             // heure du passage, en minutes depuis minuit
        public bool Notify { get; set; }
        public DateTime Baseline { get; set; }      // dernier passage, ou activation
        public DateTime LastRun { get; set; }
        public string LastText { get; set; }
        public bool LastFailed { get; set; }
        public string ExePath { get; set; }
        public AutoSettings() { Minute = 12 * 60; Notify = true; }

        /// <summary>Vrai si le dernier horaire prevu n'a pas encore ete honore, meme si le PC etait eteint.</summary>
        public bool Due(DateTime now)
        {
            var slot = now.Date.AddMinutes(Minute);
            if (now < slot) slot = slot.AddDays(-1);
            return Enabled && Baseline.ToLocalTime() < slot;
        }
    }

    public class AutoReport
    {
        public int Trash, Junk, Inbox; public List<string> Errors = new List<string>();
        public int Moved { get { return Trash + Junk + Inbox; } }

        public string Text
        {
            get
            {
                var l = new List<string>();
                if (Trash > 0) l.Add(Labels.N(Trash, "message inutile", "messages inutiles") + " à la corbeille");
                if (Junk > 0) l.Add(Labels.N(Junk, "arnaque", "arnaques") + " dans les indésirables");
                if (Inbox > 0) l.Add(Labels.N(Inbox, "message récupéré", "messages récupérés"));
                var t = l.Count > 0 ? string.Join(", ", l) + "." : Errors.Count > 0 ? "" : "Rien à ranger.";
                return (t + " " + string.Join(" ", Errors)).Trim();
            }
        }
    }

    public static class AutoClean
    {
        /// <summary>
        /// Plus strict que le tri manuel, car personne ne relit. Tout le reste attend ta verification.
        /// </summary>
        public static bool Sure(MailItem i)
        {
            if (!i.Selected || i.Flagged || i.Folder.IsShelter) return false;
            var v = i.Verdict;
            if (v.ByRule) return true;
            if (i.Action == MailAction.Junk) return v.Phish >= 8;
            if (v.Category == Category.Expired) return v.AuthPass;
            if (i.Action == MailAction.Trash) return i.HasUnsub && v.Promo >= 4 && v.Phish < 4 && !v.AuthFail && !v.Transactional && !v.Contact && !i.Answered;
            return i.Action == MailAction.Inbox;    // deja limite aux contacts et expediteurs officiels
        }

        public static AutoReport Run(List<Account> accounts, Store store, string cacheRoot, IProgress<string> progress, CancellationToken ct)
        {
            var rep = new AutoReport();
            foreach (var a in accounts)
            {
                try
                {
                    progress.Report("Nettoyage de " + a.Email + "…");
                    // Un mois suffit pour un passage quotidien, et limite l'effet d'une erreur.
                    var scan = Engine.Scan(a, store.D, 1, new Quiet<ScanProgress>(), ct, a.IsDemo ? null : cacheRoot);
                    Engine.BlockLate(scan, store, a); var sweep = new HashSet<MailItem>(store.D.Prefs.Quiet ? scan.Items.Where(i => Leftover.Sweep(i, store.D)) : new MailItem[0]);
                    var items = scan.Items.Where(i => (sweep.Contains(i) || Sure(i)) && !store.D.Handled.ContainsKey(Store.Key(a, i))).ToList();
                    foreach (var i in items.Where(sweep.Contains)) { i.Action = MailAction.Trash; i.Selected = true; }
                    if (items.Count == 0) continue;
                    int t = items.Count(i => i.Action == MailAction.Trash), j = items.Count(i => i.Action == MailAction.Junk);
                    Engine.Apply(a, scan, items, store, new Quiet<double>(), ct, null, "auto");
                    rep.Trash += t; rep.Junk += j; rep.Inbox += items.Count - t - j;
                }
                catch (MailException e) { Log.Error("Nettoyage quotidien", e); rep.Errors.Add(a.Email + " : " + e.Message); }
            }
            var s = store.D.Auto;
            s.Baseline = s.LastRun = DateTime.UtcNow; s.LastText = rep.Text; s.LastFailed = rep.Errors.Count > 0;
            store.Forget(); store.Save(); Log.Note("Nettoyage quotidien : corbeille " + rep.Trash + ", indésirables " + rep.Junk + ", réception " + rep.Inbox + ", erreurs " + rep.Errors.Count);
            return rep;
        }

        class Quiet<T> : IProgress<T> { public void Report(T value) { } }

        /// <summary>Lancement par Windows, sans fenetre. Une notification resume le passage.</summary>
        public static void Background(string dir, string mutexName)
        {
            AutoReport rep; bool notify, first;
            using (new Mutex(true, mutexName, out first))
            {
                if (!first) return;     // Clear Mail est ouvert : c'est lui qui s'en charge
                bool _; using (new Mutex(true, mutexName + "-auto", out _))
                {
                    var store = new Store(Path.Combine(dir, "reglages.json"));
                    Log.Hide(store.D.Accounts); if (store.Warning != null || !store.D.Auto.Due(DateTime.Now) || store.D.Accounts.Count == 0) return;
                    Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
                    rep = System.Threading.Tasks.Task.Run(() => Run(store.D.Accounts, store, Path.Combine(dir, "cache"), new Quiet<string>(), CancellationToken.None)).GetAwaiter().GetResult();
                    notify = store.D.Auto.Notify;
                }
            }
            if (notify && (rep.Moved > 0 || rep.Errors.Count > 0)) Toast(rep);
        }

        static void Toast(AutoReport rep)
        {
            using (var icon = new System.Windows.Forms.NotifyIcon())
            using (var end = new System.Windows.Forms.Timer { Interval = 12000 })
            using (var res = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("trimail.ico"))
            {
                icon.Icon = new System.Drawing.Icon(res); icon.Text = "Clear Mail"; icon.Visible = true;
                icon.BalloonTipClicked += (o, e) => { Process.Start(Process.GetCurrentProcess().MainModule.FileName, "--historique"); System.Windows.Forms.Application.ExitThread(); };
                end.Tick += (o, e) => System.Windows.Forms.Application.ExitThread(); end.Start();
                var t = rep.Text; if (t.Length > 240) t = t.Substring(0, 239) + "…";
                icon.ShowBalloonTip(10000, rep.Errors.Count > 0 ? "Nettoyage incomplet" : "Ta boîte est rangée", t, System.Windows.Forms.ToolTipIcon.None);
                System.Windows.Forms.Application.Run();
                icon.Visible = false;
            }
        }
    }

    /// <summary>Tache quotidienne dans le Planificateur de Windows, sans droits administrateur.</summary>
    public static class Scheduler
    {
        public const string Name = "Clear Mail - Nettoyage quotidien";

        public static string Xml(string exe, int minute, bool enabled)
        {
            var user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
                + "<RegistrationInfo><Description>Range les publicités et les arnaques de tes boîtes mail. Se règle dans Clear Mail, page Paramètres.</Description></RegistrationInfo>"
                + "<Triggers><CalendarTrigger><StartBoundary>" + DateTime.Today.AddMinutes(minute).ToString("yyyy-MM-dd'T'HH:mm:ss") + "</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger></Triggers>"
                + "<Principals><Principal id=\"Author\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>"
                + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
                + "<StartWhenAvailable>true</StartWhenAvailable><RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable><Enabled>" + (enabled ? "true" : "false") + "</Enabled><ExecutionTimeLimit>PT2H</ExecutionTimeLimit><Priority>7</Priority></Settings>"
                + "<Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape("\"" + exe + "\"") + "</Command><Arguments>--auto</Arguments></Exec></Actions></Task>";
        }

        public static void Set(string name, string exe, int minute, bool enabled = true)
        {
            var file = Path.Combine(Path.GetTempPath(), "trimail-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(file, Xml(exe, minute, enabled), Encoding.Unicode);
                if (Run("/Create /F /TN \"" + name + "\" /XML \"" + file + "\"") != 0) throw new MailException("Windows a refusé de planifier le nettoyage quotidien.");
            }
            finally { File.Delete(file); }
        }

        public static bool Exists(string name) { return Run("/Query /TN \"" + name + "\"") == 0; }

        public static void Remove(string name)
        {
            if (Exists(name) && Run("/Delete /F /TN \"" + name + "\"") != 0) throw new MailException("Windows a refusé de retirer le nettoyage quotidien.");
        }

        static int Run(string args)
        {
            var exe = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true })) { p.WaitForExit(); return p.ExitCode; }
        }
    }
}
