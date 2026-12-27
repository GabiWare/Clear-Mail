// Clear Mail - interface.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace TriMail
{
    public class RuleView { public override string ToString() { return Pattern; } public Rule Rule; public string Pattern { get { return Rule.Pattern; } } public string Label { get { return Name(Rule.Category); } }
        /// <summary>Une regle se lit comme une consigne, pas comme une categorie.</summary>
        public static string Name(Category c) { return c == Category.Essential ? "Toujours garder" : c == Category.Promo ? "Toujours jeter" : c == Category.Phishing ? "Traiter en arnaque" : "Classer en " + Labels.Of(c).ToLower(); } }

    public class Choice<T> { public string Text; public T Value; public override string ToString() { return Text; } }

    public partial class App
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        [STAThread]
        static void Main(string[] args)
        {
            ServicePointManager.Expect100Continue = false;
            // Un mail piege ne peut pas bloquer le logiciel plus de deux secondes.
            AppDomain.CurrentDomain.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromSeconds(2));
            var dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Donnees");
            var mutex = "TriMail-" + dir.ToLowerInvariant().GetHashCode();
            Log.FilePath = System.IO.Path.Combine(dir, "journal.txt");
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error("arrêt brutal", e.ExceptionObject as Exception);
            if (args.Contains("--auto")) { AutoClean.Background(dir, mutex); return; }
            bool first;
            using (var one = new Mutex(true, mutex, out first))
            {
                // Apres une mise a jour, l'ancienne fenetre finit de se fermer.
                if (!first && args.Contains("--maj")) try { first = one.WaitOne(30000); } catch (AbandonedMutexException) { first = true; }
                if (!first)
                {
                    Mutex auto; bool cleaning = Mutex.TryOpenExisting(mutex + "-auto", out auto); if (cleaning) auto.Dispose();
                    MessageBox.Show(cleaning ? "Le nettoyage quotidien est en cours. Réessaie dans un instant." : "Clear Mail est déjà ouvert.", "Clear Mail"); return;
                }
                Updater.Tidy(Exe); var app = new Application();
                app.DispatcherUnhandledException += (s, e) => { e.Handled = true; Log.Error("erreur inattendue", e.Exception); MessageBox.Show("Une erreur inattendue est survenue :\n\n" + e.Exception.Message + "\n\nPour la signaler : Paramètres, bouton « Rapport ».", "Clear Mail"); };
                var ui = new App(new Store(System.IO.Path.Combine(dir, "reglages.json"))); Log.Hide(ui.realStore.D.Accounts); Log.Note("Ouverture de Clear Mail " + Current + (args.Contains("--maj") ? ", après une mise à jour" : "")); if (ui.realStore.Warning != null) Log.Note("Réglages illisibles au démarrage"); app.Exit += (o, e) => Log.Note("Fermeture"); ui.WatchAuto();
                if (args.Contains("--historique")) ui.Go("NavHist");
                ui.Win.Loaded += async (o, e) => { ui.Greet(); await ui.CheckUpdate(false); };
                app.Run(ui.Win);
            }
        }

        static readonly string CacheRoot = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Donnees", "cache");
        static readonly string[] Locked = { "BtnClean", "Senders", "Mails", "CkAll", "CkSend", "BtnApply", "BtnDelCat", "BtnUnsub", "Follows", "BtnBlock", "BtnBlockSel", "BtnLearn", "Tips", "SeImport", "SeWipe", "BtnConnect", "AcOutlook", "BtnForget", "BtnRule", "CbAccount", "Hist", "Accs", "Rules", "BtnAddRule", "BtnScan", "BtnDemo", "BtnAgain", "AuRun", "AuOn", "AuTime", "InCat", "InAct" };
        readonly System.Windows.Threading.DispatcherTimer searchDelay = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        string sortKey = "SoDate"; bool sortDown = true;
        public readonly Window Win;
        readonly Store realStore;
        Store store;
        DemoServer demo;
        Account account;
        ScanResult scan;
        CancellationTokenSource cancel;
        ListCollectionView view;
        bool loading, busy;
        bool touched;       // des choix faits a la main attendent "Ranger"
        bool Pending { get { return touched && scan != null && scan.Items.Any(i => i.Selected); } }
        readonly Dictionary<string, RadioButton> chips = new Dictionary<string, RadioButton>();
        TaskCompletionSource<bool> dialog; bool alt;     // alt : le bouton du milieu a ete choisi

        T F<T>(string name) where T : class { return (T)Win.FindName(name); }
        Button Btn(string n) { return F<Button>(n); }
        TextBlock Txt(string n) { return F<TextBlock>(n); }
        TextBox Box(string n) { return F<TextBox>(n); }
        ComboBox Cb(string n) { return F<ComboBox>(n); }
        CheckBox Ck(string n) { return F<CheckBox>(n); }
        ListBox Lb(string n) { return F<ListBox>(n); }
        void Show(string n, bool on) { F<FrameworkElement>(n).Visibility = on ? Visibility.Visible : Visibility.Collapsed; }

        static readonly string[][] Pages =
        {
            new[] { "NavScan", "PgScan", "Analyse" }, new[] { "NavSort", "PgSort", "Tri" }, new[] { "NavSubs", "PgSubs", "Désabonnement" }, new[] { "NavTrash", "PgSort", "Corbeille" },
            new[] { "NavRules", "PgRules", "Paramètres" }, new[] { "NavHist", "PgHist", "Historique" }, new[] { "NavSet", "PgSet", "Paramètres" }
        };

        public App(Store s)
        {
            realStore = store = s; Look.For = Faces.For; Faces.On = s.D.Prefs.Logos; Faces.Dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(CacheRoot), "logos"); Faces.Reset();
            using (var r = Assembly.GetExecutingAssembly().GetManifestResourceStream("Interface.xaml")) Win = (Window)XamlReader.Load(r);
            using (var r = Assembly.GetExecutingAssembly().GetManifestResourceStream("trimail.ico")) if (r != null)
                {
                    var ico = new IconBitmapDecoder(r, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.OrderBy(f => f.PixelWidth).ToList(); Win.Icon = ico.Last();
                    F<Image>("HomeLogo").Source = (ImageSource)Win.FindResource("Envelope");
                }
            Win.Width = Math.Min(Win.Width, SystemParameters.WorkArea.Width); Win.Height = Math.Min(Win.Height, SystemParameters.WorkArea.Height);
            Sharp(Win); Win.SourceInitialized += (o, e) => TitleBar(Win);
            Win.Closed += (o, e) => { if (cancel != null) cancel.Cancel(); if (demo != null) demo.Dispose(); };
            Win.Closing += (o, e) => { if (busy && MessageBox.Show(Win, "Une opération est en cours. Fermer quand même ?", "Clear Mail", MessageBoxButton.YesNo) == MessageBoxResult.No) e.Cancel = true;
                else if (!busy && Pending && MessageBox.Show(Win, "Tes choix ne sont pas encore rangés et seront perdus. Fermer quand même ?", "Clear Mail", MessageBoxButton.YesNo) == MessageBoxResult.No) e.Cancel = true;
                else if (Writing && MessageBox.Show(Win, sending ? "Ton message est en train de partir. Fermer quand même ?" : "Le message que tu écris n'est pas envoyé et sera perdu. Fermer quand même ?", "Clear Mail", MessageBoxButton.YesNo) == MessageBoxResult.No) e.Cancel = true; };

            foreach (var p in Pages) { var page = p; F<RadioButton>(p[0]).Checked += (o, e) => { foreach (var q in Pages) Show(q[1], q[1] == page[1]); Title(); SetTabs(page[0]); if (page[1] == "PgSort") { ClearSearch(); PickBin(page[0] == "NavTrash"); } if (page[0] == "NavSet") RefreshPrefs(); FadeIn(page[1]); }; }
            foreach (var n in new[] { "CbPeriod", "SePeriod" }) Fill(n, new[] { C("Toute la boîte", 0), C("12 derniers mois", 12), C("3 derniers mois", 3), C("Dernier mois", 1) });
            Fill("SeSize", new[] { C("Normale", 100), C("Grande", 110), C("Très grande", 120) }); Fill("SeView", new[] { C("Expéditeurs", false), C("Messages", true) });
            Fill("InCat", Categories()); Fill("RuleCat", new[] { Category.Essential, Category.Promo, Category.Purchase, Category.Phishing }.Select(c => C(RuleView.Name(c), c)).ToArray());
            Fill("InAct", new[] { C("Laisser", MailAction.None), C("Corbeille", MailAction.Trash), C("Indésirables", MailAction.Junk), C("Réception", MailAction.Inbox) });
            foreach (var n in new[] { "AcIs", "AcSs" }) Fill(n, new[] { C("SSL / TLS", Security.Ssl), C("STARTTLS", Security.StartTls) });
            Fill("AuTime", Enumerable.Range(0, 48).Select(i => C((i / 2).ToString("00") + " h " + (i % 2 * 30).ToString("00"), i * 30)).ToArray());
            var ver = Number(Current); Btn("BtnHome2").Content = Btn("BtnHome").Content = Txt("HomeVersion").Text = "Version " + ver;
            Txt("Foot1").Text = Txt("Foot3").Text = Txt("Foot2").Text = "Clear Mail " + ver + "  ·  © " + DateTime.Now.Year + " GabiWare  ·  Tous droits réservés";
            new Envelopes(F<Canvas>("Flock"), Win);
            BuildSteps(0); BuildChips(); Wire(); WirePost(); RefreshAccounts(null); RefreshLists(); RefreshMails(); ApplyPrefs(); RefreshPrefs(); WirePrefs();
            if (realStore.D.Prefs.ScanAtStart && account != null && store.Warning == null) Win.Loaded += async (o, e) => { if (!busy) await RunScan(); };
            else ShowHome(true);
            if (store.Warning != null) Win.Loaded += async (o, e) => await Tell("Réglages illisibles", store.Warning);
        }

        /// <summary>Barre de titre sombre, de la couleur de la fenetre (Windows 11). Couleurs au format 0x00BBGGRR ; sans effet sur Windows 10.</summary>
        static void TitleBar(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            foreach (var a in new[] { new[] { 20, 1 }, new[] { 35, 0x00211F1F }, new[] { 36, 0x00D8D3D3 }, new[] { 34, 0x00484444 }, new[] { 38, 1 } }) { int v = a[1]; DwmSetWindowAttribute(h, a[0], ref v, 4); }
        }

        static Choice<T> C<T>(string t, T v) { return new Choice<T> { Text = t, Value = v }; }
        static Choice<Category>[] Categories() { return new[] { Category.Essential, Category.Purchase, Category.Expired, Category.Promo, Category.Phishing, Category.Doubt }.Select(c => C(Labels.Of(c), c)).ToArray(); }
        void Fill<T>(string n, Choice<T>[] items) { Cb(n).ItemsSource = items; Cb(n).SelectedIndex = 0; }
        T Get<T>(string n) { return ((Choice<T>)Cb(n).SelectedItem).Value; }
        void Set<T>(string n, T v) { Cb(n).SelectedItem = Cb(n).Items.Cast<Choice<T>>().FirstOrDefault(c => Equals(c.Value, v)); }
        Brush Br(string c) { return (Brush)new BrushConverter().ConvertFromString(c); }

        void Wire()
        {
            Btn("BtnHome").Click += (o, e) => ShowHome(true);
            Btn("HomeGo").Click += (o, e) => OpenLogin(); Btn("BtnBack").Click += (o, e) => LeaveLogin(); Btn("HomeClean").Click += (o, e) => Space("Body"); Btn("HomePost").Click += (o, e) => Space("Post");
            Btn("BtnReadBin").Click += async (o, e) => { Go("NavScan"); await RunScan(0); if (scan != null) Go("NavTrash"); };
            Btn("HomeAlt").Click += async (o, e) => { if (account != null) { OpenLogin(); return; } StartDemo(); Go("NavScan"); await RunScan(); };
            Btn("BtnScan").Click += async (o, e) => { if (account == null) OpenLogin(); else await RunScan(); };
            Btn("BtnDemo").Click += async (o, e) => { StartDemo(); await RunScan(); };
            Btn("BtnStop").Click += (o, e) => { if (cancel != null) cancel.Cancel(); Txt("ScanText").Text = "Arrêt en cours…"; };
            Btn("BtnClean").Click += async (o, e) => await Clean();
            Btn("BtnReview").Click += (o, e) => Go("NavSort");
            F<RadioButton>("TabGen").Checked += (o, e) => Go("NavSet"); Btn("InspClose").Click += (o, e) => { Lb("Senders").SelectedItem = null; Lb("Mails").SelectedItem = null; };
            Btn("SeMore").Click += (o, e) => { bool on = F<Border>("SeAdvR").Visibility != Visibility.Visible; Show("SeAdvR", on); Show("SeAdvD", on); if (on) { Win.UpdateLayout(); Btn("SeMore").BringIntoView(); } Btn("SeMore").Content = on ? "Masquer les réglages avancés" : "Réglages avancés"; Btn("SeMore").Width = on ? 210 : 140; };
            Btn("BtnAgain").Click += (o, e) => { Show("ScanDone", false); Show("ScanStart", true); };
            Btn("DlgYes").Click += (o, e) => CloseDialog(true);
            Btn("DlgNo").Click += (o, e) => CloseDialog(false);
            Btn("DlgAlt").Click += (o, e) => { alt = true; CloseDialog(true); };
            Cb("CbAccount").SelectionChanged += (o, e) => { if (!loading && Cb("CbAccount").SelectedItem != null) SelectAccount((Account)Cb("CbAccount").SelectedItem); };

            // Tri
            Box("Search").TextChanged += (o, e) => { searchDelay.Stop(); searchDelay.Start(); Show("SearchClear", Box("Search").Text.Length > 0); }; Btn("SearchClear").Click += (o, e) => { Box("Search").Text = ""; searchDelay.Stop(); RefreshFilter(); Box("Search").Focus(); };
            searchDelay.Tick += (o, e) => { searchDelay.Stop(); RefreshFilter(); };
            foreach (var h in Heads) { var k = h.Key; Btn(k).Click += (o, e) => SortBy(k); }
            Btn("BtnDelCat").Click += async (o, e) => { if (Here == Bucket.Trash) await EmptyTrash(); else await DeleteCategory(); };
            Lb("Mails").SelectionChanged += (o, e) => ShowInspector(Lb("Mails").SelectedItem as MailItem);
            Lb("Mails").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((o, e) => { touched = true; var c = e.OriginalSource as CheckBox; if (c != null && c.DataContext is MailItem) Teach((MailItem)c.DataContext); RefreshCounts(); }));
            Lb("Senders").SelectionChanged += (o, e) => ShowSender(Lb("Senders").SelectedItem as SenderGroup);
            Lb("Senders").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(async (o, e) =>
            {
                var c = e.OriginalSource as CheckBox; if (c != null) { touched = true; var t = (SenderGroup)c.DataContext; t.Refresh(); TeachSender(t, t.Ticked); RefreshCounts(); return; }
                var b = e.OriginalSource as Button; var g = b == null ? null : b.DataContext as SenderGroup; if (g == null || busy) return;
                await Decide((string)b.Tag, g);
            }));
            foreach (var n in new[] { "MdSender", "MdMail" }) F<RadioButton>(n).Checked += (o, e) => RefreshFilter();
            Btn("BtnSenderMails").Click += (o, e) => { var g = Lb("Senders").SelectedItem as SenderGroup; if (g == null) return; Box("Search").Text = g.Email; searchDelay.Stop(); F<RadioButton>("MdMail").IsChecked = true; };
            Btn("BtnSenderFile").Click += async (o, e) => { var g = Lb("Senders").SelectedItem as SenderGroup; if (g != null && !busy) await FileSender(g.Email, g.Name); };
            foreach (var k in new[] { "GrFrom", "GrCount" }) { var key = k; Btn(k).Click += (o, e) => { byName = key == "GrFrom"; RefreshFilter(); }; }
            Ck("CkAll").Click += (o, e) => { bool on = Ck("CkAll").IsChecked == true; foreach (MailItem i in view) i.Ticked = on; touched = true; RefreshCounts(); };
            Ck("CkSend").Click += (o, e) => { bool on = Ck("CkSend").IsChecked == true; foreach (var g in senders) { g.Ticked = on; g.Refresh(); } touched = true; RefreshCounts(); };
            Btn("BtnApply").Click += async (o, e) => await Apply();
            Cb("InCat").SelectionChanged += (o, e) =>
            {
                var i = Lb("Mails").SelectedItem as MailItem; if (loading || i == null) return;
                Recategorize(i, Get<Category>("InCat")); ShowInspector(i); RefreshCounts();
            };
            Cb("InAct").SelectionChanged += (o, e) =>
            {
                var i = Lb("Mails").SelectedItem as MailItem; if (loading || i == null) return;
                i.Action = Get<MailAction>("InAct"); i.Selected = i.Safe = touched = true; Teach(i); RefreshCounts();
            };
            Ck("InAlways").Click += (o, e) => Show("InScopeRow", Ck("InAlways").IsChecked == true);
            Btn("BtnRule").Click += async (o, e) => await RuleFromMessage();
            Lb("Recents").SelectionChanged += (o, e) => { var i = Lb("Recents").SelectedItem as MailItem; Txt("RdTitle").Text = i == null ? "" : i.Subject; F<ScrollViewer>("RdScroll").ScrollToTop(); Peek(i, "RdText"); };
            F<DockPanel>("InsS").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(async (o, e) => { var b = e.OriginalSource as Button; var g = Lb("Senders").SelectedItem as SenderGroup; if (b != null && b.Tag is string && g != null && !busy) await Decide((string)b.Tag, g); }));
            Btn("BtnBlockSel").Click += async (o, e) => await Block(ToBlock());

            Btn("BtnLearn").Click += (o, e) => AcceptLesson();
            Btn("BtnLearnNo").Click += (o, e) => { store.Refuse(lessonFor, lesson); HideLesson(); };

            // Desabonnement
            foreach (var n in new[] { "TbLeave", "TbFollow" }) F<RadioButton>(n).Checked += (o, e) => { Show("PnLeave", F<RadioButton>("TbLeave").IsChecked == true); Show("PnFollow", F<RadioButton>("TbFollow").IsChecked == true); };
            Lb("Follows").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(async (o, e) => { var b = e.OriginalSource as Button; if (b == null || busy) return; var f = (Followed)b.DataContext; if ((string)b.Tag == "back") PutBack(f); else await Block(f.Email, f.Name); }));
            Btn("BtnBlock").Click += async (o, e) => await Block(ToLeave().Where(s => s.Selected).Select(s => new KeyValuePair<string, string>(s.Email, s.Name)).ToList());
            Ck("CkSubs").Click += (o, e) => { if (scan == null) return; foreach (var s in ToLeave()) s.Selected = Ck("CkSubs").IsChecked == true; RefreshSubs(); };
            Lb("Subs").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(async (o, e) =>
            {
                var b = e.OriginalSource as Button;
                if (b != null && (string)b.Tag == "web") await OpenWeb((Subscription)b.DataContext); else if (b != null && (string)b.Tag == "block") await Block((Subscription)b.DataContext); else RefreshSubs();
            }));
            Btn("BtnUnsub").Click += async (o, e) => await Unsubscribe();

            // Automatique
            Ck("AuOn").Click += async (o, e) => await SwitchAuto();
            Cb("AuTime").SelectionChanged += async (o, e) => { if (!loading) await SwitchAuto(); };
            Ck("AuNotify").Click += (o, e) => { realStore.D.Auto.Notify = Ck("AuNotify").IsChecked == true; realStore.Save(); };
            Btn("AuRun").Click += async (o, e) => await RunAuto(true);

            // Regles, historique, comptes
            Btn("SeAcc").Click += (o, e) => OpenLogin(); Btn("TipScan").Click += (o, e) => Go("NavScan");
            F<ItemsControl>("Tips").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((o, e) =>
            {
                var b = e.OriginalSource as Button; var tip = b == null ? null : b.DataContext as RuleTip; if (tip == null || busy) return;
                if ((string)b.Tag == "no") { store.Refuse(tip.Pattern, tip.Category); RefreshTips(); return; }
                store.SetRule(tip.Pattern, tip.Category); touched = true; Rejudge(store.D.Rules[0]); RefreshLists(); ShowSummary();
            }));
            Btn("BtnAddRule").Click += (o, e) => AddRule();
            Lb("Rules").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((o, e) => { var b = e.OriginalSource as Button; if (b == null) return; var r = ((RuleView)b.DataContext).Rule; store.D.Rules.Remove(r); store.Save(); Rejudge(r); RefreshLists(); }));
            Lb("Hist").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(async (o, e) => { var b = e.OriginalSource as Button; if (b != null) await Undo((Journal)b.DataContext); }));
            Btn("BtnForget").Click += async (o, e) => { var a = Cb("Accs").SelectedItem as Account; if (a != null && !busy) await RemoveAccount(a); };
            Box("AcMail").TextChanged += (o, e) => FillProvider();
            Ck("AcMore").Click += (o, e) => { Show("AcAdv", Ck("AcMore").IsChecked == true); FillProvider(); };
            Show("AcOutlookBox", OutlookClient.Installed); Btn("AcOutlook").Click += async (o, e) => await ConnectOutlook(null);
            Btn("AcLink").Click += (o, e) => Process.Start((string)Btn("AcLink").Tag);
            Btn("BtnConnect").Click += async (o, e) => await ConnectAccount();
        }

        // ------------------------------------------------------------ Automatique

        void RefreshAuto()
        {
            var s = store.D.Auto; var r = realStore.D; bool was = loading; loading = true;
            Ck("AuOn").IsChecked = r.Auto.Enabled; Ck("AuOn").IsEnabled = r.Accounts.Count > 0 && !busy; Ck("AuNotify").IsChecked = r.Auto.Notify; Set("AuTime", r.Auto.Minute);
            loading = was;
            Btn("AuRun").IsEnabled = account != null && !busy;
            Txt("AuLast").Text = s.LastRun == DateTime.MinValue ? "Pas encore de passage" : "Dernier passage : " + s.LastRun.ToLocalTime().ToString("d MMMM à HH:mm");
            Txt("AuText").Text = s.LastText ?? (r.Accounts.Count == 0 ? "Connecte un compte pour l'activer." : ""); Txt("AuText").Foreground = Br(s.LastFailed ? "#FCA5A5" : "#D5D5D9");
        }

        async Task SwitchAuto()
        {
            bool on = Ck("AuOn").IsChecked == true; int minute = Get<int>("AuTime"); var s = realStore.D.Auto;
            await Work("Planification impossible", async () =>
            {
                if (on) await Task.Run(() => Scheduler.Set(Scheduler.Name, Exe, minute));
                else if (s.Enabled) await Task.Run(() => Scheduler.Remove(Scheduler.Name));
                // Depuis maintenant : activer l'option ne declenche pas un passage immediat.
                if (on) { s.Baseline = DateTime.UtcNow; s.ExePath = Exe; }
                s.Enabled = on; s.Minute = minute; realStore.Save();
            });
            RefreshAuto();
        }

        static string Exe { get { return Process.GetCurrentProcess().MainModule.FileName; } }

        /// <summary>Clear Mail ouvert prend le relais de la tache Windows, et suit le logiciel s'il a change de dossier.</summary>
        public void WatchAuto()
        {
            var s = realStore.D.Auto;
            if (s.Enabled && !string.Equals(s.ExePath, Exe, StringComparison.OrdinalIgnoreCase))
                Win.Loaded += async (o, e) => await Work("Planification impossible", async () => { await Task.Run(() => Scheduler.Set(Scheduler.Name, Exe, s.Minute)); s.ExePath = Exe; realStore.Save(); });
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            // Jamais pendant que tu relis un tri.
            t.Tick += async (o, e) => { if (!busy && dialog == null && store == realStore && !Pending && s.Due(DateTime.Now) && (scan == null || !Win.IsActive)) await RunAuto(false); };
            t.Start();
        }

        async Task RunAuto(bool byHand)
        {
            var st = store; var list = st == realStore ? st.D.Accounts.ToList() : new List<Account> { account }; AutoReport rep = null;
            var progress = new Progress<string>(p => { if (busy) { Txt("AuLast").Text = p; Txt("AuText").Text = ""; } });
            if (byHand && !await Ask("Nettoyer maintenant ?", "Les cas sûrs du dernier mois seront rangés sans autre question, sur " + Labels.N(list.Count, "compte", "comptes") + ". Tu pourras annuler depuis l'historique." + (Pending ? "\n\nAttention : tes choix en attente dans la page Tri seront perdus. Range-les d'abord." : ""), "Nettoyer")) return;
            await Work("Nettoyage interrompu", async () => { rep = await Task.Run(() => AutoClean.Run(list, st, CacheRoot, progress, CancellationToken.None)); });
            if (rep != null && rep.Moved > 0) ClearScan();
            RefreshLists(); RefreshCounts(); RefreshSubs();
        }

        // ------------------------------------------------------------ Parametres

        /// <summary>Fondu court au changement de page, sauf si les animations sont coupees dans Windows.</summary>
        void FadeIn(string page)
        {
            if (Win.IsLoaded && SystemParameters.ClientAreaAnimation) F<UIElement>(page).BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
        }

        void WirePrefs()
        {
            Cb("SePeriod").SelectionChanged += (o, e) => { if (!loading) { realStore.D.Prefs.Months = Get<int>("SePeriod"); SavePrefs(); } };
            Cb("SeSize").SelectionChanged += (o, e) => { if (!loading) { realStore.D.Prefs.TextSize = Get<int>("SeSize"); SavePrefs(); } };
            Cb("SeView").SelectionChanged += (o, e) => { if (!loading) { realStore.D.Prefs.ByMail = Get<bool>("SeView"); SavePrefs(); } };
            Ck("SeScan").Click += (o, e) => { realStore.D.Prefs.ScanAtStart = Ck("SeScan").IsChecked == true; SavePrefs(); };
            Ck("SeLearn").Click += (o, e) => { realStore.D.Prefs.Suggest = Ck("SeLearn").IsChecked == true; if (!realStore.D.Prefs.Suggest) HideLesson(); SavePrefs(); RefreshTips(); };
            Btn("SeFolder").Click += async (o, e) => { var d = System.IO.Path.GetDirectoryName(CacheRoot); if (System.IO.Directory.Exists(d)) Process.Start("explorer.exe", "\"" + d + "\""); else await Tell("Aucune donnée", "Le dossier sera créé quand tu connecteras un compte."); };
            Btn("SeHelp").Click += (o, e) => OpenGuide(); Btn("SeNews").Click += (o, e) => OpenNews(); Btn("SeReport").Click += async (o, e) => await MakeReport(); Btn("SeUpdate").Click += async (o, e) => await CheckUpdate(true); Btn("UpGo").Click += async (o, e) => await InstallUpdate(); Btn("UpNo").Click += (o, e) => Show("UpBox", false);
            Ck("SeQuiet").Click += (o, e) => { realStore.D.Prefs.Quiet = Ck("SeQuiet").IsChecked == true; SavePrefs(); }; Ck("SeUpdates").Click += (o, e) => { realStore.D.Prefs.Updates = Ck("SeUpdates").IsChecked == true; SavePrefs(); };
            Ck("SeLogos").Click += (o, e) => { Faces.On = realStore.D.Prefs.Logos = Ck("SeLogos").IsChecked == true; Faces.Reset(); SavePrefs(); RefreshMails(); }; Ck("SeChase").Click += (o, e) => { realStore.D.Prefs.Chase = Ck("SeChase").IsChecked == true; SavePrefs(); };
            Btn("SeWipe").Click += async (o, e) =>
            {
                if (!await Ask("Effacer la mémoire d'analyse ?", "Clear Mail relira toute ta boîte à la prochaine analyse, ce qui prendra plus de temps.\n\nTes mails, tes règles et ton historique ne changent pas.", "Effacer")) return;
                await Work("Effacement impossible", async () => { var l = realStore.D.Accounts.ToList(); await Task.Run(() => { foreach (var a in l) HeaderCache.Forget(CacheRoot, a); }); }); RefreshPrefs();
            };
            Btn("SeExport").Click += async (o, e) =>
            {
                if (store.D.Rules.Count == 0) { await Tell("Aucune règle", "Tu n'as pas encore de règle à exporter."); return; }
                var d = new Microsoft.Win32.SaveFileDialog { FileName = "Règles Clear Mail.json", Filter = "Règles Clear Mail|*.json" }; if (d.ShowDialog(Win) != true) return;
                if (await Work("Export impossible", async () => { var t = store.ExportRules(); await Task.Run(() => System.IO.File.WriteAllText(d.FileName, t)); })) await Tell("Règles exportées", Labels.N(store.D.Rules.Count, "règle enregistrée", "règles enregistrées") + " dans « " + System.IO.Path.GetFileName(d.FileName) + " ».");
            };
            Btn("SeImport").Click += async (o, e) =>
            {
                var d = new Microsoft.Win32.OpenFileDialog { Filter = "Règles Clear Mail|*.json" }; if (d.ShowDialog(Win) != true) return; List<Rule> add = null;
                if (!await Work("Import impossible", async () => { var t = await Task.Run(() => System.IO.File.ReadAllText(d.FileName)); add = store.ImportRules(t); })) return;
                foreach (var r in add) Rejudge(r); RefreshLists(); if (scan != null) { touched |= add.Count > 0; ShowSummary(); }
                await Tell("Règles importées", add.Count == 0 ? "Tu avais déjà toutes ces règles." : Labels.N(add.Count, "règle ajoutée", "règles ajoutées") + ". Celles que tu avais déjà n'ont pas changé.");
            };
            Btn("SeReset").Click += async (o, e) =>
            {
                if (!await Ask("Revenir aux réglages par défaut ?", "Seuls les réglages de cette page sont concernés.\n\nTes comptes, tes règles, ton historique et le nettoyage quotidien ne changent pas.", "Remettre par défaut")) return;
                realStore.D.Prefs = new Prefs(); Faces.On = true; Faces.Reset(); SavePrefs(); RefreshPrefs();
            };
        }

        void SavePrefs() { realStore.Save(); ApplyPrefs(); }

        void ApplyPrefs()
        {
            var p = realStore.D.Prefs; Set("CbPeriod", p.Months); if (Cb("CbPeriod").SelectedItem == null) Cb("CbPeriod").SelectedIndex = 0;
            F<RadioButton>(p.ByMail ? "MdMail" : "MdSender").IsChecked = true;
            // Jamais plus grand que ce que l'ecran peut montrer en entier.
            var wa = SystemParameters.WorkArea; double s = Math.Max(1, Math.Min(Math.Min(p.TextSize, 120) / 100.0, Math.Min(wa.Width / 1200, wa.Height / 680)));
            if (s == size) return;
            size = s; F<Grid>("Root").LayoutTransform = s == 1 ? Transform.Identity : new ScaleTransform(s, s);
            Win.MinWidth = 1200 * s; Win.MinHeight = 680 * s; if (Win.WindowState != WindowState.Normal) return;
            Win.Width = Math.Min(1400 * s, wa.Width); Win.Height = Math.Min(860 * s, wa.Height);
            if (Win.IsLoaded) { Win.Left = wa.Left + (wa.Width - Win.Width) / 2; Win.Top = wa.Top + (wa.Height - Win.Height) / 2; }
        }
        double size = 1;

        void RefreshPrefs()
        {
            var p = realStore.D.Prefs; bool was = loading; loading = true;
            Set("SePeriod", p.Months); Set("SeSize", p.TextSize); Set("SeView", p.ByMail); Ck("SeScan").IsChecked = p.ScanAtStart; Ck("SeLearn").IsChecked = p.Suggest; Ck("SeChase").IsChecked = p.Chase; loading = was;
            Ck("SeQuiet").IsChecked = p.Quiet; Ck("SeLogos").IsChecked = p.Logos; Ck("SeUpdates").IsChecked = p.Updates; Txt("SeVersion").Text = "Clear Mail " + Number(Current);
            long n = System.IO.Directory.Exists(CacheRoot) ? new System.IO.DirectoryInfo(CacheRoot).GetFiles().Sum(f => f.Length) : 0;
            Txt("SeCache").Text = n == 0 ? "Vide." : (n < 100000 ? "Moins de 0,1" : (n / 1048576.0).ToString("0.0")) + " Mo, chiffrée."; Btn("SeWipe").IsEnabled = n > 0 && !busy;
        }

        void Go(string nav) { F<RadioButton>(nav).IsChecked = true; ShowHome(false); }

        static readonly string[] Spaces = { "Home", "Body", "Post", "Login" }; string cameFrom = "Home";

        /// <summary>La connexion d'un compte occupe toute la fenetre, puis rend la main a l'espace precedent.</summary>
        void OpenLogin()
        {
            if (F<Grid>("Login").Visibility == Visibility.Visible) return;
            cameFrom = Spaces.First(x => F<Grid>(x).Visibility == Visibility.Visible); foreach (var x in Spaces) Show(x, x == "Login"); FadeIn("Login"); Show("AcErr", false); Box("AcMail").Focus();
        }
        void LeaveLogin() { if (busy) return; if (account == null) ShowHome(true); else Space(cameFrom); }

        void ShowHome(bool on)
        {
            var to = on ? "Home" : "Body"; if (F<Grid>(to).Visibility == Visibility.Visible) return;
            foreach (var x in Spaces) Show(x, x == to); FadeIn(on ? "HomeBox" : "Body"); if (on) Btn(account == null ? "HomeGo" : "HomeClean").Focus();
            // Des messages ont bouge dans l'espace Courrier : le tri affiche se met a jour.
            if (!on && stale) { stale = false; if (scan != null && !busy) { RefreshMails(); ShowSummary(); } }
        }

        /// <summary>La corbeille a son onglet : meme liste que le tri, sans les autres filtres.</summary>
        void ClearSearch()
        {
            // La recherche d'une page ne suit pas dans l'autre.
            if (Box("Search").Text.Length == 0) return;
            Box("Search").Text = ""; searchDelay.Stop(); Lb("Mails").SelectedItem = null; F<RadioButton>(realStore.D.Prefs.ByMail ? "MdMail" : "MdSender").IsChecked = true; RefreshFilter();
        }

        void PickBin(bool bin)
        {
            Show("Chips", !bin); if (bin) chips[Names[Bucket.Trash]].IsChecked = true; else if (Here == Bucket.Trash) chips[Names[Bucket.Toss]].IsChecked = true;
            RefreshCounts();
        }
        /// <summary>Regles et Comptes sont des onglets de Parametres : le menu reste allume dessus.</summary>
        void SetTabs(string nav)
        {
            bool on = nav == "NavSet" || nav == "NavRules"; Show("SetTabs", on); Show("HeadMail", !on); F<RadioButton>("TabGen").IsChecked = nav == "NavSet";
            System.Windows.Automation.AutomationProperties.SetItemStatus(F<RadioButton>("NavSet"), on ? "ouvert" : "");
        }

        /// <summary>Le detail ne prend de la place que si une ligne est choisie.</summary>
        void SidePanel() { bool on = (BySender ? Lb("Senders") : Lb("Mails")).SelectedItem != null; Show("Insp", on); Show("SortInfo", !on); Lb("Senders").Tag = on ? "court" : null; F<ColumnDefinition>("ActCol").Width = new GridLength(on ? 0 : 276); }

        /// <summary>Titre de la page, suivi du dossier quand le nettoyage ne porte que sur lui.</summary>
        void Title()
        {
            var p = Pages.First(q => F<RadioButton>(q[0]).IsChecked == true); bool part = scope != null && (p[0] == "NavSort" || p[0] == "NavSubs"); Txt("Title").Text = p[2] + (part ? " · " + scope.Label : ""); Txt("Title").ToolTip = part ? scope.Name : null;
            Show("ScopeBar", part && p[0] == "NavSort"); if (scope != null) Txt("ScopeText").Text = "Seulement le dossier « " + scope.Label + " »";
        }
        Folder scope { get { return scan == null ? null : scan.Only; } }    // nul : toute la boite

        int scanned;    // periode de l'analyse affichee, 0 = toute la boite

        // ------------------------------------------------------------ Dialogue

        Task<bool> Ask(string title, string text, string yes, bool cancelable = true, bool danger = false, string other = null)
        {
            if (dialog != null) CloseDialog(false);     // jamais deux questions superposees
            alt = false; Show("DlgInput", false); Show("DlgWhere", false); Txt("DlgText").Foreground = Br("#D5D5D9"); Btn("DlgAlt").Content = other; Show("DlgAlt", other != null);
            Txt("DlgTitle").Text = title; Txt("DlgText").Text = text; Btn("DlgYes").Content = yes; Btn("DlgYes").Style = (Style)Win.FindResource(danger ? "Danger" : "Primary"); Show("DlgNo", cancelable); Show("Dlg", true);
            (cancelable ? Btn("DlgNo") : Btn("DlgYes")).Focus();
            dialog = new TaskCompletionSource<bool>();
            return dialog.Task;
        }
        Task Tell(string title, string text) { return Ask(title, text, "Compris", false); }
        void CloseDialog(bool r) { Show("Dlg", false); var d = dialog; dialog = null; if (d != null) d.SetResult(r); }

        /// <summary>Rapport technique sur le Bureau. Possible meme pendant une operation bloquee.</summary>
        async Task MakeReport()
        {
            string path = null, error = null;
            try
            {
                var dpi = VisualTreeHelper.GetDpi(Win); var screen = (int)Win.ActualWidth + " x " + (int)Win.ActualHeight + ", échelle " + (int)(dpi.DpiScaleX * 100) + " %, rendu " + (RenderCapability.Tier >> 16) + (busy ? ", opération en cours" : "") + (account != null && account.IsDemo ? ", boîte fictive ouverte" : "");
                path = Report.Save(Report.Build(realStore.D, System.IO.Path.GetDirectoryName(CacheRoot), scan, screen)); Log.Note("Rapport créé");
            }
            catch (IOException e) { error = e.Message; } catch (UnauthorizedAccessException e) { error = e.Message; }
            if (error != null) { await Tell("Rapport impossible", error); return; }
            if (await Ask("Rapport prêt", "Il est sur ton Bureau :\n" + System.IO.Path.GetFileName(path) + "\n\nTes adresses et tes mails n'y figurent pas. Envoie ce fichier avec une phrase sur ce que tu faisais.", "Montrer le fichier")) Process.Start("explorer.exe", "/select,\"" + path + "\"");
        }

        /// <summary>Execute un travail hors de l'interface et affiche clairement une erreur eventuelle.</summary>
        async Task<bool> Work(string failure, Func<Task> work)
        {
            if (busy) return false;
            busy = true; string error = null; var what = Regex.Replace(failure, " (impossible|interrompue?s?)$", ""); var watch = Stopwatch.StartNew();
            var before = Locked.ToDictionary(n => n, n => F<UIElement>(n).IsEnabled);
            foreach (var n in Locked) F<UIElement>(n).IsEnabled = false;
            try { await work(); Log.Note(what + " : réussi en " + watch.ElapsedMilliseconds + " ms"); }
            catch (OperationCanceledException) { error = ""; Log.Note(what + " : arrêté après " + watch.ElapsedMilliseconds + " ms"); }
            catch (Exception e) { Log.Error(what, e); error = e is MailException ? e.Message : e.GetType().Name + " : " + e.Message; }
            foreach (var n in Locked) F<UIElement>(n).IsEnabled = before[n];
            busy = false;
            if (!string.IsNullOrEmpty(error)) await Tell(failure, error);
            return error == null;
        }

        /// <summary>Operation longue : l'avancee s'affiche au centre, quelle que soit la page.</summary>
        Task<bool> Job(Mark mark, string title, string failure, int total, string detail, Func<IProgress<double>, Task> work)
        {
            return Work(failure, async () =>
            {
                bool live = true; var clock = Stopwatch.StartNew(); Txt("JobTitle").Text = title; Txt("JobCount").Text = "Connexion à ta boîte…"; Txt("JobText").Text = detail; Show("Job", true); marks["JobBar"] = mark; Advance("JobBar", 0);
                var p = new Progress<double>(v =>
                {
                    if (!live) return; Advance("JobBar", v); double s = clock.Elapsed.TotalSeconds; int left = v <= 0 ? 0 : (int)Math.Ceiling(s * (100 - v) / v);
                    // Arrondi vers le bas : 100 % veut dire que tout est fait.
                    Txt("JobCount").Text = Math.Floor(v * total / 100 + 1e-6).ToString("N0") + " sur " + Labels.N(total, "message", "messages") + "  ·  " + Math.Floor(v + 1e-6).ToString("0") + " %";
                    Txt("JobText").Text = detail + (s > 4 && v < 100 && left > 1 ? "\nEncore environ " + (left < 90 ? left + " secondes" : Math.Round(left / 60.0) + " minutes") : "");
                });
                try { await work(p); }
                finally { live = false; Show("Job", false); Arrive("JobBar"); }
            });
        }

        // ------------------------------------------------------------ Analyse

        readonly HashSet<string> moving = new HashSet<string>();
        readonly Dictionary<string, Mark> marks = new Dictionary<string, Mark> { { "Bar", Mark.Loupe }, { "PoBar", Mark.Loupe }, { "SubBar", Mark.Bell }, { "WrBar", Mark.Plane } };

        /// <summary>Le symbole de l'action glisse jusqu'a la valeur donnee. Son balancement ne tourne que pendant une operation.</summary>
        void Advance(string bar, double percent)
        {
            var b = F<ProgressBar>(bar); bool soft = SystemParameters.ClientAreaAnimation;
            if (moving.Add(bar))
            {
                b.Visibility = Visibility.Visible; b.ApplyTemplate(); var env = (Image)b.Template.FindName("env", b); env.Source = Marks.Draw(marks[bar]); double angle, lift, seconds; Point pivot; Marks.Motion(marks[bar], out angle, out lift, out seconds, out pivot); env.RenderTransformOrigin = pivot;
                var up = new TranslateTransform(); var turn = new RotateTransform(); var g = new TransformGroup(); g.Children.Add(turn); g.Children.Add(up); env.RenderTransform = g;
                if (soft) { up.BeginAnimation(TranslateTransform.YProperty, Swing(-lift, lift, seconds * 0.7)); turn.BeginAnimation(RotateTransform.AngleProperty, Swing(-angle, angle, seconds)); }
            }
            if (!soft) { b.Value = percent; return; }
            var a = new System.Windows.Media.Animation.DoubleAnimation(percent, TimeSpan.FromMilliseconds(450)) { EasingFunction = new System.Windows.Media.Animation.QuadraticEase() }; System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(a, 30);
            b.BeginAnimation(RangeBase.ValueProperty, a);
        }

        static System.Windows.Media.Animation.DoubleAnimation Swing(double from, double to, double seconds)
        {
            var a = new System.Windows.Media.Animation.DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever, EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut } };
            System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(a, 30); return a;
        }

        void Arrive(string bar)
        {
            if (!moving.Remove(bar)) return;
            var b = F<ProgressBar>(bar); ((Image)b.Template.FindName("env", b)).RenderTransform = Transform.Identity;
            b.BeginAnimation(RangeBase.ValueProperty, null); b.Value = 0; if (bar != "Bar") b.Visibility = Visibility.Collapsed;
        }

        /// <summary>Trait entre deux etapes, avec le rabat de l'enveloppe du logo.</summary>
        System.Windows.Shapes.Path Flap(bool lit, HorizontalAlignment side)
        {
            return new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 H22 L36,10 L50,0 H72"), Stroke = Br(lit ? "#FFD768" : "#6B5A2C"), StrokeThickness = 1.3, StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 15, 0, 0) };
        }

        void BuildSteps(int current)
        {
            var g = F<UniformGrid>("Steps"); g.Children.Clear();
            var names = new[] { "Connexion", "Lecture des dossiers", "Contrôle des liens", "Plan de nettoyage" };
            for (int i = 0; i < names.Length; i++)
            {
                bool on = current == 0 || i < current;
                var cell = new Grid();
                if (i > 0) cell.Children.Add(Flap(on && current > 0, HorizontalAlignment.Left));
                if (i < names.Length - 1) cell.Children.Add(Flap(i + 1 < current, HorizontalAlignment.Right));
                var p = new StackPanel();
                p.Children.Add(new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1.5), BorderBrush = Br(on ? "#E3B341" : "#545458"), Background = Br(current > 0 && i < current ? "#4A3D1A" : "#00000000"), Child = new TextBlock { Text = (i + 1).ToString(), Foreground = Br(on ? "#FFD768" : "#B2B2B7"), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
                p.Children.Add(new TextBlock { Text = names[i], Margin = new Thickness(0, 11, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Foreground = Br(on ? "#EBEBEE" : "#B2B2B7") });
                cell.Children.Add(p); g.Children.Add(cell);
            }
        }

        public void StartDemo()
        {
            if (demo == null) demo = new DemoServer();
            store = new Store(null);
            // Une liste qui ne respecte pas le desabonnement, pour montrer le blocage automatique.
            store.D.Unsubscribed["hello@brieftech.example"] = DateTime.UtcNow.AddDays(-60); store.D.Unsubscribed["promo@anciennelettre.example"] = DateTime.UtcNow.AddDays(-45);
            RefreshAccounts(demo.Account());
            RefreshLists();
        }

        public async Task RunScan(int? period = null, string only = null)
        {
            if (Pending && !await Ask("Relancer l'analyse ?", "Tes choix ne sont pas encore rangés et seront perdus. Pour les appliquer, clique d'abord sur « Ranger » dans la page Tri.", "Relancer quand même")) return;
            var a = account; var months = period ?? Get<int>("CbPeriod"); ScanResult result = null;
            Show("ScanDone", false); Show("ScanStart", true); Show("ScanReady", false); Show("ScanBusy", true); BuildSteps(1); Txt("ScanText").Text = ""; Advance("Bar", 0);
            cancel = new CancellationTokenSource(); int step = 1;
            var progress = new Progress<ScanProgress>(p => { if (cancel == null || cancel.IsCancellationRequested) return; if (p.Step != step) BuildSteps(step = p.Step); Txt("ScanText").Text = p.Text; Advance("Bar", p.Percent); });
            var data = store.D; var ct = cancel.Token;
            bool ok = await Work("Analyse interrompue", async () => { result = await Task.Run(() => Engine.Scan(a, data, months, progress, ct, a.IsDemo ? null : CacheRoot, only)); });
            var free = Task.Run(() => Engine.FreeMemory());
            cancel = null;
            Show("ScanBusy", false); Show("ScanReady", true); BuildSteps(0); Arrive("Bar");
            if (!ok) return;
            HideLesson(); touched = false; chased = 0; scan = result; texts.Clear(); Look.Learn(result); late = Engine.BlockLate(result, store, a).Count;
            foreach (var i in result.Items) Adopt(i); scanned = months; Log.Note("Analyse" + (a.IsDemo ? " (boîte fictive)" : "") + " : " + result.Items.Count + " messages, " + string.Join(", ", result.Items.GroupBy(i => i.Category).Select(g => g.Key + " " + g.Count())) + ", dossiers illisibles " + result.Skipped.Count + ", blocages automatiques " + late); if (only == null) a.LastScan = DateTime.UtcNow; Title(); if (!a.IsDemo) store.Save();
            RefreshMails(); RefreshLists(); ShowSummary(); Show("ScanStart", false); Show("ScanDone", true); UpdateChip(); await Chase();
        }

        int chased, late;     // messages jetes et listes bloquees par cette analyse, sans question

        /// <summary>Un expediteur bloque ne revient plus : ses nouveaux messages partent sans nouvelle question. Annulable.</summary>
        async Task Chase()
        {
            var p = realStore.D.Prefs; var l = new List<MailItem>();
            if (p.Chase) l.AddRange(scan.Items.Where(i => i.Selected && i.Action == MailAction.Trash && i.Folder.Role != FolderRole.Trash && i.Verdict.ByRule && i.Category == Category.Promo && !i.Flagged));
            // Confirmations et derniers envois des listes que l'on vient de quitter.
            if (p.Quiet) l.AddRange(scan.Items.Where(i => Leftover.Sweep(i, store.D)).Except(l).ToList());
            l = l.Where(i => !store.D.Handled.ContainsKey(Store.Key(account, i))).ToList(); if (l.Count == 0) return;
            int was = scan.Items.Count; await Tidy(l, MailAction.Trash, null); chased = was - scan.Items.Count; ShowSummary();
        }

        void ShowSummary()
        {
            var it = scan.Items; int todo = it.Count(i => i.Selected); var by = it.ToLookup(i => Plan.Of(i)); int ask = by[Bucket.Verify].Count(), who = by[Bucket.Verify].Select(i => i.From.Email).Distinct().Count();
            Txt("DoneTitle").Text = todo > 0 ? Labels.N(todo, "message à nettoyer", "messages à nettoyer") : ask > 0 ? Labels.N(ask, "message à vérifier", "messages à vérifier") : scope != null ? "« " + scope.Label + " » est propre" : "Ta boîte est propre";
            Btn("BtnClean").Content = todo > 0 ? "Nettoyer" : "Vérifier"; Show("BtnClean", todo > 0 || ask > 0); Show("BtnReview", todo == 0 && ask == 0);
            Txt("DoneSub").Text = Labels.N(it.Count, "message analysé", "messages analysés") + " dans " + (scope != null ? "« " + scope.Label + " »" : "") + (scope != null ? "" : Labels.N(scan.Folders.Count(f => f.Role != FolderRole.Skip && f.Role != FolderRole.Drafts && f.Role != FolderRole.Sent), "dossier", "dossiers")) + "."
                + (scan.Skipped.Count > 0 ? " Dossiers illisibles : " + string.Join(", ", scan.Skipped) + "." : "") + (late > 0 ? "\n" + Labels.N(late, "liste bloquée : elle t'écrivait", "listes bloquées : elles t'écrivaient") + " encore 7 jours après ton désabonnement." : "") + (chased > 0 ? "\n" + Labels.N(chased, "message", "messages") + " d'expéditeurs bloqués ou de listes quittées à la corbeille." : "");
            var rows = F<StackPanel>("Results"); rows.Children.Clear();
            var by2 = scan.Whole.ToLookup(i => i.From.Email, i => i.Category, StringComparer.OrdinalIgnoreCase);
            Action<string, string, int, string, Action, IEnumerable<MailItem>> row = (title, text, n, color, go, of) =>
            {
                var g = new DockPanel { Margin = new Thickness(20, 9, 20, 9), MinHeight = 44 };
                var see = new Button { Content = "Voir", Width = 80, Style = (Style)Win.FindResource("Act"), Visibility = n > 0 ? Visibility.Visible : Visibility.Hidden }; System.Windows.Automation.AutomationProperties.SetName(see, "Voir : " + title); see.Click += (o, e) => go(); DockPanel.SetDock(see, Dock.Right); g.Children.Add(see);
                var num = new TextBlock { Text = n.ToString("N0"), FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = Br(n > 0 ? color : "#B2B2B7"), Width = 80, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 20, 0), VerticalAlignment = VerticalAlignment.Center };
                var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                t.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 15 });
                t.Children.Add(new TextBlock { Text = text, Foreground = Br("#D5D5D9"), FontSize = 13, TextWrapping = TextWrapping.Wrap });
                if (n > 0 && of != null)
                {
                    var w = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                    foreach (var f in of.GroupBy(i => i.Category).OrderByDescending(x => x.Count()))
                    {
                        int sure = Trust.Family(f, by2); var tone = sure >= 85 ? "#7EDB9C" : sure >= 65 ? "#FFD768" : "#FFA463";
                        var line = new TextBlock { FontSize = 12.5 }; line.Inlines.Add(new System.Windows.Documents.Run(Labels.N(f.Count(), Labels.Of(f.Key).ToLower(), Labels.Many(f.Key)) + "   ") { Foreground = Br("#D5D5D9") }); line.Inlines.Add(new System.Windows.Documents.Run("Fiabilité " + sure + " %") { Foreground = Br(tone), FontWeight = FontWeights.SemiBold });
                        w.Children.Add(new Border { CornerRadius = new CornerRadius(9), Background = Br("#2B2B2E"), BorderBrush = Br("#434347"), BorderThickness = new Thickness(1), Padding = new Thickness(9, 3, 9, 4), Margin = new Thickness(0, 0, 6, 4), Child = line, ToolTip = "Indice calculé sur chaque message : authentification de l'expéditeur, lien de désabonnement, contenu et régularité.\nPlus il est haut, plus le classement est sûr. Ce n'est pas une garantie." });
                    }
                    t.Children.Add(w);
                }
                g.Children.Add(num); g.Children.Add(t);
                rows.Children.Add(new Border { BorderBrush = Br("#3A3A3D"), BorderThickness = new Thickness(0, rows.Children.Count > 0 ? 1 : 0, 0, 0), Child = g });
            };
            int back = it.Count(i => i.IsMistake && i.Selected);
            row("À jeter", by[Bucket.Toss].Any() ? "Reconnus avec certitude. Rien ne bouge avant ton accord." : "Rien à jeter.", by[Bucket.Toss].Count(), "#FFD768", () => Open(Bucket.Toss), by[Bucket.Toss]);
            row("À vérifier", ask > 0 ? "Cas incertains, laissés en place. À trancher pour " + Labels.N(who, "expéditeur", "expéditeurs") + "." : "Aucun doute.", ask, "#FFA463", () => Open(Bucket.Verify), by[Bucket.Verify]);
            row("À garder", "Tes messages utiles et tes achats." + (back > 0 ? " Dont " + back.ToString("N0") + " à remettre en réception." : ""), by[Bucket.Keep].Count(), "#7EDB9C", () => Open(Bucket.Keep), by[Bucket.Keep]);
            int loud = follows.Count(f => f.State == FollowState.Insists);
            if (loud > 0) row("Désabonnements ignorés", "Elles envoient aussi des messages utiles : à toi de choisir.", loud, "#FCA5A5", () => { F<RadioButton>("TbFollow").IsChecked = true; Go("NavSubs"); }, null);
        }

        void Adopt(MailItem i) { Plan.Adopt(i, store.D.Tossed.Contains(Store.Key(account, i))); }

        /// <summary>Le bouton de l'accueil : range les cas surs, puis montre ce qu'il reste a trancher.</summary>
        async Task Clean()
        {
            if (scan.Items.Any(i => i.Selected)) { if (!await Apply(true)) return; }
            if (!scan.Items.Any(i => Plan.Of(i) == Bucket.Verify)) return;
            Open(Bucket.Verify);
        }

        void Open(Bucket b) { Box("Search").Text = ""; searchDelay.Stop(); F<RadioButton>(realStore.D.Prefs.ByMail ? "MdMail" : "MdSender").IsChecked = true; if (b == Bucket.Trash) { Go("NavTrash"); return; } chips[Names[b]].IsChecked = true; Go("NavSort"); }

        // ------------------------------------------------------------ Tri

        static readonly Dictionary<Bucket, string> Names = new Dictionary<Bucket, string> { { Bucket.Toss, "À jeter" }, { Bucket.Verify, "À vérifier" }, { Bucket.Keep, "À garder" }, { Bucket.Trash, "Corbeille" } };
        static readonly Dictionary<Bucket, string[]> Details = new Dictionary<Bucket, string[]>
        {
            { Bucket.Toss, new[] { "Tout", "Publicités", "Périmés", "Hameçonnage" } }, { Bucket.Verify, new[] { "Tout", "Douteux", "À récupérer" } }, { Bucket.Keep, new[] { "Tout", "Essentiels", "Achats" } }, { Bucket.Trash, new[] { "Tout", "Utiles" } }
        };
        readonly Dictionary<string, RadioButton> details = new Dictionary<string, RadioButton>();
        System.Collections.ObjectModel.ObservableCollection<SenderGroup> senders; bool byName;

        void BuildChips()
        {
            foreach (var n in Names.Values)
            {
                var r = new RadioButton { Style = (Style)Win.FindResource("Chip"), GroupName = "vue", Content = n, Tag = "0", IsChecked = n == "À jeter", Visibility = n == "Corbeille" ? Visibility.Collapsed : Visibility.Visible };
                r.Checked += (o, e) => { BuildDetails(); RefreshFilter(); }; chips[n] = r; F<UniformGrid>("Chips").Children.Add(r);
            }
            BuildDetails();
        }

        void BuildDetails()
        {
            var p = F<WrapPanel>("Details"); p.Children.Clear(); details.Clear();
            foreach (var n in Details[Here])
            {
                var r = new RadioButton { Style = (Style)Win.FindResource("Detail"), GroupName = "detail", Content = n, Tag = "0", IsChecked = n == "Tout" };
                r.Checked += (o, e) => RefreshFilter(); details[n] = r; p.Children.Add(r);
            }
        }

        static readonly Dictionary<string, string> Heads = new Dictionary<string, string> { { "SoFrom", "Message" }, { "SoFolder", "Dossier" }, { "SoCat", "Catégorie" }, { "SoAct", "Action" }, { "SoDate", "Date" } };
        static readonly Dictionary<string, Category> DetailOf = new Dictionary<string, Category> { { "Hameçonnage", Category.Phishing }, { "Publicités", Category.Promo }, { "Périmés", Category.Expired }, { "Achats", Category.Purchase }, { "Essentiels", Category.Essential } };

        class MailOrder : System.Collections.IComparer
        {
            public string Key; public bool Down;
            static int Rank(Category c) { return c == Category.Phishing ? 0 : c == Category.Promo ? 1 : c == Category.Expired ? 2 : c == Category.Doubt ? 3 : c == Category.Purchase ? 4 : 5; }
            public int Compare(object x, object y)
            {
                MailItem a = (MailItem)x, b = (MailItem)y; int r = 0;
                if (Key == "SoFrom") r = string.Compare(a.FromLabel, b.FromLabel, StringComparison.CurrentCultureIgnoreCase);
                else if (Key == "SoFolder") r = string.Compare(a.FolderLabel, b.FolderLabel, StringComparison.CurrentCultureIgnoreCase);
                else if (Key == "SoCat") r = Rank(a.Category).CompareTo(Rank(b.Category));
                else if (Key == "SoAct") r = string.Compare(a.ActionLabel, b.ActionLabel, StringComparison.CurrentCultureIgnoreCase);
                else r = a.Date.CompareTo(b.Date);
                // A egalite, le plus recent d'abord.
                return r != 0 ? (Down ? -r : r) : b.Date.CompareTo(a.Date);
            }
        }

        void SortBy(string key)
        {
            sortDown = key == sortKey ? !sortDown : key == "SoDate"; sortKey = key;
            ApplySort();
        }

        void ApplySort()
        {
            foreach (var h in Heads) { bool on = h.Key == sortKey; Btn(h.Key).Content = h.Value + (on ? sortDown ? " ↓" : " ↑" : ""); Btn(h.Key).Foreground = Br(on ? "#FFD768" : "#B2B2B7"); }
            // La liste est deja rangee par date : inutile de la retrier dans ce cas.
            view.CustomSort = sortKey == "SoDate" && sortDown ? null : new MailOrder { Key = sortKey, Down = sortDown };
        }

        Bucket Here { get { return Names.First(n => chips[n.Value].IsChecked == true).Key; } }
        string Detail { get { return details.Where(c => c.Value.IsChecked == true).Select(c => c.Key).FirstOrDefault() ?? "Tout"; } }
        bool BySender { get { return F<RadioButton>("MdSender").IsChecked == true; } }

        static bool Useful(MailItem i) { return i.Category == Category.Essential || i.Category == Category.Purchase; }

        static bool InDetail(string d, MailItem i)
        {
            Category c;
            return d == "Tout" || (d == "À récupérer" ? i.IsMistake : d == "Douteux" ? !i.IsMistake : d == "Utiles" ? Useful(i) : DetailOf.TryGetValue(d, out c) && i.Category == c);
        }

        /// <summary>Tous les messages du detail choisi. Vide sur "Tout" : le bouton Ranger suffit.</summary>
        List<MailItem> CategoryItems()
        {
            var b = Here; var d = Detail;
            if (scan == null || b == Bucket.Trash || d == "Tout" || d == "À récupérer") return new List<MailItem>();
            return scan.Items.Where(i => Plan.Of(i) == b && InDetail(d, i)).ToList();
        }

        async Task DeleteCategory()
        {
            var items = CategoryItems(); if (items.Count == 0) return;
            var c = Detail == "Achats" ? Category.Purchase : Detail == "Essentiels" ? Category.Essential : Category.Promo; var title = DeleteLabel(items.Count);
            var text = Labels.N(items.Count, "message ira", "messages iront") + " à la corbeille :\n" + string.Join("\n", items.GroupBy(i => i.FolderLabel).OrderByDescending(g => g.Count()).Select(g => "· " + g.Key + " : " + g.Count().ToString("N0")))
                + "\n\nTous les messages de cette catégorie sont concernés, même décochés ou masqués par la recherche. Les autres ne bougent pas."
                + (c == Category.Essential ? "\n\nAttention : ce sont tes messages utiles, comme tes documents, tes rendez-vous et tes échanges personnels." : "")
                + (c == Category.Purchase ? "\n\nAttention : ces reçus et factures peuvent servir pour une garantie ou un remboursement." : "")
                + "\n\nTu pourras annuler depuis l'historique, tant que la corbeille n'a pas été vidée.";
            if (!await Ask(title + " ?", text, "Supprimer ces messages", true, true)) return;
            await Tidy(items, MailAction.Trash, "Messages mis à la corbeille");
        }

        string DeleteLabel(int n) { return (n > 1 ? "Supprimer les " + n.ToString("N0") + " messages « " : "Supprimer le message « ") + Detail + " »"; }

        List<MailItem> TrashItems() { return scan == null ? new List<MailItem>() : scan.Items.Where(i => Plan.Of(i) == Bucket.Trash).ToList(); }

        /// <summary>Les messages utiles sont d'abord mis a l'abri dans leur propre dossier. Les effacer aussi demande un choix a part.</summary>
        async Task EmptyTrash()
        {
            var all = TrashItems(); if (all.Count == 0) return;
            var save = scan.Items.Where(i => i.Folder.Role == FolderRole.Trash && !i.Selected && (Useful(i) || i.IsMistake)).ToList(); var junk = all.Where(i => !Useful(i)).ToList(); int mine = all.Count - junk.Count;
            var text = (junk.Count > 0 ? Labels.N(junk.Count, "message sera effacé", "messages seront effacés") + " pour de bon. L'historique ne pourra plus " + (junk.Count > 1 ? "les" : "le") + " rendre." : "Il n'y a que des messages utiles dans cette corbeille.")
                + (save.Count > 0 ? "\n\n" + Labels.N(save.Count, "message utile sera d'abord mis", "messages utiles seront d'abord mis") + " à l'abri dans un dossier « " + Folder.Shelter + " » de ta boîte mail." : "")
                + (mine > 0 ? "\n\n« Tout effacer » supprime aussi " + Labels.N(mine, "message utile", "messages utiles") + " que tu avais jeté" + (mine > 1 ? "s" : "") + "." : "")
                + "\n\nSeuls les messages trouvés par cette analyse sont concernés, même s'ils sont masqués par la recherche.";
            if (!await Ask("Vider la corbeille ?", text, save.Count == 0 ? "Effacer définitivement" : junk.Count > 0 ? "Mettre à l'abri et vider" : "Mettre à l'abri", true, save.Count == 0, mine > 0 ? "Tout effacer" : null)) return;
            var erase = alt ? all : junk; if (alt) save.Clear();
            int n = 0, kept = 0; bool ok = false; var a = account; var s = scan; var st = store;
            if (save.Count == 0) ok = true; else await Job(Mark.Folder, "Mise à l'abri", "Vidage interrompu", save.Count, "Messages utiles vers « " + Folder.Shelter + " »", async p1 =>
            {
                // La mise a l'abri d'abord : si elle echoue, rien n'est efface.
                kept = await Task.Run(() => Engine.Shelter(a, s, save, st, p1, CancellationToken.None).Moves.Sum(m => m.Count));
                ok = true;
            });
            if (ok && erase.Count > 0) ok = await Job(Mark.Bin, "Vidage de la corbeille", "Vidage interrompu", erase.Count, "Effacement définitif", async p2 => { n = await Task.Run(() => Engine.EmptyTrash(a, s, erase, st, p2, CancellationToken.None)); });
            Lb("Mails").SelectedItem = null; RefreshMails(); RefreshLists(); ShowSummary(); int miss = erase.Count - n + save.Count - kept;
            if (ok) await Tell(erase.Count > 0 ? "Corbeille vidée" : "Messages à l'abri", Labels.N(n, "message effacé", "messages effacés") + "." + (kept > 0 ? "\n\n" + Labels.N(kept, "message utile mis", "messages utiles mis") + " à l'abri. Tu les retrouveras dans « " + Folder.Shelter + " » et, à la prochaine analyse, dans « À garder »." : "")
                + (miss > 0 ? "\n\n" + Labels.N(miss, "message n'a pas pu être traité et reste", "messages n'ont pas pu être traités et restent") + " à sa place : relance une analyse." : ""));
        }
        void RefreshMails()
        {
            view = new ListCollectionView(scan == null ? new List<MailItem>() : scan.Items);
            ApplySort(); Lb("Mails").ItemsSource = view; RefreshFilter();
            RefreshSubs();
        }

        Subscription SubOf(string email) { return scan == null ? null : scan.Subscriptions.FirstOrDefault(s => string.Equals(s.Email, email, StringComparison.OrdinalIgnoreCase)); }

        Predicate<MailItem> Shown()
        {
            var b = Here; var d = Detail; var q = Box("Search").Text.Trim();
            return i => Plan.Of(i) == b && InDetail(d, i) && (q.Length == 0 || i.Subject.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 || i.FromLabel.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 || i.From.Email.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        void RefreshFilter()
        {
            if (view == null) return;
            var ok = Shown(); bool by = BySender;
            foreach (var n in new[] { "Senders", "SenderHead", "InsSender" }) Show(n, by);
            foreach (var n in new[] { "Mails", "MailHead", "InsMail" }) Show(n, !by);
            // Une seule des deux listes travaille : utile sur les tres grosses boites.
            view.Filter = o => !by && ok((MailItem)o);
            var groups = by && scan != null ? SenderGroup.Of(scan.Items.Where(i => ok(i)), Here, SubOf) : new List<SenderGroup>();
            if (byName) groups = groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Btn("GrFrom").Content = "Expéditeur" + (byName ? " ↑" : ""); Btn("GrCount").Content = "Messages" + (byName ? "" : " ↓"); Btn("GrFrom").Foreground = Br(byName ? "#FFD768" : "#B2B2B7"); Btn("GrCount").Foreground = Br(byName ? "#B2B2B7" : "#FFD768");
            senders = new System.Collections.ObjectModel.ObservableCollection<SenderGroup>(groups); Lb("Senders").ItemsSource = senders;
            SidePanel(); RefreshCounts();
        }

        /// <summary>Nombre affiche a droite du menu : ce qui reste a traiter.</summary>
        void Badge(string nav, int n) { System.Windows.Automation.AutomationProperties.SetHelpText(F<RadioButton>(nav), n == 0 ? "" : n.ToString("N0")); }

        void RefreshCounts()
        {
            var items = scan == null ? new List<MailItem>() : scan.Items; int n = 0, back = 0; var here = Here; var per = new int[4]; var sub = details.Keys.ToDictionary(k => k, k => 0);
            foreach (var i in items)
            {
                if (i.Selected) { n++; if (i.Folder.Role == FolderRole.Trash) back++; }
                var b = Plan.Of(i); per[(int)b]++;
                if (b == here) foreach (var k in details.Keys) if (InDetail(k, i)) sub[k]++;
            }
            foreach (var c in Names) chips[c.Value].Tag = per[(int)c.Key].ToString("N0");
            Badge("NavSort", per[(int)Bucket.Toss] + per[(int)Bucket.Verify]); Badge("NavTrash", per[(int)Bucket.Trash]);
            foreach (var c in details) { c.Value.Tag = sub[c.Key].ToString("N0"); c.Value.Visibility = sub[c.Key] > 0 || c.Key == "Tout" || c.Value.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; }
            Btn("BtnApply").Content = n == 0 ? "Rien à ranger" : "Ranger " + Labels.N(n, "message", "messages"); Btn("BtnApply").IsEnabled = n > 0 && !busy;
            bool bin = here == Bucket.Trash; Show("BtnApply", !bin || back > 0); int del = bin ? per[(int)Bucket.Trash] : CategoryItems().Count; Show("BtnDelCat", del > 0 || bin); Show("BtnReadBin", bin && (scan == null || scope != null) && account != null); Btn("BtnDelCat").Content = bin ? "Vider la corbeille" : DeleteLabel(del);
            Btn("BtnDelCat").ToolTip = bin ? "Efface définitivement les messages de la corbeille" : "Met à la corbeille tous les messages « " + Detail + " »"; Btn("BtnDelCat").IsEnabled = del > 0 && !busy;
            Txt("SortInfo").Text = scan == null || bin && scope != null ? "" : bin ? scanned > 0 ? "Seulement les messages de la période analysée. Pour tout voir, analyse « Toute la boîte »." : "Cocher remet en réception. Vider la corbeille efface pour de bon." : "Coche ce que tu veux jeter, puis clique sur « Ranger ». Un clic sur une ligne montre le détail.";
            int stop = ToBlock().Count; Show("BtnBlockSel", stop > 0); Btn("BtnBlockSel").Content = "Bloquer " + Labels.N(stop, "expéditeur", "expéditeurs"); Btn("BtnBlockSel").IsEnabled = !busy;
            int shown = BySender ? senders.Count : view.Count;
            Txt("SortEmpty").Text = scan == null || bin && scope != null ? bin ? "Clear Mail doit d'abord lire ta corbeille.\nRien ne sera modifié." : "Lance une analyse pour voir le tri proposé." : shown > 0 ? "" : Box("Search").Text.Trim().Length > 0 ? "Aucun résultat dans « " + Names[here] + " »." : here == Bucket.Verify ? "Plus rien à vérifier." : bin && Detail == "Tout" ? "Ta corbeille est vide." : "Rien ici.";
            Ck("CkAll").IsChecked = view.Count > 0 && view.Cast<MailItem>().All(i => i.Selected); Ck("CkAll").IsEnabled = view.Count > 0 && !busy;
            Ck("CkSend").IsChecked = senders.Count > 0 && senders.All(g => g.Ticked); Ck("CkSend").IsEnabled = senders.Count > 0 && !busy;
        }

        // ------------------------------------------------------------ Decisions par expediteur

        void ShowSender(SenderGroup g)
        {
            Show("BtnSenderFile", g != null && g.CanFile); Show("BtnSBlock", g != null && g.Where != Bucket.Trash && CanBlock(g.Email)); Show("InsS", g != null); F<FrameworkElement>("InsS").DataContext = g; SidePanel();
            Lb("Recents").ItemsSource = g == null ? null : g.Recent; if (g != null) Lb("Recents").SelectedIndex = 0; else Peek(null, "RdText");
        }

        async Task Decide(string what, SenderGroup g)
        {
            if (what == "file") await FileSender(g.Email, g.Name); else if (what == "keep") KeepSender(g); else if (what == "toss") TossSender(g); else if (what == "block") await Block(g.Email, g.Name); else await LeaveSender(g);
        }

        readonly Dictionary<MailItem, string> texts = new Dictionary<MailItem, string>(); readonly SemaphoreSlim reader = new SemaphoreSlim(1); int peek;

        /// <summary>Texte du message choisi, sans le marquer comme lu. Un clic plus recent remplace le precedent.</summary>
        async void Peek(MailItem i, string box)
        {
            int me = ++peek; var t = Txt(box); string text; if (i == null) { t.Text = ""; return; } if (texts.TryGetValue(i, out text)) { t.Text = text; return; }
            t.Text = "Lecture…"; var a = account; await Task.Delay(120); if (me != peek) return;
            await reader.WaitAsync();
            try { if (me != peek) return; text = await Task.Run(() => Engine.ReadPreview(a, i)); if (texts.Count > 200) texts.Clear(); texts[i] = text; }
            catch (Exception e) { Log.Error("Aperçu d'un message", e); text = "Lecture impossible : " + e.Message; }
            finally { reader.Release(); }
            if (me == peek) t.Text = text;
        }

        bool CanBlock(string email) { return email.Length > 0 && account != null && !string.Equals(email, account.Email, StringComparison.OrdinalIgnoreCase) && !store.D.Rules.Any(r => r.Category == Category.Promo && r.Matches(email)); }

        /// <summary>Expediteurs des seules lignes cochees et affichees.</summary>
        List<KeyValuePair<string, string>> ToBlock()
        {
            if (scan == null || view == null || Here == Bucket.Trash) return new List<KeyValuePair<string, string>>();
            var l = BySender ? senders.Where(g => g.Ticked).Select(g => new KeyValuePair<string, string>(g.Email, g.Name)) : view.Cast<MailItem>().Where(i => i.Ticked).GroupBy(i => i.From.Email, StringComparer.OrdinalIgnoreCase).Select(g => new KeyValuePair<string, string>(g.Key, g.First().FromLabel));
            return l.Where(x => CanBlock(x.Key)).ToList();
        }

        /// <summary>Met la ligne a jour sans recharger la liste : elle disparait si elle n'a plus rien a faire ici.</summary>
        void Settle(SenderGroup g)
        {
            var ok = Shown(); var left = g.Items.Where(i => ok(i)).ToList();
            if (left.Count > 0) { g.Items = left; g.Refresh(); }
            else
            {
                int at = senders.IndexOf(g); bool was = Lb("Senders").SelectedItem == g; senders.Remove(g);
                if (was && senders.Count > 0) Lb("Senders").SelectedIndex = Math.Min(at, senders.Count - 1);
            }
            RefreshCounts(); ShowSummary();
        }

        void KeepSender(SenderGroup g)
        {
            var mine = g.Items.ToList();
            // Recuperer un message jete ne dit rien de l'expediteur. Le garder ailleurs, si : on s'en souvient.
            if (g.Where != Bucket.Trash && g.Email.Length > 0) { store.SetRule(g.Email, Category.Essential); Rejudge(null, g.Email); RefreshLists(); }
            foreach (var i in mine) { Plan.Keep(i); store.D.Tossed.Remove(Store.Key(account, i)); if (i.HasAction) touched = true; }
            store.Remember(account, mine); store.Save(); Settle(g);
        }

        void TossSender(SenderGroup g)
        {
            var mine = g.Items.ToList(); var old = store.D.Rules.FirstOrDefault(r => r.Category == Category.Essential && string.Equals(r.Pattern, g.Email, StringComparison.OrdinalIgnoreCase));
            if (old != null) { store.D.Rules.Remove(old); store.Save(); Rejudge(null, g.Email); RefreshLists(); }
            touched = true; store.Toss(account, mine); store.Save();
            foreach (var i in mine) Plan.Toss(i);
            TeachSender(g, true); Settle(g);
        }

        async Task LeaveSender(SenderGroup g)
        {
            var s = g.Sub; if (s == null) return;
            bool toss = g.Where != Bucket.Keep;
            if (s.CanOpen) await OpenWeb(s);
            else await Unsubscribe(new List<Subscription> { s }, toss ? "\n\nSes messages affichés ici seront cochés pour la corbeille." : "");
            if (s.Done && toss) TossSender(g); else g.Refresh();
            if (s.Failed && !s.Done) await Tell("Désabonnement refusé", s.Status + "\n\nTu peux ouvrir leur page avec le bouton de la ligne, ou bloquer l'expéditeur.");
        }

        // ------------------------------------------------------------ Apprentissage

        string lessonFor; Category lesson;

        /// <summary>Ce que la case ou l'action choisie dit du classement. Nul si elle ne le contredit pas.</summary>
        static Category? Wanted(MailItem i)
        {
            // Jeter un recu ne veut pas dire que l'expediteur est une pub ; decocher une arnaque ne la rend pas sure.
            if (i.Selected && i.Action == MailAction.Trash) return i.Category == Category.Essential || i.Category == Category.Doubt ? Category.Promo : (Category?)null;
            if (i.Selected && i.Action == MailAction.Inbox) return i.Category == Category.Promo || i.Category == Category.Doubt ? Category.Essential : (Category?)null;
            return !i.Selected && i.Category == Category.Promo && i.Folder.Role != FolderRole.Trash ? Category.Essential : (Category?)null;
        }

        void Teach(MailItem i) { Offer(i.From.Email, store.Learn(i.From.Email, Store.Key(account, i), Wanted(i))); }

        /// <summary>Une decision sur tout l'expediteur compte pour une correction, une fois par jour.</summary>
        void TeachSender(SenderGroup g, bool ticked)
        {
            var w = g.Items.Select(Wanted).Where(x => x != null).GroupBy(x => x.Value).OrderByDescending(x => x.Count()).Select(x => (Category?)x.Key).FirstOrDefault();
            Offer(g.Email, store.Learn(g.Email, "jour " + DateTime.Today.ToString("yyyyMMdd"), w));
        }

        void Offer(string email, Category? c)
        {
            if (c == null || !realStore.D.Prefs.Suggest) { if (email == lessonFor) HideLesson(); return; }
            lessonFor = email; lesson = c.Value; var i = scan.Items.FirstOrDefault(x => x.From.Email == email); var who = i == null ? email : i.FromLabel;
            Txt("LearnText").Text = c == Category.Promo ? "Toujours jeter les messages de " + who + " ?" : c == Category.Essential ? "Toujours garder les messages de " + who + " ?" : "Toujours classer " + who + " en « " + Labels.Of(c.Value) + " » ?";
            Btn("BtnLearn").Content = c == Category.Promo ? "Toujours jeter" : c == Category.Essential ? "Toujours garder" : "Toujours"; Show("Learn", true);
        }

        void HideLesson() { lessonFor = null; Show("Learn", false); }

        void AcceptLesson()
        {
            if (lessonFor == null || busy) return;
            store.SetRule(lessonFor, lesson); HideLesson(); touched = true; Rejudge(store.D.Rules[0]); RefreshLists(); ShowInspector(Lb("Mails").SelectedItem as MailItem); ShowSummary();
        }

        void ShowInspector(MailItem i)
        {
            Show("Ins", i != null); SidePanel();
            if (i == null) return;
            loading = true;
            Txt("InSubject").Text = i.Subject; Txt("InFrom").Text = i.From.Name; Txt("InMail").Text = i.From.Email; Txt("InFolder").Text = i.FolderLabel;
            Set("InCat", i.Category); Set("InAct", i.Action); F<ItemsControl>("InWhy").ItemsSource = i.Verdict.Reasons.Distinct().ToList();
            Ck("InAlways").IsChecked = false; Show("InScopeRow", false); Peek(i, "InPreview");
            var scopes = new List<Choice<string>> { C("Cette adresse", i.From.Email) };
            // Une regle sur @gmail.com ou @orange.fr toucherait tout le monde.
            if (i.From.Email.Length > 0 && !Classifier.IsFreeMail(i.From.Domain)) scopes.Add(C("Tout @" + Classifier.OrgDomain(i.From.Domain), "@" + Classifier.OrgDomain(i.From.Domain)));
            Fill("InScope", scopes.ToArray()); Ck("InAlways").IsEnabled = i.From.Email.Length > 0;
            loading = false;
        }

        void Recategorize(MailItem i, Category c)
        {
            var v = i.Auto.Copy(); v.Category = c; v.ByRule = true;    // choix explicite : traite comme une certitude
            v.Reasons = new List<string> { "Classé par toi" }; i.Set(v); Adopt(i); touched = true;
            store.Remember(account, new[] { i }); store.Save();     // le passage quotidien respecte ton choix
            // Reclasser "Essentiel" un message perdu veut dire qu'on le veut en reception.
            if ((c == Category.Essential || c == Category.Purchase) && i.Folder.Role == FolderRole.Trash) { i.Action = MailAction.Inbox; i.Selected = true; }
            Offer(i.From.Email, store.Learn(i.From.Email, Store.Key(account, i), c == Category.Doubt || c == i.Auto.Category ? (Category?)null : c));
        }

        async Task RuleFromMessage()
        {
            var i = Lb("Mails").SelectedItem as MailItem; if (i == null) return;
            var pattern = Get<string>("InScope"); var cat = i.Category;
            store.SetRule(pattern, cat); Rejudge(store.D.Rules[0]); RefreshLists(); ShowInspector(i);
            await Tell("Règle créée", "Les messages de " + pattern + " seront toujours classés « " + Labels.Of(cat) + " ». Les messages déjà analysés sont à jour.");
        }

        /// <summary>Reapplique les regles aux seuls messages concernes : les autres gardent le choix fait a la main.</summary>
        void Rejudge(Rule changed, string only = null) { Reapply(e => changed != null ? changed.Matches(e) : string.Equals(e, only, StringComparison.OrdinalIgnoreCase), only == null); }

        void Reapply(Func<string, bool> hits, bool all)
        {
            if (scan == null) return;
            scan.Context.Rules = store.D.Rules.ToList();
            foreach (var i in scan.Items)
            {
                if (!hits(i.From.Email)) continue;
                bool hit = store.D.Rules.Any(r => r.Matches(i.From.Email));
                if (hit || i.Verdict.Reasons.Any(r => r.StartsWith("Ta règle"))) { i.Set(Classifier.WithRules(i.Auto, i.From.Email, scan.Context)); Adopt(i); }
            }
            // Les autres listes restent telles quelles : leurs messages sont peut-etre deja ranges, et on ne les retrouverait plus.
            Func<string, Rule> rule = e => store.D.Rules.FirstOrDefault(r => r.Matches(e)); var subs = scan.Subscriptions;
            subs.RemoveAll(s => { if (!hits(s.Email)) return false; var r = rule(s.Email); return r != null && r.Category == Category.Essential; });
            foreach (var s in subs.Where(s => hits(s.Email)))
            {
                var r = rule(s.Email); bool shut = r != null && r.Category == Category.Promo;
                if (shut && !s.Done) { s.Blocked = true; s.Selected = s.Failed = false; s.Status = "Bloqué"; } else if (!shut && s.Blocked) { s.Blocked = false; s.Status = ""; }
            }
            var known = new HashSet<string>(subs.Select(s => s.Email), StringComparer.OrdinalIgnoreCase); subs.AddRange(Engine.Subscriptions(scan, store.D).Where(s => hits(s.Email) && !known.Contains(s.Email)));
            RefreshSubs(); if (all) RefreshFilter();
        }

        async Task<bool> Apply(bool home = false)
        {
            var items = scan.Items.Where(i => i.Selected).ToList(); if (items.Count == 0) return false;
            var lines = items.GroupBy(i => i.Action).Select(g => Labels.N(g.Count(), "message", "messages") + " vers « " + Labels.Of(g.Key) + " »");
            int good = items.Count(i => i.Action == MailAction.Trash && Useful(i));
            if (good > 0) lines = lines.Concat(new[] { "\nAttention : " + Labels.N(good, "message classé utile part", "messages classés utiles partent") + " à la corbeille." });
            if (!await Ask((home ? "Nettoyer " : "Ranger ") + Labels.N(items.Count, "message", "messages") + " ?", string.Join("\n", lines) + "\n\nTu pourras annuler depuis l'historique, tant que ton fournisseur n'a pas vidé la corbeille (souvent au bout de 30 jours).", home ? "Nettoyer" : "Ranger", true, good > 0)) return false;
            // Ce que tu as decoche reste en place, y compris pour le passage quotidien.
            store.Remember(account, scan.Items.Where(i => i.HasAction && !i.Selected && i.Safe));
            return await Tidy(items, null, "C'est rangé");
        }

        async Task<bool> Tidy(List<MailItem> items, MailAction? force, string success)
        {
            store.Toss(account, items.Where(i => (force ?? i.Action) == MailAction.Trash));
            Journal j = null; var a = account; var s = scan; var st = store;
            var to = string.Join(", ", items.GroupBy(i => force ?? i.Action).Select(g => g.Count().ToString("N0") + " vers « " + Labels.Of(g.Key) + " »"));
            await Job(Mark.Broom, "Rangement en cours", "Rangement interrompu", items.Count, to, async progress => { j = await Task.Run(() => Engine.Apply(a, s, items, st, progress, CancellationToken.None, force)); });
            Lb("Mails").SelectedItem = null; Lb("Senders").SelectedItem = null; RefreshMails(); RefreshLists(); ShowSummary();
            // Un message deja a la bonne place ne compte pas comme un echec.
            var still = new HashSet<MailItem>(s.Items); int left = items.Count(i => still.Contains(i) && !(i.Folder.Role == FolderRole.Trash && (force ?? i.Action) == MailAction.Trash));
            if (j != null) touched = false;
            if (j != null && success != null) await Tell(success, Labels.N(j.Moves.Sum(m => m.Count), "message déplacé", "messages déplacés") + "." + (left > 0 ? "\n\n" + Labels.N(left, "message n'a pas pu l'être", "messages n'ont pas pu l'être") + " : relance une analyse pour voir où ils sont." : "") + (!items.All(i => i.Verdict.ByRule) && scan.Subscriptions.Any(x => x.CanSelect) ? "\n\nPour que les publicités ne reviennent pas, passe par la page Désabonnement." : "")
                + (!items.All(i => i.Verdict.ByRule) && scan.Items.Any(i => Plan.Of(i) == Bucket.Verify) ? "\n\nIl te reste des cas à trancher dans « À vérifier »." : ""));
            return j != null;
        }

        // ------------------------------------------------------------ Desabonnement

        /// <summary>Les listes encore a quitter. Celles deja quittees sont dans le suivi, les bloquees dans les regles.</summary>
        List<Subscription> ToLeave() { return scan == null ? new List<Subscription>() : scan.Subscriptions.Where(s => !s.Done && !s.Blocked).ToList(); }

        void RefreshTips()
        {
            bool on = realStore.D.Prefs.Suggest; var l = scan == null || !on ? new List<RuleTip>() : Engine.Advise(scan, store.D); Show("TipBox", on); Badge("NavRules", l.Count);
            F<ItemsControl>("Tips").ItemsSource = l.Take(3).ToList(); Show("Tips", l.Count > 0); Show("TipNone", l.Count == 0); Show("TipScan", scan == null);
            Txt("TipHead").Text = l.Count == 0 ? "Conseils pour ta boîte" : Labels.N(l.Count, "conseil pour ta boîte", "conseils pour ta boîte");
            Txt("TipText").Text = scan == null ? "Lance une analyse : Clear Mail te proposera des règles adaptées." : "Rien à conseiller : le tri automatique suffit pour ta boîte.";
        }

        void RefreshSubs()
        {
            RefreshFollows(); RefreshTips(); var l = ToLeave(); Badge("NavSubs", l.Count); int n = l.Count(s => s.Selected);
            var shown = Lb("Subs").ItemsSource as List<Subscription>; if (shown == null || !shown.SequenceEqual(l)) Refill("Subs", l);
            Btn("BtnUnsub").Content = n == 0 ? "Rien de coché" : "Me désabonner de " + Labels.N(n, "liste", "listes"); Btn("BtnUnsub").IsEnabled = n > 0 && !busy; Show("BtnBlock", n > 0); Btn("BtnBlock").Content = "Bloquer " + Labels.N(n, "liste", "listes"); Btn("BtnBlock").IsEnabled = !busy;
            Txt("SubEmpty").Text = scan == null ? "Lance une analyse pour trouver tes abonnements." : l.Count > 0 ? "" : follows.Count > 0 ? "Plus aucune liste à quitter. Celles que tu viens de quitter sont dans « Historique »." : "Aucun abonnement trouvé.";
            int web = l.Count(s => s.Selected && s.CanOpen);
            Txt("SubInfo").Text = web > 0 ? Labels.N(web, "page s'ouvrira", "pages s'ouvriront") + " dans ton navigateur pour terminer." : "";
            var can = l.Where(s => s.CanSelect).ToList(); Ck("CkSubs").IsChecked = can.Count > 0 && can.All(s => s.Selected); Ck("CkSubs").IsEnabled = can.Count > 0;
        }

        /// <summary>Remplace une liste sans la faire remonter tout en haut.</summary>
        void Refill(string n, System.Collections.IEnumerable l)
        {
            var b = Lb(n); DependencyObject d = b; while (d != null && !(d is ScrollViewer)) d = System.Windows.Media.VisualTreeHelper.GetChildrenCount(d) > 0 ? System.Windows.Media.VisualTreeHelper.GetChild(d, 0) : null;
            var v = d as ScrollViewer; double at = v == null ? 0 : v.VerticalOffset; b.ItemsSource = l; if (at > 0) { b.UpdateLayout(); v.ScrollToVerticalOffset(at); }
        }

        List<Followed> follows = new List<Followed>();

        void RefreshFollows()
        {
            follows = scan == null ? new List<Followed>() : Engine.Follow(scan, store.D).Where(f => f.State == FollowState.Waiting || f.State == FollowState.Insists).ToList(); Refill("Follows", follows); int loud = follows.Count(f => f.State == FollowState.Insists);
            F<RadioButton>("TbFollow").Tag = follows.Count.ToString("N0"); F<RadioButton>("TbLeave").Tag = ToLeave().Count.ToString("N0");
            Txt("FollowEmpty").Text = scan == null ? "Lance une analyse pour voir tes derniers désabonnements." : follows.Count == 0 ? "Aucun désabonnement ces 7 derniers jours." : "";
            Txt("FollowInfo").Text = loud > 0 ? Labels.N(loud, "liste t'écrit encore", "listes t'écrivent encore") + ", mais envoie" + (loud > 1 ? "nt" : "") + " aussi des messages utiles : à toi de choisir." : "";
        }

        string Each { get { return realStore.D.Prefs.Chase ? "à chaque analyse" : "à chaque rangement"; } }

        /// <summary>Annule un depart note trop vite : la liste revient dans "A quitter".</summary>
        void PutBack(Followed f)
        {
            store.D.Unsubscribed.Remove(f.Email); store.Save(); var s = SubOf(f.Email); if (s != null) { s.Done = false; s.Status = ""; } RefreshSubs();
            Txt("FollowInfo").Text = f.Name + (s != null ? " est de nouveau dans « À quitter »." : " reviendra dans « À quitter » à la prochaine analyse, s'il t'écrit encore.");
        }

        /// <summary>Bloque les expediteurs donnes, et aucun autre.</summary>
        async Task Block(List<KeyValuePair<string, string>> who)
        {
            if (who.Count == 0 || scan == null) return; if (who.Count == 1) { await Block(who[0].Key, who[0].Value); return; }
            var set = new HashSet<string>(who.Select(x => x.Key), StringComparer.OrdinalIgnoreCase);
            var mixed = new HashSet<string>(scan.Whole.Where(i => set.Contains(i.From.Email) && (i.Auto.Category == Category.Essential || i.Auto.Category == Category.Purchase)).Select(i => i.From.Email), StringComparer.OrdinalIgnoreCase);
            Func<IEnumerable<KeyValuePair<string, string>>, int, string> names = (l, max) => { var a = l.ToList(); return string.Join("\n", a.Take(max).Select(x => "· " + x.Value)) + (a.Count > max ? "\n· et " + Labels.N(a.Count - max, "autre", "autres") : ""); };
            if (!await Ask("Bloquer ces " + who.Count + " expéditeurs ?", names(who, 8) + "\n\nLeurs messages iront à la corbeille " + Each + "."
                + (mixed.Count > 0 ? "\n\nAttention, " + Labels.N(mixed.Count, "t'envoie", "t'envoient") + " aussi des messages utiles :\n" + names(who.Where(x => mixed.Contains(x.Key)), 5) + "\nDécoche-les pour les garder." : "")
                + "\n\nPour les débloquer : Paramètres, onglet Règles.", "Bloquer", true, mixed.Count > 0)) return;
            foreach (var x in who) store.SetRule(x.Key, Category.Promo);
            Reapply(set.Contains, true); RefreshLists(); ShowSummary(); await Blocked(who.Select(x => x.Key).ToList());
        }

        /// <summary>Apres un blocage : ne propose de jeter que les messages de ces expediteurs. Le reste du tri ne bouge pas.</summary>
        async Task Blocked(List<string> who)
        {
            var set = new HashSet<string>(who, StringComparer.OrdinalIgnoreCase); bool one = who.Count == 1; var title = one ? "Expéditeur bloqué" : "Expéditeurs bloqués";
            var mine = scan.Items.Where(i => i.Selected && i.Action == MailAction.Trash && i.Folder.Role != FolderRole.Trash && set.Contains(i.From.Email)).ToList();
            var next = realStore.D.Prefs.Chase ? "Les prochains messages partiront tout seuls à la corbeille, à chaque analyse" + (realStore.D.Auto.Enabled ? " et au passage quotidien." : ".") : "Les prochains messages partiront à la corbeille " + (realStore.D.Auto.Enabled ? "au passage quotidien." : "à ton prochain rangement.");
            if (mine.Count == 0) { await Tell(title, "Les autres expéditeurs ne sont pas touchés.\n\n" + next); return; }
            bool was = touched; var ask = Ask(title, Labels.N(mine.Count, "message", "messages") + (one ? " de cet expéditeur" : " de ces expéditeurs") + " à mettre à la corbeille maintenant ? Les autres expéditeurs ne sont pas touchés.\n\n" + next, "Mettre à la corbeille"); Btn("DlgNo").Content = "Plus tard";
            bool yes = await ask; Btn("DlgNo").Content = "Retour"; if (!yes) { touched = true; return; }
            await Tidy(mine, null, "C'est rangé"); touched = was;
        }

        Task Unsubscribe() { return Unsubscribe(ToLeave().Where(s => s.Selected).ToList(), ""); }

        async Task Unsubscribe(List<Subscription> list, string more)
        {
            if (list.Count == 0) return; var sites = list.Where(s => s.CanOpen && !s.Failed).ToList(); var hand = sites.Take(8).ToList(); var direct = list.Except(sites).ToList(); int mails = direct.Count(s => s.Method == UnsubMethod.Mail);
            if (!await Ask("Te désabonner de " + Labels.N(list.Count, "liste", "listes") + " ?", string.Join("\n", list.Take(8).Select(s => "· " + s.Name)) + (list.Count > 8 ? "\n· et " + Labels.N(list.Count - 8, "autre", "autres") : "") + (direct.Count > 0 ? "\n\nUne demande part à " + (sites.Count > 0 ? Labels.N(direct.Count, "expéditeur", "expéditeurs") : "chaque expéditeur") + ". Si un site refuse, elle part par mail quand c'est possible." : "") + (hand.Count > 0 ? "\n\n" + Labels.N(hand.Count, "page s'ouvrira", "pages s'ouvriront") + " dans ton navigateur : termine sur le site, sans jamais donner de mot de passe." + (sites.Count > hand.Count ? " Les " + (sites.Count - hand.Count) + " autres resteront cochées pour la suite." : "") : "") + (mails > 0 ? " Pour " + mails + " d'entre eux, c'est un mail envoyé depuis ton adresse." : "") + "\n\nCette étape ne s'annule pas : il faudrait te réinscrire sur leur site." + more, "Me désabonner")) return;
            var a = account; int ok = 0, at = 0, open = 0; list = direct.Concat(hand).ToList();
            await Work("Désabonnement interrompu", async () =>
            {
                foreach (var s in list)
                {
                    Advance("SubBar", 100.0 * at++ / list.Count); Txt("SubInfo").Text = "Désabonnement… " + at + " sur " + list.Count;
                    s.Failed = false; s.Status = "En cours…"; string error = null; bool byMail = false;
                    if (hand.Contains(s))
                    {
                        string url = null; try { url = await PageOf(a, s); } catch (MailException e) { Log.Error("Recherche d'une page de désabonnement", e); error = e.Message; }
                        if (url != null) { if (!a.IsDemo) Process.Start(url); open++; MarkUnsubscribed(s, "Page ouverte"); Refill("Subs", ToLeave()); } else { s.Failed = true; s.Selected = false; s.Status = error ?? "Aucun lien trouvé"; }
                        continue;
                    }
                    try { byMail = await Engine.Unsubscribe(a, s); }
                    catch (MailException e) { Log.Error("Désabonnement (" + s.Method + ")", e); error = e.Message; }
                    if (error == null) { ok++; MarkUnsubscribed(s, byMail ? "Demande envoyée" : "Désabonné"); Refill("Subs", ToLeave()); }
                    else { s.Failed = true; s.Selected = false; s.Status = error; }
                }
                if (ok + open > 0) store.D.History.Insert(0, new Journal { Date = DateTime.UtcNow, AccountId = a.Id, AccountEmail = a.Email, Kind = "desabonnement", Detail = "Désabonnement de " + Labels.N(ok + open, "liste", "listes") });
                store.Save();
            });
            Arrive("SubBar"); RefreshSubs(); RefreshLists();
            int bad = list.Count(s => s.Failed && !s.Done); if (ok + open + bad > 0) Txt("SubInfo").Text = string.Join(", ", new[] { ok > 0 ? Labels.N(ok, "demande envoyée", "demandes envoyées") : null, open > 0 ? Labels.N(open, "page à terminer sur le site", "pages à terminer sur leur site") : null, bad > 0 ? Labels.N(bad, "refus : bloque l'expéditeur", "refus : bloque ces expéditeurs") : null }.Where(x => x != null)) + ".";
        }

        void MarkUnsubscribed(Subscription s, string status) { s.Done = true; s.Insists = false; s.Selected = false; s.Status = status; store.D.Unsubscribed[s.Email] = DateTime.UtcNow; store.Save(); }

        /// <summary>Page de desabonnement : lien officiel, lien trouve dans le mail, ou reglages du site. Nul si rien n'est trouve.</summary>
        async Task<string> PageOf(Account a, Subscription s)
        {
            if (s.Target == null) { var link = await Task.Run(() => Engine.FindUnsubLink(a, s.Samples)); if (link == null) { var p = Engine.SettingsPage(s.Email); return p == null ? null : p[0]; } s.Target = link; }
            Uri u; return Uri.TryCreate(s.Target, UriKind.Absolute, out u) && (u.Scheme == "https" || u.Scheme == "http") ? u.AbsoluteUri : null;
        }

        async Task OpenWeb(Subscription s)
        {
            if (s.Target == null)
            {
                string link = null; bool read = false; var a = account; s.Status = "Recherche…";
                await Work("Recherche impossible", async () => { link = await Task.Run(() => Engine.FindUnsubLink(a, s.Samples)); read = true; });
                s.Status = "";
                if (!read) return;
                var page = link == null ? Engine.SettingsPage(s.Email) : null;
                if (page != null)
                {
                    if (!await Ask("Ouvrir les réglages de " + s.Name + " ?", "Ses mails ne contiennent pas de lien de désabonnement. Le site " + new Uri(page[0]).Host + " va s'ouvrir.\n\nConnecte-toi, va dans " + page[1] + ", puis décoche les mails que tu ne veux plus.", "Ouvrir")) return;
                    await Browse(s, page[0]); return;
                }
                if (link == null)
                {
                    s.Status = "Aucun lien trouvé";
                    if (await Ask("Aucun lien trouvé", "Les derniers messages de " + s.Name + " ne contiennent pas de lien de désabonnement. Tu peux bloquer cet expéditeur à la place.", "Bloquer…")) await Block(s);
                    return;
                }
                s.Target = link;
            }
            var u = new Uri(s.Target);
            if (u.Scheme != "https" && u.Scheme != "http") return;
            if (!await Ask("Ouvrir la page de désabonnement ?", "Le site " + u.Host + " va s'ouvrir dans ton navigateur. Ne donne jamais de mot de passe pour te désabonner.", "Ouvrir")) return;
            await Browse(s, u.AbsoluteUri);
        }

        async Task Browse(Subscription s, string url)
        {
            if (account.IsDemo) await Tell("Boîte fictive", "Dans une vraie boîte, la page de " + s.Name + " s'ouvrirait ici.");
            else Process.Start(url);
            // Pas de question au retour : la liste passe dans Historique, d'ou l'on peut la remettre.
            if (!s.Done) MarkUnsubscribed(s, "Page ouverte");
            RefreshSubs(); Txt("SubInfo").Text = "Termine sur la page de " + s.Name + ". Pas fini ? « Remettre », dans Historique.";
        }

        /// <summary>Dernier recours : une regle envoie tout ce que l'expediteur ecrit a la corbeille.</summary>
        Task Block(Subscription s) { return Block(s.Email, s.Name); }

        async Task Block(string email, string name)
        {
            int useful = scan.Whole.Count(i => i.From.Email == email && (i.Auto.Category == Category.Essential || i.Auto.Category == Category.Purchase));
            if (!await Ask("Bloquer " + name + " ?", "Tous les messages de " + email + " seront classés en publicité, puis mis à la corbeille " + Each + "."
                + (useful > 0 ? "\n\nAttention : cette adresse t'a aussi envoyé " + Labels.N(useful, "message utile", "messages utiles") + ", comme des commandes ou des documents. Ils seront concernés." : "")
                + "\n\nL'expéditeur n'est pas prévenu. Pour le débloquer : Paramètres, onglet Règles.", "Bloquer", true, useful > 0)) return;
            store.SetRule(email, Category.Promo); Rejudge(store.D.Rules[0]); RefreshLists();
            ShowSummary(); await Blocked(new List<string> { email });
        }

        // ------------------------------------------------------------ Regles, historique, comptes

        void AddRule()
        {
            var t = Box("RuleText").Text.Trim().ToLowerInvariant(); var err = Store.RuleError(t);
            Txt("RuleErr").Text = err ?? ""; Show("RuleErr", err != null);
            if (err != null) return;
            store.SetRule(t, Get<Category>("RuleCat")); Box("RuleText").Text = ""; Rejudge(store.D.Rules[0]); RefreshLists();
        }

        void RefreshLists()
        {
            RefreshAuto();
            Lb("Rules").ItemsSource = store.D.Rules.Select(r => new RuleView { Rule = r }).ToList(); Show("RulesEmpty", store.D.Rules.Count == 0);
            Lb("Hist").ItemsSource = store.D.History.ToList(); Show("HistEmpty", store.D.History.Count == 0);
        }

        async Task Undo(Journal j)
        {
            var a = j.AccountId == "demo" ? account : store.D.Accounts.FirstOrDefault(x => x.Id == j.AccountId);
            if (a == null) { await Tell("Compte absent", "Reconnecte " + j.AccountEmail + " pour annuler ce rangement."); return; }
            int total = j.Moves.Where(m => m.CanUndo).Sum(m => m.Left ?? m.Count), n = 0; var st = store;
            if (!await Ask("Annuler ce rangement ?", Labels.N(total, "message retournera", "messages retourneront") + " dans leur dossier d'origine.", "Annuler le rangement")) return;
            bool ok = await Job(Mark.Back, "Annulation en cours", "Annulation interrompue", total, "Retour dans leur dossier d'origine", async p => { n = await Task.Run(() => Engine.Undo(a, j, st, p)); });
            RefreshLists(); if (j.Kind == "courrier" || j.Kind == "dossier") staleBoxes = true;
            // Les numeros des messages ont change : l'ancienne analyse n'est plus fiable.
            if (a == account) ClearScan();
            if (ok) await Tell("Rangement annulé", Labels.N(n, "message remis en place", "messages remis en place") + (n < total ? ", " + (total - n) + " introuvables (corbeille vidée ou messages déplacés)." : ".") + "\n\nRelance une analyse pour mettre la liste à jour.");
        }

        void ClearScan() { HideLesson(); scan = null; touched = false; Title(); ShowInspector(null); RefreshMails(); Show("ScanDone", false); Show("ScanStart", true); }

        async void SelectAccount(Account a)
        {
            if (a == account) return;
            if (sending) { loading = true; Cb("CbAccount").SelectedItem = account; loading = false; await Tell("Envoi en cours", "Attends que ton message soit parti pour changer de compte."); return; }
            if (Writing)
            {
                loading = true; Cb("CbAccount").SelectedItem = account; loading = false;
                if (!await Ask("Changer de compte ?", "Le message que tu écris sera perdu. Pour le garder, enregistre-le d'abord comme brouillon.", "Changer quand même")) return;
                CloseLetter(); loading = true; Cb("CbAccount").SelectedItem = a; loading = false;
            }
            if (Pending)
            {
                // Rien ne change tant que la reponse n'est pas donnee.
                loading = true; Cb("CbAccount").SelectedItem = account; loading = false;
                if (!await Ask("Changer de compte ?", "Tes choix ne sont pas encore rangés et seront perdus. Pour les appliquer, clique d'abord sur « Ranger » dans la page Tri.", "Changer quand même")) return;
                touched = false; loading = true; Cb("CbAccount").SelectedItem = a; loading = false;
            }
            CloseDesk(); account = a;
            if (a != null && !a.IsDemo && store != realStore) { store = realStore; RefreshAccounts(a); RefreshLists(); }
            ClearScan(); UpdateChip(); if (F<Grid>("Post").Visibility == Visibility.Visible) await OpenPost();
        }

        void RefreshAccounts(Account select)
        {
            loading = true;
            var l = realStore.D.Accounts.ToList(); if (demo != null) { var d = select != null && select.IsDemo ? select : account != null && account.IsDemo ? account : null; if (d != null) l.Add(d); }
            Cb("CbAccount").ItemsSource = l; Cb("Accs").ItemsSource = l; var a = select ?? l.FirstOrDefault(); Cb("CbAccount").SelectedItem = a; Cb("Accs").SelectedItem = a;
            loading = false;
            Show("CbAccount", l.Count > 0); Show("NoAccount", l.Count == 0); Show("AccBox", l.Count > 0); Show("BtnDemo", realStore.D.Accounts.Count == 0);
            if (a != account) { CloseDesk(); account = a; ClearScan(); }
            UpdateChip();
        }

        void UpdateChip()
        {
            Btn("BtnScan").Content = account == null ? "Connecter un compte" : "Lancer l'analyse"; Show("PeriodRow", account != null); Txt("HeadMail").Text = account != null && Cb("CbAccount").Items.Count > 1 ? account.Email : "";
            Show("HomeAcc", account != null); Show("HomeSpaces", account != null); Show("HomeGo", account == null); Show("NavPost", account != null); Btn("HomeAlt").Content = account == null ? "Essayer avec une boîte fictive" : "Ajouter un compte";
            F<Ellipse>("Dot").Fill = Br(account == null ? "#A3A3A8" : "#7EDB9C");
            Txt("Chip").Text = account == null ? "Aucun compte" : account.IsDemo ? "Démonstration" : account.LastScan == DateTime.MinValue ? "Jamais analysé" : "Analysé le " + account.LastScan.ToLocalTime().ToString("d MMMM à HH:mm");
        }

        void FillProvider()
        {
            var mail = Box("AcMail").Text.Trim(); if (!Regex.IsMatch(mail, @"@[^@\s]+\.\w{2,}$")) return;
            var p = Provider.For(mail);
            Txt("AcProv").Text = p.Name == "Autre" ? "Autre fournisseur" : p.Name; Txt("AcHelp").Text = p.Help;
            Btn("AcLink").Content = p.OAuth ? "Créer l'ID d'application" : p.Name == "Proton Mail" ? "Télécharger Proton Bridge" : "Créer le mot de passe d'application"; Btn("AcLink").Tag = p.Url; Show("AcLink", p.Url != null && !ByOutlook(p));
            Txt("AcPwdLabel").Text = p.Name == "Proton Mail" ? "Mot de passe affiché par Bridge" : p.Url != null ? "Mot de passe d'application" : "Mot de passe";
            Show("AcPwdRow", !p.OAuth); Show("AcIdRow", p.OAuth && !ByOutlook(p));
            Box("AcIh").Text = p.Imap; Box("AcIp").Text = p.ImapPort.ToString(); Set("AcIs", p.ImapSec); Box("AcSh").Text = p.Smtp; Box("AcSp").Text = p.SmtpPort.ToString(); Set("AcSs", p.SmtpSec);
            if (p.Name == "Autre") { Ck("AcMore").IsChecked = true; Show("AcAdv", true); }
        }

        /// <summary>L'identifiant Microsoft ne sert plus que sans Outlook classique, ou si tu ouvres les reglages avances.</summary>
        bool ByOutlook(Provider p) { return p.OAuth && OutlookClient.Installed && Ck("AcMore").IsChecked != true; }

        async Task ConnectOutlook(string only)
        {
            List<string> found = null; Show("AcErr", false); Btn("AcOutlook").Content = "Recherche dans Outlook…";
            await Work("Outlook indisponible", async () => { found = await Task.Run(() => OutlookClient.Accounts()); });
            Btn("AcOutlook").Content = "Utiliser Outlook de ce PC";
            if (found == null) return;
            if (only != null) found = found.Where(m => string.Equals(m, only, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 0)
            {
                await Tell(only == null ? "Aucun compte dans Outlook" : "Adresse absente d'Outlook", "Ouvre « Outlook (classic) » depuis le menu Démarrer, ajoute ton adresse et attends que tes mails s'affichent. Reviens ensuite ici.\n\nLe nouveau « Outlook » tout court ne permet pas ce lien.");
                return;
            }
            var fresh = found.Where(m => !realStore.D.Accounts.Any(x => x.Outlook && string.Equals(x.Email, m, StringComparison.OrdinalIgnoreCase))).ToList();
            if (fresh.Count == 0) { await Tell("Déjà connecté", string.Join("\n", found) + "\n\nTu peux lancer une analyse."); return; }
            if (!await Ask(fresh.Count > 1 ? "Connecter ces comptes ?" : "Connecter ce compte ?", string.Join("\n", fresh) + "\n\nClear Mail lira et rangera " + (fresh.Count > 1 ? "ces boîtes" : "cette boîte") + " à travers Outlook. Rien ne bouge avant ton accord.", "Connecter")) return;
            Account first = null;
            await Work("Connexion impossible", async () =>
            {
                foreach (var m in fresh)
                {
                    var old = realStore.D.Accounts.FirstOrDefault(x => string.Equals(x.Email, m, StringComparison.OrdinalIgnoreCase));
                    var a = new Account { Id = Guid.NewGuid().ToString("N"), Email = m, User = m, Outlook = true };
                    await Task.Run(() => { using (var c = Engine.Connect(a)) c.ListFolders(); });
                    if (old != null) { realStore.D.Accounts.Remove(old); HeaderCache.Forget(CacheRoot, old); }
                    realStore.D.Accounts.Add(a); realStore.Save(); first = first ?? a;
                }
            });
            if (first == null) return;
            store = realStore; Box("AcMail").Text = ""; RefreshAccounts(first); RefreshLists(); Go("NavScan");
        }

        async Task ConnectAccount()
        {
            Action<string> err = m => { Txt("AcErr").Text = m ?? ""; Show("AcErr", m != null); };
            err(null);
            var mail = Box("AcMail").Text.Trim(); var p = Provider.For(mail); int ip, sp; var pwd = F<PasswordBox>("AcPwd").Password;
            if (!Regex.IsMatch(mail, @"^[^@\s<>]+@[^@\s<>]+\.[^@\s<>.]+$")) { err("Entre une adresse email complète."); return; }
            if (ByOutlook(p)) { await ConnectOutlook(mail); return; }
            if (!p.OAuth && pwd.Length == 0) { err("Entre le mot de passe."); return; }
            Guid id; if (p.OAuth && !Guid.TryParse(Box("AcId").Text.Trim(), out id)) { err("L'ID d'application ressemble à 1a2b3c4d-0000-0000-0000-000000000000."); return; }
            if (!int.TryParse(Box("AcIp").Text, out ip) || !int.TryParse(Box("AcSp").Text, out sp) || ip < 1 || ip > 65535 || sp < 1 || sp > 65535 || Box("AcIh").Text.Trim().Length == 0) { err("Vérifie les réglages des serveurs."); return; }
            // Google et Apple affichent le mot de passe d'application avec des espaces ou des tirets.
            if (p.Name == "Gmail") pwd = pwd.Replace(" ", "");
            var old = realStore.D.Accounts.FirstOrDefault(x => string.Equals(x.Email, mail, StringComparison.OrdinalIgnoreCase));
            var a = new Account
            {
                Id = old != null ? old.Id : Guid.NewGuid().ToString("N"), Email = mail, User = Box("AcUser").Text.Trim().Length > 0 ? Box("AcUser").Text.Trim() : mail,
                ImapHost = Box("AcIh").Text.Trim(), ImapPort = ip, ImapSecurity = Get<Security>("AcIs"), SmtpHost = Box("AcSh").Text.Trim(), SmtpPort = sp, SmtpSecurity = Get<Security>("AcSs"), OAuth = p.OAuth, ClientId = Box("AcId").Text.Trim()
            };
            if (!p.OAuth) a.SetSecret(pwd);
            Btn("BtnConnect").Content = p.OAuth ? "En attente du navigateur…" : "Connexion…"; string error = null;
            await Work("Connexion impossible", async () =>
            {
                try
                {
                    if (a.OAuth) await MicrosoftLogin.SignIn(a, CancellationToken.None);
                    await Task.Run(() => { using (Engine.Connect(a)) { } });
                }
                catch (MailException e) { Log.Error("Connexion à un compte (" + (a.Outlook ? "Outlook" : a.ImapHost) + ")", e); error = e.Message; return; }
                if (old != null) realStore.D.Accounts.Remove(old);
                realStore.D.Accounts.Add(a); realStore.Save();
            });
            Btn("BtnConnect").Content = "Connecter"; F<PasswordBox>("AcPwd").Clear();
            if (error != null) { err(error); return; }
            if (!realStore.D.Accounts.Contains(a)) return;
            store = realStore; Box("AcMail").Text = ""; RefreshAccounts(a); RefreshLists(); Go("NavScan");
        }

        async Task RemoveAccount(Account a)
        {
            if (!a.IsDemo && !await Ask("Déconnecter ce compte ?", a.Email + " sera oublié par Clear Mail, avec son mot de passe et ce qu'il avait mémorisé. Tes mails ne bougent pas.", "Déconnecter")) return;
            if (!a.IsDemo) { realStore.D.Accounts.Remove(a); realStore.Save(); HeaderCache.Forget(CacheRoot, a); } else { store = realStore; }
            CloseDesk(); account = null; RefreshAccounts(null); ClearScan(); RefreshLists();
            if (realStore.D.Accounts.Count == 0 && realStore.D.Auto.Enabled) { Ck("AuOn").IsChecked = false; await SwitchAuto(); }
        }
    }
}
