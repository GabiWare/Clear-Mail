// Espace Courrier : menus du clic droit, gestion des dossiers et balai par dossier.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace TriMail
{
    public partial class App
    {
        List<BoxView> places = new List<BoxView>();     // dossiers ou un message peut etre range
        bool staleBoxes;    // des dossiers ont change depuis l'historique

        static T Above<T>(object o) where T : DependencyObject
        {
            var d = o as DependencyObject;
            while (d != null && !(d is T)) d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }

        void WireMenus()
        {
            var l = Lb("Boxes"); l.ContextMenu = NewMenu(); BoxView hit = null;
            // Le clic droit ouvre le menu sans changer de dossier.
            l.PreviewMouseRightButtonDown += (o, e) => { var i = Above<ListBoxItem>(e.OriginalSource); hit = i == null ? null : i.DataContext as BoxView; e.Handled = true; };
            l.ContextMenuOpening += (o, e) => { if (desk == null || desk.Folders.Count == 0) { e.Handled = true; return; } FillBoxMenu(l.ContextMenu, e.CursorLeft < 0 ? l.SelectedItem as BoxView : hit); };
            l.PreviewKeyDown += async (o, e) => { var b = l.SelectedItem as BoxView; if (b == null || !b.Own) return; if (e.Key == Key.F2) { e.Handled = true; await RenameBox(b); } else if (e.Key == Key.Delete) { e.Handled = true; await DeleteBox(b); } };
            l.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(async (o, e) => { var b = e.OriginalSource as Button; if (b != null) await CleanBox((BoxView)b.DataContext); }));

            var n = Lb("Notes"); n.ContextMenu = NewMenu();
            n.ContextMenuOpening += (o, e) => { if (Picked.Count == 0 || e.CursorLeft >= 0 && Above<ListBoxItem>(e.OriginalSource) == null) { e.Handled = true; return; } FillNoteMenu(n.ContextMenu); };
            Btn("ScopeAll").Click += async (o, e) => { Go("NavScan"); await RunScan(0); if (scan != null && scope == null) Go("NavSort"); };
            Btn("ScopeBack").Click += (o, e) => Space("Post");
            Box("DlgInput").KeyDown += (o, e) => { if (e.Key == Key.Enter) { e.Handled = true; CloseDialog(true); } };
        }

        ContextMenu NewMenu() { return new ContextMenu { Style = (Style)Win.FindResource("Menu"), ItemContainerStyle = (Style)Win.FindResource("MenuRow") }; }

        MenuItem Entry(string icon, string text, Func<Task> go, bool on = true)
        {
            var m = new MenuItem { Header = text, Tag = icon, IsEnabled = on, Style = (Style)Win.FindResource("MenuRow"), ItemContainerStyle = (Style)Win.FindResource("MenuRow") }; if (go != null) m.Click += async (o, e) => { if (e.OriginalSource == m) await go(); }; return m;
        }
        Separator Line() { return new Separator { Style = (Style)Win.FindResource("MenuLine") }; }

        void FillBoxMenu(ContextMenu m, BoxView b)
        {
            m.Items.Clear(); if (b == null) { m.Items.Add(Entry("\uE710", "Nouveau dossier…", () => NewBox(null))); return; }
            var r = b.Folder.Role; bool sub = !string.IsNullOrEmpty(b.Folder.Sep) && (r == FolderRole.Normal || r == FolderRole.Inbox);
            if (r == FolderRole.Trash) m.Items.Add(Entry("\uE74D", "Vider la corbeille…", () => CleanBox(b))); else if (b.CanClean) m.Items.Add(Entry("\uEA99", "Nettoyer ce dossier", () => CleanBox(b)));
            if (r != FolderRole.Drafts) m.Items.Add(Entry("\uE8C3", "Tout marquer comme lu", () => ReadBox(b)));
            if (r == FolderRole.Normal || r == FolderRole.Junk) m.Items.Add(Entry("\uE74D", "Mettre tous les messages à la corbeille…", () => EmptyBox(b)));
            if (m.Items.Count > 0) m.Items.Add(Line());
            m.Items.Add(Entry("\uE710", "Nouveau dossier…", () => NewBox(null))); if (sub) m.Items.Add(Entry("\uE8F4", "Nouveau sous-dossier…", () => NewBox(b)));
            m.Items.Add(Line());
            m.Items.Add(Entry("\uE70F", b.Own ? "Renommer…" : "Renommer (dossier de base)", () => RenameBox(b), b.Own));
            var to = Entry("\uE8DE", "Déplacer dans", null, b.Own);
            if (b.Own)
            {
                if (b.Folder.Parent != null) to.Items.Add(Entry("\uE80F", "Racine de la boîte", () => PlaceBox(b, null)));
                foreach (BoxView v in Lb("Boxes").Items) { var t = v; if ((t.Folder.Role == FolderRole.Normal || t.Folder.Role == FolderRole.Inbox) && !t.Folder.IsShelter && t != b && t.Folder.Raw != b.Folder.Parent && !t.Folder.Under(b.Folder) && !string.IsNullOrEmpty(t.Folder.Sep)) to.Items.Add(Entry(t.Icon, t.Label, () => PlaceBox(b, t.Folder))); }
                to.IsEnabled = to.Items.Count > 0;
            }
            m.Items.Add(to);
            m.Items.Add(Entry("\uE74D", b.Own || b.Folder.IsShelter ? "Supprimer ce dossier…" : "Supprimer (dossier de base)", () => DeleteBox(b), b.Own || b.Folder.IsShelter));
        }

        /// <summary>Les gestes moins courants, sous le bouton « Plus » au-dessus d'un message.</summary>
        void FillMore(ContextMenu m)
        {
            m.Items.Clear(); var l = Picked; bool seen = l.Any(n => !n.Seen), flag = l.Any(n => !n.Flagged), junk = box.Folder.Role == FolderRole.Junk;
            m.Items.Add(Entry("\uE8C3", seen ? "Marquer comme lu" : "Marquer comme non lu", () => MarkAll("\\Seen", seen)));
            m.Items.Add(Entry("\uE734", flag ? "Suivre" : "Ne plus suivre", () => MarkAll("\\Flagged", flag)));
            var to = Role(junk ? FolderRole.Inbox : FolderRole.Junk); if (box.Folder.Role != FolderRole.Sent && to != null) m.Items.Add(Entry("\uE7BA", junk ? "Pas indésirable" : "Indésirable", () => MoveTo(to)));
        }

        void FillNoteMenu(ContextMenu m)
        {
            m.Items.Clear(); var l = Picked; bool one = l.Count == 1; var r = box.Folder.Role; bool drafts = r == FolderRole.Drafts;
            if (one && !drafts) { m.Items.Add(Entry("\uE97A", "Répondre", () => Once(() => Answer(false)))); m.Items.Add(Entry("\uE8C2", "Répondre à tous", () => Once(() => Answer(true)))); m.Items.Add(Entry("\uE89C", "Transférer", () => Once(Forward))); m.Items.Add(Line()); }
            if (one && drafts && !Courier.IsOutbox(box.Folder)) { m.Items.Add(Entry("\uE70F", "Reprendre ce brouillon", () => Once(EditDraft))); m.Items.Add(Line()); }
            if (!drafts)
            {
                if (one || l.Any(n => n.Seen)) m.Items.Add(Entry("\uE715", "Marquer comme non lu", () => Unread())); if (!one && l.Any(n => !n.Seen)) m.Items.Add(Entry("\uE8C3", "Marquer comme lu", () => MarkAll("\\Seen", true)));
                bool flag = l.Any(n => !n.Flagged); m.Items.Add(Entry(flag ? "\uE734" : "\uE735", flag ? "Suivre" : "Ne plus suivre", () => MarkAll("\\Flagged", flag)));
                var to = Entry("\uE8DE", "Classer dans", null); FillPlaces(to.Items); m.Items.Add(to);
                var junk = Role(r == FolderRole.Junk ? FolderRole.Inbox : FolderRole.Junk); if (r != FolderRole.Sent && junk != null) m.Items.Add(Entry("\uE730", r == FolderRole.Junk ? "Pas indésirable" : "Indésirable", () => MoveTo(junk)));
                m.Items.Add(Line());
            }
            m.Items.Add(Entry("\uE74D", r == FolderRole.Trash ? "Effacer définitivement…" : "Supprimer", Discard));
        }

        /// <summary>Les dossiers en arborescence, puis de quoi en creer un pour ces messages ou pour cet expediteur.</summary>
        void FillPlaces(ItemCollection to)
        {
            foreach (var v in places) { var t = v; if (t.Folder.Raw != box.Folder.Raw) to.Add(Entry(t.Icon, new string('\u2003', t.Rank == 7 ? Math.Max(0, t.Branch.Count - 1) : 0) + t.Short, () => MoveTo(t.Folder))); }
            if (to.Count > 0) to.Add(Line()); to.Add(Entry("\uE8F4", "Nouveau dossier…", async () => { var l = Picked; var f = await NewBox(null); if (f != null && Picked.SequenceEqual(l)) await MoveTo(f); }));
            var n = Picked.FirstOrDefault(); if (n == null || box.Folder.Role == FolderRole.Sent || Picked.Any(x => x.From.Email != n.From.Email) || n.From.Email.IndexOf('@') < 1 || Me(n.From)) return;
            to.Add(Entry("\uE77B", "Dossier pour cet expéditeur…", () => FileSender(n.From.Email, n.From.Name.Length > 0 ? n.From.Name : n.From.Email)));
        }

        /// <summary>Range tous les messages d'un expediteur dans un dossier, cree au besoin.</summary>
        async Task FileSender(string email, string name)
        {
            if (busy || account == null) return; var a = account; var st = store; var s = scan; SenderMail mail = null;
            var toss = new HashSet<string>(s == null ? new string[0] : s.Whole.Where(i => i.Selected && i.Action == MailAction.Trash).Select(i => i.Folder.Raw + "\n" + i.Uid));
            if (!await Job(Mark.Loupe, "Recherche des messages", "Recherche impossible", 1, name, async p => { mail = await Task.Run(() => SenderMail.Find(a, email, (raw, uid) => toss.Contains(raw + "\n" + uid))); })) return;
            if (mail.Count == 0) { await Tell("Rien à ranger", mail.Elsewhere > 0 ? "Les messages de " + name + " sont déjà dans tes dossiers." : "Aucun message de " + name + " en réception."); return; }
            var all = mail.Folders; var start = System.Text.RegularExpressions.Regex.Replace(name, "[/\\\\*%\"\\x00-\\x1f.]+", " ").Trim(); if (start.Length > 60) start = start.Substring(0, 60).Trim();
            var leaf = await AskName("Un dossier pour " + name, Labels.N(mail.Count, "message y sera rangé", "messages y seront rangés") + ", lus ou non." + (mail.Elsewhere > 0 ? " " + Labels.N(mail.Elsewhere, "autre reste dans le dossier où tu l'avais mis", "autres restent dans les dossiers où tu les avais mis") + "." : "") + "\n\nTu pourras annuler depuis l'historique.", "Créer et ranger", start,
                x => SenderMail.Existing(all, place == null ? null : place.Raw, x) != null ? null : Shelf.NameError(x, place == null ? null : place.Raw, all), all, null);
            if (leaf == null || a != account || busy) return;
            var up = place == null ? null : place.Raw; var j = new Journal { Date = DateTime.UtcNow, AccountId = a.Id, AccountEmail = a.Email, Kind = "dossier" }; var gone = new HashSet<string>(); Folder to = null; int total = mail.Count;
            bool ok = await Job(Mark.Folder, "Rangement en cours", "Rangement interrompu", total, "Vers « " + leaf + " »", async p => { to = await Task.Run(() => mail.File(a, up, leaf, j, st, p, (raw, uid) => gone.Add(raw + "\n" + uid))); });
            if (s != null) { Func<List<MailItem>, List<MailItem>> rest = l => l.Where(i => !gone.Contains(i.Folder.Raw + "\n" + i.Uid)).ToList(); s.Items = rest(s.Items); if (s.All != null) s.All = rest(s.All); if (to != null && s.Folders.All(f => f.Raw != to.Raw)) s.Folders.Add(to); }
            staleBoxes = true; RefreshLists(); if (scan != null) { Lb("Senders").SelectedItem = null; RefreshMails(); ShowSummary(); }
            if (F<Grid>("Post").IsVisible && desk != null) { if (j.Moves.Count > 0) lastMove = j; await ReloadBoxes(box == null ? null : box.Folder.Raw); await LoadBox(false); }
            int n = j.Moves.Sum(m => m.Count); if (ok) await Tell("C'est rangé", Labels.N(n, "message rangé", "messages rangés") + " dans « " + to.Label + " »." + (n < total ? "\n\n" + Labels.N(total - n, "message n'a pas pu être déplacé.", "messages n'ont pas pu être déplacés.") : "") + "\n\nPour y ajouter ses prochains messages, refais la même action : le dossier sera réutilisé.");
        }

        /// <summary>Le clic droit vient peut-etre de choisir le message : on attend qu'il soit ouvert.</summary>
        async Task Once(Action go) { var n = Picked.FirstOrDefault(); if (await Opened(n) && letter != null) go(); }
        async Task Unread() { if (Picked.Count == 1) await Opened(Picked[0]); await MarkAll("\\Seen", false); }
        async Task<bool> Opened(Note n)
        {
            for (int i = 0; i < 300 && n != null && reading == n && letter == null && Txt("ReEmpty").Text == "Ouverture…"; i++) await Task.Delay(50);
            return n != null && reading == n;
        }

        // ------------------------------------------------------------ Dossiers

        /// <summary>Affiche les dossiers en arborescence. raw : celui qui reste choisi.</summary>
        void ShowBoxes(string raw)
        {
            var old = Lb("Boxes").ItemsSource as List<BoxView>; var all = desk.Folders; var l = all.Where(f => f.Role != FolderRole.Skip).Select(f => new BoxView { Folder = f }).ToList(); var by = l.ToDictionary(v => v.Folder.Raw);
            foreach (var v in l)
            {
                var path = new List<string> { v.Folder.Leaf ?? v.Label }; var f = v.Folder; BoxView up;
                while (v.Rank == 7 && f.Parent != null && by.TryGetValue(f.Parent, out up) && up.Rank == 7 && path.Count < 20) { f = up.Folder; path.Insert(0, f.Leaf); }
                v.Branch = path; v.Rooted = v.Rank == 7 && f.Parent != null && !by.ContainsKey(f.Parent);
            }
            l.Sort((a, b) =>
            {
                if (a.Rank != b.Rank) return a.Rank.CompareTo(b.Rank);
                for (int i = 0; i < Math.Min(a.Branch.Count, b.Branch.Count); i++) { int c = string.Compare(a.Branch[i], b.Branch[i], StringComparison.CurrentCultureIgnoreCase); if (c != 0) return c; }
                return a.Branch.Count.CompareTo(b.Branch.Count);
            });
            if (old != null) foreach (var o in old.Where(x => x.Count > 0 && by.ContainsKey(x.Folder.Raw))) by[o.Folder.Raw].Count = o.Count;
            loading = true; Lb("Boxes").ItemsSource = l; places = l.Where(v => v.Folder.Role != FolderRole.Drafts && v.Folder.Role != FolderRole.Sent && v.Folder.Role != FolderRole.All).ToList();
            BoxView keep = null; if (raw != null && by.TryGetValue(raw, out keep)) { keep.Folder.UidValidity = box == null ? 0 : box.Folder.UidValidity; box = keep; Lb("Boxes").SelectedItem = keep; if (F<Grid>("PoList").IsVisible) Txt("PoTitle").Text = keep.Label; }
            loading = false; if (keep == null) Lb("Boxes").SelectedItem = l.First(v => v.Folder.Role == FolderRole.Inbox);
        }

        async Task ReloadBoxes(string raw)
        {
            var d = desk; if (d == null) return; staleBoxes = false; List<Folder> l = null;
            if (!await Wait("Lecture impossible", "Lecture des dossiers…", async () => { l = await d.Do(c => c.ListFolders()); }) || d != desk) return;
            d.Folders = l; ShowBoxes(raw);
        }

        async Task<Folder> NewBox(BoxView parent)
        {
            if (desk == null || desk.Folders.Count == 0 || await Tidying()) return null; var d = desk; var p = parent == null ? null : parent.Folder; var all = d.Folders;
            var name = await AskName(p == null ? "Nouveau dossier" : "Nouveau sous-dossier de « " + parent.Label + " »", "Choisis un nom et un emplacement.", "Créer", "", s => Shelf.NameError(s, place == null ? null : place.Raw, all), all, p); if (name == null || d != desk) return null; var up = place; string raw = null;
            if (!await Wait("Création impossible", "Création du dossier…", async () => { raw = await d.Do(c => c.Add(up, name, all), false); })) return null;
            await ReloadBoxes(box == null ? null : box.Folder.Raw); Txt("PoInfo").Text = "Dossier « " + name + " » créé."; return d != desk ? null : d.Folders.FirstOrDefault(f => f.Raw == raw) ?? SenderMail.Existing(d.Folders, up == null ? null : up.Raw, name);
        }

        async Task RenameBox(BoxView b)
        {
            if (desk == null || !b.Own || await Tidying()) return; var d = desk; var f = b.Folder; var all = d.Folders; string raw = null;
            var name = await AskName("Renommer « " + f.Leaf + " »", "Ses messages ne changent pas.", "Renommer", f.Leaf, s => Shelf.NameError(s, f.Parent, all, f)); if (name == null || name == f.Leaf || d != desk) return;
            if (!await Wait("Changement impossible", "Changement de nom…", async () => { raw = await d.Do(c => c.Rename(f, name), false); })) return;
            await Follow(f, raw); Txt("PoInfo").Text = "Dossier renommé « " + name + " ».";
        }

        async Task PlaceBox(BoxView b, Folder to)
        {
            if (desk == null || !b.Own || await Tidying()) return; var d = desk; var f = b.Folder; var all = d.Folders; string raw = null; var no = Shelf.NameError(f.Leaf, to == null ? null : to.Raw, all, f);
            if (no != null) { await Tell("Déplacement impossible", no); return; }
            if (!await Wait("Déplacement impossible", "Déplacement du dossier…", async () => { raw = await d.Do(c => c.Place(f, to, all), false); })) return;
            await Follow(f, raw); Txt("PoInfo").Text = "« " + f.Leaf + " » déplacé " + (to == null ? "à la racine." : "dans « " + new BoxView { Folder = to }.Label + " ».");
        }

        /// <summary>Un dossier a change d'adresse : l'historique, l'analyse et le message en cours suivent.</summary>
        async Task Follow(Folder was, string raw)
        {
            var head = was.Raw + was.Sep; bool tree = !desk.Account.Outlook && !string.IsNullOrEmpty(was.Sep);
            Func<string, string> map = r => r == null ? null : r == was.Raw ? raw : tree && r.StartsWith(head, StringComparison.Ordinal) ? raw + r.Substring(was.Raw.Length) : r;
            var mine = store.D.History.Where(j => j.AccountId == account.Id).ToList(); if (lastMove != null && !mine.Contains(lastMove)) mine.Add(lastMove);
            foreach (var m in mine.SelectMany(j => j.Moves)) { m.From = map(m.From); m.To = map(m.To); } foreach (var x in mine.SelectMany(j => j.Lost)) x.Parent = map(x.Parent);
            if (draft != null) draft.SourceRaw = map(draft.SourceRaw); if (scan != null) foreach (var f in scan.Folders) f.Raw = map(f.Raw);
            await ReloadBoxes(box == null ? null : map(box.Folder.Raw)); if (desk == null) return; var by = desk.Folders.GroupBy(f => f.Raw).ToDictionary(g => g.Key, g => g.First()); Folder now;
            foreach (var m in mine.SelectMany(j => j.Moves)) if (m.From != null && by.TryGetValue(m.From, out now)) m.FromLabel = now.Label;
            if (scan != null) foreach (var f in scan.Folders) if (by.TryGetValue(f.Raw, out now)) { f.Name = now.Name; f.Leaf = now.Leaf; f.Path = now.Path; f.Parent = now.Parent; }
            store.Save(); stale = true;
        }

        async Task ReadBox(BoxView b)
        {
            var d = desk; if (d == null) return; int n = 0; if (!await Ask("Tout marquer comme lu ?", "Tous les messages non lus de « " + b.Label + " » seront marqués comme lus.", "Tout marquer")) return;
            if (!await Wait("Modification impossible", "Modification…", async () => { n = await d.Do(c => { c.Open(b.Folder.Raw, false); var l = c.Unseen(); for (int i = 0; i < l.Count; i += 500) c.Mark(l.Skip(i).Take(500).ToList(), "\\Seen", true); return l.Count; }); })) return;
            b.Count = 0; if (box == b) { foreach (var x in notes) x.Seen = true; if (Picked.Count > 0) Tools(); } Txt("PoInfo").Text = n == 0 ? "Tout était déjà lu." : Labels.N(n, "message marqué lu.", "messages marqués lus.");
        }

        /// <summary>Note l'operation dans l'historique, et retire ces messages de l'analyse en cours.</summary>
        void Record(Journal j, string what, List<Folder> from)
        {
            int n = j.Moves.Sum(m => m.Count); j.Detail = what + (n > 0 ? " : " + n.ToString("N0") + " vers Corbeille" : ""); lastMove = j; if (n > 0) { store.D.History.Insert(0, j); store.Save(); RefreshLists(); }
            if (scan == null) return; var raws = new HashSet<string>(from.Select(f => f.Raw)); int was = scan.Items.Count; scan.Items = scan.Items.Where(i => !raws.Contains(i.Folder.Raw)).ToList(); stale |= scan.Items.Count != was;
        }

        async Task<int> Total(Desk d, List<Folder> l) { int n = 0; bool ok = await Wait("Lecture impossible", "Lecture du dossier…", async () => { n = await d.Do(c => l.Sum(f => { c.Open(f.Raw, true); return c.Search("ALL").Count; })); }); return ok ? n : -1; }

        async Task EmptyBox(BoxView b)
        {
            if (desk == null || await Tidying()) return; var d = desk; var f = b.Folder; var one = new List<Folder> { f }; int n = await Total(d, one); if (n < 0 || d != desk) return;
            if (n == 0) { await Tell("Dossier déjà vide", "« " + b.Label + " » ne contient aucun message."); return; }
            if (!await Ask("Vider « " + b.Label + " » ?", Labels.N(n, "message ira", "messages iront") + " à la corbeille, même les utiles. Le dossier reste.\n\nTu pourras annuler tant que la corbeille n'est pas vidée.", "Mettre à la corbeille", true, true)) return;
            var j = new Journal { Date = DateTime.UtcNow, AccountId = account.Id, AccountEmail = account.Email, Kind = "courrier" }; var bin = Role(FolderRole.Trash);
            bool ok = await Wait("Opération interrompue", "Déplacement vers la corbeille…", async () => { await d.Do(c => Shelf.Empty(c, j, f, bin), false); }); if (d != desk) return;
            if (j.Moves.Count > 0) Record(j, "Dossier « " + b.Label + " » vidé", ok ? one : new List<Folder>()); if (f.Role == FolderRole.Inbox) b.Count = 0;
            if (box == b) await LoadBox(false); else ListInfo(); if (ok) Txt("PoInfo").Text = Labels.N(j.Moves.Sum(m => m.Count), "message mis", "messages mis") + " à la corbeille.";
        }

        async Task DeleteBox(BoxView b)
        {
            if (desk == null || !b.Own && !b.Folder.IsShelter || await Tidying()) return; var d = desk; var f = b.Folder; var all = d.Folders; var tree = Shelf.Tree(f, all); int subs = tree.Count - 1, n = await Total(d, tree); if (n < 0 || d != desk) return;
            if (!await Ask("Supprimer « " + b.Label + " » ?", (subs > 0 ? "Le dossier et " + Labels.N(subs, "sous-dossier seront supprimés", "sous-dossiers seront supprimés") + ".\n\n" : "") + (n > 0 ? Labels.N(n, "message ira", "messages iront") + " à la corbeille.\n\nTu pourras annuler tant que la corbeille n'est pas vidée." : "Il ne contient aucun message."), "Supprimer le dossier", true, true)) return;
            var j = new Journal { Date = DateTime.UtcNow, AccountId = account.Id, AccountEmail = account.Email, Kind = "courrier" }; var bin = Role(FolderRole.Trash); var a = account; bool back = false;
            bool ok = await Wait("Suppression impossible", "Suppression du dossier…", async () =>
            {
                try { await d.Do(c => { Shelf.Delete(c, j, f, all, bin); return 0; }, false); }
                catch (MailException e)
                {
                    // Le dossier est reste : ses messages y retournent.
                    if (e is LostException || j.Moves.Count == 0) throw; Exception no = null; try { Undoing(a, j); back = true; } catch (MailException x) { no = x; }
                    throw new MailException(e.Message + (no == null ? "\n\nLe dossier et ses messages sont restés à leur place." : "\n\nSes messages sont dans la corbeille : utilise « Annuler » pour les remettre."), e);
                }
            });
            if (d != desk) return; bool gone = box != null && tree.Any(x => x.Raw == box.Folder.Raw);
            if (!back && (j.Moves.Count > 0 || j.Lost.Count > 0)) Record(j, "Dossier « " + b.Label + " » supprimé", ok ? tree : new List<Folder>());
            await ReloadBoxes(gone && ok ? null : box == null ? null : box.Folder.Raw); if (gone && !ok && desk == d) await LoadBox(false);
            if (ok) { if (gone) await Settled(); Txt("PoInfo").Text = "Dossier « " + b.Label + " » supprimé."; }
        }

        /// <summary>La reception se recharge apres une suppression : on attend, pour que le message final reste affiche.</summary>
        async Task Settled() { for (int i = 0; i < 200 && desk != null && desk.Busy; i++) await Task.Delay(50); await Task.Delay(50); }

        void Undoing(Account a, Journal j) { Engine.Undo(a, j, new Store(null)); }

        /// <summary>Balai : analyse et nettoie un seul dossier.</summary>
        async Task CleanBox(BoxView b)
        {
            if (await Tidying()) return; if (b.Folder.Role == FolderRole.Trash) { Space("Body"); Go("NavTrash"); return; }
            Space("Body"); Go("NavScan"); await RunScan(0, b.Folder.Raw); if (scan == null || scope == null || scope.Raw != b.Folder.Raw) return;
            var by = scan.Items.ToLookup(i => Plan.Of(i)); Open(by[Bucket.Toss].Any() ? Bucket.Toss : by[Bucket.Verify].Any() ? Bucket.Verify : by[Bucket.Keep].Any() ? Bucket.Keep : Bucket.Toss);
        }

        Folder place;     // emplacement choisi dans la derniere question, nul : racine

        async Task<string> AskName(string title, string text, string yes, string start, Func<string, string> check, List<Folder> all = null, Folder parent = null)
        {
            place = parent; var where = all == null ? null : new[] { C<Folder>("Racine de la boîte", null) }.Concat(all.Where(f => (f.Role == FolderRole.Normal || f.Role == FolderRole.Inbox) && !f.IsShelter && !string.IsNullOrEmpty(f.Sep)).OrderBy(f => f.Role != FolderRole.Inbox).ThenBy(f => f.Label, StringComparer.CurrentCultureIgnoreCase).Select(f => C(f.Label, f))).ToArray();
            if (where != null) { Cb("DlgPlace").ItemsSource = where; Cb("DlgPlace").SelectedItem = where.FirstOrDefault(x => x.Value != null && parent != null && x.Value.Raw == parent.Raw) ?? where[0]; }
            var t = Box("DlgInput"); var v = start; string no = null;
            while (true)
            {
                var ask = Ask(title, no ?? text, yes); Txt("DlgText").Foreground = Br(no == null ? "#D5D5D9" : "#FCA5A5"); Show("DlgInput", true); Show("DlgWhere", where != null && where.Length > 1); t.Text = v; t.Focus(); t.SelectAll();
                bool ok = await ask; v = t.Text.Trim(); if (!ok) return null; if (where != null) place = Get<Folder>("DlgPlace"); no = check(v); if (no == null) return v;
            }
        }
    }
}
