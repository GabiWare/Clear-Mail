// Clear Mail - analyse, application du tri, annulation et desabonnement.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Runtime;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TriMail
{
    public class MailItem : INotifyPropertyChanged
    {
        public override string ToString() { return Subject; }
        public event PropertyChangedEventHandler PropertyChanged;
        public Folder Folder;
        public uint Uid;
        public string MessageId = "";
        public Address From = new Address();
        public DateTime Date;
        public bool Seen, Flagged, Answered;
        public Verdict Auto;        // classement automatique
        public Verdict Verdict;     // apres application des regles
        public bool HasUnsub;
        public bool Safe;           // cas sur, ou tranche par l'utilisateur
        public string Subject { get; set; }

        Category category; MailAction action; bool selected;
        public Category Category { get { return category; } set { category = value; Changed("CategoryLabel", "CategoryKey", "IsMistake"); } }
        public MailAction Action { get { return action; } set { action = value; Changed("ActionLabel", "HasAction", "IsMistake"); if (value == MailAction.None) Selected = false; } }
        public bool Selected { get { return selected; } set { selected = value && action != MailAction.None; Changed("Selected", "Ticked"); } }
        bool given;
        /// <summary>La case de la ligne. Cocher un message sans action propose la plus naturelle : le jeter, ou le recuperer s'il est deja jete.</summary>
        public bool Ticked
        {
            get { return selected; }
            set
            {
                if (value && action == MailAction.None) { Action = Folder.Role == FolderRole.Trash ? MailAction.Inbox : MailAction.Trash; given = true; }
                Selected = value;
                if (!value && given) { given = false; Action = MailAction.None; }
            }
        }

        void Changed(params string[] names) { var h = PropertyChanged; if (h != null) foreach (var n in names) h(this, new PropertyChangedEventArgs(n)); }

        public bool HasAction { get { return action != MailAction.None; } }
        public bool IsMistake { get { return action == MailAction.Inbox; } }
        public string FromLabel { get { return From.Name.Length > 0 ? From.Name : From.Email.Length > 0 ? From.Email : "(inconnu)"; } }
        public string FolderLabel { get { return Folder.Label; } }
        public object Face { get { return Look.Of(From.Email, From.Name, Look.Judge(this)); } }
        public string DateLabel { get { return Date == DateTime.MinValue ? "" : Date.Year == DateTime.Now.Year ? Date.ToString("d MMM") : Date.ToString("MMM yyyy"); } }
        public string CategoryKey { get { return category.ToString(); } }
        public string CategoryLabel { get { return Labels.Of(category); } }
        public string ActionLabel { get { return Labels.Of(action); } }

        /// <summary>Applique un verdict et l'action qui en decoule.</summary>
        public void Judge(Verdict auto, Context ctx) { Auto = auto; Set(Classifier.WithRules(auto, From.Email, ctx)); }

        public void Set(Verdict v)
        {
            Verdict = v; bool sure;
            var a = Classifier.Propose(v, Folder.Role, Seen, out sure);
            Category = v.Category; Action = a; Selected = sure; Safe = Plan.Sure(this);
        }
    }

    public enum Bucket { Toss, Verify, Keep, Trash }

    /// <summary>Range chaque message dans une seule des quatre vues : a jeter, a verifier, a garder, corbeille.</summary>
    public static class Plan
    {
        /// <summary>Assez sur pour etre coche d'avance. Un peu moins strict que le passage automatique, car l'utilisateur valide.</summary>
        public static bool Sure(MailItem i)
        {
            if (AutoClean.Sure(i)) return true;
            var v = i.Verdict;
            return i.Selected && !i.Flagged && !v.Contact && (v.Category == Category.Phishing || (v.Category == Category.Expired && !v.AuthFail));
        }

        static bool Bad(Category c) { return c == Category.Phishing || c == Category.Promo || c == Category.Expired; }

        /// <summary>Decoche les cas incertains, et propose de vider les indesirables reconnus comme tels.</summary>
        public static void Adopt(MailItem i, bool tossed = false)
        {
            // Un message mis a l'abri y reste, sauf si une de tes regles le vise.
            if (i.Folder.IsShelter && !i.Verdict.ByRule) { i.Action = MailAction.None; i.Safe = true; return; }
            if (tossed && i.IsMistake) { i.Action = MailAction.None; return; }
            // Une arnaque reconnue part directement a la corbeille : pas de second passage par les indesirables.
            if (i.Action == MailAction.Junk) i.Action = MailAction.Trash;
            if (i.Folder.Role == FolderRole.Junk && i.Action == MailAction.None && Bad(i.Category))
            {
                // Une arnaque seulement probable peut etre un vrai message : a verifier.
                i.Action = MailAction.Trash; i.Selected = i.Safe = !i.Flagged && (i.Category != Category.Phishing || i.Verdict.Phish >= 6 || i.Verdict.ByRule);
            }
            else if (!i.Safe && (i.Action == MailAction.Trash || i.Action == MailAction.Junk)) i.Selected = false;
        }

        public static Bucket Of(MailItem i)
        {
            if (i.IsMistake) return i.Selected ? Bucket.Keep : Bucket.Verify;
            if (i.Folder.Role == FolderRole.Trash) return Bucket.Trash;
            if (i.HasAction) return i.Safe || i.Selected ? Bucket.Toss : Bucket.Verify;
            // Un message sans danger apparent reste dans les indesirables : a l'utilisateur de dire s'il le veut.
            return !i.Safe && (i.Category == Category.Doubt || i.Folder.Role == FolderRole.Junk) ? Bucket.Verify : Bucket.Keep;
        }

        public static void Toss(MailItem i)
        {
            if (i.Folder.Role == FolderRole.Trash) { i.Action = MailAction.None; return; }
            if (i.Action != MailAction.Junk) i.Action = MailAction.Trash;
            i.Selected = i.Safe = true;
        }

        public static void Keep(MailItem i)
        {
            bool lost = i.Folder.Role == FolderRole.Trash || i.Folder.Role == FolderRole.Junk;
            if (i.Category != Category.Essential && i.Category != Category.Purchase) i.Category = Category.Essential;
            i.Action = lost ? MailAction.Inbox : MailAction.None; i.Selected = lost; i.Safe = true;
        }
    }

    /// <summary>Une ligne de la vue par expediteur : ses messages dans le filtre affiche.</summary>
    public class SenderGroup : INotifyPropertyChanged
    {
        public override string ToString() { return Email; }
        public event PropertyChangedEventHandler PropertyChanged;
        public string Email { get; set; }
        public Bucket Where;
        public List<MailItem> Items = new List<MailItem>();
        public Func<string, Subscription> Lookup;
        public Subscription Sub { get { return Email.Length == 0 || Lookup == null ? null : Lookup(Email); } }
        public string Name { get { return Items[0].FromLabel; } }
        public string EmailLabel { get { return Email.Length > 0 ? Email : "adresse illisible"; } }
        public string CountLabel { get { return Labels.N(Items.Count, "message", "messages"); } }
        public object Face { get { return Look.Of(Email, Items[0].From.Name, Look.Judge(Items)); } }
        public string DateLabel { get { return Items[0].DateLabel; } }
        int Checked { get { return Items.Count(i => i.Selected); } }
        /// <summary>Sous le nombre de messages : la date, ou combien sont coches quand ils ne le sont pas tous.</summary>
        public string NoteLabel { get { return Checked > 0 && Checked < Items.Count ? Checked.ToString("N0") + (Checked > 1 ? " cochés" : " coché") : DateLabel; } }
        public bool Ticked { get { return Items.All(i => i.Selected); } set { foreach (var i in Items) i.Ticked = value; } }
        bool All(MailAction a) { return Items.All(i => i.Selected && i.Action == a); }
        public string State
        {
            get
            {
                if (All(MailAction.Inbox)) return "À récupérer";
                if (Where == Bucket.Trash && Checked == 0) return "";
                if (Checked == Items.Count) return All(MailAction.Junk) ? "À écarter" : Items.Any(i => i.Action == MailAction.Inbox) ? "Mélangé" : "À jeter";
                if (Checked > 0) return Checked.ToString("N0") + " sur " + Items.Count.ToString("N0");
                return Where == Bucket.Keep ? "Gardé" : Where == Bucket.Verify ? "À décider" : "Laissé";
            }
        }
        public string StateKey { get { return Checked > 0 ? All(MailAction.Inbox) ? "Keep" : "Toss" : Where == Bucket.Verify ? "Ask" : Where == Bucket.Keep ? "Keep" : ""; } }
        public string KeepLabel { get { return Items.All(i => i.Folder.Role == FolderRole.Trash || i.Folder.Role == FolderRole.Junk) ? "Récupérer" : "Garder"; } }
        public bool CanKeep { get { return Where != Bucket.Keep || Checked > 0; } }
        /// <summary>Un expediteur garde peut avoir son dossier. Souvent : il revient assez pour que ce soit utile.</summary>
        public bool CanFile { get { return Where == Bucket.Keep && Checked == 0 && Email.IndexOf('@') > 0; } }
        public bool Often { get { return CanFile && Items.Count >= 5; } }
        public bool CanToss { get { return Where != Bucket.Trash && !(Checked == Items.Count && !Items.Any(i => i.Action == MailAction.Inbox)); } }
        public bool CanLeave { get { var s = Sub; return s != null && !s.Done && !s.Blocked && Where != Bucket.Trash; } }
        public string LeaveLabel { get { var s = Sub; return s != null && s.CanOpen ? "Ouvrir la page" : "Se désabonner"; } }
        public string Mix { get { return string.Join(", ", Items.GroupBy(i => i.Category).OrderByDescending(g => g.Count()).Select(g => Labels.N(g.Count(), Labels.Of(g.Key).ToLower(), Labels.Many(g.Key)))); } }
        public string Places { get { return string.Join(", ", Items.GroupBy(i => i.FolderLabel).OrderByDescending(g => g.Count()).Select(g => g.Key)); } }
        public List<MailItem> Recent { get { return Items.Take(50).ToList(); } }
        public void Refresh() { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs("")); }

        /// <summary>items du plus recent au plus ancien.</summary>
        public static List<SenderGroup> Of(IEnumerable<MailItem> items, Bucket where, Func<string, Subscription> lookup)
        {
            return items.GroupBy(i => i.From.Email, StringComparer.OrdinalIgnoreCase).Select(g => new SenderGroup { Email = g.Key, Where = where, Items = g.ToList(), Lookup = lookup }).OrderByDescending(g => g.Items.Count).ThenByDescending(g => g.Items[0].Date).ToList();
        }
    }

    public static class Labels
    {
        public static string Many(Category c) { return c == Category.Promo ? "publicités" : c == Category.Phishing ? "arnaques" : c == Category.Expired ? "périmés" : c == Category.Purchase ? "achats" : c == Category.Doubt ? "à vérifier" : "essentiels"; }

        public static string Of(Category c) { return c == Category.Phishing ? "Hameçonnage" : c == Category.Promo ? "Publicité" : c == Category.Doubt ? "À vérifier" : c == Category.Expired ? "Périmé" : c == Category.Purchase ? "Achat" : "Essentiel"; }
        public static string Of(MailAction a) { return a == MailAction.Trash ? "Corbeille" : a == MailAction.Junk ? "Indésirables" : a == MailAction.Inbox ? "Réception" : "Laisser"; }
        public static string N(int n, string one, string many) { return n.ToString("N0") + " " + (n > 1 ? many : one); }
    }

    public enum UnsubMethod { OneClick, Mail, Web, InMail }

    public class Subscription : INotifyPropertyChanged
    {
        public override string ToString() { return Email; }
        public event PropertyChangedEventHandler PropertyChanged;
        public string Email { get; set; }
        public string Name { get; set; }
        public int Count { get; set; }
        public DateTime Last;
        public UnsubMethod Method;
        public string Target, MailTarget;
        /// <summary>Messages recents ou chercher le lien, quand l'expediteur n'en annonce pas.</summary>
        public List<MailItem> Samples = new List<MailItem>();
        bool selected; string status = "";
        public bool Selected { get { return selected; } set { selected = value && CanSelect; Changed("Selected"); } }
        public string Status { get { return status; } set { status = value; Changed("Status", "Done", "Failed", "CanSelect", "ButtonLabel", "CanOpen", "CanBlock"); } }
        public bool Done { get; set; }
        public bool Failed { get; set; }
        public bool Blocked { get; set; }
        /// <summary>Ecrit encore plus d'une semaine apres le desabonnement.</summary>
        public bool Insists { get; set; }
        public Genuine Truth; public object Face { get { return Look.Of(Email, Name, Truth); } }
        public bool CanSelect { get { return !Done && !Blocked; } }
        public bool IsWeb { get { return Method == UnsubMethod.Web || Method == UnsubMethod.InMail; } }
        public bool CanOpen { get { return IsWeb || (Failed && Method == UnsubMethod.OneClick); } }
        public bool CanBlock { get { return !Blocked && !Done; } }
        public string ButtonLabel { get { return Done ? "Rouvrir" : "Ouvrir la page"; } }
        public string CountLabel { get { return Labels.N(Count, "message", "messages"); } }
        public string MethodLabel { get { return Method == UnsubMethod.OneClick ? "Automatique" : Method == UnsubMethod.Mail ? "Par mail" : Method == UnsubMethod.InMail ? "Lien dans le mail" : "Page web"; } }
        void Changed(params string[] names) { var h = PropertyChanged; if (h != null) foreach (var n in names) h(this, new PropertyChangedEventArgs(n)); }
    }

    /// <summary>Regle conseillee, avec sa raison en clair.</summary>
    public class RuleTip
    {
        public override string ToString() { return Title; }
        public string Pattern { get; set; }
        public Category Category { get; set; }
        public string Title { get; set; }
        public string Why { get; set; }
        public int Count; public bool Voted;
        public string Icon { get { return Category == Category.Promo ? "\uE74D" : "\uE73E"; } }
        public string Kind { get { return Category.ToString(); } }
    }

    public enum FollowState { Insists, Waiting, Quiet, Blocked }

    /// <summary>Une liste quittee : tient-elle parole ? On lui laisse une semaine ; ensuite, elle est bloquee.</summary>
    public class Followed
    {
        public override string ToString() { return Email; }
        public const int Grace = 7;
        public string Email { get; set; }
        public string Name { get; set; }
        public DateTime When, Latest;
        /// <summary>Publicites recues apres le delai, et messages utiles envoyes par la meme adresse.</summary>
        public int Late, Early, Useful; public Genuine Truth; public object Face { get { return Look.Of(Email, Name, Truth); } }
        public FollowState State;
        public string StateKey { get { return State.ToString(); } }
        public string WhenLabel { get { return When.ToLocalTime().ToString("d MMM yyyy"); } }
        public string CountLabel { get { int n = Late + Early; return n == 0 ? "Rien" : Labels.N(n, "publicité", "publicités"); } }
        /// <summary>Seulement si elle a ecrit depuis : bloquer une liste muette ne sert a rien.</summary>
        public bool CanBlock { get { return State == FollowState.Insists || State == FollowState.Waiting && Early > 0; } }
        public string StateLabel
        {
            get
            {
                if (State == FollowState.Blocked) return "Bloqué";
                if (State == FollowState.Insists) return "T'écrit encore, mais envoie aussi des messages utiles";
                if (State == FollowState.Quiet) return "N'écrit plus";
                int left = Math.Max(1, (int)Math.Ceiling((When.ToLocalTime().AddDays(Grace) - DateTime.Now).TotalDays)); return "Surveillé encore " + Labels.N(left, "jour", "jours");
            }
        }
    }

    public class UnsubInfo { public DateTime Date; public UnsubMethod Method; public string Target, Name, Mail; }

    public class ScanProgress { public int Step; public string Text; public double Percent; }

    public class ScanResult
    {
        public List<MailItem> Items = new List<MailItem>();
        public List<Subscription> Subscriptions = new List<Subscription>();
        public List<Folder> Folders = new List<Folder>();
        /// <summary>Nettoyage d'un seul dossier : Items ne contient que ses messages, All garde les autres pour comparer.</summary>
        public Folder Only; public List<MailItem> All;
        public List<MailItem> Whole { get { return All ?? Items; } }
        public List<string> Skipped = new List<string>();
        public Context Context;
        /// <summary>Dernier lien de desabonnement valable, par expediteur.</summary>
        public Dictionary<string, UnsubInfo> Unsub = new Dictionary<string, UnsubInfo>();
    }

    public static class Engine
    {
        const string Fields = "BODY.PEEK[HEADER.FIELDS (FROM REPLY-TO SUBJECT MESSAGE-ID LIST-UNSUBSCRIBE LIST-UNSUBSCRIBE-POST LIST-ID PRECEDENCE FEEDBACK-ID X-CAMPAIGN-ID X-CSA-COMPLAINTS AUTHENTICATION-RESULTS)]";
        const int Batch = 500;

        public static MailClient Connect(Account a)
        {
            if (a.Outlook) return new OutlookClient(a.Email);
            var c = new ImapClient(a.ImapHost, a.ImapPort, a.ImapSecurity);
            try
            {
                if (a.OAuth) c.LoginOAuth(a.User, MicrosoftLogin.AccessToken(a));
                else c.Login(a.User, a.GetSecret());
                return c;
            }
            catch { c.Dispose(); throw; }
        }

        /// <summary>Lit toute la boite en lecture seule. Ne modifie rien, ne marque rien comme lu.</summary>
        public static ScanResult Scan(Account a, Store.Data data, int months, IProgress<ScanProgress> progress, CancellationToken ct, string cacheRoot = null, string only = null)
        {
            var res = new ScanResult(); var cache = new HeaderCache(cacheRoot, a);
            progress.Report(new ScanProgress { Step = 1, Text = "Connexion à " + a.Email });
            using (var s = new ReadSession(a, ct))
            {
                res.Folders = s.Do(c => c.ListFolders());
                var ctx = res.Context = new Context { Me = a.Email, Rules = data.Rules.ToList(), Unsubscribed = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase) };
                foreach (var kv in data.Unsubscribed) ctx.Unsubscribed[kv.Key] = kv.Value;

                progress.Report(new ScanProgress { Step = 2, Text = "Repérage de tes contacts" });
                foreach (var sent in res.Folders.Where(f => f.Role == FolderRole.Sent)) ReadContacts(s, cache, sent, ctx, ct);

                var order = new[] { FolderRole.Inbox, FolderRole.Junk, FolderRole.Trash, FolderRole.Normal, FolderRole.All };
                var folders = res.Folders.Where(f => order.Contains(f.Role)).OrderBy(f => Array.IndexOf(order, f.Role)).ToList();
                var target = only == null ? null : folders.FirstOrDefault(f => f.Raw == only); if (only != null && target == null) throw new MailException("Ce dossier n'existe plus. Actualise la liste des dossiers.");
                if (target != null) { months = 12; folders.Remove(target); folders.Insert(0, target); res.Only = target; }
                var plan = new List<Tuple<Folder, List<uint>>>();
                var criteria = months > 0 ? "SINCE " + DateTime.Today.AddMonths(-months).ToString("d-MMM-yyyy", CultureInfo.InvariantCulture) : "ALL";
                foreach (var f in folders)
                {
                    try { s.Open(f); plan.Add(Tuple.Create(f, s.Do(c => c.Search(f == target ? "ALL" : criteria)))); }
                    catch (MailException e) { if (e is LostException || e is AuthException || f == target) throw; res.Skipped.Add(f.Name); }
                }
                DropGmailCopies(s, res.Folders, plan);
                int total = Math.Max(1, plan.Sum(p => p.Item2.Count)), done = 0;
                res.Items.Capacity = total;
                var seen = new HashSet<string>(); var pool = new Pool(); var clock = Stopwatch.StartNew(); long last = -1000;
                var doubtful = new List<KeyValuePair<MailItem, Headers>>(); var unclear = new List<KeyValuePair<MailItem, Headers>>();
                foreach (var p in plan)
                {
                    if (p.Item2.Count == 0) continue;
                    var f = p.Item1; s.Open(f);
                    foreach (var batch in cache.Read(s, f, p.Item2, Fields, months == 0 || f == target))
                    {
                        // Le classement est reparti sur la moitie des coeurs au plus : le PC reste utilisable.
                        var judged = batch.Where(m => !HasFlag(m, "\\Deleted")).AsParallel().AsOrdered().WithDegreeOfParallelism(Cores).Select(m =>
                        {
                            var h = Headers.Parse(m.Data); var it = Build(m, h, f);
                            return new { Item = it, Headers = h, Auto = Classifier.Judge(h, f.Role, it.Flagged, it.Answered, ctx, null, it.Date) };
                        }).ToList();
                        done += batch.Count; ct.ThrowIfCancellationRequested();
                        if (clock.ElapsedMilliseconds - last > 100)
                        {
                            last = clock.ElapsedMilliseconds;
                            progress.Report(new ScanProgress { Step = 2, Percent = 85.0 * done / total, Text = f.Label + " · " + done.ToString("N0") + " sur " + total.ToString("N0") });
                        }
                        foreach (var x in judged)
                        {
                        var it = x.Item; var h = x.Headers; it.From = pool.Of(it.From);
                        // Gmail montre le meme message dans plusieurs libelles : on ne le garde qu'une fois.
                        if ((f.Role == FolderRole.All || f.Role == FolderRole.Normal) && it.MessageId.Length > 0 && seen.Contains(it.MessageId)) continue;
                        if (it.MessageId.Length > 0) seen.Add(it.MessageId);
                        // "Tous les messages" contient aussi ce que tu as envoye.
                        if (f.Role == FolderRole.All && string.Equals(it.From.Email, a.Email, StringComparison.OrdinalIgnoreCase)) continue;
                        it.Judge(pool.Of(x.Auto), ctx);
                        NoteUnsub(res, it, h);
                        // Les en-tetes ne restent en memoire que pour les rares messages a controler de pres.
                        if (target != null && f != target) { }
                        else if (!it.Verdict.ByRule && it.Auto.Phish >= 2 && it.Auto.Phish < 6 && f.Role != FolderRole.Junk && f.Role != FolderRole.Trash)
                        {
                            doubtful.Add(new KeyValuePair<MailItem, Headers>(it, h));
                            if (doubtful.Count >= 2 * DeepLimit) doubtful = doubtful.OrderByDescending(y => y.Key.Date).Take(DeepLimit).ToList();
                        }
                        else if (!it.Verdict.ByRule && f.Role != FolderRole.Junk && f.Role != FolderRole.Trash && Classifier.WorthReading(it))
                        {
                            unclear.Add(new KeyValuePair<MailItem, Headers>(it, h));
                            if (unclear.Count >= 2 * DeepLimit) unclear = unclear.OrderByDescending(y => y.Key.Date).Take(DeepLimit).ToList();
                        }
                        res.Items.Add(it);
                        }
                    }
                }
                DeepCheck(s, cache, doubtful.OrderByDescending(x => x.Key.Date).Take(DeepLimit).Concat(unclear.OrderByDescending(x => x.Key.Date).Take(DeepLimit)).ToList(), ctx, progress);
                Habits(res, ctx); Regret(res, data, a); if (months == 0) Recount(res, data, a);
                progress.Report(new ScanProgress { Step = 4, Percent = 100, Text = "Préparation du plan" });
            }
            res.Items.Sort((x, y) => y.Date.CompareTo(x.Date)); if (res.Only != null) { res.All = res.Items; res.Items = res.Items.Where(i => i.Folder == res.Only).ToList(); } res.Items.TrimExcess();
            res.Subscriptions = Subscriptions(res, data);
            return res;
        }

        const int DeepLimit = 600;

        /// <summary>Relit ce que Clear Mail a lui-meme jete : si le tri le juge utile aujourd'hui, il propose de le rendre, sans le cocher.</summary>
        static void Regret(ScanResult res, Store.Data data, Account a)
        {
            // Ce qui venait des indesirables n'est pas repropose : le doute etait deja la.
            var moves = data.History.Where(j => j.Kind != "courrier").SelectMany(j => j.Moves.Select(m => new { j.AccountId, m })).Where(x => !x.m.Undone && x.m.ToLabel == "Corbeille" && x.m.FromLabel != "Indésirables").ToList();
            var mine = new HashSet<string>(moves.Where(x => x.m.MessageIds != null).SelectMany(x => x.m.MessageIds));
            var spans = moves.Where(x => x.AccountId == a.Id && !string.IsNullOrEmpty(x.m.Uids)).SelectMany(x => x.m.Uids.Split(',').Select(p => p.Split(':')).Select(p => new { x.m.To, x.m.ToValidity, Lo = uint.Parse(p[0]), Hi = uint.Parse(p[p.Length - 1]) })).ToList();
            foreach (var i in res.Items)
                if (i.Folder.Role == FolderRole.Trash && i.Action == MailAction.None && !i.Auto.AuthFail && i.Auto.Phish < 2 && (i.Category == Category.Essential || i.Category == Category.Purchase) && (mine.Contains(i.MessageId) || spans.Any(p => p.To == i.Folder.Raw && p.ToValidity == i.Folder.UidValidity && i.Uid >= p.Lo && i.Uid <= p.Hi)))
                { i.Action = MailAction.Inbox; i.Selected = false; }
        }

        /// <summary>Compte ce qu'une annulation retrouverait : inutile de la proposer si la corbeille a ete videe.</summary>
        static void Recount(ScanResult res, Store.Data data, Account a)
        {
            foreach (var f in res.Folders.Where(x => (x.Role == FolderRole.Trash || x.Role == FolderRole.Junk) && !res.Skipped.Contains(x.Name)))
            {
                var here = res.Items.Where(i => i.Folder == f).ToList(); var uids = new HashSet<uint>(here.Select(i => i.Uid)); var ids = new HashSet<string>(here.Select(i => i.MessageId));
                foreach (var m in data.History.Where(j => j.AccountId == a.Id).SelectMany(j => j.Moves).Where(m => !m.Undone && m.To == f.Raw))
                    m.Left = m.Uids != null ? (m.ToValidity == f.UidValidity ? ImapClient.FromSet(m.Uids).Count(uids.Contains) : 0) : (m.MessageIds ?? new List<string>()).Count(id => id.StartsWith("outlook:") ? uids.Count > 0 : ids.Contains(id));
            }
        }

        /// <summary>Un expediteur se juge aussi sur l'ensemble de ses messages, corbeille comprise.</summary>
        static void Habits(ScanResult res, Context ctx)
        {
            // Un inconnu, vu une seule fois, qui parle d'abonnement ou de facturation.
            foreach (var g in res.Items.Where(i => i.From.Domain.Length > 0).GroupBy(i => Classifier.OrgDomain(i.From.Domain)).Where(g => g.Count() == 1))
            {
                var i = g.First(); var a = i.Auto;
                if (a.Contact || a.Official || i.HasUnsub || i.Flagged || i.Answered || !(a.Category == Category.Essential || a.Category == Category.Promo) || Classifier.IsFreeMail(i.From.Domain) || !Classifier.Billing.IsMatch(i.Subject)) continue;
                var v = a.Copy(); v.Category = Category.Doubt; v.Reasons.Clear(); v.Reasons.Add("Parle d'abonnement, mais cet expéditeur ne t'a jamais écrit d'autre message"); i.Judge(v, ctx);
            }
            foreach (var g in res.Items.Where(i => i.From.Email.Length > 0 && !Classifier.IsFreeMail(i.From.Domain)).GroupBy(i => i.From.Email, StringComparer.OrdinalIgnoreCase))
            {
                int n = g.Count(), bad = g.Count(i => i.Auto.Category == Category.Phishing), ads = g.Count(i => i.Auto.Category == Category.Promo);
                bool crook = bad >= 2 && bad * 2 >= n, seller = ads >= 4 && ads * 10 >= n * 7;
                if (!crook && !seller) continue;
                foreach (var i in g)
                {
                    var a = i.Auto; if (a.Contact || i.Flagged || i.Answered || a.Category == Category.Phishing) continue;
                    if (!(crook && !a.Official) && !(seller && a.Topic == Topic.None && a.Category == Category.Essential)) continue;
                    var v = a.Copy(); v.Category = crook && !a.Official ? Category.Phishing : Category.Promo; v.Phish = v.Category == Category.Phishing ? Math.Max(6, v.Phish) : v.Phish;
                    v.Reasons.Clear(); v.Reasons.Add(v.Category == Category.Phishing ? "Cet expéditeur envoie des arnaques" : "Cet expéditeur envoie presque uniquement des publicités");
                    i.Judge(v, ctx);
                }
            }
        }
        static readonly int Cores = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));

        /// <summary>Rend a Windows la memoire de travail d'une grosse analyse.</summary>
        public static void FreeMemory()
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
        }

        /// <summary>Gmail range le meme message sous plusieurs libelles. Son numero unique evite de telecharger les copies.</summary>
        static void DropGmailCopies(ReadSession s, List<Folder> folders, List<Tuple<Folder, List<uint>>> plan)
        {
            if (!s.Do(c => c.Has("X-GM-EXT-1"))) return;
            var seen = new HashSet<string>();
            Func<Folder, List<uint>, List<FetchedMessage>> read = (f, ids) =>
            {
                var all = new List<FetchedMessage>(ids.Count); s.Open(f);
                for (int i = 0; i < ids.Count; i += 5000) { uint a = ids[i], b = ids[Math.Min(i + 5000, ids.Count) - 1]; all.AddRange(s.Do(c => c.FetchLight(a, b, "X-GM-MSGID"))); }
                return all;
            };
            // "Tous les messages" contient aussi tes envois et brouillons : inutile de les lire.
            foreach (var f in folders.Where(x => x.Role == FolderRole.Sent || x.Role == FolderRole.Drafts))
            {
                s.Open(f); foreach (var m in read(f, s.Do(c => c.Search("ALL")))) if (m.GmailId != null) seen.Add(m.GmailId);
            }
            foreach (var p in plan)
            {
                bool view = p.Item1.Role == FolderRole.All || p.Item1.Role == FolderRole.Normal;
                var copies = new HashSet<uint>();
                foreach (var m in read(p.Item1, p.Item2)) if (m.GmailId != null && !seen.Add(m.GmailId) && view) copies.Add(m.Uid);
                p.Item2.RemoveAll(copies.Contains);
            }
        }

        /// <summary>Partage les textes identiques entre messages : une newsletter de cinq ans ne stocke son nom qu'une fois.</summary>
        class Pool
        {
            readonly Dictionary<string, Address> from = new Dictionary<string, Address>();
            readonly Dictionary<string, Verdict> verdicts = new Dictionary<string, Verdict>();

            public Address Of(Address a)
            {
                Address p; var k = a.Email + "\n" + a.Name;
                if (!from.TryGetValue(k, out p)) from[k] = p = a;
                return p;
            }

            public Verdict Of(Verdict v)
            {
                Verdict p;
                var k = (int)v.Category + "|" + (int)v.Topic + "|" + v.Phish + "|" + v.Promo + "|" + ((v.Contact ? 1 : 0) + (v.AuthPass ? 2 : 0) + (v.AuthFail ? 4 : 0) + (v.Official ? 8 : 0) + (v.Transactional ? 16 : 0)) + "|" + string.Join("|", v.Reasons);
                if (!verdicts.TryGetValue(k, out p)) verdicts[k] = p = v;
                return p;
            }
        }

        static bool HasFlag(FetchedMessage m, string flag)
        {
            foreach (var x in m.Flags) if (string.Equals(x, flag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static MailItem Build(FetchedMessage m, Headers h, Folder f)
        {
            var s = Mime.Decode(h["Subject"]);
            return new MailItem
            {
                Folder = f, Uid = m.Uid, Date = m.Date, MessageId = h["Message-ID"].Trim(), HasUnsub = h.Has("List-Unsubscribe"),
                From = Mime.Addresses(h["From"]).FirstOrDefault() ?? new Address(),
                Subject = s.Length > 0 ? s : "(sans objet)",
                Seen = HasFlag(m, "\\Seen"), Flagged = HasFlag(m, "\\Flagged"), Answered = HasFlag(m, "\\Answered")
            };
        }

        static void NoteUnsub(ScanResult res, MailItem it, Headers h)
        {
            if (!it.HasUnsub || !SafeToAnswer(it)) return;
            UnsubInfo known; UnsubMethod method; string target;
            if (res.Unsub.TryGetValue(it.From.Email, out known) && known.Date >= it.Date) return;
            if (Parse(h, out method, out target)) res.Unsub[it.From.Email] = new UnsubInfo { Date = it.Date, Method = method, Target = target, Name = it.FromLabel, Mail = Regex.Matches(h["List-Unsubscribe"], @"<\s*(mailto:[^>]+)>", RegexOptions.IgnoreCase).Cast<Match>().Select(m => Regex.Replace(m.Groups[1].Value, @"\s", "")).FirstOrDefault() };
        }

        static void ReadContacts(ReadSession s, HeaderCache cache, Folder sent, Context ctx, CancellationToken ct)
        {
            List<uint> ids;
            try { s.Open(sent); ids = s.Do(c => c.Search("ALL")); }
            catch (MailException e) { if (e is LostException || e is AuthException) throw; return; }
            foreach (var m in cache.Read(s, sent, ids.Skip(Math.Max(0, ids.Count - (s.Single ? 1000 : 4000))).ToList(), "BODY.PEEK[HEADER.FIELDS (TO CC SUBJECT)]", false).SelectMany(b => b))
            {
                ct.ThrowIfCancellationRequested();
                var h = Headers.Parse(m.Data);
                // Une demande de desabonnement ne fait pas de l'expediteur un contact.
                if (Regex.IsMatch(Mime.Decode(h["Subject"]), "unsub|d[eé]sabo", RegexOptions.IgnoreCase)) continue;
                foreach (var to in Mime.Addresses(h["To"]).Concat(Mime.Addresses(h["Cc"])))
                    if (!Regex.IsMatch(to.Local, "unsub|leave|optout|bounce|remove", RegexOptions.IgnoreCase) && !string.Equals(to.Email, ctx.Me, StringComparison.OrdinalIgnoreCase))
                        ctx.Contacts.Add(to.Email);
            }
        }

        /// <summary>Lit le contenu des seuls messages ambigus pour y chercher des liens trompeurs.</summary>
        static void DeepCheck(ReadSession s, HeaderCache cache, List<KeyValuePair<MailItem, Headers>> doubtful, Context ctx, IProgress<ScanProgress> progress)
        {
            const string Kind = "indices-2";
            var todo = doubtful;
            int done = 0; if (todo.Count > 0) progress.Report(new ScanProgress { Step = 3, Percent = 85, Text = "Contrôle des liens" });
            foreach (var g in todo.GroupBy(x => x.Key.Folder))
            {
                var known = cache.Notes(s, g.Key, Kind, g.Select(x => x.Key.Uid).ToList()); var fresh = new List<FetchedMessage>();
                Action<KeyValuePair<MailItem, Headers>, Classifier.Signs> judge = (x, signs) =>
                    x.Key.Judge(Classifier.Judge(x.Value, x.Key.Folder.Role, x.Key.Flagged, x.Key.Answered, ctx, signs, x.Key.Date), ctx);
                var byUid = g.ToDictionary(x => x.Key.Uid); string note;
                foreach (var x in g) if (known.TryGetValue(x.Key.Uid, out note)) { judge(x, Classifier.Signs.Load(note)); byUid.Remove(x.Key.Uid); done++; }
                var uids = byUid.Keys.ToList();
                if (uids.Count > 0) s.Open(g.Key);
                for (int i = 0; i < uids.Count; i += 10)
                {
                    var part = uids.GetRange(i, Math.Min(10, uids.Count - i));
                    foreach (var m in s.Do(c => c.Fetch(part, "BODY.PEEK[]<0.100000>")))
                    {
                        KeyValuePair<MailItem, Headers> x;
                        if (!byUid.TryGetValue(m.Uid, out x)) continue;
                        var signs = Classifier.Signs.Of(m.Data, x.Key.From.Domain);
                        judge(x, signs); fresh.Add(new FetchedMessage { Uid = m.Uid, Date = m.Date, Data = signs.Save() });
                    }
                    done += part.Count;
                    progress.Report(new ScanProgress { Step = 3, Percent = 85 + 14.0 * done / todo.Count, Text = "Contrôle des liens · " + done + " sur " + todo.Count });
                }
                cache.AddNotes(s, g.Key, Kind, fresh);
            }
        }

        public static string ReadPreview(Account a, MailItem it)
        {
            using (var c = Connect(a))
            {
                CheckValidity(c.Open(it.Folder.Raw, true), it.Folder.UidValidity);
                var m = c.Fetch(new[] { it.Uid }, "BODY.PEEK[]<0.150000>").FirstOrDefault();
                if (m == null) throw new MailException("Ce message n'est plus dans ce dossier.");
                var body = Mime.Body(m.Data);
                var t = Mime.Preview(body, 4000);
                if (body.Files.Count > 0) t += "\n\nPièces jointes : " + string.Join(", ", body.Files);
                return t.Trim().Length > 0 ? t.Trim() : "(message sans texte)";
            }
        }

        public static void CheckValidity(uint now, uint before)
        {
            if (now != before) throw new MailException("Le dossier a changé sur le serveur depuis l'analyse. Relance une analyse avant de continuer.");
        }

        /// <summary>Deplace les messages choisis. Aucune suppression definitive : tout est annulable.
        /// "force" impose la meme action a tous, pour vider une categorie.</summary>
        public static Journal Apply(Account a, ScanResult scan, List<MailItem> items, Store store, IProgress<double> progress, CancellationToken ct, MailAction? force = null, string kind = "tri", bool shelter = false)
        {
            Func<MailItem, MailAction> action = i => force ?? i.Action;
            var gone = new HashSet<MailItem>();
            var j = new Journal { Date = DateTime.UtcNow, AccountId = a.Id, AccountEmail = a.Email, Kind = kind };
            int done = 0;
            try
            {
            using (var c = Connect(a))
            {
                c.Stop = ct; c.Moved = n => progress.Report(100.0 * (done + n) / items.Count);
                foreach (var g in items.Where(i => action(i) != MailAction.None).GroupBy(i => new { i.Folder, Action = action(i) }).ToList())
                {
                    var dest = shelter ? Refuge(c, scan.Folders) : Destination(c, scan.Folders, g.Key.Action);
                    if (dest.Raw == g.Key.Folder.Raw) continue;
                    uint toValidity = c.Open(dest.Raw, true);
                    CheckValidity(c.Open(g.Key.Folder.Raw, false), g.Key.Folder.UidValidity);
                    var list = g.OrderBy(i => i.Uid).ToList();     // des numeros qui se suivent donnent des commandes courtes
                    for (int i = 0; i < list.Count; i += Batch)
                    {
                        ct.ThrowIfCancellationRequested();
                        var part = list.GetRange(i, Math.Min(Batch, list.Count - i));
                        // Note avant d'agir : si la connexion coupe en plein deplacement, l'annulation retrouvera les messages.
                        var mv = new Move
                        {
                            From = g.Key.Folder.Raw, To = dest.Raw, FromLabel = g.Key.Folder.Label, ToLabel = dest.Label, ToValidity = toValidity, Count = part.Count,
                            MessageIds = part.Select(x => x.MessageId).Where(x => x.Length > 0).ToList()
                        };
                        j.Moves.Add(mv); store.Remember(a, part);
                        if (j.Moves.Count == 1) store.D.History.Insert(0, j);
                        j.Detail = Summary(j); store.Save();
                        try { mv.Uids = c.Move(part.Select(x => x.Uid).ToList(), dest.Raw); }
                        catch (MailException e)
                        {
                            if (!(e is LostException))
                            {
                                // Refus net : rien n'a bouge.
                                j.Moves.Remove(mv); j.Detail = Summary(j);
                                if (j.Moves.Count == 0) store.D.History.Remove(j);
                                store.Save();
                            }
                            throw;
                        }
                        if (mv.Uids != null) mv.MessageIds = null;
                        if (c.NotMoved.Count > 0 || c.ArrivedAs.Count > 0)
                        {
                            var went = part.Where(x => !c.NotMoved.Contains(x.Uid)).ToList();
                            mv.Count = went.Count; mv.MessageIds = went.Select(x => x.MessageId).Where(x => x.Length > 0).Concat(c.ArrivedAs).ToList();
                            if (went.Count == 0) j.Moves.Remove(mv);
                            if (j.Moves.Count == 0) store.D.History.Remove(j);
                            j.Detail = Summary(j);
                        }
                        foreach (var x in part) if (!c.NotMoved.Contains(x.Uid)) gone.Add(x);
                        done += part.Count; progress.Report(100.0 * done / items.Count);
                    }
                }
            }
            }
            finally { scan.Items = scan.Items.Where(i => !gone.Contains(i)).ToList(); if (scan.All != null) scan.All = scan.All.Where(i => !gone.Contains(i)).ToList(); store.Save(); }
            return j;
        }

        /// <summary>Efface definitivement des messages deja dans la corbeille. Jamais appele par le nettoyage automatique. Renvoie le nombre efface.</summary>
        public static int EmptyTrash(Account a, ScanResult scan, List<MailItem> items, Store store, IProgress<double> progress, CancellationToken ct)
        {
            if (items.Any(i => i.Folder.Role != FolderRole.Trash)) throw new InvalidOperationException("Seule la corbeille peut être vidée.");
            var gone = new HashSet<MailItem>();
            try
            {
                using (var c = Connect(a))
                {
                    c.Stop = ct; c.Moved = n => progress.Report(100.0 * (gone.Count + n) / items.Count);
                    foreach (var g in items.GroupBy(i => i.Folder).ToList())
                    {
                        CheckValidity(c.Open(g.Key.Raw, false), g.Key.UidValidity);
                        var list = g.OrderBy(i => i.Uid).ToList();
                        for (int i = 0; i < list.Count; i += Batch)
                        {
                            ct.ThrowIfCancellationRequested();
                            var part = list.GetRange(i, Math.Min(Batch, list.Count - i));
                            c.Erase(part.Select(x => x.Uid).ToList());
                            foreach (var x in part) if (!c.NotMoved.Contains(x.Uid)) gone.Add(x);
                            progress.Report(100.0 * gone.Count / items.Count);
                        }
                    }
                }
            }
            finally
            {
                scan.Items = scan.Items.Where(i => !gone.Contains(i)).ToList();
                foreach (var g in gone.GroupBy(i => i.Folder))
                {
                    var uids = new HashSet<uint>(g.Select(i => i.Uid)); var ids = new HashSet<string>(g.Select(i => i.MessageId));
                    foreach (var m in store.D.History.Where(j => j.AccountId == a.Id).SelectMany(j => j.Moves).Where(m => m.CanUndo && m.To == g.Key.Raw))
                    {
                        int out_ = m.Uids != null ? ImapClient.FromSet(m.Uids).Count(uids.Contains) : (m.MessageIds ?? new List<string>()).Count(ids.Contains);
                        m.Left = Math.Max(0, (m.Left ?? m.Count) - out_); if (m.Left == 0) { m.Uids = null; m.MessageIds = null; }
                    }
                }
                if (gone.Count > 0) { store.D.History.Insert(0, new Journal { Date = DateTime.UtcNow, AccountId = a.Id, AccountEmail = a.Email, Kind = "vidage", Detail = "Corbeille vidée : " + Labels.N(gone.Count, "message effacé", "messages effacés") }); store.Save(); }
            }
            return gone.Count;
        }

        static string Summary(Journal j) { return (j.Kind == "auto" ? "Automatique : " : "") + string.Join(" · ", j.Moves.GroupBy(m => m.ToLabel).Select(m => m.Sum(x => x.Count).ToString("N0") + " vers " + m.Key)); }

        static Folder Refuge(MailClient c, List<Folder> folders)
        {
            var d = folders.FirstOrDefault(f => f.IsShelter); if (d != null) return d;
            d = new Folder { Raw = c.Create(Folder.Shelter), Name = Folder.Shelter, Role = FolderRole.Normal }; folders.Add(d); return d;
        }

        /// <summary>Range des messages utiles de la corbeille dans leur dossier a part. Annulable comme un rangement.</summary>
        public static Journal Shelter(Account a, ScanResult scan, List<MailItem> items, Store store, IProgress<double> progress, CancellationToken ct)
        {
            if (items.Any(i => i.Folder.Role != FolderRole.Trash)) throw new InvalidOperationException("Seule la corbeille se met à l'abri.");
            foreach (var i in items) store.D.Tossed.Remove(Store.Key(a, i));
            return Apply(a, scan, items, store, progress, ct, MailAction.Inbox, "abri", true);
        }

        static Folder Destination(MailClient c, List<Folder> folders, MailAction action)
        {
            if (action == MailAction.Inbox) return folders.First(f => f.Role == FolderRole.Inbox);
            var role = action == MailAction.Junk ? FolderRole.Junk : FolderRole.Trash;
            var d = folders.FirstOrDefault(f => f.Role == role);
            if (d != null) return d;
            var name = role == FolderRole.Junk ? "Junk" : "Trash";
            d = new Folder { Raw = c.Create(name), Name = name, Role = role };
            folders.Add(d);
            return d;
        }

        /// <summary>Remet les messages d'une operation a leur place d'origine. Renvoie le nombre retrouve.</summary>
        public static int Undo(Account a, Journal j, Store store, IProgress<double> progress = null)
        {
            int n = 0, past = 0, all = Math.Max(1, j.Moves.Where(x => x.CanUndo).Sum(x => x.Left ?? x.Count));
            using (var c = Connect(a))
            {
                c.Everything = j.Kind == "courrier"; if (progress != null) c.Moved = k => progress.Report(Math.Min(100, 100.0 * (past + k) / all)); if (j.Lost.Count > 0) { Shelf.Restore(c, j); store.Save(); }
                foreach (var m in j.Moves.Where(x => x.CanUndo).ToList())
                {
                    CheckValidity(c.Open(m.To, false), m.ToValidity);
                    List<uint> uids;
                    if (m.Uids != null)
                    {
                        // On ne compte que ce qui est encore la : l'utilisateur a pu vider la corbeille.
                        uids = c.Search("UID " + m.Uids);
                    }
                    else
                    {
                        uids = new List<uint>();
                        foreach (var id in m.MessageIds ?? new List<string>()) uids.AddRange(c.Search("HEADER Message-ID " + ImapClient.Quote(id)));
                    }
                    if (uids.Count > 0) c.Move(uids, m.From);
                    n += uids.Count - c.NotMoved.Count; m.Undone = true; store.Save(); past += m.Left ?? m.Count; if (progress != null) progress.Report(Math.Min(100, 100.0 * past / all));
                }
            }
            return n;
        }

        // ---------------------------------------------------------------- Desabonnement

        /// <summary>Jamais pour une arnaque ou un indesirable : repondre confirmerait que l'adresse est active.</summary>
        static bool SafeToAnswer(MailItem i) { return i.Folder.Role != FolderRole.Junk && !i.Verdict.AuthFail && i.Verdict.Phish < 4; }

        public static List<Subscription> Subscriptions(ScanResult scan, Store.Data data)
        {
            var list = new List<Subscription>();
            foreach (var g in scan.Items.Where(i => i.Category == Category.Promo && i.HasUnsub && SafeToAnswer(i)).GroupBy(i => i.From.Email))
            {
                UnsubInfo u; DateTime when;
                if (!scan.Unsub.TryGetValue(g.Key, out u)) continue;
                var s = new Subscription { Email = g.Key, Name = u.Name, Count = g.Count(), Last = u.Date, Method = u.Method, Target = u.Target, MailTarget = u.Mail, Truth = Look.Judge(g) };
                if (data.Unsubscribed.TryGetValue(g.Key, out when) && u.Date <= when.AddDays(Followed.Grace)) { s.Done = true; s.Status = "Désabonné le " + when.ToLocalTime().ToString("d MMM"); }
                else if (data.Unsubscribed.ContainsKey(g.Key)) Insist(s);
                // Rien n'est coche d'avance : un desabonnement ne s'annule pas.
                list.Add(s);
            }
            // Pubs sans lien officiel : on cherchera le lien dans le texte, a la demande. Expediteurs authentifies seulement.
            var known = new HashSet<string>(list.Select(s => s.Email));
            foreach (var g in scan.Items.Where(i => i.Category == Category.Promo && !i.HasUnsub && SafeToAnswer(i) && i.Verdict.AuthPass && !Classifier.IsFreeMail(i.From.Domain)).GroupBy(i => i.From.Email).Where(g => !known.Contains(g.Key)))
            {
                DateTime when; var last = g.OrderByDescending(i => i.Date).Take(3).ToList();
                var s = new Subscription { Email = g.Key, Name = last[0].FromLabel, Count = g.Count(), Last = last[0].Date, Method = UnsubMethod.InMail, Samples = last, Truth = Look.Judge(g) };
                if (data.Unsubscribed.TryGetValue(g.Key, out when) && s.Last <= when.AddDays(Followed.Grace)) { s.Done = true; s.Status = "Désabonné le " + when.ToLocalTime().ToString("d MMM"); }
                else if (data.Unsubscribed.ContainsKey(g.Key)) Insist(s);
                list.Add(s);
            }
            foreach (var s in list.Where(s => !s.Done && data.Rules.Any(r => r.Category == Category.Promo && r.Matches(s.Email)))) { s.Blocked = true; s.Selected = false; s.Status = "Bloqué"; }
            return list.OrderBy(s => s.Done || s.Blocked).ThenByDescending(s => s.Count).ToList();
        }

        static void Insist(Subscription s) { s.Insists = true; s.Status = "T'écrit encore malgré ta demande"; }

        /// <summary>Etat de chaque liste quittee, d'apres les messages de l'analyse. Les plus insistantes d'abord.</summary>
        /// <summary>
        /// Regles utiles pour cette boite. Jeter : que des pubs, presque jamais ouvertes. Garder : expediteur authentifie
        /// dont des messages utiles ont ete perdus ou mal classes. Une correction deja faite compte aussi.
        /// </summary>
        public static List<RuleTip> Advise(ScanResult scan, Store.Data data)
        {
            var left = new HashSet<string>(data.Unsubscribed.Keys, StringComparer.OrdinalIgnoreCase); var tips = new List<RuleTip>();
            Func<string, Category, bool> refused = (p, c) => data.Lessons.Any(l => l.Email == p && l.Refused.Contains((int)c));
            Func<MailItem, bool> ad = i => i.Auto.Category == Category.Promo && !i.Auto.Contact && !i.Flagged && !i.Answered;
            var all = scan.Whole.Where(i => i.Auto != null && i.From.Email.IndexOf('@') > 0 && !string.Equals(i.From.Email, scan.Context == null ? "" : scan.Context.Me, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var g in all.GroupBy(i => i.From.Email.ToLowerInvariant()))
            {
                if (data.Rules.Any(r => r.Matches(g.Key))) continue;
                var votes = data.Lessons.Where(l => l.Email == g.Key).SelectMany(l => l.Votes.Values).ToList(); bool toss = votes.Contains((int)Category.Promo), keep = votes.Contains((int)Category.Essential); var name = g.First().FromLabel;
                int n = g.Count(), unread = g.Count(i => !i.Seen), useful = g.Count(i => i.Auto.Category == Category.Essential || i.Auto.Category == Category.Purchase), lost = g.Count(i => i.IsMistake || i.Auto.Category == Category.Doubt);
                if (g.All(ad) && !left.Contains(g.Key) && !keep && !refused(g.Key, Category.Promo) && (toss || (n >= 5 && unread * 10 >= n * 6)))
                    tips.Add(new RuleTip { Pattern = g.Key, Category = Category.Promo, Count = n, Voted = toss, Title = "Toujours jeter les messages de " + name, Why = toss ? "Tu l'as déjà fait une fois, et il n'envoie que des publicités." : Labels.N(n, "publicité", "publicités") + ", dont " + unread.ToString("N0") + " jamais ouvertes. Aucun message utile." });
                else if (useful > 0 && !toss && !g.Any(i => i.Auto.AuthFail || i.Auto.Category == Category.Phishing) && g.Any(i => i.Auto.Contact || i.Auto.AuthPass) && !refused(g.Key, Category.Essential) && (keep || (useful >= 2 && lost > 0 && useful + lost >= n)))
                    tips.Add(new RuleTip { Pattern = g.Key, Category = Category.Essential, Count = n, Voted = keep, Title = "Toujours garder les messages de " + name, Why = keep ? "Tu l'as déjà fait une fois, et il t'envoie des messages utiles." : Labels.N(useful, "message utile", "messages utiles") + ", mais " + Labels.N(lost, "a failli être perdu.", "ont failli être perdus.") });
            }
            // Plusieurs adresses du meme site, toutes publicitaires : une seule regle pour le site.
            foreach (var g in all.Where(i => !Classifier.IsFreeMail(i.From.Domain)).GroupBy(i => i.From.Domain.ToLowerInvariant()))
            {
                var r = new Rule { Pattern = "@" + g.Key, Category = Category.Promo }; int n = g.Count(), who = g.Select(i => i.From.Email.ToLowerInvariant()).Distinct().Count();
                if (who < 2 || n < 5 || g.Count(i => !i.Seen) * 10 < n * 6 || refused(r.Pattern, Category.Promo) || g.Any(i => left.Contains(i.From.Email) || data.Rules.Any(x => x.Matches(i.From.Email)) || data.Lessons.Any(l => l.Email == i.From.Email.ToLowerInvariant() && l.Votes.ContainsValue((int)Category.Essential))) || !all.Where(i => r.Matches(i.From.Email)).All(ad)) continue;
                tips.RemoveAll(x => r.Matches(x.Pattern));
                tips.Add(new RuleTip { Pattern = r.Pattern, Category = Category.Promo, Count = n, Title = "Toujours jeter tout ce qui vient de " + g.Key, Why = Labels.N(n, "publicité", "publicités") + " depuis " + who + " adresses différentes. Aucun message utile." });
            }
            return tips.OrderByDescending(x => x.Voted).ThenBy(x => x.Category == Category.Promo).ThenByDescending(x => x.Count).Take(6).ToList();
        }

        public static List<Followed> Follow(ScanResult scan, Store.Data data)
        {
            var by = scan.Whole.ToLookup(i => i.From.Email, StringComparer.OrdinalIgnoreCase); var list = new List<Followed>();
            foreach (var kv in data.Unsubscribed)
            {
                var mine = by[kv.Key].ToList(); var when = kv.Value.ToLocalTime(); var limit = when.AddDays(Followed.Grace);
                var ads = mine.Where(i => i.Category == Category.Promo && i.Date > when).ToList(); int late = ads.Count(i => i.Date > limit);
                var sub = mine.Count > 0 ? null : scan.Subscriptions.FirstOrDefault(x => string.Equals(x.Email, kv.Key, StringComparison.OrdinalIgnoreCase)); var f = new Followed { Email = kv.Key, Name = mine.Count > 0 ? mine[0].FromLabel : sub != null ? sub.Name : kv.Key, Truth = sub != null ? sub.Truth : Look.Judge(mine), When = kv.Value, Late = late, Early = ads.Count - late, Latest = ads.Count > 0 ? ads.Max(i => i.Date) : DateTime.MinValue, Useful = mine.Count(i => i.Auto.Category == Category.Essential || i.Auto.Category == Category.Purchase) };
                f.State = data.Rules.Any(r => r.Category == Category.Promo && r.Matches(kv.Key)) ? FollowState.Blocked : late > 0 ? FollowState.Insists : DateTime.Now < limit ? FollowState.Waiting : FollowState.Quiet;
                list.Add(f);
            }
            return list.OrderBy(f => f.State).ThenByDescending(f => f.Late + f.Early).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>
        /// Une liste quittee qui ecrit encore apres le delai est bloquee, sans question. Jamais si la meme adresse a
        /// envoye un message utile, meme vu dans une analyse precedente : c'est alors a l'utilisateur de choisir.
        /// </summary>
        public static List<Followed> BlockLate(ScanResult scan, Store store, Account a)
        {
            var d = store.D; var all = Follow(scan, d); foreach (var f in all.Where(f => f.Useful > 0)) d.Mixed.Add(f.Email.ToLowerInvariant());
            var l = all.Where(f => f.State == FollowState.Insists && f.Useful == 0 && !d.Mixed.Contains(f.Email.ToLowerInvariant())).ToList(); if (l.Count == 0) return l;
            foreach (var f in l) store.SetRule(f.Email, Category.Promo);
            var set = new HashSet<string>(l.Select(f => f.Email), StringComparer.OrdinalIgnoreCase); scan.Context.Rules = d.Rules.ToList();
            foreach (var i in scan.Whole.Where(i => set.Contains(i.From.Email))) i.Set(Classifier.WithRules(i.Auto, i.From.Email, scan.Context));
            foreach (var s in scan.Subscriptions.Where(s => set.Contains(s.Email))) { s.Blocked = true; s.Selected = false; s.Status = "Bloqué"; }
            d.History.Insert(0, new Journal { Date = DateTime.UtcNow, AccountId = a.Id, AccountEmail = a.Email, Kind = "blocage", Detail = "Bloqué après désabonnement ignoré : " + string.Join(", ", l.Take(5).Select(f => f.Name)) + (l.Count > 5 ? " et " + (l.Count - 5) + " autres" : "") }); store.Save(); return l;
        }

        public static bool Parse(Headers h, out UnsubMethod method, out string target)
        {
            method = UnsubMethod.Web; target = null;
            var urls = Regex.Matches(h["List-Unsubscribe"], "<([^>]+)>").Cast<Match>().Select(m => Regex.Replace(m.Groups[1].Value, @"\s", "")).ToList();
            var https = urls.FirstOrDefault(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase));
            var web = https ?? urls.FirstOrDefault(u => u.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
            var mail = urls.FirstOrDefault(u => u.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase));
            if (https != null && h["List-Unsubscribe-Post"].IndexOf("One-Click", StringComparison.OrdinalIgnoreCase) >= 0) { method = UnsubMethod.OneClick; target = https; }
            else if (mail != null) { method = UnsubMethod.Mail; target = mail; }
            else if (web != null) { method = UnsubMethod.Web; target = web; }
            Uri u2;
            return target != null && Uri.TryCreate(target, UriKind.Absolute, out u2);
        }

        /// <summary>Reglages de mails des services connus qui ne mettent pas toujours de lien. Le chemin sert quand aucune page directe n'est sure.</summary>
        static readonly Dictionary<string, string[]> Pages = new Dictionary<string, string[]>
        {
            { "youtube.com", new[] { "https://www.youtube.com/account_notifications", "Paramètres > Notifications" } }, { "dropbox.com", new[] { "https://www.dropbox.com/account/notifications", "Paramètres > Notifications" } },
            { "facebookmail.com", new[] { "https://www.facebook.com/settings?tab=notifications", "Paramètres > Notifications" } }, { "instagram.com", new[] { "https://www.instagram.com/emails/settings/", "Paramètres > Notifications" } },
            { "linkedin.com", new[] { "https://www.linkedin.com/mypreferences/d/categories/notifications", "Préférences > Notifications" } }, { "spotify.com", new[] { "https://www.spotify.com/account/notifications/", "Compte > Notifications" } },
            { "mega.nz", new[] { "https://mega.nz/fm/account/notifications", "Paramètres > Notifications" } }, { "mega.io", new[] { "https://mega.nz/fm/account/notifications", "Paramètres > Notifications" } },
            { "amazon.fr", new[] { "https://www.amazon.fr/gp/css/homepage.html", "ton compte, puis « Communication et contenu »" } }, { "leboncoin.fr", new[] { "https://www.leboncoin.fr/", "ton compte, puis les notifications et tes recherches enregistrées" } },
            { "mcdonalds.fr", new[] { "https://www.mcdonalds.fr/", null } }, { "tebex.io", new[] { "https://www.tebex.io/", null } }, { "norauto.fr", new[] { "https://www.norauto.fr/", null } }, { "infomaniak.com", new[] { "https://www.infomaniak.com/", null } },
            { "g2a.com", new[] { "https://www.g2a.com/", null } }, { "sonos.com", new[] { "https://www.sonos.com/", null } }, { "discord.com", new[] { "https://discord.com/", null } }, { "studi.fr", new[] { "https://www.studi.com/", null } }, { "studi.com", new[] { "https://www.studi.com/", null } },
            { "laboutiqueofficielle.com", new[] { "https://www.laboutiqueofficielle.com/", null } }, { "openclassrooms.com", new[] { "https://openclassrooms.com/", null } }, { "doctolib.com", new[] { "https://www.doctolib.fr/", null } }, { "totalenergies.fr", new[] { "https://www.totalenergies.fr/", null } }
        };

        /// <summary>Renvoie l'adresse et le chemin a suivre, ou null pour un expediteur inconnu.</summary>
        public static string[] SettingsPage(string email)
        {
            string[] p; int at = email.LastIndexOf('@');
            return at >= 0 && Pages.TryGetValue(Classifier.OrgDomain(email.Substring(at + 1)), out p) ? new[] { p[0], p[1] ?? "ton compte, puis « Notifications », « Communications » ou « Newsletter »" } : null;
        }

        /// <summary>Cherche le lien dans les derniers messages, en lecture seule. Null si aucun.</summary>
        public static string FindUnsubLink(Account a, List<MailItem> samples)
        {
            using (var c = Connect(a))
                foreach (var it in samples)
                {
                    CheckValidity(c.Open(it.Folder.Raw, true), it.Folder.UidValidity);
                    var m = c.Fetch(new[] { it.Uid }, "BODY.PEEK[]<0.400000>").FirstOrDefault(); if (m == null) continue;
                    var link = Classifier.UnsubLink(Mime.Body(m.Data).Html); if (link != null) return link;
                }
            return null;
        }

        /// <summary>Renvoie vrai si la demande est partie par mail.</summary>
        public static async Task<bool> Unsubscribe(Account a, Subscription s)
        {
            if (s.Method == UnsubMethod.OneClick)
            {
                try { await OneClick(s.Target, a.IsDemo).ConfigureAwait(false); return false; }
                catch (MailException) { if (string.IsNullOrEmpty(s.MailTarget)) throw; }
                // Le site refuse : l'expediteur accepte aussi les demandes par mail.
                await Task.Run(() => MailUnsub(a, s.MailTarget)).ConfigureAwait(false); return true;
            }
            else if (s.Method == UnsubMethod.Mail) await Task.Run(() => MailUnsub(a, s.Target)).ConfigureAwait(false);
            else throw new InvalidOperationException();
            return true;
        }

        /// <summary>Desabonnement en un clic, norme RFC 8058 : une requete POST sans cookie ni redirection.</summary>
        static async Task OneClick(string url, bool demo)
        {
            var u = new Uri(url);
            if (!demo)
            {
                if (u.Scheme != "https") throw new MailException("Lien non sécurisé, ignoré.");
                IPAddress[] ips;
                try { ips = await Dns.GetHostAddressesAsync(u.DnsSafeHost).ConfigureAwait(false); }
                catch (System.Net.Sockets.SocketException) { throw new MailException("Site de désabonnement introuvable."); }
                if (ips.Length == 0 || ips.Any(IsPrivate)) throw new MailException("Lien vers une adresse interne, ignoré.");
            }
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("TriMail/1.0");
                HttpResponseMessage r;
                try { r = await http.PostAsync(u, new StringContent("List-Unsubscribe=One-Click", Encoding.ASCII, "application/x-www-form-urlencoded")).ConfigureAwait(false); }
                catch (HttpRequestException) { throw new MailException("Site de désabonnement injoignable."); }
                catch (TaskCanceledException) { throw new MailException("Le site de désabonnement ne répond pas."); }
                int code = (int)r.StatusCode; if (code >= 300 && code < 500) throw new MailException("À confirmer sur leur page.");
                if (!r.IsSuccessStatusCode) throw new MailException("Le site a répondu par une erreur (" + (int)r.StatusCode + ").");
            }
        }

        public static bool IsPrivate(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.Equals(IPAddress.IPv6Any)) return true;
            var b = ip.GetAddressBytes();
            if (b.Length == 16) return (b[0] & 0xFE) == 0xFC;
            return b[0] == 0 || b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] < 128);
        }

        static void MailUnsub(Account a, string mailto)
        {
            var rest = mailto.Substring(7); string query = "";
            int q = rest.IndexOf('?');
            if (q >= 0) { query = rest.Substring(q + 1); rest = rest.Substring(0, q); }
            var to = Uri.UnescapeDataString(rest);
            // Une seule adresse simple : un en-tete piege ne doit pas pouvoir viser d'autres destinataires.
            if (!Regex.IsMatch(to, @"^[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9.-]+$")) throw new MailException("Adresse de désabonnement illisible.");
            string subject = "unsubscribe", text = "unsubscribe";
            foreach (var kv in query.Split('&'))
            {
                int e = kv.IndexOf('=');
                if (e < 0) continue;
                var val = Regex.Replace(Uri.UnescapeDataString(kv.Substring(e + 1)), @"[\r\n\0]+", " ");
                if (val.Length == 0) continue;
                if (kv.StartsWith("subject=", StringComparison.OrdinalIgnoreCase)) subject = val;
                if (kv.StartsWith("body=", StringComparison.OrdinalIgnoreCase)) text = val;
            }
            if (a.Outlook) using (var o = new OutlookClient(a.Email)) o.Send(to, subject, text);
            else Smtp.Send(a, to, subject, text);
        }
    }

    public static class Smtp
    {
        static string B64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s)); }

        public static void Send(Account a, string to, string subject, string text)
        {
            var now = DateTimeOffset.Now; var body = Regex.Replace(B64(text), ".{1,76}", "$0\r\n");
            Send(a, new List<string> { to }, "From: <" + a.Email + ">\r\nTo: <" + to + ">\r\nSubject: =?utf-8?B?" + B64(subject) + "?=\r\nDate: " + now.ToString("ddd, dd MMM yyyy HH:mm:ss ", CultureInfo.InvariantCulture)
                + now.ToString("zzz", CultureInfo.InvariantCulture).Replace(":", "") + "\r\nMessage-ID: <" + Guid.NewGuid().ToString("N") + "@" + a.Email.Split('@').Last()
                + ">\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n" + body, null);
        }

        /// <summary>Envoie un message deja construit. Jamais retente : il pourrait partir deux fois.</summary>
        public static void Send(Account a, List<string> to, string message, IProgress<double> progress)
        {
            if (string.IsNullOrEmpty(a.SmtpHost)) throw new MailException("Serveur d'envoi non renseigné.");
            using (var io = new LineStream(a.SmtpHost, a.SmtpPort, a.SmtpSecurity))
            {
                Expect(io, null, "220");
                var ehlo = Expect(io, "EHLO localhost", "250");
                if (a.SmtpSecurity == Security.StartTls)
                {
                    Expect(io, "STARTTLS", "220"); io.StartTls();
                    ehlo = Expect(io, "EHLO localhost", "250");
                }
                if (a.OAuth)
                {
                    var r = Command(io, "AUTH XOAUTH2 " + B64("user=" + a.User + "\x01" + "auth=Bearer " + MicrosoftLogin.AccessToken(a) + "\x01\x01"));
                    if (!r.StartsWith("235")) throw new AuthException("Envoi refusé par le serveur.");
                }
                else if (Regex.IsMatch(ehlo, @"AUTH[ =].*\bPLAIN\b", RegexOptions.IgnoreCase))
                    Expect(io, "AUTH PLAIN " + B64("\0" + a.User + "\0" + a.GetSecret()), "235");
                else
                {
                    Expect(io, "AUTH LOGIN", "334"); Expect(io, B64(a.User), "334"); Expect(io, B64(a.GetSecret()), "235");
                }
                Expect(io, "MAIL FROM:<" + a.Email + ">", "250");
                foreach (var one in to)
                {
                    var r = Command(io, "RCPT TO:<" + one + ">");
                    if (!r.StartsWith("25")) throw new MailException("Rien n'a été envoyé : le serveur refuse l'adresse " + one + ". " + r.Substring(3).Trim());
                }
                Expect(io, "DATA", "354");
                try
                {
                    io.Write(message.Replace("\r\n.", "\r\n..") + (message.EndsWith("\r\n") ? "" : "\r\n"), progress == null ? (Action<double>)null : p => progress.Report(p));
                    Expect(io, ".", "250");
                }
                catch (LostException) { throw new MailException("La connexion a été coupée pendant l'envoi. Regarde dans « Envoyés », ou demande au destinataire, avant de renvoyer."); }
                try { io.Write("QUIT\r\n"); } catch (MailException) { }
            }
        }

        static string Command(LineStream io, string cmd)
        {
            if (cmd != null) io.Write(cmd + "\r\n");
            var all = "";
            while (true) { var l = io.ReadLine(); all += l; if (l.Length < 4 || l[3] != '-') return all.Substring(all.Length - l.Length, 3) + all; }
        }

        static string Expect(LineStream io, string cmd, string code)
        {
            var r = Command(io, cmd);
            if (!r.StartsWith(code)) throw new MailException("Le serveur d'envoi a refusé : " + r.Substring(3).Trim());
            return r;
        }
    }
}
