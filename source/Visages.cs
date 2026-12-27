// Clear Mail - pastille de chaque expediteur : logo officiel, initiale, ou alerte.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TriMail
{
    public class Face : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public string Letter { get; set; }
        public string Kind { get; set; }
        public string Tip { get; set; }
        ImageSource logo;
        public ImageSource Logo { get { return logo; } set { logo = value; var h = PropertyChanged; if (h != null) { h(this, new PropertyChangedEventArgs("Logo")); h(this, new PropertyChangedEventArgs("HasLogo")); } } }
        public bool HasLogo { get { return logo != null; } }
    }

    /// <summary>
    /// Le logo vient directement du site de la marque, jamais d'un annuaire tiers ni du mail lui-meme, et seulement si
    /// l'expediteur est authentifie. Le site d'un expediteur suspect n'est jamais contacte.
    /// </summary>
    public static class Faces
    {
        public static bool On; public static string Dir;
        static readonly Dictionary<string, Face> faces = new Dictionary<string, Face>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Task<ImageSource>> logos = new Dictionary<string, Task<ImageSource>>(StringComparer.OrdinalIgnoreCase);
        static readonly SemaphoreSlim gate = new SemaphoreSlim(4);
        static readonly Dictionary<string, string> Site = new Dictionary<string, string> { { "facebookmail.com", "facebook.com" }, { "metamail.com", "meta.com" }, { "amazonses.com", "amazon.com" }, { "notif-laposte.info", "laposte.fr" }, { "googlemail.com", "google.com" } };

        public static void Reset() { faces.Clear(); logos.Clear(); }

        public static object For(string email, string name, Genuine g)
        {
            Face f; var key = g + "|" + email + "|" + name; if (faces.TryGetValue(key, out f)) return f; if (faces.Count > 5000) faces.Clear();
            var dom = email.Substring(email.LastIndexOf('@') + 1).ToLowerInvariant(); var c = (name.Length > 0 ? name : email).FirstOrDefault(char.IsLetterOrDigit);
            f = faces[key] = new Face { Letter = g == Genuine.Fake ? "\uE7BA" : c == 0 ? "?" : char.ToUpper(c).ToString(), Kind = g.ToString(), Tip = g == Genuine.Fake ? "Faux expéditeur probable : ne clique sur aucun lien" : g == Genuine.Real ? "Expéditeur vérifié : le message vient bien de " + dom : "Authenticité non confirmée" };
            if (On && g == Genuine.Real && dom.Length > 0 && !Classifier.IsFreeMail(dom) && !dom.EndsWith(".example") && !dom.StartsWith("exemple.")) Fill(f, Classifier.OrgDomain(dom));
            return f;
        }

        static async void Fill(Face f, string dom)
        {
            string site; if (Site.TryGetValue(dom, out site)) dom = site; Task<ImageSource> t; if (!logos.TryGetValue(dom, out t)) logos[dom] = t = Task.Run(() => Load(dom));
            var i = await t; if (i != null) f.Logo = i;
        }

        static string FileOf(string dom) { using (var sha = SHA256.Create()) return Path.Combine(Dir, BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(dom)), 0, 12).Replace("-", "") + ".png"); }

        public static async Task<ImageSource> Load(string dom)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var file = Dir == null ? null : FileOf(dom);
                // Un site sans logo n'est redemande qu'au bout d'un mois.
                if (file != null && File.Exists(file) && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-30)) { var b = File.ReadAllBytes(file); return b.Length == 0 ? null : Decode(b); }
                bool reached = false; BitmapSource got = null;
                foreach (var host in new[] { "www." + dom, dom })
                {
                    Uri at = null; var page = await Get(new Uri("https://" + host + "/"), 400000, true, u => at = u).ConfigureAwait(false); if (at != null) reached = true;
                    if (at == null) continue;
                    foreach (var u in Links(page == null ? "" : Encoding.UTF8.GetString(page), at)) { var b = await Get(u, 600000, false, null).ConfigureAwait(false); got = b == null ? null : Decode(b); if (got != null) break; }
                    if (got != null) break;
                }
                if (file != null && (reached || got != null)) { Directory.CreateDirectory(Dir); File.WriteAllBytes(file, got == null ? new byte[0] : Png(got)); }
                return got;
            }
            catch (Exception e) { if (e is HttpRequestException || e is OperationCanceledException || e is IOException || e is UnauthorizedAccessException || e is UriFormatException || e is RegexMatchTimeoutException) return null; throw; }
            finally { gate.Release(); }
        }

        /// <summary>Icones annoncees par la page, la plus nette d'abord, puis les emplacements habituels.</summary>
        public static List<Uri> Links(string html, Uri page)
        {
            var l = new List<KeyValuePair<int, Uri>>();
            foreach (Match m in Regex.Matches(html, @"<link\b[^>]{0,600}>", RegexOptions.IgnoreCase))
            {
                Func<string, string> at = n => { var x = Regex.Match(m.Value, @"\b" + n + @"\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase); return WebUtility.HtmlDecode(x.Groups[1].Value + x.Groups[2].Value + x.Groups[3].Value); };
                var rel = at("rel").ToLowerInvariant(); Uri u; if (!Regex.IsMatch(rel, @"(^|\s)(icon|apple-touch-icon(-precomposed)?)(\s|$)") || !Uri.TryCreate(page, at("href"), out u) || u.Scheme != "https" || u.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) continue;
                int size; int.TryParse(Regex.Match(at("sizes"), @"^\d+").Value, out size); if (rel.Contains("apple")) size = Math.Max(size, 120); l.Add(new KeyValuePair<int, Uri>(size > 256 ? 40 : size, u));
            }
            return l.OrderByDescending(x => x.Key).Select(x => x.Value).Take(3).Concat(new[] { new Uri(page, "/apple-touch-icon.png"), new Uri(page, "/favicon.ico") }).Distinct().ToList();
        }

        /// <summary>Lecture limitee, en https seulement, sans temoin de connexion, jamais vers le reseau local.</summary>
        static async Task<byte[]> Get(Uri u, int max, bool cut, Action<Uri> final)
        {
            using (var h = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
            using (var http = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(8) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ClearMail"); http.DefaultRequestHeaders.Accept.ParseAdd("text/html,image/png,image/*,*/*");
                for (int hop = 0; hop < 5; hop++)
                {
                    if (u.Scheme != "https") return null; IPAddress[] ips; try { ips = await Dns.GetHostAddressesAsync(u.DnsSafeHost).ConfigureAwait(false); } catch (System.Net.Sockets.SocketException) { return null; } if (ips.Length == 0 || ips.Any(Engine.IsPrivate)) return null;
                    try
                    {
                        using (var r = await http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                        {
                            int code = (int)r.StatusCode; if (code >= 300 && code < 400 && r.Headers.Location != null) { u = new Uri(u, r.Headers.Location); continue; }
                            if (final != null) final(u); if (!r.IsSuccessStatusCode) return null;
                            using (var s = await r.Content.ReadAsStreamAsync().ConfigureAwait(false)) using (var o = new MemoryStream()) { var b = new byte[16384]; int n; while ((n = await s.ReadAsync(b, 0, b.Length).ConfigureAwait(false)) > 0) { o.Write(b, 0, n); if (o.Length > max) { if (cut) break; return null; } } return o.ToArray(); }
                        }
                    }
                    catch (HttpRequestException) { return null; } catch (OperationCanceledException) { return null; } catch (IOException) { return null; }
                }
                return null;
            }
        }

        static BitmapSource Decode(byte[] b)
        {
            try
            {
                var d = BitmapDecoder.Create(new MemoryStream(b), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad); var f = d.Frames.OrderBy(x => x.PixelWidth).ToList(); BitmapSource x64 = f.FirstOrDefault(x => x.PixelWidth >= 64) ?? f.Last();
                if (x64.PixelWidth < 16 || x64.PixelHeight < 16 || x64.PixelWidth > 2000) return null; if (x64.PixelWidth > 128) x64 = new TransformedBitmap(x64, new ScaleTransform(128.0 / x64.PixelWidth, 128.0 / x64.PixelWidth));
                x64 = new FormatConvertedBitmap(x64, PixelFormats.Bgra32, null, 0); x64 = new WriteableBitmap(x64); x64.Freeze(); return x64;
            }
            catch (Exception e) { if (e is NotSupportedException || e is FileFormatException || e is ArgumentException || e is IOException || e is OverflowException || e is InvalidOperationException || e is System.Runtime.InteropServices.COMException) return null; throw; }
        }
        static byte[] Png(BitmapSource s) { var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(s)); using (var m = new MemoryStream()) { e.Save(m); return m.ToArray(); } }
    }
}