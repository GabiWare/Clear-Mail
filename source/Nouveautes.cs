// Clear Mail - fenetre Nouveautes et mise a jour.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TriMail
{
    public partial class App
    {
        Window news; Release update; bool checking;
        static Version Current { get { return Assembly.GetExecutingAssembly().GetName().Version; } }
        static string Number(Version v) { return v.Major + "." + v.Minor + (v.Build > 0 ? "." + v.Build : ""); }

        /// <summary>Une seule fois par version. Rien au tout premier lancement : tout est nouveau.</summary>
        void Greet()
        {
            var p = realStore.D; var v = Number(Current); if (p.SeenVersion == v) return; bool known = p.SeenVersion != null || p.Accounts.Count > 0; p.SeenVersion = v; if (!known) return; realStore.Save(); OpenNews();
        }

        void OpenNews()
        {
            if (news != null) { news.Activate(); return; }
            string text; using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Nouveautes.txt"), Encoding.UTF8)) text = r.ReadToEnd();
            var body = new StackPanel { Margin = new Thickness(28, 24, 28, 8) };
            foreach (var line in text.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0))
            {
                if (line.StartsWith("# "))
                {
                    var h = line.Substring(2).Split('|'); body.Children.Add(new TextBlock { Text = "Nouveautés de Clear Mail " + h[0], FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, body.Children.Count > 0 ? 26 : 0, 0, 2) });
                    body.Children.Add(new TextBlock { Text = h[1], Foreground = Ink("#FFD768"), Margin = new Thickness(0, 0, 0, 16) }); continue;
                }
                var p = line.Split('|'); var g = new DockPanel();
                g.Children.Add(new TextBlock { Text = ((char)Convert.ToInt32(p[0], 16)).ToString(), FontFamily = (FontFamily)Win.FindResource("Icons"), FontSize = 20, Width = 42, Foreground = Ink("#FFD768"), Margin = new Thickness(0, 2, 0, 0) });
                var t = new StackPanel(); t.Children.Add(new TextBlock { Text = p[1], FontWeight = FontWeights.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap }); t.Children.Add(new TextBlock { Text = p[2], Foreground = Ink("#D5D5D9"), TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(0, 3, 0, 0) }); g.Children.Add(t);
                body.Children.Add(new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush = (Brush)Win.FindResource("Edge"), Background = (Brush)Win.FindResource("Card"), Padding = new Thickness(16, 13, 16, 14), Margin = new Thickness(0, 0, 0, 10), Child = g });
            }
            var ok = new Button { Content = "C'est parti", Style = (Style)Win.FindResource("Primary"), Height = 42, Width = 200, Margin = new Thickness(0, 14, 0, 18), IsCancel = true }; DockPanel.SetDock(ok, Dock.Bottom);
            var all = new DockPanel { LayoutTransform = F<Grid>("Root").LayoutTransform }; all.Children.Add(ok); all.Children.Add(new ScrollViewer { Content = body, Style = (Style)Win.FindResource("Over"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            double z = all.LayoutTransform.Value.M11; var wa = SystemParameters.WorkArea;
            news = new Window
            {
                Title = "Nouveautés", Owner = Win, Icon = Win.Icon, Background = Win.Background, Foreground = Win.Foreground, FontFamily = Win.FontFamily, FontSize = Win.FontSize, UseLayoutRounding = true, SnapsToDevicePixels = true, Resources = Win.Resources, Content = all,
                Width = Math.Min(620 * z, wa.Width), Height = Math.Min(720 * z, wa.Height), MinWidth = 460, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
            };
            Sharp(news); ok.Click += (o, e) => news.Close(); news.SourceInitialized += (o, e) => TitleBar((Window)o); news.Closed += (o, e) => { news = null; Win.Activate(); }; news.PreviewKeyDown += (o, e) => { if (e.Key == Key.Escape) ((Window)o).Close(); }; news.Show();
        }

        /// <summary>Lettres lissees a toutes les tailles, au lieu d'etre calees sur les pixels.</summary>
        static void Sharp(Window w) { TextOptions.SetTextFormattingMode(w, TextFormattingMode.Ideal); }

        /// <summary>Au lancement, en silence si GitHub ne repond pas. A la demande, une reponse dans tous les cas.</summary>
        async Task CheckUpdate(bool asked)
        {
            if (checking || !asked && !realStore.D.Prefs.Updates) return; checking = true; string error = null; Btn("SeUpdate").Content = "Recherche…";
            try { update = await Task.Run(() => Updater.Check(Current)); Log.Note("Mises à jour : " + (update == null ? "rien de nouveau" : "version " + Number(update.Version) + " disponible")); } catch (MailException e) { Log.Error("Recherche de mise à jour", e); error = e.Message; }
            checking = false; Btn("SeUpdate").Content = update == null ? "Mises à jour" : "Installer la " + Number(update.Version); Show("UpBox", update != null);
            if (update == null) { if (asked) await Tell(error == null ? "Clear Mail est à jour" : "Vérification impossible", error ?? "Tu as déjà la dernière version, la " + Number(Current) + "."); return; }
            Txt("UpText").Text = "Clear Mail " + Number(update.Version) + " est disponible"; if (asked) await InstallUpdate();
        }

        async Task InstallUpdate()
        {
            if (update == null || busy) return;
            if (Pending || Writing) { await Tell("Termine d'abord ce que tu fais", Writing ? "Envoie ton message ou garde-le en brouillon, puis relance la mise à jour." : "Tes choix ne sont pas encore rangés. Clique sur « Ranger » dans la page Tri, puis relance la mise à jour."); return; }
            var r = update; if (!await Ask("Installer Clear Mail " + Number(r.Version) + " ?", "Clear Mail la télécharge depuis GitHub, vérifie le fichier, puis redémarre.\n\nTes comptes, tes règles et ton historique ne changent pas.", "Mettre à jour")) return;
            Btn("UpGo").Content = Btn("SeUpdate").Content = "Téléchargement…"; Btn("UpGo").IsEnabled = false; bool ok = await Work("Mise à jour impossible", async () => { var exe = Exe; await Task.Run(() => Updater.Install(r, exe)); });
            Btn("UpGo").IsEnabled = true; Btn("UpGo").Content = "Mettre à jour"; Btn("SeUpdate").Content = "Installer la " + Number(r.Version); if (!ok) return;
            Process.Start(new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Path.GetFileName(Exe)), "--maj") { UseShellExecute = false }); Win.Close();
        }
    }
}