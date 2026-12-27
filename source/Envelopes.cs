// Clear Mail - enveloppes dorees qui circulent derriere l'accueil.
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace TriMail
{
    /// <summary>
    /// Trois images dessinees une fois, deplacees par la carte graphique. Tout s'arrete des que la fenetre n'est
    /// plus au premier plan, et tout est libere quand on quitte l'accueil.
    /// </summary>
    public class Envelopes
    {
        const int Count = 32, FrameRate = 24;
        readonly Canvas canvas; readonly Window win;
        readonly System.Windows.Threading.DispatcherTimer resize = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        ClockGroup clock;

        public Envelopes(Canvas c, Window w)
        {
            canvas = c; win = w;
            resize.Tick += (o, e) => { resize.Stop(); Build(); };
            c.SizeChanged += (o, e) => { if (canvas.Children.Count == 0) Build(); else { resize.Stop(); resize.Start(); } };
            c.IsVisibleChanged += (o, e) => { if (c.IsVisible) Build(); else { resize.Stop(); Clear(); } };
            w.Activated += (o, e) => Play(); w.Deactivated += (o, e) => Play();
        }

        void Play() { if (clock == null) return; if (win.IsActive) clock.Controller.Resume(); else clock.Controller.Pause(); }

        void Clear() { if (clock != null) clock.Controller.Remove(); clock = null; canvas.Children.Clear(); }

        void Build()
        {
            Clear(); double w = canvas.ActualWidth, h = canvas.ActualHeight; if (!canvas.IsVisible || w < 1 || h < 1) return;
            var pics = new[] { 48, 88, 144 }.Select(Draw).ToArray(); var r = new Random(11);
            var rows = Enumerable.Range(0, Count).OrderBy(i => r.Next()).ToArray(); var all = new ParallelTimeline(); Timeline.SetDesiredFrameRate(all, FrameRate);
            // Sans carte graphique, ou animations coupees dans Windows : les enveloppes restent immobiles.
            bool move = SystemParameters.ClientAreaAnimation && RenderCapability.Tier >> 16 > 0; var moves = new TranslateTransform[Count]; var turns = new RotateTransform[Count];
            for (int i = 0; i < Count; i++)
            {
                double z = (i + r.NextDouble()) / Count, size = 24 + 72 * z * z, phase = r.NextDouble(), seconds = 110 - 65 * z, turn = -16 + 32 * r.NextDouble(), y = (rows[i] + 0.2 + 0.6 * r.NextDouble()) / Count * (h - 80) - size / 6;
                var img = new Image { Source = pics[size < 34 ? 0 : size < 60 ? 1 : 2], Width = size, Opacity = 0.16 + 0.5 * z, RenderTransformOrigin = new Point(0.5, 0.5) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.LowQuality); Canvas.SetTop(img, y);
                double from = -size * 1.3, to = w + size * 0.3; moves[i] = new TranslateTransform(from + (to - from) * phase, 0); turns[i] = new RotateTransform(turn);
                var g = new TransformGroup(); g.Children.Add(turns[i]); g.Children.Add(moves[i]); img.RenderTransform = g; canvas.Children.Add(img);
                if (!move) continue;
                all.Children.Add(new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(-seconds * phase) });
                double sway = 5 + 4 * r.NextDouble(); var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
                all.Children.Add(new DoubleAnimation(-8 - 10 * z, 8 + 10 * z, TimeSpan.FromSeconds(sway)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(-2 * sway * r.NextDouble()), EasingFunction = ease });
                all.Children.Add(new DoubleAnimation(turn - 5, turn + 5, TimeSpan.FromSeconds(sway * 1.3)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(-2 * sway * r.NextDouble()), EasingFunction = ease });
            }
            if (!move) return;
            clock = all.CreateClock(true) as ClockGroup;
            for (int i = 0; i < Count; i++)
            {
                moves[i].ApplyAnimationClock(TranslateTransform.XProperty, (AnimationClock)clock.Children[3 * i]);
                moves[i].ApplyAnimationClock(TranslateTransform.YProperty, (AnimationClock)clock.Children[3 * i + 1]);
                turns[i].ApplyAnimationClock(RotateTransform.AngleProperty, (AnimationClock)clock.Children[3 * i + 2]);
            }
            Play();
        }

        public static BitmapSource Draw(int w)
        {
            double h = w * 0.68, m = w * 0.03; var v = new DrawingVisual(); var k = new Func<string, Color>(s => (Color)ColorConverter.ConvertFromString(s));
            using (var d = v.RenderOpen())
            {
                var line = new Pen(new SolidColorBrush(k("#7A5712")), w * 0.022) { LineJoin = PenLineJoin.Round };
                var body = new Rect(m, m, w - 2 * m, h - 2 * m); d.DrawRoundedRectangle(new LinearGradientBrush(k("#E9BC48"), k("#A97A1C"), 90), line, body, w * 0.05, w * 0.05);
                d.DrawLine(line, new Point(m * 2, h - m * 2), new Point(w * 0.4, h * 0.5)); d.DrawLine(line, new Point(w - m * 2, h - m * 2), new Point(w * 0.6, h * 0.5));
                d.DrawGeometry(new LinearGradientBrush(k("#FFE08A"), k("#D9A636"), 90), line, Geometry.Parse(string.Format(System.Globalization.CultureInfo.InvariantCulture, "M{0},{0} L{1},{2} L{3},{0} Z", m * 1.6, w / 2.0, h * 0.62, w - m * 1.6)));
            }
            var b = new RenderTargetBitmap(w, (int)Math.Ceiling(h), 96, 96, PixelFormats.Pbgra32); b.Render(v); b.Freeze(); return b;
        }
    }
}
