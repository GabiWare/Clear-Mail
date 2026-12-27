// Clear Mail - espace Courrier : l'interface pour lire, ecrire et gerer ses messages.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TriMail
{
    /// <summary>
    /// Affiche le HTML d'un mail sans navigateur : aucun script, aucun cadre, et rien n'est telecharge sans ton accord.
    /// Ecrit aussi en HTML ce que tu composes.
    /// </summary>
    public class HtmlView
    {
        class Fmt { public bool B, I, U; public double Size; public string Link; public Fmt Copy() { return (Fmt)MemberwiseClone(); } }
        class Open { public string Tag; public Fmt Before; public bool Hides; }

        static readonly Regex Token = new Regex(@"<!--.*?-->|<(/?)([a-zA-Z][a-zA-Z0-9]*)\b((?:""[^""]*""|'[^']*'|[^""'>])*)>|<[^>]*>|[^<]+|<", RegexOptions.Singleline | RegexOptions.Compiled);
        static readonly HashSet<string> Void = new HashSet<string> { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr" };
        static readonly HashSet<string> Skip = new HashSet<string> { "script", "style", "title", "head", "noscript", "textarea", "select", "svg", "iframe", "object", "template" };
        static readonly HashSet<string> Blocky = new HashSet<string> { "p", "div", "tr", "table", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "blockquote", "section", "article", "header", "footer", "center", "pre", "address", "dl", "dt", "dd", "form", "main", "aside", "figure", "figcaption" };
        const double Normal = 14;

        public int Blocked;         // images distantes laissees de cote
        readonly List<Block> blocks = new List<Block>(); Paragraph now; bool space, gap; int quotes, chars;
        readonly bool remote; readonly List<Attachment> files; readonly Action<string, string> go;

        HtmlView(List<Attachment> files, bool remote, Action<string, string> go) { this.files = files ?? new List<Attachment>(); this.remote = remote; this.go = go; }

        public static List<Block> Build(string html, List<Attachment> files, bool remote, Action<string, string> go, out int blocked)
        {
            var v = new HtmlView(files, remote, go);
            try { v.Walk(html); }
            catch (RegexMatchTimeoutException) { v.blocks.Clear(); v.blocks.Add(new Paragraph(new Run("Ce message est trop complexe pour être affiché ici. Ouvre-le avec « Voir l'original »."))); }
            v.Flush(); blocked = v.Blocked; return v.blocks;
        }

        static string Attr(string a, string name) { var m = Regex.Match(a, @"(?:^|[\s""'])" + name + @"\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+))", RegexOptions.IgnoreCase); return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value).Trim() : ""; }

        void Walk(string html)
        {
            var stack = new List<Open>(); var f = new Fmt { Size = Normal }; int hidden = 0, pre = 0; var lists = new Stack<int>(); int skipTo = 0;
            foreach (Match m in Token.Matches(html))
            {
                if (m.Index < skipTo) continue;
                if (chars > 400000) { Flush(); Add(new Run("… Message très long : la suite est dans « Voir l'original ».")); return; }
                if (m.Groups[2].Length == 0) { if (hidden == 0 && m.Value[0] != '<') Text(m.Value, f, pre > 0); continue; }
                var tag = m.Groups[2].Value.ToLowerInvariant(); var attr = m.Groups[3].Value;
                if (m.Groups[1].Length > 0)
                {
                    int at = stack.FindLastIndex(o => o.Tag == tag); if (at < 0) continue;
                    if (Blocky.Contains(tag)) Flush();
                    for (int i = stack.Count - 1; i >= at; i--)
                    {
                        var o = stack[i]; f = o.Before; if (o.Hides) hidden--; if (o.Tag == "pre") pre--; if (o.Tag == "blockquote") quotes--; if ((o.Tag == "ul" || o.Tag == "ol") && lists.Count > 0) lists.Pop();
                    }
                    stack.RemoveRange(at, stack.Count - at); if (tag == "td" || tag == "th") { if (now != null && hidden == 0) { Add(new Run("   ")); space = true; } }
                    if (tag == "p" || tag.Length == 2 && tag[0] == 'h' && tag != "hr" || tag == "ul" || tag == "ol" || tag == "table") gap = true;
                    continue;
                }
                if (Skip.Contains(tag)) { int end = html.IndexOf("</" + tag, m.Index + m.Length, StringComparison.OrdinalIgnoreCase); if (end > 0) skipTo = end; else if (tag != "head") return; continue; }
                if (tag == "br") { if (hidden == 0) { if (now == null) { now = Para(); now.Inlines.Add(new Run("")); Flush(true); } else { now.Inlines.Add(new LineBreak()); space = true; } } continue; }
                if (tag == "hr") { if (hidden == 0) { Flush(); blocks.Add(new Paragraph { BorderBrush = Brushes.DimGray, BorderThickness = new Thickness(0, 1, 0, 0), FontSize = 2, Margin = new Thickness(0, 8, 0, 8) }); } continue; }
                if (tag == "img") { if (hidden == 0) Picture(attr, f); continue; }
                if (Void.Contains(tag)) continue;
                if (Blocky.Contains(tag)) { Flush(); if (tag == "p" && blocks.Count > 0) gap = true; }
                if (stack.Count > 400) continue;
                var style = Attr(attr, "style"); var open = new Open { Tag = tag, Before = f, Hides = Regex.IsMatch(style, @"display\s*:\s*none|visibility\s*:\s*hidden|max-height\s*:\s*0(px)?\s*(;|$|!)|font-size\s*:\s*[01](px)?\s*(;|$|!)|opacity\s*:\s*0\s*(;|$)", RegexOptions.IgnoreCase) };
                stack.Add(open); if (open.Hides) hidden++; f = f.Copy();
                if (tag == "b" || tag == "strong" || tag == "th" || tag == "dt" || tag.Length == 2 && tag[0] == 'h') f.B = true;
                if (tag == "i" || tag == "em") f.I = true; if (tag == "u") f.U = true;
                if (tag.Length == 2 && tag[0] == 'h' && char.IsDigit(tag[1])) f.Size = tag == "h1" ? 22 : tag == "h2" ? 19 : tag == "h3" ? 16.5 : Normal;
                if (tag == "a") { var u = Attr(attr, "href"); if (Regex.IsMatch(u, @"^(https?://|mailto:)", RegexOptions.IgnoreCase)) f.Link = u; }
                if (tag == "pre") pre++; if (tag == "blockquote") quotes++;
                if (style.Length > 0)
                {
                    var w = Regex.Match(style, @"font-weight\s*:\s*(\w+)", RegexOptions.IgnoreCase); int n; if (w.Success) f.B = w.Groups[1].Value.StartsWith("bold", StringComparison.OrdinalIgnoreCase) || int.TryParse(w.Groups[1].Value, out n) && n >= 600;
                    if (Regex.IsMatch(style, @"font-style\s*:\s*italic", RegexOptions.IgnoreCase)) f.I = true; if (tag != "a" && Regex.IsMatch(style, @"text-decoration[\w-]*\s*:\s*underline", RegexOptions.IgnoreCase)) f.U = true;
                    var z = Regex.Match(style, @"font-size\s*:\s*(\d+(?:\.\d+)?)\s*(px|pt)", RegexOptions.IgnoreCase); double d;
                    if (z.Success && double.TryParse(z.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) f.Size = Math.Max(12, Math.Min(28, z.Groups[2].Value.ToLowerInvariant() == "pt" ? d * 4 / 3 : d));
                }
                if (tag == "ul") lists.Push(0); if (tag == "ol") lists.Push(1);
                if (tag == "li" && hidden == 0)
                {
                    now = Para(); now.Margin = new Thickness(now.Margin.Left + 18 * Math.Max(1, lists.Count), 0, 0, 3); now.TextIndent = -14; int k = lists.Count > 0 ? lists.Pop() : 0;
                    now.Inlines.Add(new Run(k == 0 ? "•  " : k + ". ")); space = true; if (lists.Count >= 0) lists.Push(k == 0 ? 0 : k + 1);
                }
            }
        }

        Paragraph Para()
        {
            var p = new Paragraph { Margin = new Thickness(quotes > 0 ? 2 : 0, gap && blocks.Count > 0 ? 10 : 0, 0, 0), LineHeight = double.NaN }; gap = false; space = true;
            if (quotes > 0) { p.BorderBrush = Brushes.DimGray; p.BorderThickness = new Thickness(2, 0, 0, 0); p.Padding = new Thickness(12 * Math.Min(4, quotes), 0, 0, 0); }
            return p;
        }

        void Add(Inline i) { if (now == null) now = Para(); now.Inlines.Add(i); }

        void Flush(bool blank = false)
        {
            var p = now; now = null; space = true; if (p == null) return;
            bool empty = p.Inlines.All(i => i is Run && string.IsNullOrWhiteSpace(((Run)i).Text) || i is LineBreak);
            // Jamais deux lignes vides de suite : les mails en sont remplis.
            if (empty) { if (!blank || blocks.Count == 0 || blocks[blocks.Count - 1].Tag as string == "vide") return; p.Tag = "vide"; }
            while (!empty && p.Inlines.LastInline is LineBreak) p.Inlines.Remove(p.Inlines.LastInline);
            blocks.Add(p);
        }

        void Text(string raw, Fmt f, bool pre)
        {
            var t = Regex.Replace(WebUtility.HtmlDecode(raw), @"[\u200B-\u200F\u202A-\u202E\u2060-\u2069\uFEFF\u00AD\u034F\u061C]", ""); chars += t.Length;
            if (pre) { var lines = t.Replace("\r\n", "\n").Split('\n'); for (int i = 0; i < lines.Length; i++) { if (i > 0 && now != null) now.Inlines.Add(new LineBreak()); if (lines[i].Length > 0) Add(Make(lines[i], f)); } return; }
            t = Regex.Replace(t, @"[ \t\r\n]+", " "); if (now == null || space) t = t.TrimStart(' '); if (t.Length == 0) return;
            if (now == null && string.IsNullOrWhiteSpace(t)) return;
            Add(Make(t, f)); space = t.EndsWith(" ");
        }

        Inline Make(string t, Fmt f)
        {
            var r = new Run(t); if (f.B) r.FontWeight = FontWeights.SemiBold; if (f.I) r.FontStyle = FontStyles.Italic; if (Math.Abs(f.Size - Normal) > 0.6) r.FontSize = f.Size; if (f.U && f.Link == null) r.TextDecorations = TextDecorations.Underline;
            if (f.Link == null) return r;
            var h = new Hyperlink(r) { Tag = f.Link, ToolTip = f.Link.Length > 300 ? f.Link.Substring(0, 300) + "…" : f.Link, Foreground = Gold, Cursor = Cursors.Hand }; var url = f.Link; if (go != null) h.Click += (o, e) => go(url, t); return h;
        }
        static readonly Brush Gold = new SolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x68));

        /// <summary>L'image d'un brouillon est reecrite telle quelle a l'enregistrement.</summary>
        static string Source(string src, double w, string attr) { return "<img src=\"" + WebUtility.HtmlEncode(src) + "\"" + (w > 0 ? " width=\"" + (int)w + "\"" : "") + " alt=\"" + WebUtility.HtmlEncode(Attr(attr, "alt")) + "\">"; }

        void Picture(string attr, Fmt f)
        {
            var src = Attr(attr, "src"); double w, h; Func<string, double> px = n => { double d; return double.TryParse(Regex.Match(Attr(attr, n), @"^\d+").Value, out d) ? d : 0; }; w = px("width"); h = px("height");
            if (w > 0 && w <= 3 || h > 0 && h <= 3) return;        // mouchard : une image invisible qui signale ta lecture
            byte[] data = null; Uri uri = null;
            if (src.StartsWith("cid:", StringComparison.OrdinalIgnoreCase)) { var a = files.FirstOrDefault(x => string.Equals(x.Cid, Uri.UnescapeDataString(src.Substring(4)), StringComparison.OrdinalIgnoreCase)); if (a == null || a.Data == null) return; data = a.Data; }
            else if (Regex.IsMatch(src, @"^data:image/[\w.+-]+;base64,", RegexOptions.IgnoreCase)) { try { data = Convert.FromBase64String(Regex.Replace(src.Substring(src.IndexOf(',') + 1), @"\s", "")); } catch (FormatException) { return; } }
            else if (Uri.TryCreate(src, UriKind.Absolute, out uri) && (uri.Scheme == "https" || uri.Scheme == "http")) { if (!remote) { Blocked++; if (go == null) Add(new InlineUIContainer(new TextBlock { Text = "[image]", Foreground = Brushes.Gray, Tag = Source(src, w, attr) })); return; } }
            else return;
            try
            {
                var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile; if (w == 0 || w > 640) b.DecodePixelWidth = 640; if (data != null) b.StreamSource = new MemoryStream(data); else b.UriSource = uri; b.EndInit();
                var img = new Image { Source = b, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxWidth = w > 0 ? Math.Min(w, 640) : 640, MaxHeight = 900, HorizontalAlignment = HorizontalAlignment.Left, Tag = Source(src, w, attr) }; var alt = Attr(attr, "alt"); if (alt.Length > 0) img.ToolTip = alt;
                if (f.Link != null && go != null) { var url = f.Link; img.Cursor = Cursors.Hand; img.MouseLeftButtonUp += (o, e) => go(url, ""); }
                Add(new InlineUIContainer(img)); space = false;
            }
            catch (Exception e) { if (!(e is NotSupportedException || e is IOException || e is FileFormatException || e is ArgumentException || e is COMException || e is OverflowException || e is InvalidOperationException)) throw; }
        }

        // ------------------------------------------------------------ Ce que tu ecris, en HTML

        public static string Write(BlockCollection all) { return "<div style=\"font-family:'Segoe UI',Arial,sans-serif;font-size:14px\">" + string.Concat(all.Select(Write)) + "</div>"; }

        static string Write(Block b)
        {
            if (b is Section) return string.Concat(((Section)b).Blocks.Select(Write));
            var l = b as List; if (l != null) { var t = l.MarkerStyle == TextMarkerStyle.Decimal ? "ol" : "ul"; return "<" + t + " style=\"margin:4px 0 4px 0\">" + string.Concat(l.ListItems.Select(i => "<li>" + string.Concat(i.Blocks.Select(Write)) + "</li>")) + "</" + t + ">"; }
            var p = b as Paragraph; if (p == null) return "";
            var s = string.Concat(p.Inlines.Select(i => Write(i, false))); s = "<div>" + (s.Length == 0 ? "<br>" : s) + "</div>"; return p.BorderThickness.Left > 0 ? "<blockquote style=\"margin:0;padding-left:12px;border-left:2px solid #ccc\">" + s + "</blockquote>" : s;
        }

        static string Write(Inline i, bool link)
        {
            if (i is LineBreak) return "<br>"; var box = i as InlineUIContainer; if (box != null) return box.Child is FrameworkElement ? ((FrameworkElement)box.Child).Tag as string ?? "" : "";
            var h = i as Hyperlink; if (h != null) { var u = h.Tag as string ?? (h.NavigateUri == null ? "" : h.NavigateUri.OriginalString); var s = string.Concat(h.Inlines.Select(x => Write(x, true))); return Regex.IsMatch(u, @"^(https?://|mailto:)", RegexOptions.IgnoreCase) ? "<a href=\"" + WebUtility.HtmlEncode(u) + "\">" + s + "</a>" : s; }
            if (i is Span) { var s = string.Concat(((Span)i).Inlines.Select(x => Write(x, link))); return Under(i) && s.Length > 0 ? "<u>" + s + "</u>" : s; }
            var r = i as Run; if (r == null || r.Text.Length == 0) return "";
            var t = Regex.Replace(WebUtility.HtmlEncode(r.Text), "  ", " &nbsp;");
            // Une adresse web ecrite dans le texte devient un lien.
            if (!link) t = Regex.Replace(t, @"(?<![\w@/.])(https?://|www\.)[^\s<>""']+?(?=&gt;|&quot;|&#39;|[).,;:!?]*(?:\s|&nbsp;|$))", m => "<a href=\"" + (m.Value.StartsWith("www") ? "https://" : "") + m.Value + "\">" + m.Value + "</a>", RegexOptions.IgnoreCase);
            if (r.FontWeight.ToOpenTypeWeight() >= 600) t = "<b>" + t + "</b>"; if (r.FontStyle == FontStyles.Italic) t = "<i>" + t + "</i>"; if (Under(r)) t = "<u>" + t + "</u>";
            if (Math.Abs(r.FontSize - Normal) > 0.6) t = "<span style=\"font-size:" + r.FontSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "px\">" + t + "</span>";
            return t;
        }

        static bool Under(Inline i) { return i.TextDecorations != null && i.TextDecorations.Any(d => d.Location == TextDecorationLocation.Underline); }
    }

    /// <summary>Un dossier dans le menu du courrier.</summary>
    public class BoxView : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        public override string ToString() { return Label; }
        public Folder Folder; int count;
        public int Count { get { return count; } set { count = Math.Max(0, value); var h = PropertyChanged; if (h != null) h(this, new System.ComponentModel.PropertyChangedEventArgs("CountLabel")); } }
        public string CountLabel { get { return count == 0 ? "" : count.ToString("N0"); } }
        public string Label { get { return Folder.Role == FolderRole.Sent ? "Envoyés" : Folder.Role == FolderRole.Drafts && !Courier.IsOutbox(Folder) ? "Brouillons" : Folder.Label; } }
        public List<string> Branch = new List<string>(); public bool Rooted;
        /// <summary>Nom court, decale sous son dossier parent.</summary>
        public string Short { get { return Rank < 7 || Rooted || Branch.Count == 0 ? Label : Branch[Branch.Count - 1]; } }
        public Thickness Indent { get { return new Thickness(14 * Math.Min(4, Math.Max(0, Branch.Count - 1)), 0, 0, 0); } }
        /// <summary>Dossier cree par toi : il se renomme, se deplace et se supprime.</summary>
        public bool Own { get { return Folder.Role == FolderRole.Normal && !Folder.IsShelter; } }
        public bool CanClean { get { return Folder.Role != FolderRole.Drafts && Folder.Role != FolderRole.Sent; } }
        public string Broom { get { return Folder.Role == FolderRole.Trash ? "Vider la corbeille" : "Nettoyer « " + Label + " »"; } }
        public string Icon { get { switch (Folder.Role) { case FolderRole.Inbox: return "\uE715"; case FolderRole.Sent: return "\uE724"; case FolderRole.Drafts: return "\uE70F"; case FolderRole.Junk: return "\uE730"; case FolderRole.Trash: return "\uE74D"; case FolderRole.All: return "\uE7B8"; default: return "\uE8B7"; } } }
        public int Rank { get { switch (Folder.Role) { case FolderRole.Inbox: return 0; case FolderRole.Drafts: return Courier.IsOutbox(Folder) ? 3 : 1; case FolderRole.Sent: return 2; case FolderRole.All: return 4; case FolderRole.Junk: return 5; case FolderRole.Trash: return 6; default: return 7; } } }
    }

    public partial class App
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr template);

        const int PageSize = 100;
        Desk desk; readonly ObservableCollection<Note> notes = new ObservableCollection<Note>(); List<uint> ids = new List<uint>(); BoxView box; string query = "";
        Letter letter; Note reading; int turn, readTurn; bool more, sending, imagesOk; Journal lastMove; string temp;
        Outgoing draft; string quote = "", clean = ""; Signature sign; readonly ObservableCollection<Attachment> joined = new ObservableCollection<Attachment>(); List<Address> people = new List<Address>(); TextBox asking;
        readonly System.Windows.Threading.DispatcherTimer fresh = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(2) }, seek = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };

        RichTextBox Rich(string n) { return F<RichTextBox>(n); }
        List<Note> Picked { get { return Lb("Notes").SelectedItems.Cast<Note>().ToList(); } }
        /// <summary>Un message commence et pas encore envoye.</summary>
        bool Writing { get { return draft != null && (sending || Stamp() != clean); } }
        string Stamp() { return string.Join("\n", Box("WrTo").Text, Box("WrCc").Text, Box("WrBcc").Text, Box("WrSubject").Text, string.Join("|", joined.Select(f => f.Name)), HtmlView.Write(Rich("WrBody").Document.Blocks)); }

        void WirePost()
        {
            Lb("Notes").ItemsSource = notes; F<ItemsControl>("WrFiles").ItemsSource = joined;
            Btn("BtnHome2").Click += (o, e) => Space("Home"); Btn("PoClean").Click += (o, e) => Space("Body"); Btn("NavPost").Click += (o, e) => Space("Post");
            Btn("PoNew").Click += (o, e) => { if (draft != null) Pane("PoWrite"); else Compose(new Outgoing(), ""); };
            Btn("PoSign").Click += (o, e) => { Pane("PoSigns"); ShowSigns(sign ?? store.D.Signatures.FirstOrDefault()); };
            Lb("Boxes").SelectionChanged += async (o, e) => { var b = Lb("Boxes").SelectedItem as BoxView; if (loading || b == null) return; Box("PoSearch").Text = ""; seek.Stop(); query = ""; box = b; Pane("PoList"); await LoadBox(false); };
            Lb("Boxes").PreviewMouseLeftButtonUp += (o, e) => { if (box != null && Above<Button>(e.OriginalSource) == null && Above<ListBoxItem>(e.OriginalSource) != null) Pane("PoList"); }; WireMenus();
            Btn("PoRefresh").Click += async (o, e) => { if (desk == null) await OpenPost(); else await LoadBox(true); }; Btn("PoEmpty").Click += (o, e) => { Space("Body"); Go("NavTrash"); };
            Box("PoSearch").TextChanged += (o, e) => { seek.Stop(); seek.Start(); };
            seek.Tick += async (o, e) => { seek.Stop(); var q = Box("PoSearch").Text.Trim(); if (q == query || box == null) return; query = q; await LoadBox(false); };
            fresh.Tick += async (o, e) => { if (F<Grid>("Post").IsVisible && Win.IsActive && F<Grid>("PoList").IsVisible && desk != null && !desk.Busy && query.Length == 0 && notes.Count <= PageSize && Picked.Count < 2 && dialog == null) await LoadBox(true, true); }; fresh.Start();
            Lb("Notes").AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(async (o, e) => { var v = (ScrollViewer)e.OriginalSource; if (e.VerticalChange > 0 && v.VerticalOffset > v.ScrollableHeight - 400) await LoadMore(); }));
            Lb("Notes").SelectionChanged += async (o, e) => { if (!loading) await ShowPicked(); };
            Lb("Notes").MouseDoubleClick += (o, e) => { if (box != null && box.Folder.Role == FolderRole.Drafts && letter != null) EditDraft(); };
            Lb("Notes").PreviewKeyDown += async (o, e) => { if (e.Key == Key.Delete) { e.Handled = true; await Discard(); } };
            Btn("ReReply").Click += (o, e) => Answer(false); Btn("ReAll").Click += (o, e) => Answer(true); Btn("ReForward").Click += (o, e) => Forward(); Btn("ReEdit").Click += (o, e) => EditDraft();
            Btn("ReDelete").Click += async (o, e) => await Discard();
            Btn("ReFile").ContextMenu = NewMenu(); Btn("ReFile").ContextMenuOpening += (o, e) => e.Handled = true; Btn("ReFile").Click += (o, e) => { var m = Btn("ReFile").ContextMenu; m.Items.Clear(); FillPlaces(m.Items); m.PlacementTarget = Btn("ReFile"); m.Placement = PlacementMode.Bottom; m.IsOpen = true; };
            Btn("ReMore").ContextMenu = NewMenu(); Btn("ReMore").ContextMenuOpening += (o, e) => e.Handled = true; Btn("ReMore").Click += (o, e) => { var m = Btn("ReMore").ContextMenu; FillMore(m); m.PlacementTarget = Btn("ReMore"); m.Placement = PlacementMode.Bottom; m.IsOpen = true; };
            Btn("PoNewBox").Click += async (o, e) => await NewBox(null);
            Btn("PoUndo").Click += async (o, e) => await UndoMove();
            Btn("ReImages").Click += (o, e) => { imagesOk = true; Render(); };
            Btn("ReOriginal").Click += (o, e) => OpenOriginal();
            F<ItemsControl>("ReFiles").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(async (o, e) => { var b = e.OriginalSource as Button; if (b != null) await SaveFile((Attachment)b.DataContext); }));

            // Ecriture
            Btn("WrMore").Click += (o, e) => { Show("WrCcRow", true); Show("WrBccRow", true); Show("WrMore", false); Box("WrCc").Focus(); };
            Btn("WrJoin").Click += async (o, e) => { var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Joindre des fichiers" }; if (d.ShowDialog(Win) == true) await Join(d.FileNames); };
            F<ItemsControl>("WrFiles").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((o, e) => { var b = e.OriginalSource as Button; if (b != null) { joined.Remove((Attachment)b.DataContext); WriteInfo(); } }));
            F<Grid>("PoWrite").PreviewDragOver += (o, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
            F<Grid>("PoWrite").PreviewDrop += async (o, e) => { var l = e.Data.GetData(DataFormats.FileDrop) as string[]; if (l != null) { e.Handled = true; await Join(l); } };
            Btn("WrSend").Click += async (o, e) => await SendLetter(); Btn("WrSave").Click += async (o, e) => await SaveLetter();
            Btn("WrDrop").Click += async (o, e) => { if (Writing && !await Ask("Abandonner ce message ?", "Ce que tu as écrit sera perdu.", "Abandonner", true, true)) return; CloseLetter(); };
            Cb("WrSign").SelectionChanged += (o, e) => { if (!loading) PutSign(Cb("WrSign").SelectedItem as Choice<Signature>); };
            foreach (var n in new[] { "WrBody", "SgBody" })
            {
                // Coller du texte seul : pas de couleurs ni de polices venues d'ailleurs.
                DataObject.AddPastingHandler(Rich(n), (o, e) => { if (e.DataObject.GetDataPresent(DataFormats.UnicodeText)) { var t = e.DataObject.GetData(DataFormats.UnicodeText) as string; var d = new DataObject(); d.SetData(DataFormats.UnicodeText, t ?? ""); e.DataObject = d; e.FormatToApply = DataFormats.UnicodeText; } else e.CancelCommand(); });
                // Sans cela, chaque ligne collee prend une marge d'une ligne entiere.
                foreach (var t in new[] { typeof(Paragraph), typeof(List) }) { var tight = new Style(t); tight.Setters.Add(new Setter(System.Windows.Documents.Block.MarginProperty, new Thickness(0))); Rich(n).Resources[t] = tight; }
                SpellCheck.SetIsEnabled(Rich(n), true); Rich(n).Language = System.Windows.Markup.XmlLanguage.GetLanguage("fr-FR");
            }
            foreach (var n in new[] { "WrTo", "WrCc", "WrBcc" })
            {
                var t = Box(n); t.TextChanged += (o, e) => Suggest(t); t.LostKeyboardFocus += (o, e) => { if (!F<Popup>("WrHelp").IsKeyboardFocusWithin) F<Popup>("WrHelp").IsOpen = false; };
                t.PreviewKeyDown += (o, e) =>
                {
                    var l = Lb("WrPeople"); if (!F<Popup>("WrHelp").IsOpen) return;
                    if (e.Key == Key.Down || e.Key == Key.Up) { l.SelectedIndex = Math.Max(0, Math.Min(l.Items.Count - 1, l.SelectedIndex + (e.Key == Key.Down ? 1 : -1))); e.Handled = true; }
                    else if (e.Key == Key.Enter || e.Key == Key.Tab) { PickPerson(); e.Handled = true; } else if (e.Key == Key.Escape) { F<Popup>("WrHelp").IsOpen = false; e.Handled = true; }
                };
            }
            Lb("WrPeople").PreviewMouseLeftButtonUp += (o, e) => PickPerson();

            Ck("WrSeal").Click += (o, e) => { realStore.D.Prefs.Seal = Ck("WrSeal").IsChecked == true; realStore.Save(); };
            WireSize("WrSize", "WrBody"); WireSize("SgSize", "SgBody");

            // Signatures
            Btn("SgPic").Click += async (o, e) => { var d = new Microsoft.Win32.OpenFileDialog { Title = "Choisir une image", Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.bmp" }; if (d.ShowDialog(Win) == true) await AddPicture(d.FileName); };
            Btn("SgLess").Click += (o, e) => SizePicture(1 / 1.2); Btn("SgMore").Click += (o, e) => SizePicture(1.2); Rich("SgBody").TextChanged += (o, e) => ShowPicture();
            Rich("SgBody").PreviewMouseLeftButtonDown += (o, e) => { var p = e.OriginalSource as Image; if (p != null) { picture = p; ShowPicture(); } };
            Lb("Signs").SelectionChanged += (o, e) => { if (!loading) ShowSigns(Lb("Signs").SelectedItem as Signature); };
            Btn("SgNew").Click += (o, e) => { var s = new Signature { Id = Guid.NewGuid().ToString("N"), Name = "Signature " + (store.D.Signatures.Count + 1), Html = "" }; store.D.Signatures.Add(s); if (store.D.Signatures.Count == 1 && account != null) store.D.SignOf[account.Email] = s.Id; store.Save(); ShowSigns(s); Rich("SgBody").Focus(); };
            Btn("SgSave").Click += (o, e) => SaveSign();
            // Un texte tape sans cliquer sur Enregistrer n'est plus perdu.
            Rich("SgBody").LostKeyboardFocus += (o, e) => KeepSign(); Box("SgName").LostKeyboardFocus += (o, e) => KeepSign(); Win.Closing += (o, e) => KeepSign();
            Btn("SgDelete").Click += async (o, e) => { if (sign == null || !await Ask("Supprimer cette signature ?", "« " + sign.Name + " » ne sera plus proposée. Tes messages déjà envoyés ne changent pas.", "Supprimer", true, true)) return; store.D.Signatures.Remove(sign); foreach (var k in store.D.SignOf.Where(x => x.Value == sign.Id).Select(x => x.Key).ToList()) store.D.SignOf.Remove(k); store.Save(); sign = null; ShowSigns(store.D.Signatures.FirstOrDefault()); };
            Win.Closed += (o, e) => { fresh.Stop(); if (desk != null) desk.Dispose(); try { if (temp != null) Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } };
        }

        /// <summary>Passe d'un espace a l'autre : accueil, nettoyage ou courrier.</summary>
        async void Space(string s)
        {
            if (s != "Post") { ShowHome(s == "Home"); return; }
            if (account == null) { OpenLogin(); return; }
            bool same = desk != null && desk.Account == account; foreach (var x in Spaces) Show(x, x == s); FadeIn(s);
            await OpenPost(); if (same && box != null && !desk.Busy && F<Grid>("PoList").IsVisible) await LoadBox(true, true);
        }

        // ------------------------------------------------------------ Dossiers et liste

        void Pane(string n) { foreach (var x in new[] { "PoList", "PoWrite", "PoSigns" }) Show(x, x == n); Txt("PoTitle").Text = n == "PoList" ? box == null ? "Courrier" : box.Label : n == "PoWrite" ? draft == null || draft.Kind == LetterKind.New ? "Nouveau message" : draft.Kind == LetterKind.Reply ? "Réponse" : draft.Kind == LetterKind.Forward ? "Transfert" : "Brouillon" : "Signatures"; Show("PoRefresh", n == "PoList"); Btn("PoNew").Content = draft != null ? "Reprendre le message" : "Écrire"; }
        Folder Role(FolderRole r) { return desk == null ? null : desk.Folders.FirstOrDefault(f => f.Role == r); }

        /// <summary>Ferme la connexion du courrier : compte change ou retire.</summary>
        void CloseDesk()
        {
            var d = desk; desk = null; box = null; turn++; readTurn++; letter = null; reading = null; lastMove = null; people = new List<Address>(); if (draft != null) CloseLetter(); sign = null;
            notes.Clear(); ids = new List<uint>(); loading = true; Lb("Boxes").ItemsSource = null; loading = false; if (d != null) Task.Run(() => d.Dispose());
        }

        public async Task OpenPost()
        {
            if (account == null) { OpenLogin(); return; }
            Txt("PoMail").Text = account.Email; Show("PoMail", Cb("CbAccount").Items.Count < 2); Show("PoAccount", Cb("CbAccount").Items.Count > 1);
            if (desk != null && desk.Account == account) { if (staleBoxes) await ReloadBoxes(box == null ? null : box.Folder.Raw); return; }
            CloseDesk(); var d = desk = new Desk(account); Pane("PoList"); ClearReading(); Txt("NoEmpty").Text = "";
            bool ok = await Wait("Connexion impossible", "Connexion…", async () => { var l = await d.Do(c => c.ListFolders()); if (d == desk) d.Folders = l; });
            if (d != desk) return; if (!ok) { desk = null; Txt("NoEmpty").Text = "Connexion impossible. Clique sur la flèche en haut pour réessayer."; return; }
            ShowBoxes(null);
        }

        /// <summary>Une operation du courrier : l'enveloppe avance, et une erreur s'explique.</summary>
        async Task<bool> Wait(string failure, string text, Func<Task> work, bool quiet = false)
        {
            string error = null; if (!quiet) { Advance("PoBar", 0); Advance("PoBar", 70); Txt("PoInfo").Text = text; }
            try { await work(); } catch (OperationCanceledException) { error = ""; } catch (Exception e) { Log.Error("Courrier : " + failure, e); error = e is MailException ? e.Message : e.GetType().Name + " : " + e.Message; }
            if (!quiet) { Arrive("PoBar"); ListInfo(); }
            if (!string.IsNullOrEmpty(error) && !quiet) await Tell(failure, error);
            return error == null;
        }

        void ListInfo()
        {
            Txt("PoInfo").Text = box == null ? "" : ids.Count == 0 ? "" : Labels.N(ids.Count, "message", "messages") + (query.Length > 0 ? " trouvé" + (ids.Count > 1 ? "s" : "") : ""); Show("PoUndo", lastMove != null); Show("PoEmpty", lastMove == null && box != null && box.Folder.Role == FolderRole.Trash && notes.Count > 0);
            Txt("NoEmpty").Text = box == null || notes.Count > 0 ? "" : query.Length > 0 ? "Aucun message trouvé pour « " + query + " »." : "Aucun message ici.";
        }

        async Task LoadBox(bool keep, bool quiet = false)
        {
            var d = desk; var b = box; if (d == null || b == null) return; int t = ++turn; var q = query; var old = keep ? Picked.Select(n => n.Uid).ToList() : new List<uint>();
            if (!keep) { notes.Clear(); ids = new List<uint>(); ClearReading(); } Txt("NoEmpty").Text = ""; Txt("PoTitle").Text = b.Label;
            List<uint> all = null; List<Note> page = null; int unread = 0; bool outbound = b.Folder.Role == FolderRole.Sent || b.Folder.Role == FolderRole.Drafts;
            bool ok = await Wait("Lecture impossible", q.Length > 0 ? "Recherche…" : "Lecture de " + b.Label + "…", async () =>
            {
                await d.Do(c =>
                {
                    uint v = c.Open(b.Folder.Raw, true); all = c.Newest(q.Length == 0 ? c.Search("ALL") : c.Find(q)); page = Order(c.Notes(all.Take(PageSize).ToList()), all); b.Folder.UidValidity = v;
                    if (b.Folder.Role == FolderRole.Inbox) unread = c.Unread(b.Folder.Raw); return 0;
                });
            }, quiet);
            if (!ok || t != turn) return;
            foreach (var n in page) n.Outbound = outbound;
            if (b.Folder.Role == FolderRole.Inbox) b.Count = unread;
            loading = true; ids = all; notes.Clear(); foreach (var n in page) notes.Add(n);
            foreach (var n in notes.Where(n => old.Contains(n.Uid))) Lb("Notes").SelectedItems.Add(n);
            loading = false; ListInfo(); if (old.Count > 0 && Picked.Count == 0) ClearReading(); else if (keep && Picked.Count == 1) { reading = Picked[0]; Tools(); }
        }

        static List<Note> Order(List<Note> l, List<uint> all) { var by = l.ToDictionary(n => n.Uid); return all.Where(by.ContainsKey).Select(i => by[i]).OrderByDescending(n => n.Date).ToList(); }

        async Task LoadMore()
        {
            if (more || desk == null || notes.Count >= ids.Count) return; more = true; int t = turn; var d = desk; var b = box; var known = new HashSet<uint>(notes.Select(n => n.Uid)); var next = ids.Where(i => !known.Contains(i)).Take(PageSize).ToList(); List<Note> page = null;
            bool ok = await Wait("Lecture impossible", "Lecture…", async () => { page = await d.Do(c => { Engine.CheckValidity(c.Open(b.Folder.Raw, true), b.Folder.UidValidity); return Order(c.Notes(next), next); }); }, true);
            if (ok && t == turn) { foreach (var n in page) { n.Outbound = b.Folder.Role == FolderRole.Sent || b.Folder.Role == FolderRole.Drafts; int at = notes.Count; while (at > 0 && notes[at - 1].Date < n.Date) at--; notes.Insert(at, n); } var got = new HashSet<uint>(page.Select(n => n.Uid)); ids.RemoveAll(i => next.Contains(i) && !got.Contains(i)); }
            more = false;
        }

        // ------------------------------------------------------------ Lecture

        void ClearReading() { readTurn++; letter = null; reading = null; Show("Reading", false); Show("ReActions", false); Txt("ReEmpty").Text = "Choisis un message pour le lire."; }

        async Task ShowPicked()
        {
            var l = Picked; int t = ++readTurn;
            if (l.Count != 1) { ClearReading(); if (l.Count > 1) { Txt("ReEmpty").Text = Labels.N(l.Count, "message sélectionné", "messages sélectionnés"); Show("ReActions", true); Tools(); } return; }
            var n = l[0]; var d = desk; var b = box; Letter got = null; letter = null; reading = n; Show("Reading", false); Show("ReActions", false); Txt("ReEmpty").Text = "Ouverture…"; imagesOk = false; string error = null;
            try { got = await d.Do(c => { Engine.CheckValidity(c.Open(b.Folder.Raw, n.Seen), b.Folder.UidValidity); var x = c.Read(n.Uid); if (!n.Seen) c.Mark(new[] { n.Uid }, "\\Seen", true); return x; }); }
            catch (OperationCanceledException) { return; } catch (MailException e) { Log.Error("Courrier : ouverture d'un message", e); error = e.Message; } catch (Exception e) { Log.Error("Courrier : ouverture d'un message", e); error = "Ce message est illisible (" + e.GetType().Name + ")."; }
            if (error == null && !n.Seen) { n.Seen = true; if (b.Folder.Role == FolderRole.Inbox) b.Count--; }
            if (t != readTurn) return;
            if (error != null) { Txt("ReEmpty").Text = error; return; }
            letter = got; Txt("ReEmpty").Text = ""; Txt("ReSubject").Text = n.Title; F<ContentControl>("ReFace").Content = Look.Of(got.From.Email, got.From.Name, n.Outbound ? Genuine.Unknown : Look.Recall(n.MessageId)); Txt("ReFrom").Text = got.From.Name.Length > 0 ? got.From.Name : got.From.Email; Txt("ReFromMail").Text = got.From.Name.Length > 0 ? got.From.Email : ""; Txt("ReDate").Text = got.Date == DateTime.MinValue ? "" : got.Date.ToString("dddd d MMMM yyyy, HH:mm");
            Func<List<Address>, string> names = a => string.Join(", ", a.Select(x => string.Equals(x.Email, account.Email, StringComparison.OrdinalIgnoreCase) ? "moi" : x.Name.Length > 0 ? x.Name : x.Email)); var to = names(got.To) + (got.Cc.Count > 0 ? "   Cc : " + names(got.Cc) : ""); Txt("ReTo").Text = to.Length > 0 ? "À : " + to : ""; Txt("ReTo").ToolTip = Courier.Show(got.To.Concat(got.Cc));
            var files = got.Joined.ToList(); F<ItemsControl>("ReFiles").ItemsSource = files; Show("ReFiles", files.Count > 0); Render(); Show("Reading", true); Show("ReActions", true); Tools(); Rich("ReBody").ScrollToHome();
        }

        void Render()
        {
            int blocked; var html = letter.Html.Trim().Length > 0 ? letter.Html : Courier.FromText(letter.Text); var doc = NewDoc(new Thickness(20, 16, 24, 24));
            doc.Blocks.AddRange(HtmlView.Build(html, letter.Files, imagesOk, OpenLink, out blocked)); if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph(new Run(blocked > 0 ? "Ce message ne contient que des images." : "(message sans texte)")));
            Rich("ReBody").Document = doc; Show("ReBlocked", blocked > 0); Txt("ReBlockedText").Text = Labels.N(blocked, "image distante bloquée", "images distantes bloquées") + " : l'expéditeur saurait que tu as ouvert ce message."; Show("ReOriginal", letter.Html.Trim().Length > 0);
        }

        static FlowDocument NewDoc(Thickness pad) { return new FlowDocument { PagePadding = pad, FontFamily = new FontFamily("Segoe UI"), FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(0xEC, 0xEE, 0xF1)), TextAlignment = TextAlignment.Left }; }

        /// <summary>Les boutons suivent le dossier et la selection.</summary>
        void Tools()
        {
            var l = Picked; bool one = letter != null && l.Count == 1; var r = box.Folder.Role; bool drafts = r == FolderRole.Drafts, junk = r == FolderRole.Junk;
            Show("ReReply", one && !drafts); Show("ReAll", one && !drafts && letter.To.Concat(letter.Cc).Count(a => !Me(a)) > (r == FolderRole.Sent ? 1 : 0)); Show("ReForward", one && !drafts); Show("ReEdit", one && drafts && !Courier.IsOutbox(box.Folder));
            Show("ReMore", !drafts);
            Show("ReFile", !drafts); Btn("ReDelete").Content = r == FolderRole.Trash ? "Effacer" : "Supprimer";
        }

        bool Me(Address a) { return string.Equals(a.Email, account.Email, StringComparison.OrdinalIgnoreCase); }

        async void OpenLink(string url, string shown)
        {
            if (url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) { if (draft != null) { Pane("PoWrite"); return; } var m = new Outgoing(); try { m.To = Courier.Parse(Uri.UnescapeDataString(url.Substring(7).Split('?')[0])); } catch (MailException) { return; } Compose(m, ""); return; }
            Uri u; if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != "http" && u.Scheme != "https") return;
            // Le texte annonce un site, le lien mene ailleurs : l'arnaque la plus courante.
            var s = Regex.Match(shown ?? "", @"(?:https?://)?(?:www\.)?((?:[\w-]+\.)+[a-z]{2,})(?:[/\s]|$)", RegexOptions.IgnoreCase); bool lie = s.Success && !("." + u.Host).EndsWith("." + s.Groups[1].Value, StringComparison.OrdinalIgnoreCase), odd = u.HostNameType != UriHostNameType.Dns || u.Host.Contains("xn--") || u.UserInfo.Length > 0, junk = box != null && box.Folder.Role == FolderRole.Junk;
            if ((lie || odd || junk) && !await Ask("Ouvrir ce lien ?", (lie ? "Le message affiche « " + s.Groups[1].Value + " », mais le lien mène ailleurs :" : junk ? "Ce message est dans tes indésirables. Le lien mène vers :" : "L'adresse de ce lien est inhabituelle :") + "\n\n" + u.Host + "\n\nN'y donne ni mot de passe ni carte bancaire.", "Ouvrir quand même", true, true)) return;
            Process.Start(u.AbsoluteUri);
        }

        /// <summary>Mise en page d'origine, dans le navigateur. La page interdit elle-meme les scripts et, sauf accord, les images distantes.</summary>
        void OpenOriginal()
        {
            if (letter == null) return; if (temp == null) Directory.CreateDirectory(temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ClearMail-" + Guid.NewGuid().ToString("N")));
            var body = Courier.Safe(letter.Html); foreach (var f in letter.Files.Where(x => x.Inline && x.Data != null && Regex.IsMatch(x.Type, @"^image/[\w.+-]+$"))) body = Regex.Replace(body, "cid:" + Regex.Escape(f.Cid), "data:" + f.Type + ";base64," + Convert.ToBase64String(f.Data), RegexOptions.IgnoreCase);
            var file = System.IO.Path.Combine(temp, Guid.NewGuid().ToString("N") + ".html");
            File.WriteAllText(file, "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data:" + (imagesOk ? " https: http:" : "") + "\"><meta name=\"referrer\" content=\"no-referrer\"><title>" + WebUtility.HtmlEncode(letter.Subject) + "</title></head><body style=\"background:#fff\">" + body + "</body></html>", new UTF8Encoding(true));
            Process.Start(file);
        }

        async Task SaveFile(Attachment f)
        {
            var d = desk; var b = box; var n = reading; if (n == null) return; var name = Attachment.Clean(f.Name);
            if (Attachment.IsRisky(name) && !await Ask("Fichier risqué", "« " + name + " » peut contenir un programme. Ne l'enregistre que si tu attendais ce fichier de cette personne.", "Enregistrer quand même", true, true)) return;
            var s = new Microsoft.Win32.SaveFileDialog { FileName = name, Title = "Enregistrer la pièce jointe", Filter = "Tous les fichiers|*.*" }; if (s.ShowDialog(Win) != true) return;
            if (await Wait("Enregistrement impossible", "Enregistrement…", async () => await d.Do(c => { if (f.Data != null) File.WriteAllBytes(s.FileName, f.Data); else { c.Open(b.Folder.Raw, true); c.SaveFile(n.Uid, f, s.FileName); } Web(s.FileName); return 0; }))) await Tell("Pièce jointe enregistrée", s.FileName);
        }

        /// <summary>Marque le fichier comme venu d'Internet : Windows et Office l'ouvriront avec prudence.</summary>
        static void Web(string file)
        {
            using (var h = CreateFile(file + ":Zone.Identifier", 0x40000000, 0, IntPtr.Zero, 2, 0x80, IntPtr.Zero)) { if (h.IsInvalid) return; var b = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n"); using (var s = new FileStream(h, FileAccess.Write)) s.Write(b, 0, b.Length); }
        }

        // ------------------------------------------------------------ Gestion

        async Task MarkAll(string flag, bool on)
        {
            var l = Picked; var d = desk; var b = box; if (l.Count == 0) return;
            if (!await Wait("Modification impossible", "Modification…", async () => await d.Do(c => { Engine.CheckValidity(c.Open(b.Folder.Raw, false), b.Folder.UidValidity); c.Mark(l.Select(n => n.Uid).ToList(), flag, on); return 0; }))) return;
            foreach (var n in l) if (flag == "\\Seen") { if (n.Seen != on && b.Folder.Role == FolderRole.Inbox) b.Count += on ? -1 : 1; n.Seen = on; } else n.Flagged = on;
            if (b == box && Picked.Count > 0) Tools();
        }

        /// <summary>Retire les messages de la liste, et de l'analyse de nettoyage s'ils y figurent.</summary>
        void Gone(List<Note> l, BoxView b)
        {
            var u = new HashSet<uint>(l.Select(n => n.Uid)); if (scan != null) { int was = scan.Items.Count; scan.Items = scan.Items.Where(i => i.Folder.Raw != b.Folder.Raw || !u.Contains(i.Uid)).ToList(); stale |= scan.Items.Count != was; }
            if (b.Folder.Role == FolderRole.Inbox) b.Count -= l.Count(n => !n.Seen); if (b != box) return;
            int at = notes.IndexOf(l[0]); loading = true; foreach (var n in l) notes.Remove(n); ids.RemoveAll(u.Contains); loading = false; ListInfo();
            if (l.Count == 1 && notes.Count > 0) Lb("Notes").SelectedItem = notes[Math.Min(Math.Max(0, at), notes.Count - 1)]; else ClearReading();
        }
        bool stale;

        /// <summary>Un nettoyage en cours travaille sur les memes messages : on attend qu'il finisse.</summary>
        async Task<bool> Tidying() { if (busy) await Tell("Nettoyage en cours", "Attends la fin de l'opération dans l'espace Nettoyage, puis réessaie."); return busy; }

        async Task MoveTo(Folder to)
        {
            var l = Picked; var d = desk; var b = box; if (l.Count == 0 || to.Raw == b.Folder.Raw || await Tidying()) return; Journal j = null;
            if (!await Wait("Déplacement impossible", "Déplacement…", async () => { j = await d.Move(l, b.Folder, to); })) return;
            int n = j.Moves.Sum(m => m.Count); if (n < l.Count) { await LoadBox(false); await Tell("Déplacement incomplet", Labels.N(l.Count - n, "message n'a pas pu être déplacé.", "messages n'ont pas pu être déplacés.")); return; }
            lastMove = j; Gone(l, b); Txt("PoInfo").Text = Labels.N(n, "message déplacé", "messages déplacés") + " vers " + new BoxView { Folder = to }.Label + ".";
        }

        async Task UndoMove()
        {
            var j = lastMove; var a = account; if (j == null) return; lastMove = null; Show("PoUndo", false);
            bool dirs = j.Lost.Count > 0; var st = store.D.History.Contains(j) ? store : new Store(null);
            if (!await Wait("Annulation impossible", "Annulation…", async () => { await Task.Run(() => Engine.Undo(a, j, st)); })) { if (j.CanUndo || j.Lost.Count > 0) { lastMove = j; ListInfo(); } return; }
            RefreshLists(); if (dirs) await ReloadBoxes(box == null ? null : box.Folder.Raw); await LoadBox(false);
        }

        async Task Discard()
        {
            var l = Picked; var d = desk; var b = box; if (l.Count == 0 || await Tidying()) return;
            if (b.Folder.Role != FolderRole.Trash) { var bin = Role(FolderRole.Trash); if (bin == null) await Tell("Pas de corbeille", "Cette boîte n'a pas de dossier Corbeille."); else await MoveTo(bin); return; }
            if (!await Ask("Effacer définitivement ?", Labels.N(l.Count, "message sera effacé", "messages seront effacés") + " pour de bon. Tu ne pourras pas annuler.", "Effacer définitivement", true, true)) return;
            HashSet<uint> left = null;
            if (!await Wait("Effacement impossible", "Effacement…", async () => { left = await d.Do(c => { Engine.CheckValidity(c.Open(b.Folder.Raw, false), b.Folder.UidValidity); c.Erase(l.Select(n => n.Uid).ToList()); return new HashSet<uint>(c.NotMoved); }); })) return;
            var done = l.Where(n => !left.Contains(n.Uid)).ToList(); if (done.Count > 0) Gone(done, b); if (left.Count > 0) await Tell("Effacement incomplet", Labels.N(left.Count, "message est resté.", "messages sont restés."));
        }

        // ------------------------------------------------------------ Ecriture

        void Answer(bool all)
        {
            var l = letter; if (l == null) return; bool mine = Me(l.From); var to = mine ? l.To : l.ReplyTo.Count > 0 ? l.ReplyTo : new List<Address> { l.From };
            var m = new Outgoing { Kind = LetterKind.Reply, SourceUid = l.Uid, SourceRaw = box.Folder.Raw, Subject = Courier.Prefix("Re: ", l.Subject), InReplyTo = l.MessageId, References = l.References, To = to.ToList() };
            if (all) m.Cc = (mine ? l.Cc : l.To.Concat(l.Cc)).Where(a => !Me(a) && a.Email.Length > 0 && !m.To.Any(x => string.Equals(x.Email, a.Email, StringComparison.OrdinalIgnoreCase))).ToList();
            m.Files = l.Files.Where(f => f.Inline && f.Data != null).ToList(); Compose(m, Courier.Quote(l, false));
        }

        void Forward()
        {
            var l = letter; if (l == null) return;
            Compose(new Outgoing { Kind = LetterKind.Forward, SourceUid = l.Uid, SourceRaw = box.Folder.Raw, Subject = Courier.Prefix("Tr : ", l.Subject), Files = l.Files.ToList() }, Courier.Quote(l, true));
        }

        void EditDraft()
        {
            var l = letter; if (l == null || Courier.IsOutbox(box.Folder)) return;
            Compose(new Outgoing { Kind = LetterKind.Draft, SourceUid = l.Uid, SourceRaw = box.Folder.Raw, Subject = l.Subject, To = l.To, Cc = l.Cc, Bcc = l.Bcc, Files = l.Files.ToList(), InReplyTo = l.InReplyTo, References = l.References, Html = l.Html.Trim().Length > 0 ? l.Html : Courier.FromText(l.Text) }, "");
        }

        async void Compose(Outgoing m, string quoted)
        {
            if (Writing) { if (!await Ask("Un message est déjà commencé", "Que veux-tu faire de celui que tu écrivais ?", "Le reprendre", true, false, "L'abandonner")) return; if (!alt) { Pane("PoWrite"); return; } }
            if (sending) return; draft = m; quote = quoted; joined.Clear(); foreach (var f in m.Files.Where(x => !x.Inline)) joined.Add(f);
            Box("WrTo").Text = Courier.Show(m.To); Box("WrCc").Text = Courier.Show(m.Cc); Box("WrBcc").Text = Courier.Show(m.Bcc); Box("WrSubject").Text = m.Subject; F<Popup>("WrHelp").IsOpen = false;
            bool copies = m.Cc.Count + m.Bcc.Count > 0; Show("WrCcRow", copies); Show("WrBccRow", copies); Show("WrMore", !copies); Show("WrQuote", quoted.Length > 0); Ck("WrQuote").IsChecked = true; Ck("WrQuote").Content = m.Kind == LetterKind.Forward ? "Inclure le message transféré" : "Citer le message d'origine";
            var doc = NewDoc(new Thickness(16, 14, 16, 14)); int n; if (m.Kind == LetterKind.Draft) doc.Blocks.AddRange(HtmlView.Build(m.Html, m.Files, false, null, out n)); if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph { Margin = new Thickness(0) }); Rich("WrBody").Document = doc;
            string id; var pick = m.Kind != LetterKind.Draft && store.D.SignOf.TryGetValue(account.Email, out id) ? store.D.Signatures.FirstOrDefault(s => s.Id == id) : null;
            loading = true; var l = new List<Choice<Signature>> { C<Signature>("Sans signature", null) }; l.AddRange(store.D.Signatures.Select(s => C(s.Name, s))); Cb("WrSign").ItemsSource = l; Cb("WrSign").SelectedItem = l.First(x => x.Value == pick); loading = false; PutSign(l.First(x => x.Value == pick));
            Ck("WrSeal").IsChecked = realStore.D.Prefs.Seal; Pane("PoWrite"); clean = Stamp(); WriteInfo(); if (m.To.Count == 0) Box("WrTo").Focus(); else { Rich("WrBody").CaretPosition = doc.ContentStart; Rich("WrBody").Focus(); }
            LoadPeople();
        }

        void PutSign(Choice<Signature> c)
        {
            var d = Rich("WrBody").Document; bool was = Stamp() == clean; foreach (var s in d.Blocks.OfType<Section>().Where(x => x.Tag as string == "signature").ToList()) d.Blocks.Remove(s);
            if (c != null && c.Value != null) { int n; var s = new Section { Tag = "signature" }; s.Blocks.Add(new Paragraph { Margin = new Thickness(0) }); s.Blocks.AddRange(HtmlView.Build(c.Value.Html, null, false, null, out n)); d.Blocks.Add(s); }
            if (d.Blocks.Count == 0 || d.Blocks.FirstBlock is Section) { var p = new Paragraph { Margin = new Thickness(0) }; if (d.Blocks.Count == 0) d.Blocks.Add(p); else d.Blocks.InsertBefore(d.Blocks.FirstBlock, p); }
            if (was) clean = Stamp();
        }

        void WriteInfo() { long n = joined.Sum(f => f.Size); Show("WrFiles", joined.Count > 0); Txt("WrInfo").Text = joined.Count == 0 ? "" : Labels.N(joined.Count, "pièce jointe", "pièces jointes") + ", " + new Attachment { Size = n }.SizeLabel; }

        async Task Join(string[] paths)
        {
            string no = null; foreach (var p in paths.Where(File.Exists)) { long n = new FileInfo(p).Length; if (joined.Sum(f => f.Size) + n > Courier.MaxFiles) { no = System.IO.Path.GetFileName(p); break; } if (!joined.Any(f => f.Path == p)) joined.Add(new Attachment { Name = System.IO.Path.GetFileName(p), Path = p, Size = n, Type = Attachment.TypeOf(p) }); }
            WriteInfo(); if (no != null) await Tell("Fichiers trop lourds", "« " + no + " » dépasse la limite de 25 Mo par message. Envoie-le en plusieurs fois, ou par un service de partage.");
        }

        Outgoing Collect(string seal = "")
        {
            var m = draft; m.To = Courier.Parse(Box("WrTo").Text); m.Cc = Courier.Parse(Box("WrCc").Text); m.Bcc = Courier.Parse(Box("WrBcc").Text); m.Subject = Box("WrSubject").Text.Trim(); bool cite = quote.Length > 0 && Ck("WrQuote").IsChecked == true;
            m.Html = HtmlView.Write(Rich("WrBody").Document.Blocks) + seal + (cite ? quote : ""); m.Files = joined.Concat(m.Files.Where(f => f.Inline && m.Html.IndexOf("cid:" + f.Cid, StringComparison.OrdinalIgnoreCase) >= 0)).ToList(); Courier.Embed(m); return m;
        }

        async Task SendLetter()
        {
            if (sending || draft == null) return; Outgoing m; string bad = null; m = null;
            try { m = Collect(); if (!m.Everyone.Any()) bad = "Ajoute au moins un destinataire dans « À »."; } catch (MailException e) { bad = e.Message; }
            if (bad != null) { await Tell("Message pas encore prêt", bad); return; }
            var own = new TextRange(Rich("WrBody").Document.ContentStart, Rich("WrBody").Document.ContentEnd).Text;
            if (m.Subject.Length == 0 && !await Ask("Envoyer sans objet ?", "Ton message n'a pas d'objet. Il risque d'être moins bien repéré.", "Envoyer sans objet")) return;
            if (joined.Count == 0 && Regex.IsMatch(own, @"ci[- ]joint|pi[èe]ces? jointes?|en pj\b", RegexOptions.IgnoreCase) && !await Ask("Pièce jointe oubliée ?", "Tu parles d'une pièce jointe, mais il n'y en a pas.", "Envoyer sans")) return;
            if (Ck("WrSeal").IsChecked == true)
            {
                string why = null; var got = Checkup.Unavailable; sending = true; F<Grid>("PoWrite").IsEnabled = false; Txt("WrInfo").Text = "Vérification par l'antivirus…"; var files = m.Files.ToList(); var html = m.Html;
                try { got = await Task.Run(() => Shield.Run(html, files, out why)); } finally { sending = false; F<Grid>("PoWrite").IsEnabled = true; WriteInfo(); }
                if (got == Checkup.Threat) { await Tell("Message non envoyé", why + "\n\nRetire le fichier concerné avant d'envoyer."); return; }
                // La mention n'est jamais ajoutee sans un controle reussi.
                if (got == Checkup.Clean) m = Collect(Shield.Seal(files.Count(f => !f.Inline), DateTime.Now)); else if (!await Ask("Vérification impossible", why + "\n\nLe message peut partir sans la mention antivirus.", "Envoyer sans la mention")) return;
            }
            await Post(m, true);
        }

        async Task SaveLetter()
        {
            if (sending || draft == null) return; Outgoing m = null; string bad = null; try { m = Collect(); } catch (MailException e) { bad = e.Message; }
            if (bad != null) { await Tell("Brouillon pas enregistré", bad); return; } await Post(m, false);
        }

        async Task Post(Outgoing m, bool send)
        {
            var d = desk; string error = null, note = null; sending = true; F<Grid>("PoWrite").IsEnabled = false; Advance("WrBar", 5); Txt("WrInfo").Text = send ? "Envoi…" : "Enregistrement…"; var p = new Progress<double>(x => { if (sending) Advance("WrBar", x); });
            try { await Task.Run(() => { if (send) note = Courier.Send(d, m, p); else Courier.Draft(d, m); }); } catch (OperationCanceledException) { error = "Opération interrompue."; } catch (Exception e) { Log.Error(send ? "Envoi d'un message" : "Enregistrement d'un brouillon", e); error = e is MailException || e is IOException ? e.Message : e.GetType().Name + " : " + e.Message; }
            sending = false; F<Grid>("PoWrite").IsEnabled = true; Arrive("WrBar"); WriteInfo(); if (error == null) Log.Note((send ? "Message envoyé" : "Brouillon enregistré") + (note != null ? ", avec une réserve : " + note : "")); if (error != null) { await Tell(send ? "Envoi impossible" : "Brouillon pas enregistré", error); return; }
            CloseLetter(); if (note != null) await Tell("Message envoyé, avec une réserve", note);
            if (box != null && (box.Folder.Role == FolderRole.Drafts || box.Folder.Role == FolderRole.Sent)) await LoadBox(false); Txt("PoInfo").Text = send ? "Message envoyé." : "Brouillon enregistré.";
        }

        void CloseLetter() { draft = null; quote = clean = ""; joined.Clear(); F<Popup>("WrHelp").IsOpen = false; Pane("PoList"); }

        // ------------------------------------------------------------ Destinataires deja connus

        async void LoadPeople()
        {
            if (people.Count > 0 || desk == null) return; var d = desk; var sent = Role(FolderRole.Sent); var l = new List<Address>();
            if (sent != null) try { await d.Do(c => { c.Open(sent.Raw, true); foreach (var m in c.Fetch(c.Newest(c.Search("ALL")).Take(150).ToList(), "BODY.PEEK[HEADER.FIELDS (TO CC SUBJECT)]")) { var h = Headers.Parse(m.Data); l.AddRange(Mime.Addresses(h["To"])); l.AddRange(Mime.Addresses(h["Cc"])); } return 0; }); } catch (MailException) { } catch (OperationCanceledException) { return; }
            if (d != desk) return; l.AddRange(notes.Where(n => !n.Outbound && !Regex.IsMatch(n.From.Email, @"no-?reply|ne-?pas-?repondre|notification|newsletter", RegexOptions.IgnoreCase)).Select(n => n.From));
            people = l.Where(a => a.Email.Contains("@") && !Me(a)).GroupBy(a => a.Email.ToLowerInvariant()).OrderByDescending(g => g.Count()).Select(g => g.FirstOrDefault(a => a.Name.Length > 0) ?? g.First()).ToList();
        }

        static int Start(TextBox t) { return t.Text.LastIndexOfAny(new[] { ';', ',' }, Math.Max(0, t.CaretIndex - 1), Math.Max(0, Math.Min(t.CaretIndex, t.Text.Length))) + 1; }

        void Suggest(TextBox t)
        {
            var pop = F<Popup>("WrHelp"); if (!t.IsKeyboardFocused) { pop.IsOpen = false; return; } int s = Start(t); var q = t.Text.Substring(s, Math.Max(0, t.CaretIndex - s)).Trim(); if (q.Length < 2) { pop.IsOpen = false; return; }
            var ci = System.Globalization.CultureInfo.CurrentCulture.CompareInfo; const System.Globalization.CompareOptions soft = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
            var hit = people.Where(a => ci.IndexOf(a.Email, q, soft) >= 0 || ci.IndexOf(a.Name, q, soft) >= 0).Take(6).Select(a => C(a.Name.Length > 0 ? a.Name + "  ·  " + a.Email : a.Email, a)).ToList();
            asking = t; Lb("WrPeople").ItemsSource = hit; Lb("WrPeople").SelectedIndex = 0; pop.PlacementTarget = t; pop.IsOpen = hit.Count > 0;
        }

        void PickPerson()
        {
            var c = Lb("WrPeople").SelectedItem as Choice<Address>; F<Popup>("WrHelp").IsOpen = false; if (c == null || asking == null) return; int s = Start(asking); var head = asking.Text.Substring(0, s).TrimEnd(); var tail = asking.Text.Substring(Math.Max(s, asking.CaretIndex)).TrimStart();
            var add = (head.Length > 0 ? head + " " : "") + Courier.Show(new[] { c.Value }) + "; "; asking.Text = add + tail; asking.CaretIndex = add.Length; F<Popup>("WrHelp").IsOpen = false; asking.Focus();
        }

        // ------------------------------------------------------------ Signatures

        void ShowSigns(Signature s)
        {
            loading = true; Lb("Signs").ItemsSource = store.D.Signatures.ToList(); Lb("Signs").SelectedItem = s; loading = false; sign = s; Show("SgEdit", s != null); Show("SgNone", s == null); bool imap = account != null && !account.Outlook; Show("SgWho", imap); Box("SgMe").Text = account == null ? "" : account.DisplayName ?? "";
            if (s == null) return; string id; Box("SgName").Text = s.Name; Ck("SgUse").IsChecked = store.D.SignOf.TryGetValue(account.Email, out id) && id == s.Id; Txt("SgUseText").Text = "L'ajouter à chaque nouveau message de " + account.Email; Txt("SgInfo").Text = "";
            int n; var d = NewDoc(new Thickness(16, 14, 16, 14)); d.Blocks.AddRange(HtmlView.Build(s.Html ?? "", null, false, null, out n)); if (d.Blocks.Count == 0) d.Blocks.Add(new Paragraph { Margin = new Thickness(0) }); Rich("SgBody").Document = d;
        }

        static readonly double[] Sizes = { 12, 14, 16, 18, 20, 24, 28 };

        /// <summary>Taille du texte selectionne, ou de celui qui va etre ecrit. La liste suit le curseur.</summary>
        void WireSize(string list, string body)
        {
            Fill(list, Sizes.Select(x => C(x.ToString("0"), x)).ToArray()); Set(list, 14.0); bool follow = false; var r = Rich(body);
            Cb(list).SelectionChanged += (o, e) => { if (follow || Cb(list).SelectedItem == null) return; r.Focus(); r.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, Get<double>(list)); };
            r.SelectionChanged += (o, e) => { var v = r.Selection.GetPropertyValue(TextElement.FontSizeProperty); follow = true; if (v is double) Set(list, Sizes.OrderBy(x => Math.Abs(x - (double)v)).First()); else Cb(list).SelectedItem = null; follow = false; };
        }

        Image picture;
        static IEnumerable<Inline> Deep(IEnumerable<Inline> l) { return l.SelectMany(i => i is Span ? Deep(((Span)i).Inlines) : new[] { i }); }
        static IEnumerable<Inline> Deep(IEnumerable<Block> l) { return l.SelectMany(b => b is Paragraph ? Deep(((Paragraph)b).Inlines) : b is Section ? Deep(((Section)b).Blocks) : b is List ? ((List)b).ListItems.SelectMany(x => Deep(x.Blocks)) : new Inline[0]); }

        /// <summary>L'image reglee : celle cliquee, sinon la derniere ajoutee.</summary>
        void ShowPicture()
        {
            var l = Deep(Rich("SgBody").Document.Blocks).OfType<InlineUIContainer>().Select(x => x.Child).OfType<Image>().ToList(); if (!l.Contains(picture)) picture = l.LastOrDefault();
            Show("SgPicBox", picture != null); if (picture != null) Txt("SgPicText").Text = (int)picture.MaxWidth + " px";
        }

        void SizePicture(double by)
        {
            if (picture == null) return; double w = Math.Round(Math.Max(32, Math.Min(480, picture.MaxWidth * by))); picture.MaxWidth = w; picture.StretchDirection = StretchDirection.Both; picture.Width = w;
            picture.Tag = Regex.Replace((string)picture.Tag, "\" (width=\"\\d+\" )?alt=", "\" width=\"" + w + "\" alt="); ShowPicture(); KeepSign();
        }

        async Task AddPicture(string path)
        {
            byte[] data = null; string type = null; double w = 0; string error = null;
            try
            {
                await Task.Run(() =>
                {
                    if (new FileInfo(path).Length > 30000000) throw new IOException("L'image dépasse 30 Mo.");
                    BitmapSource b; using (var f = File.OpenRead(path)) b = BitmapDecoder.Create(f, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
                    // Deux fois la taille affichee : net aussi sur les ecrans haute definition, sans alourdir chaque message.
                    if (b.PixelWidth > 640) b = new TransformedBitmap(b, new ScaleTransform(640.0 / b.PixelWidth, 640.0 / b.PixelWidth)); w = Math.Min(200, b.PixelWidth);
                    BitmapEncoder p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(b)); using (var m = new MemoryStream()) { p.Save(m); data = m.ToArray(); type = "image/png"; }
                    if (data.Length > 250000)
                    {
                        // Fond blanc sous les zones transparentes, que le JPEG ne sait pas garder.
                        var v = new DrawingVisual(); using (var d = v.RenderOpen()) { var all = new Rect(0, 0, b.PixelWidth, b.PixelHeight); d.DrawRectangle(Brushes.White, null, all); d.DrawImage(b, all); }
                        var t = new RenderTargetBitmap(b.PixelWidth, b.PixelHeight, 96, 96, PixelFormats.Pbgra32); t.Render(v); var j = new JpegBitmapEncoder { QualityLevel = 90 }; j.Frames.Add(BitmapFrame.Create(t)); using (var m = new MemoryStream()) { j.Save(m); if (m.Length < data.Length) { data = m.ToArray(); type = "image/jpeg"; } }
                    }
                });
            }
            catch (Exception e) { Log.Error("Image de signature", e); error = e is NotSupportedException || e is FileFormatException ? "Ce fichier n'est pas une image lisible." : e.Message; }
            if (error != null) { await Tell("Image impossible à ajouter", error); return; }
            int n; var made = Deep(HtmlView.Build("<img src=\"data:" + type + ";base64," + Convert.ToBase64String(data) + "\" width=\"" + (int)w + "\" alt=\"\">", null, false, null, out n)).OfType<InlineUIContainer>().FirstOrDefault(); if (made == null) { await Tell("Image impossible à ajouter", "Ce fichier n'est pas une image lisible."); return; }
            var r = Rich("SgBody"); var img = made.Child; made.Child = null; var line = r.CaretPosition.Paragraph;
            // Sous le texte deja ecrit, pas a cote.
            if (line != null && new TextRange(line.ContentStart, line.ContentEnd).Text.Trim().Length > 0) r.CaretPosition = r.CaretPosition.InsertParagraphBreak(); r.CaretPosition = new InlineUIContainer(img, r.CaretPosition.GetInsertionPosition(LogicalDirection.Forward)).ElementEnd; picture = (Image)img; ShowPicture(); r.Focus(); KeepSign();
        }

        void KeepSign()
        {
            if (sign == null || !F<FrameworkElement>("SgEdit").IsVisible || !store.D.Signatures.Contains(sign)) return; var h = HtmlView.Write(Rich("SgBody").Document.Blocks); var n = Box("SgName").Text.Trim(); if (n.Length == 0) n = sign.Name;
            if (h == sign.Html && n == sign.Name) return; bool named = n != sign.Name; sign.Html = h; sign.Name = n; store.Save(); if (named) Lb("Signs").Items.Refresh(); Txt("SgInfo").Text = "Enregistré automatiquement.";
        }

        void SaveSign()
        {
            if (sign == null) return; sign.Name = Box("SgName").Text.Trim().Length > 0 ? Box("SgName").Text.Trim() : "Sans nom"; sign.Html = HtmlView.Write(Rich("SgBody").Document.Blocks); string id;
            if (Ck("SgUse").IsChecked == true) store.D.SignOf[account.Email] = sign.Id; else if (store.D.SignOf.TryGetValue(account.Email, out id) && id == sign.Id) store.D.SignOf.Remove(account.Email);
            account.DisplayName = Regex.Replace(Box("SgMe").Text, @"[\x00-\x1F<>""]", " ").Trim(); store.Save(); ShowSigns(sign); Txt("SgInfo").Text = "Signature enregistrée.";
        }
    }
}
