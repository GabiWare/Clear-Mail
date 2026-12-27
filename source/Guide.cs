// Clear Mail - mode d'emploi, dans une fenetre du logiciel.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace TriMail
{
    public partial class App
    {
        Window guide;

        static Brush Ink(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        /// <summary>Une ligne : "- " en puce, "## " en sous-titre, "**" en gras.</summary>
        static UIElement GuideLine(string line)
        {
            bool sub = line.StartsWith("## "), dot = line.StartsWith("- ");
            var t = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 22, FontSize = sub ? 16 : 14.5, Foreground = Ink(sub ? "#FFD768" : "#D5D5D9"), Margin = new Thickness(0, sub ? 16 : 0, 0, sub ? 6 : 10) };
            if (sub) { t.FontWeight = FontWeights.SemiBold; t.Text = line.Substring(3); return t; }
            var part = (dot ? line.Substring(2) : line).Split(new[] { "**" }, StringSplitOptions.None);
            for (int i = 0; i < part.Length; i++) t.Inlines.Add(i % 2 == 0 ? new Run(part[i]) : new Run(part[i]) { FontWeight = FontWeights.SemiBold, Foreground = Ink("#F0F0F2") });
            if (!dot) return t;
            var d = new DockPanel(); d.Children.Add(new TextBlock { Text = "•", Width = 18, FontSize = 14.5, LineHeight = 22, Foreground = Ink("#F2C230") }); d.Children.Add(t); return d;
        }

        void OpenGuide()
        {
            if (guide != null) { if (guide.WindowState == WindowState.Minimized) guide.WindowState = WindowState.Normal; guide.Activate(); return; }
            string text; using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Guide.txt"), Encoding.UTF8)) text = r.ReadToEnd();
            var menu = new StackPanel { Margin = new Thickness(14) }; var body = new StackPanel { Margin = new Thickness(30, 24, 30, 24), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Style = (Style)Win.FindResource("Over") };
            foreach (var chapter in text.Replace("\r", "").Split(new[] { "\n# " }, StringSplitOptions.None))
            {
                var lines = chapter.TrimStart('#', ' ').Split('\n').Where(l => l.Trim().Length > 0).ToList(); var title = lines[0].Substring(5);
                var tab = new RadioButton { Style = (Style)Win.FindResource("Nav"), GroupName = "guide", Content = title, Tag = ((char)Convert.ToInt32(lines[0].Substring(0, 4), 16)).ToString() };
                tab.Checked += (o, e) =>
                {
                    body.Children.Clear(); body.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ink("#F0F0F2"), Margin = new Thickness(0, 0, 0, 16) });
                    foreach (var l in lines.Skip(1)) body.Children.Add(GuideLine(l)); scroll.ScrollToTop();
                };
                menu.Children.Add(tab);
            }
            Func<UIElement, Border> card = x => new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = (Brush)Win.FindResource("Edge"), Background = (Brush)Win.FindResource("Panel"), Child = x };
            var grid = new Grid { Margin = new Thickness(16) }; foreach (var w in new[] { new GridLength(250), new GridLength(16), new GridLength(1, GridUnitType.Star) }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            Border left = card(new ScrollViewer { Content = menu, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false }), right = card(scroll); Grid.SetColumn(right, 2); grid.Children.Add(left); grid.Children.Add(right);
            var z = F<Grid>("Root").LayoutTransform; grid.LayoutTransform = z; var wa = SystemParameters.WorkArea;
            guide = new Window
            {
                Title = "Mode d'emploi", Owner = Win, Icon = Win.Icon, Background = Win.Background, Foreground = Win.Foreground, FontFamily = Win.FontFamily, FontSize = Win.FontSize, UseLayoutRounding = true, SnapsToDevicePixels = true,
                Resources = Win.Resources, Content = grid, Width = Math.Min(960 * z.Value.M11, wa.Width), Height = Math.Min(660 * z.Value.M11, wa.Height), MinWidth = 720, MinHeight = 480, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
            };
            TextOptions.SetTextFormattingMode(guide, TextOptions.GetTextFormattingMode(Win));
            guide.SourceInitialized += (o, e) => TitleBar((Window)o); guide.Closed += (o, e) => { guide = null; Win.Activate(); }; guide.PreviewKeyDown += (o, e) => { if (e.Key == Key.Escape) ((Window)o).Close(); };
            ((RadioButton)menu.Children[0]).IsChecked = true; guide.Show();
        }
    }
}