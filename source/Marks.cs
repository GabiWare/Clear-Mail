// Clear Mail - symbole qui avance le long des barres de progression.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TriMail
{
    public enum Mark { Loupe, Broom, Bin, Folder, Back, Bell, Plane }

    /// <summary>Un symbole par action, dessine une fois sur une grille de 100. Le lisere sombre le detache de la barre.</summary>
    public static class Marks
    {
        static readonly Dictionary<Mark, ImageSource> done = new Dictionary<Mark, ImageSource>();
        static Color K(string s) { return (Color)ColorConverter.ConvertFromString(s); }
        static readonly Color Dark = K("#222224");
        static Brush Gold { get { return new LinearGradientBrush(K("#FFE595"), K("#DDA22A"), 90); } }
        static Brush Deep { get { return new LinearGradientBrush(K("#D9A636"), K("#A97A1C"), 90); } }
        static Pen Stroke(Brush b, double w) { return new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; }

        static void Line(DrawingContext d, double x1, double y1, double x2, double y2, double w, Brush b)
        {
            d.DrawLine(Stroke(new SolidColorBrush(Dark), w + 7), new Point(x1, y1), new Point(x2, y2)); d.DrawLine(Stroke(b, w), new Point(x1, y1), new Point(x2, y2));
        }
        static void Shape(DrawingContext d, string path, Brush b)
        {
            var g = Geometry.Parse(path); d.DrawGeometry(null, Stroke(new SolidColorBrush(Dark), 8), g); d.DrawGeometry(b, null, g);
        }
        static void Cut(DrawingContext d, double x1, double y1, double x2, double y2) { d.DrawLine(Stroke(new SolidColorBrush(K("#7A5712")), 3.2), new Point(x1, y1), new Point(x2, y2)); }

        /// <summary>Balancement propre a chaque symbole : angle de part et d'autre, hauteur, duree, point d'appui.</summary>
        public static void Motion(Mark m, out double angle, out double lift, out double seconds, out Point pivot)
        {
            angle = m == Mark.Broom ? 13 : m == Mark.Bell ? 11 : m == Mark.Loupe ? 9 : m == Mark.Back ? 12 : 4; lift = m == Mark.Loupe || m == Mark.Plane ? 3 : m == Mark.Broom ? 0 : 1.5;
            seconds = m == Mark.Broom ? 0.42 : m == Mark.Bell ? 0.35 : 0.75; pivot = m == Mark.Broom ? new Point(0.68, 0.18) : m == Mark.Bell ? new Point(0.5, 0.15) : new Point(0.5, 0.5);
        }

        public static ImageSource Draw(Mark m)
        {
            ImageSource got; if (done.TryGetValue(m, out got)) return got;
            const int size = 144; var v = new DrawingVisual();
            using (var d = v.RenderOpen())
            {
                d.PushTransform(new ScaleTransform(size / 100.0, size / 100.0));
                switch (m)
                {
                    case Mark.Loupe:
                        Line(d, 64, 64, 86, 86, 13, Deep);
                        d.DrawEllipse(new SolidColorBrush(Dark), null, new Point(42, 42), 36, 36); d.DrawEllipse(new SolidColorBrush(Color.FromArgb(70, 255, 229, 149)), Stroke(Gold, 8.5), new Point(42, 42), 28, 28);
                        d.DrawGeometry(null, Stroke(new SolidColorBrush(K("#FFF6D8")), 4), Geometry.Parse("M26,41 A16,16 0 0 1 41,26")); break;
                    case Mark.Broom:
                        d.PushTransform(new RotateTransform(28, 50, 50)); Line(d, 50, 4, 50, 46, 8, Deep);
                        Shape(d, "M36,54 L64,54 C66,68 72,80 80,90 Q50,100 20,90 C28,80 34,68 36,54 Z", Gold); Cut(d, 43, 66, 37, 88); Cut(d, 50, 66, 50, 90); Cut(d, 57, 66, 63, 88);
                        Shape(d, "M36,43 L64,43 L65,55 L35,55 Z", Deep); break;
                    case Mark.Bin:
                        Shape(d, "M27,35 L73,35 L69,88 Q68,93 63,93 L37,93 Q32,93 31,88 Z", Gold); Cut(d, 41, 47, 43, 81); Cut(d, 50, 47, 50, 81); Cut(d, 59, 47, 57, 81);
                        Shape(d, "M39,18 L39,11 L61,11 L61,18 L80,18 L80,29 L20,29 L20,18 Z", Deep); break;
                    case Mark.Folder:
                        Shape(d, "M12,24 Q12,20 16,20 L38,20 L47,30 L84,30 Q88,30 88,34 L88,76 L12,76 Z", Deep);
                        Shape(d, "M12,42 L88,42 L88,78 Q88,84 82,84 L18,84 Q12,84 12,78 Z", Gold); break;
                    case Mark.Back:
                        var arc = Geometry.Parse("M27,40 A28,28 0 1 1 34,73"); d.DrawGeometry(null, Stroke(new SolidColorBrush(Dark), 17), arc); d.DrawGeometry(null, Stroke(Gold, 10), arc);
                        Shape(d, "M20,61 L10,33 L42,46 Z", Gold); break;
                    case Mark.Bell:
                        Shape(d, "M20,70 C30,61 29,52 29,42 C29,25 38,16 50,16 C62,16 71,25 71,42 C71,52 70,61 80,70 Z", Gold); Shape(d, "M40,77 L60,77 A10,10 0 0 1 40,77 Z", Deep);
                        Line(d, 18, 18, 82, 84, 6.5, new SolidColorBrush(K("#FFF0C2"))); break;
                    case Mark.Plane:
                        Shape(d, "M8,46 L92,12 L66,86 L47,59 Z", Gold); Shape(d, "M92,12 L47,59 L45,86 L57,72 Z", Deep); break;
                }
            }
            var b = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32); b.Render(v); b.Freeze(); done[m] = b; return b;
        }
    }
}