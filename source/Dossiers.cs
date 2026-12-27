// Dossiers de la boite : creer, renommer, deplacer, supprimer. Un dossier supprime envoie d'abord
// ses messages a la corbeille, et l'annulation le recree.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TriMail
{
    /// <summary>Dossier supprime, garde dans l'historique pour pouvoir le recreer.</summary>
    public class LostFolder { public string Raw { get; set; } public string Parent { get; set; } public string Name { get; set; } }

    public abstract partial class MailClient
    {
        /// <summary>Cree un dossier (parent nul : a la racine) et renvoie son nom exact.</summary>
        public abstract string Add(Folder parent, string leaf, List<Folder> all);
        public abstract string Rename(Folder f, string leaf);
        public abstract string Place(Folder f, Folder parent, List<Folder> all);
        /// <summary>Supprime des dossiers deja vides, les plus profonds d'abord. Le dernier est celui choisi.</summary>
        public abstract void Remove(List<Folder> tree);
        public abstract List<uint> Unseen();
    }

    public partial class ImapClient
    {
        /// <summary>Certains serveurs rangent tout sous INBOX : un dossier cree ailleurs serait refuse.</summary>
        static string Root(List<Folder> all)
        {
            var sep = all.Select(f => f.Sep).FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? ""; if (sep.Length == 0) return "";
            var sub = all.Where(f => !f.Raw.Equals("INBOX", StringComparison.OrdinalIgnoreCase)).ToList(); var p = "INBOX" + sep;
            return sub.Count > 0 && sub.All(f => f.Raw.StartsWith(p, StringComparison.OrdinalIgnoreCase)) ? sub[0].Raw.Substring(0, p.Length) : "";
        }

        static string Join(Folder parent, string leaf, List<Folder> all)
        {
            if (parent == null) return Root(all) + EncodeUtf7(leaf);
            if (string.IsNullOrEmpty(parent.Sep)) throw new MailException("Ce fournisseur n'accepte pas de sous-dossiers.");
            return parent.Raw + parent.Sep + EncodeUtf7(leaf);
        }

        /// <summary>Un dossier non "abonne" resterait invisible dans d'autres logiciels de mail.</summary>
        void Follow(string raw, bool on) { try { Run((on ? "SUBSCRIBE " : "UNSUBSCRIBE ") + Quote(raw)); } catch (LostException) { throw; } catch (MailException) { } }

        public override string Add(Folder parent, string leaf, List<Folder> all) { var raw = Join(parent, leaf, all); Create(raw); Follow(raw, true); return raw; }

        /// <summary>Un dossier ouvert ne se renomme ni ne se supprime sur certains serveurs.</summary>
        string To(Folder f, string raw) { Open("INBOX", true); Run("RENAME " + Quote(f.Raw) + " " + Quote(raw)); Follow(f.Raw, false); Follow(raw, true); return raw; }

        public override string Rename(Folder f, string leaf) { int i = string.IsNullOrEmpty(f.Sep) ? -1 : f.Raw.LastIndexOf(f.Sep, StringComparison.Ordinal); return To(f, f.Raw.Substring(0, i + 1) + EncodeUtf7(leaf)); }
        public override string Place(Folder f, Folder parent, List<Folder> all) { return To(f, Join(parent, f.Leaf, all)); }

        public override void Remove(List<Folder> tree)
        {
            foreach (var f in tree)
            {
                Open(f.Raw, true); if (Search("UNDELETED").Count > 0) throw new MailException("« " + f.Leaf + " » contient encore des messages. Il n'a pas été supprimé.");
                Open("INBOX", true); Run("DELETE " + Quote(f.Raw)); Follow(f.Raw, false);
            }
        }

        public override List<uint> Unseen() { return Search("UNSEEN"); }

        public static string EncodeUtf7(string s)
        {
            return Regex.Replace(s, @"&|[^\x20-\x7E]+", m => m.Value == "&" ? "&-" : "&" + Convert.ToBase64String(Encoding.BigEndianUnicode.GetBytes(m.Value)).TrimEnd('=').Replace('/', ',') + "-");
        }
    }

    public partial class OutlookClient
    {
        dynamic Dir(Folder f) { return f == null ? Call(() => store.GetRootFolder()) : Call(() => ns.GetFolderFromID(f.Raw, store.StoreID)); }

        public override string Add(Folder parent, string leaf, List<Folder> all) { return Guard(() => { dynamic p = Dir(parent); changed = true; return (string)Call(() => p.Folders.Add(leaf).EntryID); }); }
        public override string Rename(Folder f, string leaf) { return Guard(() => { dynamic d = Dir(f); changed = true; Call(() => { d.Name = leaf; return null; }); return (string)Call(() => d.EntryID); }); }
        public override string Place(Folder f, Folder parent, List<Folder> all) { return Guard(() => { dynamic d = Dir(f), p = Dir(parent); changed = true; Call(() => { d.MoveTo(p); return null; }); return (string)Call(() => d.EntryID); }); }
        /// <summary>Outlook met le dossier entier, sous-dossiers compris, dans Elements supprimes.</summary>
        public override void Remove(List<Folder> tree) { Guard(() => { dynamic d = Dir(tree[tree.Count - 1]); folder = null; listed = null; changed = true; Call(() => { d.Delete(); return null; }); return 0; }); }
        public override List<uint> Unseen() { return Guard(() => List().Where(i => !Get(i).Seen).ToList()); }
    }

    /// <summary>Tous les messages d'un expediteur, prets a rejoindre son dossier.</summary>
    public class SenderMail
    {
        public List<Folder> Folders; public List<KeyValuePair<Folder, List<Note>>> Found = new List<KeyValuePair<Folder, List<Note>>>();
        /// <summary>Deja ranges par l'utilisateur dans ses propres dossiers : ils y restent.</summary>
        public int Elsewhere;
        public int Count { get { return Found.Sum(x => x.Value.Count); } }

        /// <summary>Lecture seule. skip : messages coches pour la corbeille, a laisser de cote.</summary>
        public static SenderMail Find(Account a, string email, Func<string, uint, bool> skip)
        {
            var res = new SenderMail(); var seen = new HashSet<string>();
            using (var c = Engine.Connect(a))
            {
                res.Folders = c.ListFolders(); var order = new[] { FolderRole.Inbox, FolderRole.Normal, FolderRole.All };
                foreach (var f in res.Folders.Where(x => order.Contains(x.Role)).OrderBy(x => Array.IndexOf(order, x.Role)))
                {
                    f.UidValidity = c.Open(f.Raw, true); var ids = c.Find(email); var hits = new List<Note>();
                    for (int i = 0; i < ids.Count; i += 500) hits.AddRange(c.Notes(ids.Skip(i).Take(500).ToList()).Where(n => string.Equals(n.From.Email, email, StringComparison.OrdinalIgnoreCase)));
                    // Gmail montre aussi dans ses archives ce qui est deja ailleurs.
                    if (f.Role == FolderRole.All) hits = hits.Where(n => n.MessageId.Length == 0 || !seen.Contains(n.MessageId)).ToList();
                    foreach (var n in hits) if (n.MessageId.Length > 0) seen.Add(n.MessageId);
                    if (f.Role == FolderRole.Normal && !f.IsShelter) { res.Elsewhere += hits.Count; continue; }
                    hits = hits.Where(n => !skip(f.Raw, n.Uid)).ToList(); if (hits.Count > 0) res.Found.Add(new KeyValuePair<Folder, List<Note>>(f, hits));
                }
            }
            return res;
        }

        public static Folder Existing(List<Folder> all, string parent, string leaf) { return all.FirstOrDefault(f => f.Role == FolderRole.Normal && !f.IsShelter && (f.Parent ?? "") == (parent ?? "") && string.Equals(f.Leaf, leaf, StringComparison.CurrentCultureIgnoreCase)); }

        /// <summary>Cree le dossier s'il manque et y range les messages. Annulable depuis l'historique. gone recoit ce qui est parti.</summary>
        public Folder File(Account a, string parent, string leaf, Journal j, Store store, IProgress<double> progress, Action<string, uint> gone)
        {
            int done = 0, total = Math.Max(1, Count);
            using (var c = Engine.Connect(a))
            {
                var all = c.ListFolders(); var to = Existing(all, parent, leaf);
                if (to == null)
                {
                    var up = parent == null ? null : all.FirstOrDefault(f => f.Raw == parent); if (parent != null && up == null) throw new MailException("Le dossier choisi n'existe plus.");
                    var raw = c.Add(up, leaf, all); all = c.ListFolders(); to = all.FirstOrDefault(f => f.Raw == raw) ?? Existing(all, parent, leaf); if (to == null) throw new MailException("Le dossier vient d'être créé, mais le serveur ne le montre pas encore. Réessaie dans un instant.");
                }
                c.Moved = n => progress.Report(100.0 * (done + n) / total);
                foreach (var g in Found)
                {
                    uint v = c.Open(to.Raw, true); Engine.CheckValidity(c.Open(g.Key.Raw, false), g.Key.UidValidity); var l = g.Value.OrderBy(n => n.Uid).ToList();
                    for (int i = 0; i < l.Count; i += 500)
                    {
                        var part = l.Skip(i).Take(500).ToList();
                        try { Desk.Shift(c, j, part, g.Key, to, v); }
                        finally
                        {
                            // Meme en cas de coupure, ce qui est parti reste annulable.
                            if (j.Moves.Count > 0) { j.Detail = j.Moves.Sum(m => m.Count).ToString("N0") + " vers " + to.Label; if (!store.D.History.Contains(j)) store.D.History.Insert(0, j); store.Save(); }
                        }
                        foreach (var n in part) if (!c.NotMoved.Contains(n.Uid)) gone(g.Key.Raw, n.Uid);
                        done += part.Count; progress.Report(100.0 * done / total);
                    }
                }
                return to;
            }
        }
    }

    /// <summary>Operations sur un dossier entier.</summary>
    public static class Shelf
    {
        public static List<Folder> Tree(Folder top, List<Folder> all) { return all.Where(f => f.Raw == top.Raw || f.Under(top)).OrderByDescending(f => (f.Path ?? f.Raw).Length).ToList(); }

        /// <summary>Raison pour laquelle ce nom est refuse, ou null.</summary>
        public static string NameError(string leaf, string parentRaw, List<Folder> all, Folder self = null)
        {
            if (leaf.Length == 0) return "Écris un nom.";
            if (leaf.Length > 60) return "Ce nom est trop long : 60 caractères au maximum.";
            var bad = "/\\*%\"" + string.Concat(all.Select(f => f.Sep ?? "").Distinct()); var hit = leaf.FirstOrDefault(c => c < 32 || c == 127 || bad.IndexOf(c) >= 0);
            if (leaf.Any(c => c < 32 || c == 127 || bad.IndexOf(c) >= 0)) return "Ce caractère n'est pas accepté dans un nom de dossier : " + (hit < 32 ? "retour à la ligne" : hit.ToString());
            if (ImapClient.RoleOf(new List<string>(), leaf, "/") != FolderRole.Normal || leaf.Equals(Folder.Shelter, StringComparison.OrdinalIgnoreCase)) return "Ce nom est réservé à un dossier de base. Choisis-en un autre.";
            if (all.Any(f => (self == null || f.Raw != self.Raw) && f.Role != FolderRole.Skip && (f.Parent ?? "") == (parentRaw ?? "") && string.Equals(f.Leaf, leaf, StringComparison.CurrentCultureIgnoreCase))) return "Un dossier porte déjà ce nom à cet endroit.";
            return null;
        }

        /// <summary>Envoie tous les messages d'un dossier a la corbeille, en notant de quoi annuler.</summary>
        public static int Empty(MailClient c, Journal j, Folder f, Folder bin)
        {
            uint to = bin == null ? 0 : c.Open(bin.Raw, true); f.UidValidity = c.Open(f.Raw, false); var ids = c.Search("ALL"); int n = 0;
            if (ids.Count > 0 && bin == null) throw new MailException("Cette boîte n'a pas de dossier Corbeille : ses messages n'auraient nulle part où aller.");
            for (int i = 0; i < ids.Count; i += 500)
            {
                var part = c.Notes(ids.Skip(i).Take(500).ToList()); if (part.Count == 0) continue;
                n += Desk.Shift(c, j, part, f, bin, to);
                if (c.NotMoved.Count > 0) throw new MailException(Labels.N(c.NotMoved.Count, "message n'a pas pu être déplacé", "messages n'ont pas pu être déplacés") + " depuis « " + f.Leaf + " ».");
            }
            return n;
        }

        /// <summary>Vide le dossier et ses sous-dossiers, puis les supprime.</summary>
        public static void Delete(MailClient c, Journal j, Folder top, List<Folder> all, Folder bin)
        {
            var tree = Tree(top, all); foreach (var f in tree) Empty(c, j, f, bin);
            c.Remove(tree);
            foreach (var f in Enumerable.Reverse(tree)) j.Lost.Add(new LostFolder { Raw = f.Raw, Parent = f.Parent, Name = f.Leaf });
        }

        /// <summary>Recree les dossiers supprimes, parents d'abord, avant d'y remettre leurs messages.</summary>
        public static void Restore(MailClient c, Journal j)
        {
            foreach (var l in j.Lost.ToList())
            {
                var all = c.ListFolders(); var at = all.FirstOrDefault(f => f.Raw == l.Raw); var up = l.Parent == null ? null : all.FirstOrDefault(f => f.Raw == l.Parent && f.Role != FolderRole.Skip); var raw = l.Raw;
                if (at == null)
                {
                    var same = all.FirstOrDefault(f => f.Role == FolderRole.Normal && (f.Parent ?? "") == (up == null ? "" : up.Raw) && string.Equals(f.Leaf, l.Name, StringComparison.OrdinalIgnoreCase));
                    raw = same != null ? same.Raw : c.Add(up, l.Name, all);
                }
                else if (at.Role == FolderRole.Skip) raw = c.Place(at, up, all);     // Outlook : il attendait dans Elements supprimes
                foreach (var m in j.Moves.Where(m => m.From == l.Raw)) m.From = raw;
                foreach (var x in j.Lost.Where(x => x.Parent == l.Raw)) x.Parent = raw;
                j.Lost.Remove(l);
            }
        }
    }
}
