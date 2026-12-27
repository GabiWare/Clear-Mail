// Clear Mail - tests du moteur sur la boite fictive.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using TriMail;

static class Tests
{
    static int ok, bad;
    static void Check(string name, bool cond, string info = "")
    {
        if (cond) ok++; else { bad++; Console.WriteLine("ECHEC  " + name + "  " + info); }
    }
    static void Eq(string name, object got, object want) { Check(name, Equals(got, want), "obtenu : " + got + " / attendu : " + want); }
    static bool Throws(Action a) { try { a(); return false; } catch (MailException) { return true; } }

    class P<T> : IProgress<T> { public void Report(T v) { } }

    static ScanResult Scan(Account a, Store s, int months = 0) { return Engine.Scan(a, s.D, months, new P<ScanProgress>(), CancellationToken.None); }

    static Verdict Judge(string from, string subject, string extra = "", string auth = "pass", Context ctx = null, FolderRole role = FolderRole.Inbox)
    {
        var h = Headers.Parse("Authentication-Results: mx; dmarc=" + auth + "\r\nFrom: " + from + "\r\nSubject: " + subject + "\r\n" + extra);
        return Classifier.Classify(h, role, false, false, ctx ?? new Context { Me = "moi@test.fr" }, null, DateTime.Now);
    }

    static int Main(string[] args)
    {
        ServicePointManager.Expect100Continue = false;
        AppDomain.CurrentDomain.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromSeconds(2));
        // Trois parties independantes, lancees en meme temps par construire.ps1.
        var part = args.Length > 0 ? args[0] : "tout";
        if (part == "base" || part == "tout") Base();
        if (part == "grosses" || part == "tout") Big();
        if (part == "auto" || part == "tout") Auto();
        if (part == "volume" || part == "tout") Volume();
        if (part == "courrier" || part == "tout") Courrier();
        Console.WriteLine(part + " : " + ok + " reussis, " + bad + " echecs");
        return bad;
    }

    static string Sig(ScanResult r) { return string.Join("\n", r.Items.Select(i => i.Folder.Raw + i.Uid + i.Category + i.Action + i.Selected + i.Seen + i.Subject).OrderBy(x => x, StringComparer.Ordinal)); }

    static void Big()
    {
        var dir = Path.Combine(Path.GetTempPath(), "trimail-" + Guid.NewGuid().ToString("N"));
        using (var srv = new DemoServer())
        {
            for (int i = 0; i < 3000; i++) srv.Add("INBOX", "Liste", "n@liste.example", "Offre " + i, i % 900, "List-Unsubscribe: <https://x.fr/u>");
            var a = srv.Account(); var s = new Store(null);
            Func<int, ScanResult> scan = m => Engine.Scan(a, s.D, m, new P<ScanProgress>(), CancellationToken.None, dir);
            var sure = Sig(Scan(a, s)); srv.HeaderBytes = 0;
            Eq("memoire : premier passage", Sig(scan(0)), sure); long full = srv.HeaderBytes; srv.HeaderBytes = 0;
            Eq("memoire : second passage identique", Sig(scan(0)), sure);
            Check("memoire : presque rien a relire", srv.HeaderBytes < full / 20, srv.HeaderBytes + " / " + full);
            Check("memoire : illisible en clair", Directory.GetFiles(dir, "*.bin", SearchOption.AllDirectories).All(f => !System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(f)).Contains("liste.example")));
            srv.Add("INBOX", "Nouveau", "x@y.example", "Tout neuf", 0); srv["INBOX"].Msgs.RemoveAll(m => m.Raw.Contains("rdv@cabinet")); srv["INBOX"].Msgs[0].Flags.Add("\\Flagged");
            var r = scan(0);
            Check("memoire : ajout, suppression et etat suivis", r.Items.Any(i => i.Subject == "Tout neuf") && !r.Items.Any(i => i.From.Email.StartsWith("rdv@")) && r.Items.Any(i => i.Flagged));
            Eq("memoire : periode reduite", Sig(scan(1)), Sig(Scan(a, s, 1)));

            // Fichier tronque, comme apres une coupure de courant
            sure = Sig(Scan(a, s)); var big = Directory.GetFiles(dir, "*.bin", SearchOption.AllDirectories).OrderByDescending(f => new FileInfo(f).Length).First();
            using (var f = File.OpenWrite(big)) f.SetLength(f.Length * 2 / 3);
            Eq("memoire : fichier tronque", Sig(scan(0)), sure); Eq("memoire : reparee", Sig(scan(0)), sure);
            srv["INBOX"].Validity++; srv.HeaderBytes = 0; Eq("memoire : dossier recree", Sig(scan(0)), sure); Check("memoire : dossier recree relu", srv.HeaderBytes > full / 2);

            // Suppression massive puis nettoyage de la memoire
            srv["INBOX"].Msgs.RemoveAll(m => m.Raw.Contains("n@liste.example") && m.Uid % 10 != 0); long size = new FileInfo(big).Length;
            sure = Sig(Scan(a, s)); Eq("memoire : tri massif", Sig(scan(0)), sure); Check("memoire : allegee", new FileInfo(big).Length < size / 2); Eq("memoire : apres allegement", Sig(scan(0)), sure);

            // Coupures repetees du serveur
            HeaderCache.Forget(dir, a); Check("memoire effacee avec le compte", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length == 0);
            srv.DropEvery = 4; Eq("reprise apres coupures", Sig(scan(0)), sure); srv.DropEvery = 0;

            // Coupure en plein deplacement : l'annulation doit retrouver les messages
            r = scan(0); var before = srv["INBOX"].Msgs.Count; srv.DropMove = true;
            Check("coupure pendant un rangement", Throws(() => Engine.Apply(a, r, r.Items.Where(i => i.Selected && i.Category == Category.Promo && i.Folder.Role == FolderRole.Inbox).ToList(), s, new P<double>(), CancellationToken.None)));
            Check("coupure : messages bien partis", srv["INBOX"].Msgs.Count < before); Engine.Undo(a, s.D.History[0], s); Eq("coupure : tout revient", srv["INBOX"].Msgs.Count, before);

            // Suppression d'une categorie entiere
            r = scan(0); var ads = r.Items.Where(i => i.Category == Category.Promo && i.Folder.Role != FolderRole.Trash).ToList(); foreach (var i in ads.Take(50)) i.Selected = false;
            int keep = r.Items.Count - ads.Count; var j = Engine.Apply(a, r, ads, s, new P<double>(), CancellationToken.None, MailAction.Trash);
            Eq("categorie : tout part, meme decoche", j.Moves.Sum(m => m.Count), ads.Count); Eq("categorie : le reste ne bouge pas", r.Items.Count, keep);
            Check("categorie : vide", scan(0).Items.All(i => i.Category != Category.Promo || i.Folder.Role == FolderRole.Trash)); Eq("categorie : annulable", Engine.Undo(a, j, s), ads.Count);
        }
        Directory.Delete(dir, true);

        // Gmail : copies jamais telechargees, resultat identique
        using (var srv = new DemoServer())
        {
            srv.Boxes.Add(new DemoServer.Box { Name = "[Gmail]/Tous", Attr = "\\All" }); var all = srv["\\All"];
            for (int i = 0; i < 2000; i++) srv.Add("INBOX", "Liste", "n@liste.example", "Offre " + i, i % 900, L);
            foreach (var b in srv.Boxes.Where(b => b != all && b.Attr != "\\Trash" && b.Attr != "\\Junk")) foreach (var m in b.Msgs) all.Msgs.Add(new DemoServer.Msg { Uid = all.Next++, Raw = m.Raw, Date = m.Date });
            srv.Add("[Gmail]/Tous", "Archive", "x@y.example", "Message archivé", 3);
            var a = srv.Account(); var s = new Store(null); srv.HeaderBytes = 0; var sure = Sig(Scan(a, s)); long twice = srv.HeaderBytes;
            srv.Gmail = true; srv.HeaderBytes = 0; var r = Scan(a, s);
            Eq("gmail : meme resultat", Sig(r), sure); Check("gmail : moitie moins de donnees", srv.HeaderBytes < twice * 0.6, srv.HeaderBytes + " / " + twice); Eq("gmail : archive vue", r.Items.Count(i => i.Subject == "Message archivé"), 1);
        }

        // Connexions paralleles : resultat identique, meme si le fournisseur les refuse ou les coupe
        using (var srv = new DemoServer())
        {
            for (int i = 0; i < 6000; i++) srv.Add("INBOX", "Liste " + i % 7, "n" + i % 7 + "@liste.example", "Offre " + i, i % 900, L);
            for (int i = 0; i < 30; i++) srv.Add("INBOX", "Relance", "a" + i + "@relance.example", "Dernier rappel", 1, "", "", "<a href=\"https://autre.example\">www.banque.example</a>", null, "text/html");
            var a = srv.Account(); var s = new Store(null); srv.MaxClients = 1; var sure = Sig(Scan(a, s)); Check("une seule connexion acceptee", sure.Length > 0);
            srv.MaxClients = 99; Eq("trois connexions", Sig(Scan(a, s)), sure); srv.DropEvery = 5; Eq("trois connexions avec coupures", Sig(Scan(a, s)), sure); srv.DropEvery = 0;
            var d2 = Path.Combine(Path.GetTempPath(), "trimail-" + Guid.NewGuid().ToString("N"));
            Func<ScanResult> scan = () => Engine.Scan(a, s.D, 0, new P<ScanProgress>(), CancellationToken.None, d2);
            Eq("indices : premier passage", Sig(scan()), sure); srv.HeaderBytes = 0; srv.Commands.Clear(); Eq("indices : second passage", Sig(scan()), sure);
            Check("indices : aucun contenu retelecharge", !srv.Commands.Any(c => c.Contains("BODY.PEEK[]")));
            using (var stop = new CancellationTokenSource())
            {
                HeaderCache.Forget(d2, a); srv.Delay = 40; stop.CancelAfter(250); bool stopped = false;
                try { Engine.Scan(a, s.D, 0, new P<ScanProgress>(), stop.Token, d2); } catch (OperationCanceledException) { stopped = true; }
                Check("arret pendant l'analyse", stopped); srv.Delay = 0; Eq("reprise apres arret", Sig(scan()), sure);
            }
            Directory.Delete(d2, true);
        }

        var ctx = new Context(); var auto = Judge("B <x@b.fr>", "Bonjour", "", "pass", ctx); ctx.Rules.Add(new Rule { Pattern = "@b.fr", Category = Category.Promo });
        Eq("regle posee", Classifier.WithRules(auto, "x@b.fr", ctx).Category, Category.Promo); ctx.Rules.Clear(); Eq("regle retiree", Classifier.WithRules(auto, "x@b.fr", ctx).Category, Category.Essential);
        var w = System.Diagnostics.Stopwatch.StartNew();
        try { Classifier.Judge(Headers.Parse("From: a@b.fr"), FolderRole.Inbox, false, false, ctx, Classifier.Signs.Of(() => new Mime.Content { Html = string.Concat(Enumerable.Repeat("<a <style ", 30000)) }, "b.fr"), DateTime.Now); } catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { Check("expression non protegee", false); }
        Check("mail piege sans blocage", w.ElapsedMilliseconds < 15000, w.ElapsedMilliseconds + " ms");
    }

    const string L = "List-Unsubscribe: <https://x.fr/u>";

    static void Base()
    {

        // Decodage
        Eq("RFC2047 B", Mime.Decode("=?utf-8?B?w4l0w6k=?="), "Été");
        Eq("RFC2047 Q latin1", Mime.Decode("=?iso-8859-1?Q?=C9t=E9_2026?="), "Été 2026");
        Eq("caractere coupe entre deux mots", Mime.Decode("=?utf-8?Q?caf=C3?= =?utf-8?Q?=A9?="), "café");
        Eq("adresses", string.Join("|", Mime.Addresses("\"Roux, Camille\" <C@X.fr>, b@y.fr").Select(a => a.Name + ":" + a.Email)), "Roux, Camille:c@x.fr|:b@y.fr");
        Eq("utf7", ImapClient.DecodeUtf7("Ind&AOk-sirables &- co"), "Indésirables & co");
        Eq("ensemble UID", ImapClient.ToSet(new uint[] { 5, 1, 2, 3, 9 }), "1:3,5,9");
        var t = Tokens.Parse("(UID 5 BODY[HEADER.FIELDS (A B)] {5}\r\na)\"(b X \"q\\\"z\" NIL)")[0] as List<object>;
        Eq("litteral piege", t[3], "a)\"(b"); Eq("guillemet echappe", t[5], "q\"z");
        var mp = Mime.Body("Content-Type: multipart/mixed; boundary=\"b\"\r\n\r\n--b\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\nSalut =C3=A0 toi=\r\n !\r\n--b\r\nContent-Type: application/x; name=\"a.exe\"\r\n\r\nxx\r\n--b--");
        Eq("multipart", mp.Text.Trim(), "Salut à toi !"); Eq("piece jointe", mp.Files.Single(), "a.exe");

        // Classement
        Eq("vraie pub Amazon", Judge("Amazon <promo@amazon.fr>", "Offres du jour", L).Category, Category.Promo);
        Eq("facture avec lien desabo", Judge("Boutique <a@boutique.fr>", "Votre facture", L).Category, Category.Purchase);
        Topics();
        Eq("faux PayPal", Judge("PayPal <a@secure-pay.info>", "Votre compte est suspendu", "", "none").Category, Category.Phishing);
        Eq("vrai PayPal alarmant", Judge("PayPal <service@paypal.fr>", "Votre compte est suspendu").Category, Category.Essential);
        Eq("domaine imite", Judge("Support <a@arnazon-fr.com>", "Votre compte est suspendu", "", "none").Category, Category.Phishing);
        Eq("Camelia pas ameli", Judge("Camelia <c@camelia-fantaisie.fr>", "Bonjour").Phish, 0);
        Eq("Amelie particuliere Orange", Judge("Amelie <amelie@orange.fr>", "Coucou").Category, Category.Essential);
        var ctx = new Context { Me = "moi@test.fr" }; ctx.Contacts.Add("ami@test.fr");
        Eq("contact", Judge("Ami <ami@test.fr>", "Profitez de cette offre", L, "pass", ctx).Category, Category.Essential);
        Eq("contact usurpe", Judge("Ami <ami@test.fr>", "Votre compte est suspendu, bitcoin", "", "fail", ctx).Category, Category.Phishing);
        Eq("ma propre adresse usurpee", Judge("Moi <moi@test.fr>", "Bonjour", "", "fail").Category, Category.Phishing);
        ctx.Rules.Add(new Rule { Pattern = "@boutique.fr", Category = Category.Promo });
        ctx.Rules.Add(new Rule { Pattern = "sav@boutique.fr", Category = Category.Essential });
        Eq("regle domaine", Judge("B <x@news.boutique.fr>", "Bonjour", "", "pass", ctx).Category, Category.Promo);
        Eq("regle precise gagne", Judge("B <sav@boutique.fr>", "Offres", L, "pass", ctx).Category, Category.Essential);
        Eq("regle ne deborde pas", Judge("B <x@maboutique.fr>", "Bonjour", "", "pass", ctx).Category, Category.Essential);

        // Securite
        Check("mot de passe jamais en clair", Throws(() => new LineStream("imap.example.com", 143, Security.None)));
        Check("adresses internes", new[] { "127.0.0.1", "10.1.2.3", "192.168.1.1", "172.20.0.1", "169.254.1.1", "::1", "fd00::1", "::ffff:10.0.0.1" }.All(i => Engine.IsPrivate(IPAddress.Parse(i))));
        Check("adresse publique", !Engine.IsPrivate(IPAddress.Parse("93.184.216.34")));
        Check("injection IMAP", Throws(() => ImapClient.Quote("a\r\nT1 DELETE INBOX")));

        foreach (var move in new[] { true, false })
            using (var srv = new DemoServer { SupportsMove = move })
            {
                var mode = move ? " [MOVE]" : " [COPY]";
                var a = srv.Account(); var store = new Store(null);
                Func<string> snap = () => string.Join("\n", srv.Boxes.Select(b => b.Name + ":" + string.Join(",", b.Msgs.Select(m => m.Raw.GetHashCode() + string.Join("", m.Flags.OrderBy(f => f))).OrderBy(x => x))));
                var before = snap(); int total = srv.Boxes.Sum(b => b.Msgs.Count);
                var r = Scan(a, store);
                Eq("lecture seule" + mode, snap(), before);
                Check("aucune ouverture en ecriture" + mode, !srv.Commands.Any(c => c.StartsWith("SELECT")));
                if (move)
                {
                    foreach (var i in r.Items.OrderBy(i => i.Category)) Console.WriteLine("{0,-12} {1,-13} {2,-12} {3} {4,-26} {5}", i.CategoryLabel, i.FolderLabel, i.ActionLabel, i.Selected ? "x" : " ", i.FromLabel, i.Subject);
                    foreach (var s in r.Subscriptions) Console.WriteLine("ABO {0,-20} {1} {2} {3}", s.Name, s.Count, s.MethodLabel, s.Target);
                }
                Eq("essentiels jamais touches" + mode, r.Items.Count(i => i.Category == Category.Essential && (i.Action == MailAction.Trash || i.Action == MailAction.Junk)), 0);
                Eq("hameconnages trouves" + mode, r.Items.Count(i => i.Folder.Role == FolderRole.Inbox && i.Category == Category.Phishing), 5);
                Eq("devis recupere" + mode, r.Items.Single(i => i.Subject == "Nouvelle version du devis").Action, MailAction.Inbox);
                Eq("corbeille suggeree sans cocher" + mode, r.Items.Single(i => i.Subject == "Adresse pour samedi").Selected, false);
                Eq("commande gardee" + mode, r.Items.Single(i => i.Subject.StartsWith("Confirmation de votre commande")).Category, Category.Purchase);
                Check("jamais de desabo vers une arnaque" + mode, r.Subscriptions.All(s => !s.Email.Contains("paypa1")));

                Check("apercu" + mode, Engine.ReadPreview(a, r.Items.Single(i => i.Subject == "Photos du week-end")).Contains("imprimer"));

                // Desabonnement
                Check("rien de coche d'avance" + mode, r.Subscriptions.All(s => !s.Selected)); foreach (var s in r.Subscriptions) s.Selected = true; foreach (var s in r.Subscriptions.Where(s => s.Selected && !s.IsWeb)) Engine.Unsubscribe(a, s).Wait();
                Check("POST un clic" + mode, srv.Posts.Count == 3 && srv.Posts.All(p => p.StartsWith("POST /u/") && p.EndsWith("List-Unsubscribe=One-Click")), string.Join(";", srv.Posts));
                Eq("mails de desabo" + mode, srv.Mails.Count, 2);
                Check("web jamais automatique" + mode, r.Subscriptions.Where(s => s.IsWeb).All(s => !s.Done));

                // Application puis annulation
                var chosen = r.Items.Where(i => i.Selected).ToList();
                var j = Engine.Apply(a, r, chosen, store, new P<double>(), CancellationToken.None);
                Eq("rien de perdu" + mode, srv.Boxes.Sum(b => b.Msgs.Count), total);
                Eq("tout deplace" + mode, j.Moves.Sum(m => m.Count), chosen.Count);
                Check("reception propre" + mode, srv["INBOX"].Msgs.All(m => !m.Raw.Contains("paypa1") && !m.Raw.Contains("news@maison")));
                Check("boite a deja jour" + mode, Scan(a, store).Items.All(i => !i.Selected));
                Eq("annulation" + mode, Engine.Undo(a, j, store), chosen.Count);
                Eq("etat d'origine retrouve" + mode, snap(), before);
                Check("annulation unique" + mode, !j.CanUndo);

                // Dossier recree entre-temps : aucun deplacement a l'aveugle
                var r2 = Scan(a, store); srv["INBOX"].Validity++;
                Check("UIDVALIDITY verifie" + mode, Throws(() => Engine.Apply(a, r2, r2.Items.Where(i => i.Selected && i.Folder.Role == FolderRole.Inbox).ToList(), store, new P<double>(), CancellationToken.None)));
                Eq("rien deplace" + mode, snap(), before);

                a.SetSecret("faux"); Check("mauvais mot de passe" + mode, Throws(() => Scan(a, store)));
            }

        // Reglages
        var dir = Path.Combine(Path.GetTempPath(), "trimail-" + Guid.NewGuid().ToString("N")); var file = Path.Combine(dir, "r.json");
        var st = new Store(file); var ac = new Account { Id = "1", Email = "x@y.fr" }; ac.SetSecret("SecretTresVisible");
        st.D.Accounts.Add(ac); st.SetRule("@pub.fr", Category.Promo); st.Save();
        Check("mot de passe chiffre", !File.ReadAllText(file).Contains("SecretTresVisible"));
        var st2 = new Store(file);
        Eq("relecture secret", st2.D.Accounts[0].GetSecret(), "SecretTresVisible"); Eq("relecture regle", st2.D.Rules[0].Category, Category.Promo);
        File.WriteAllText(file, "{casse"); Check("fichier abime sauvegarde", new Store(file).Warning != null && Directory.GetFiles(dir, "*.illisible").Length == 1);
        Directory.Delete(dir, true);

    }

    static Verdict Old(string from, string subject, int days, string extra = "", Classifier.Signs body = null, string auth = "pass")
    {
        var h = Headers.Parse("Authentication-Results: x; dkim=" + auth + "; spf=" + auth + "; dmarc=" + auth + "\r\nFrom: " + from + "\r\nSubject: =?utf-8?B?" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(subject)) + "?=\r\n" + extra);
        return Classifier.Judge(h, FolderRole.Inbox, false, false, new Context { Me = "moi@test.fr" }, body, DateTime.Now.AddDays(-days));
    }

    static void Topics()
    {
        const string L = "List-Unsubscribe: <https://x.example/u>\r\nList-Id: <x>\r\n", N = "S <no-reply@service.example>"; var leave = new Classifier.Signs { Unsub = true };
        Action<string, Category, int> old = (s, c, d) => Eq("objet : " + s, Old(N, s, d).Category, c);
        foreach (var s in new[] { "Votre code de vérification : 123456", "123456 – Votre code de connexion", "Your ChatGPT code is 123456", "Votre code est : MKN3JZ" }) { old(s, Category.Expired, 5); old(s, Category.Essential, 0); }
        foreach (var s in new[] { "Alerte de sécurité", "Nouvelle connexion à votre compte", "Verify Your Email", "Réinitialisation de votre mot de passe", "Votre colis est livré", "Votre livreur approche", "Mise à jour de nos Conditions générales", "Bienvenue dans la communauté", "Ton abonnement Nitro a été annulé" }) old(s, Category.Expired, 90);
        foreach (var s in new[] { "Votre facture annuelle 2025", "Confirmation de votre commande n° 4821", "Votre ticket de caisse", "Thank you for your Isolya purchase", "Merci pour votre achat", "Command\u00e9\u00a0: \u00ab Coque \u00bb" }) old(s, Category.Purchase, 400);
        foreach (var s in new[] { "Votre contrat est disponible", "Attestation de droits", "Votre candidature", "Votre relevé de compte est disponible", "Information précontractuelle relative au crédit", "Nouveau message de votre conseiller", "Vos billets de train", "Remboursement effectué" }) old(s, Category.Essential, 400);
        foreach (var s in new[] { "Vous nous manquez", "Votre panier vous attend", "Donnez votre avis sur votre achat", "Séance découverte offerte", "Votre bon d'achat expire demain" }) old(s, Category.Promo, 5);
        Eq("newsletter sans en-tete", Old("Deezer <mail@deezer.example>", "Ton mix est prêt", 5, "", leave).Category, Category.Promo); Eq("sans lien : garde", Old("Deezer <mail@deezer.example>", "Ton mix est prêt", 5).Category, Category.Essential);
        Eq("facture avec lien dans le texte", Old(N, "Votre facture", 5, "", leave).Category, Category.Purchase); Eq("bienvenue avec liste", Old(N, "Bienvenue au club", 5, L).Category, Category.Promo); Eq("rendez-vous publicitaire", Old(N, "Pensez à planifier votre Rendez-Vous Énergie", 5, L).Category, Category.Promo);
        Eq("code promo n'est pas un code", Old(N, "Votre code promo est arrivé", 5, L).Category, Category.Promo); Eq("domaine publicitaire", Old("C <x@newsletter-boutique.example>", "François, on vous attend", 5).Category, Category.Promo);
        Eq("particulier jamais perime", Old("Ami <ami@gmail.com>", "Nouvelle connexion, voici ton code de connexion : 1234", 900, "", leave).Category, Category.Essential);
        Eq("service public garde", Old("Ameli <x@ameli.fr>", "Mise à jour de nos Conditions générales", 900, "", leave).Category, Category.Essential); Eq("code public perime", Old("Impots <otp@dgfip.finances.gouv.fr>", "impots.gouv.fr - Code de sécurité", 9).Category, Category.Expired);
        Eq("faux gain", Old("Kit <info@menteur.example>", "Vous avez gagn un Medicare Kit !", 5).Category, Category.Phishing); Eq("marque dans l'objet", Old("Info <info@menteur.example>", "Votre compte Netflix sera supprimé aujourd'hui", 5).Category, Category.Phishing);
        Eq("crypto", Old("P <x@parfum.example>", "Notice: You May Be Eligible for a 1000 USDC Reward", 5).Category, Category.Phishing); Eq("chantage aux photos", Old("P <x@info.example>", "Toutes vos photos seront supprimées", 5).Category, Category.Phishing);
        Eq("compte et lien dans le texte : a verifier", Old(N, "À propos de votre demande", 5, "", leave).Category, Category.Doubt); Eq("reponse d'un vendeur : a verifier", Old(N, "Re: article épuisé", 5, "", leave).Category, Category.Doubt);
        Eq("caisse regionale", Old("Crédit Agricole <x@ca-corse.fr>", "Vos documents Banque, Assurance", 5).Category, Category.Essential); Eq("fausse caisse", Old("Crédit Agricole <x@ca-corse.example>", "Votre virement", 5, "", null, "fail").Category, Category.Phishing);
        Eq("mensualite avec lien", Old(N, "Votre prochaine mensualité va être prélevée", 5, L).Category, Category.Essential); Eq("remise prochain achat", Old(N, "Here's 10% off your next purchase!", 5).Category, Category.Promo);
        foreach (var x in new[] { "Votre virement a été effectué", "Votre facture" }) { bool sure; Eq("corbeille, recuperer : " + x, Classifier.Propose(Old(N, x, 5), FolderRole.Trash, true, out sure), MailAction.Inbox); Check("corbeille, jamais coche : " + x, !sure); }
        using (var srv = new DemoServer())
        {
            var a = srv.Account(); var st = new Store(null); var r = Scan(a, st); var bad = r.Items.Where(i => i.Category == Category.Phishing).ToList(); var ids = new HashSet<string>(bad.Select(i => i.From.Email + i.Subject));
            Engine.Apply(a, r, bad.Where(i => i.Folder.Role != FolderRole.Trash).ToList(), st, new P<double>(), CancellationToken.None, MailAction.Trash);
            var back = Scan(a, st).Items.Where(i => ids.Contains(i.From.Email + i.Subject) && i.Action != MailAction.None).ToList(); Check("arnaque jetee jamais reproposee", bad.Count > 4 && back.Count == 0, string.Join(" | ", back.Select(i => i.Subject + " " + i.Category + " " + i.Auto.Phish)));
        }
        using (var srv = new DemoServer())
        {
            var a = srv.Account(); var st = new Store(null); srv.Add("INBOX", "Club", "x@club.example", "Un mot pour toi", 2, L); srv.Add("INBOX", "Club", "x@autre.example", "Un autre mot", 2);
            var r = Scan(a, st); var it = r.Items.Single(i => i.Subject == "Un mot pour toi"); it.Action = MailAction.Trash; Engine.Apply(a, r, new List<MailItem> { it }, st, new P<double>(), CancellationToken.None);
            srv.Boxes.SelectMany(b => b.Msgs).Single(m => m.Raw.Contains("x@club.example")).Raw = srv.Boxes.SelectMany(b => b.Msgs).Single(m => m.Raw.Contains("x@club.example")).Raw.Replace("List-Unsubscribe", "X-Rien").Replace("List-Id", "X-Rien2");
            it = Scan(a, st).Items.Single(i => i.Subject == "Un mot pour toi"); Check("erreur de Clear Mail reproposee, non cochee", it.Folder.Role == FolderRole.Trash && it.Action == MailAction.Inbox && !it.Selected, it.Folder.Label + " " + it.Action);
        }
        using (var srv = new DemoServer())
        {
            var a = srv.Account(); var st = new Store(null); var r = Scan(a, st); int total = r.Items.Count; var bin = r.Items.Where(i => i.Folder.Role == FolderRole.Trash).ToList();
            bool no = false; try { Engine.EmptyTrash(a, r, r.Items.Take(5).Concat(bin).Where(i => i.Folder.Role != FolderRole.Trash).ToList(), st, new P<double>(), CancellationToken.None); } catch (InvalidOperationException) { no = true; } Check("vidage refuse hors corbeille", no && Scan(a, st).Items.Count == total);
            srv.Add(bin[0].Folder.Raw, "Tardif", "x@tardif.example", "Arrive apres analyse", 0); Eq("corbeille videe", Engine.EmptyTrash(a, r, bin, st, new P<double>(), CancellationToken.None), bin.Count);
            var left = Scan(a, st).Items; Check("vidage : seulement les messages choisis", bin.Count > 1 && left.Count == total - bin.Count + 1 && left.Count(i => i.Folder.Role == FolderRole.Trash) == 1, left.Count.ToString()); Check("vidage note, non annulable", st.D.History[0].Kind == "vidage" && !st.D.History[0].CanUndo);
        }
        Func<string, string> ul = Classifier.UnsubLink; const string X = "<a href=\"https://b.example/shop\">Boutique</a> ";
        Eq("lien texte", ul(X + "<a href=\"https://b.example/x?a=1&amp;b=2\"><span>Se d&eacute;sabonner</span></a>"), "https://b.example/x?a=1&b=2"); Eq("lien adresse", ul(X + "<a href=\"https://b.example/unsubscribe/9\">ici</a>"), "https://b.example/unsubscribe/9");
        Eq("lien apres phrase", ul(X + "Pour vous désabonner, <a href=\"https://b.example/k9\">cliquez ici</a>"), "https://b.example/k9"); Eq("lien apres phrase codee", ul(X + "Pour vous d&eacute;sinscrire, <a href=\"https://b.example/k9\">cliquez ici</a>"), "https://b.example/k9");
        Eq("aucun lien", ul(X), null); Eq("lien ip ignore", ul("<a href=\"http://1.2.3.4/unsubscribe\">unsubscribe</a>"), null); Eq("lien script ignore", ul("<a href=\"javascript:unsubscribe()\">unsubscribe</a>"), null);
        using (var srv = new DemoServer())
        {
            var a = srv.Account(); var st = new Store(null); srv.Add("INBOX", "Zik", "mail@zik.example", "Offres -20 %", 1, "", "", "<a href=\"https://zik.example/u\">Se désabonner</a>", "pass", "text/html"); srv.Add("INBOX", "Louche", "mail@louche.example", "Offres -20 %", 1, "", "", "<a href=\"https://louche.example/u\">Se désabonner</a>", "fail", "text/html");
            var r = Scan(a, st); var z = r.Subscriptions.Single(x => x.Email == "mail@zik.example"); Check("liste sans lien officiel", z.Method == UnsubMethod.InMail && z.CanOpen && z.CanBlock && !z.Selected && z.CanSelect); Eq("lien retrouve", Engine.FindUnsubLink(a, z.Samples), "https://zik.example/u"); Check("non authentifie exclu", r.Subscriptions.All(x => x.Email != "mail@louche.example"));
            st.SetRule("mail@zik.example", Category.Promo); r = Scan(a, st); z = r.Subscriptions.Single(x => x.Email == "mail@zik.example"); Check("bloque", z.Blocked && !z.CanBlock && r.Items.Single(i => i.From.Email == z.Email).Selected);
            int before = srv.Mails.Count; var f = new Subscription { Email = "x@y.example", Method = UnsubMethod.OneClick, Target = "http://localhost:1/u", MailTarget = "mailto:stop@y.example" }; Check("site en panne : demande par mail", Engine.Unsubscribe(a, f).Result && srv.Mails.Count == before + 1);
            f.MailTarget = null; bool ko = false; try { Engine.Unsubscribe(a, f).GetAwaiter().GetResult(); } catch (MailException) { ko = true; } Check("site en panne sans mail : signale", ko);
        }
        Eq("page de reglages", Engine.SettingsPage("x@txn.dropbox.com")[0], "https://www.dropbox.com/account/notifications"); Check("page avec chemin", Engine.SettingsPage("x@norauto.fr")[1].Contains("Notifications")); Check("page inconnue ou imitee", Engine.SettingsPage("x@inconnu.example") == null && Engine.SettingsPage("x@dropbox.com.pirate.example") == null);
        using (var srv = new DemoServer())
        {
            var a = srv.Account(); var st = new Store(null); srv.Add("INBOX", "Tiede", "noreply@tiede.example", "Soldes : -50 % sur tout, profitez vite de nos promotions", 2); srv.Add("INBOX", "Tiede", "noreply@tiede.example", "Votre facture", 3);
            var r = Scan(a, st); foreach (var i in r.Items) Plan.Adopt(i); Func<Bucket, List<MailItem>> bk = b => r.Items.Where(i => Plan.Of(i) == b).ToList();
            Eq("quatre vues : tout y est une fois", Enum.GetValues(typeof(Bucket)).Cast<Bucket>().Sum(b => bk(b).Count), r.Items.Count);
            Check("a verifier : rien de coche", bk(Bucket.Verify).Count > 0 && bk(Bucket.Verify).All(i => !i.Selected)); Check("a jeter : coche, hors corbeille", bk(Bucket.Toss).Count > 10 && bk(Bucket.Toss).All(i => i.Selected && i.Folder.Role != FolderRole.Trash));
            Check("a garder : seulement utile", bk(Bucket.Keep).All(i => i.Category == Category.Essential || i.Category == Category.Purchase)); Check("corbeille", bk(Bucket.Trash).All(i => i.Folder.Role == FolderRole.Trash));
            var pub = r.Items.Single(i => i.Subject == "Soldes : -50 % sur tout, profitez vite de nos promotions"); Eq("pub sans lien : a verifier", Plan.Of(pub), Bucket.Verify);
            var g = SenderGroup.Of(bk(Bucket.Verify), Bucket.Verify, null).Single(x => x.Email == "noreply@tiede.example"); Check("groupe : seulement la vue", g.Items.Count == 1 && g.State == "À décider");
            Plan.Toss(pub); Check("jeter", Plan.Of(pub) == Bucket.Toss && pub.Selected && pub.Action == MailAction.Trash); Plan.Keep(pub); Check("garder", Plan.Of(pub) == Bucket.Keep && !pub.Selected && !pub.HasAction);
            var lost = r.Items.First(i => i.Folder.Role == FolderRole.Trash); Plan.Keep(lost); Check("recuperer", lost.Action == MailAction.Inbox && lost.Selected && Plan.Of(lost) == Bucket.Keep); Plan.Toss(lost); Check("laisser en corbeille", !lost.HasAction && Plan.Of(lost) == Bucket.Trash);
            lost.Action = MailAction.Inbox; Plan.Adopt(lost, true); Check("jete par choix : pas repropose", !lost.HasAction); st.Toss(a, new[] { r.Items.First(i => i.Category == Category.Essential) });
            var js = new System.Web.Script.Serialization.JavaScriptSerializer(); Eq("choix memorises", js.Deserialize<Store.Data>(js.Serialize(st.D)).Tossed.Count, 1); Check("anciens reglages lisibles", js.Deserialize<Store.Data>("{\"Rules\":[]}").Tossed.Count == 0);
            st.SetRule("noreply@tiede.example", Category.Essential); r = Scan(a, st); Check("garder un expediteur : la facture reste un achat", r.Items.Single(i => i.Subject == "Votre facture" && i.From.Email == "noreply@tiede.example").Category == Category.Purchase && r.Items.Single(i => i.Subject == "Soldes : -50 % sur tout, profitez vite de nos promotions").Category == Category.Essential);
        }
        using (var srv = new DemoServer())
        {
            var a = srv.Account(); var st = new Store(null); var r = Scan(a, st); foreach (var i in r.Items) Plan.Adopt(i);
            var keep = r.Items.First(i => Plan.Of(i) == Bucket.Keep && !i.HasAction); keep.Ticked = true; Check("cocher un message garde : a jeter", keep.Selected && keep.Action == MailAction.Trash && Plan.Of(keep) == Bucket.Toss); keep.Ticked = false; Check("decocher : comme avant", !keep.HasAction && Plan.Of(keep) == Bucket.Keep);
            var bin = r.Items.First(i => Plan.Of(i) == Bucket.Trash); bin.Ticked = true; Check("cocher dans la corbeille : recuperer", bin.Selected && bin.Action == MailAction.Inbox); bin.Ticked = false; Eq("decocher dans la corbeille", Plan.Of(bin), Bucket.Trash);
            var pub = r.Items.First(i => Plan.Of(i) == Bucket.Toss); pub.Ticked = false; Check("decocher une pub garde l'action proposee", pub.HasAction && !pub.Selected); pub.Ticked = true;
            Engine.Apply(a, r, r.Items.Where(i => i.Selected && i.Action == MailAction.Trash).Take(5).ToList(), st, new P<double>(), CancellationToken.None); var j = st.D.History[0]; Check("rangement annulable", j.CanUndo);
            r = Scan(a, st); Check("annulable apres analyse", j.CanUndo && j.Moves.Sum(m => m.Left) == 5);
            Engine.EmptyTrash(a, r, r.Items.Where(i => i.Folder.Role == FolderRole.Trash).ToList(), st, new P<double>(), CancellationToken.None); Check("corbeille videe : plus d'annulation proposee", !j.CanUndo && j.State == "Corbeille vidée");
            var js = new System.Web.Script.Serialization.JavaScriptSerializer(); Check("relu apres redemarrage", !js.Deserialize<Store.Data>(js.Serialize(st.D)).History.Last().CanUndo);
        }
        using (var srv = new DemoServer())
        {
            // 2.0 : blocage automatique apres 7 jours, menage apres un desabonnement
            var a = srv.Account(); var now = DateTime.UtcNow; Action<string, string, int> ad = (m, t, d) => srv.Add("INBOX", m.Split('@')[0], m, t, d, "List-Unsubscribe: <https://x.example/u>\r\nPrecedence: bulk");
            ad("tetu@liste.example", "Soldes : -50 % sur tout", 1); ad("mixte@liste.example", "Soldes : -50 % sur tout", 1); srv.Add("INBOX", "mixte", "mixte@liste.example", "Votre facture", 2); ad("frais@liste.example", "Soldes : -50 % sur tout", 2); srv.Add("INBOX", "frais", "info@liste.example", "Votre désabonnement est confirmé", 2); srv.Add("INBOX", "ami", "ami@autre.example", "Je me suis désabonné du journal", 1);
            var st = new Store(null); st.D.Unsubscribed["Tetu@Liste.example"] = now.AddDays(-9); st.D.Unsubscribed["mixte@liste.example"] = now.AddDays(-9); st.D.Unsubscribed["frais@liste.example"] = now.AddDays(-4); Check("adresse : majuscules sans effet", st.D.Unsubscribed.ContainsKey("tetu@liste.example"));
            var r = Scan(a, st); var sweep = r.Items.Where(i => Leftover.Sweep(i, st.D)).Select(i => i.From.Email).OrderBy(x => x).ToList(); Eq("menage : confirmation et dernier envoi seulement", string.Join("|", sweep), "frais@liste.example|info@liste.example");
            var l = Engine.BlockLate(r, st, a); Eq("bloque apres 7 jours, sauf adresse mixte", string.Join("|", l.Select(f => f.Email.ToLower())), "tetu@liste.example"); Check("regle et messages a jeter", st.D.Rules.Single().Pattern == "tetu@liste.example" && r.Items.Single(i => i.From.Email == "tetu@liste.example").Verdict.ByRule && st.D.History.Any(h => h.Kind == "blocage"));
            Eq("une seule fois", Engine.BlockLate(r, st, a).Count, 0); var js = new System.Web.Script.Serialization.JavaScriptSerializer(); var back = js.Deserialize<Store.Data>(js.Serialize(st.D)); Check("relu : mixte et desabonnes", back.Mixed.Contains("mixte@liste.example") && back.Unsubscribed.ContainsKey("TETU@liste.example") && back.Prefs.Quiet && back.Prefs.Updates);

            // Expediteurs et fiabilite
            var fake = r.Items.First(i => i.Category == Category.Phishing); Eq("faux expediteur", Look.Judge(fake), Genuine.Fake); Check("vrai expediteur", r.Items.Any(i => Look.Judge(i) == Genuine.Real) && r.Items.Where(i => Look.Judge(i) == Genuine.Real).All(i => i.Auto.AuthPass)); Look.Learn(r); Eq("reconnu dans le courrier", Look.Recall(fake.MessageId), fake.MessageId.Length > 0 ? Genuine.Fake : Genuine.Unknown);
            var by = r.Whole.ToLookup(i => i.From.Email, i => i.Category, StringComparer.OrdinalIgnoreCase); foreach (var g in r.Items.GroupBy(i => i.Category)) { int n = Trust.Family(g, by); Check("fiabilite " + g.Key, n >= 20 && n <= 99 && (g.Key != Category.Doubt || n < 60), n.ToString()); }
        }
        {
            // Mises a jour
            var h64 = new string('a', 64); var day = new DateTime(2026, 12, 27, 10, 5, 0); Func<string, string, string, string> js = (tag, url, dig) => "{\"tag_name\":\"" + tag + "\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\"Clear-Mail.zip\",\"digest\":\"" + dig + "\",\"browser_download_url\":\"" + url + "\"}]}"; const string good = "https://github.com/GabiWare/Clear-Mail/releases/download/v2.1/Clear-Mail.zip"; var v2 = new Version(2, 0, 0, 0);
            var rel = Updater.Parse(js("v2.1", good, "sha256:" + h64), v2); Check("version plus recente", rel != null && rel.Version == new Version(2, 1) && rel.Url == good); Check("meme version ou plus ancienne", Updater.Parse(js("v2.0", good, "sha256:" + h64), v2) == null && Updater.Parse(js("v1.7.1", good, "sha256:" + h64), v2) == null);
            Check("autre site ou sans empreinte refuse", Updater.Parse(js("v2.1", "https://github.com/pirate/x/releases/download/v2.1/Clear-Mail.zip", "sha256:" + h64), v2) == null && Updater.Parse(js("v2.1", good, ""), v2) == null);
            var dir = Path.Combine(Path.GetTempPath(), "clearmail-t" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); var exe = Path.Combine(dir, "Clear Mail.exe"); File.WriteAllText(exe, "ancien"); Directory.CreateDirectory(Path.Combine(dir, "Donnees")); File.WriteAllText(Path.Combine(dir, "Donnees", "reglages.json"), "moi");
            byte[] zip; using (var m = new MemoryStream()) { using (var z = new System.IO.Compression.ZipArchive(m, System.IO.Compression.ZipArchiveMode.Create, true)) foreach (var n in new[] { "Clear Mail/Clear Mail.exe", "Clear Mail/LISEZ-MOI.txt", "Clear Mail/Donnees/reglages.json", "Clear Mail/autre.txt" }) using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write("nouveau"); zip = m.ToArray(); }
            string sum; using (var sha = System.Security.Cryptography.SHA256.Create()) sum = BitConverter.ToString(sha.ComputeHash(zip)).Replace("-", "");
            Check("fichier modifie : refuse", Throws(() => Updater.Install(zip, h64, exe)) && File.ReadAllText(exe) == "ancien"); Updater.Install(zip, sum, exe); Check("installe, donnees intactes", File.ReadAllText(exe) == "nouveau" && File.ReadAllText(Path.Combine(dir, "Donnees", "reglages.json")) == "moi" && Directory.GetFiles(dir).Length == 3); Updater.Tidy(exe); Check("ancienne version retiree", Directory.GetFiles(dir).Length == 2); Directory.Delete(dir, true);

            // Rapport : aucune donnee personnelle, erreurs lisibles
            Eq("masque", Log.Mask("Serveur : a.b@perso.fr refuse « Ma banque » \"INBOX/Secret\" https://x.example/u?id=9 mailto:z@y.fr"), "Serveur : ‹adresse› refuse «…» «…» ‹lien› ‹lien›"); Check("dossier utilisateur masque", !Log.Mask(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\x").Contains(Environment.UserName));
            using (var srv = new DemoServer())
            {
                var a = srv.Account(); var st = new Store(null); st.D.Accounts.Add(new Account { Email = "jean@dupont-sarl.fr", DisplayName = "Jean Martin", ImapHost = "imap.dupont-sarl.fr", Secret = "MOTSECRET" }); st.SetRule("@boutique.example", Category.Promo); var r = Scan(a, st); foreach (var i in r.Items) Plan.Adopt(i);
                Engine.Apply(a, r, r.Items.Where(i => i.Selected).Take(3).ToList(), st, new P<double>(), CancellationToken.None); Log.Hide(st.D.Accounts); try { throw new MailException("Refus de jean@dupont-sarl.fr", new InvalidOperationException("cause interne")); } catch (MailException e) { Log.Error("Essai", e); }
                var t = Report.Build(st.D, null, r, null); var leak = r.Items.SelectMany(i => new[] { i.From.Email, i.Subject, i.From.Name }).Concat(new[] { "dupont", "Jean", "MOTSECRET", "boutique.example", Environment.UserName }).Where(w => w.Length > 5 && t.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0).ToList(); Check("rapport : rien de personnel", leak.Count == 0, string.Join(" | ", leak.Take(5)));
                Check("rapport : utile", t.Contains("ERREUR  Essai") && t.Contains("cause interne") && t.Contains("tri, 3 messages") && t.Contains("Règles") && t.Contains("Messages"), t);
            }
            var lf = Path.Combine(Path.GetTempPath(), "clearmail-j" + Guid.NewGuid().ToString("N") + ".txt"); File.WriteAllText(lf, string.Concat(Enumerable.Repeat("ligne ancienne é\r\n", 20000))); Log.FilePath = lf; Log.Note("derniere"); Log.FilePath = null; Check("journal limite en taille", new FileInfo(lf).Length < 160 * 1024 && File.ReadAllText(lf).StartsWith("ligne") && File.ReadAllText(lf).TrimEnd().EndsWith("derniere")); File.Delete(lf);

            // Antivirus et images
            string why; if (Shield.Tool != null) Eq("message sain", Shield.Run("<p>Bonjour</p>", new[] { new Attachment { Name = "note.txt", Data = new byte[] { 65, 66 } } }, out why), Checkup.Clean); Eq("piece d'origine non verifiable", Shield.Run("", new[] { new Attachment { Name = "x" } }, out why), Checkup.Unavailable); Check("mention", Shield.Seal(2, day).Contains("2 pièces jointes analysés") && Shield.Seal(0, day).Contains("Message analysé par"));
            var o = new Outgoing { Html = "<p>a</p><img src=\"data:image/png;base64,AQID\" width=\"80\" alt=\"\"><img src=\"data:image/png;base64,AQID\">" }; Courier.Embed(o); Check("image jointe une seule fois", o.Files.Count == 1 && o.Files[0].Inline && o.Files[0].Data.Length == 3 && !o.Html.Contains("data:") && System.Text.RegularExpressions.Regex.Matches(o.Html, "cid:" + o.Files[0].Cid).Count == 2);
        }
        using (var srv = new DemoServer())
        {
            // Apprentissage
            var st = new Store(null); Func<string, Category?, Category?> learn = (k, c) => st.Learn("Pub@Zed.example", k, c);
            Eq("une correction ne suffit pas", learn("a", Category.Promo), null); Eq("le meme message ne compte qu'une fois", learn("a", Category.Promo), null); Eq("sens contraire", learn("b", Category.Essential), null);
            Eq("deux corrections : regle proposee", learn("c", Category.Promo), Category.Promo); Eq("geste annule", learn("c", null), null); Eq("retour a une", learn("a", Category.Promo), null);
            Eq("de nouveau deux", learn("c", Category.Promo), Category.Promo); st.Refuse("pub@zed.example", Category.Promo); Eq("refus retenu", learn("d", Category.Promo), null); Eq("refus limite a ce sens", learn("e", Category.Essential), Category.Essential);
            st.SetRule("pub@zed.example", Category.Essential); Check("regle creee : corrections oubliees", st.D.Lessons.Count == 0); learn("f", Category.Essential); Eq("deja couvert par la regle", learn("g", Category.Essential), null);
            var js = new System.Web.Script.Serialization.JavaScriptSerializer(); st.Learn("x@y.example", "k", Category.Promo); Check("corrections relues", js.Deserialize<Store.Data>(js.Serialize(st.D)).Lessons.Last().Votes["k"] == (int)Category.Promo); Check("anciens reglages acceptes", js.Deserialize<Store.Data>("{\"Rules\":[]}").Lessons.Count == 0);

            // Suivi des desabonnements
            var a = srv.Account(); Action<string, string, int> ad = (m, t, d) => srv.Add("INBOX", m.Split('@')[0], m, t, d, "List-Unsubscribe: <https://x.example/u>\r\nPrecedence: bulk");
            foreach (var d in new[] { 1, 3, 70 }) ad("tetu@liste.example", "Soldes : -50 % sur tout", d); foreach (var d in new[] { 1 }) ad("frais@liste.example", "Soldes : -50 % sur tout", d); ad("muet@liste.example", "Soldes : -50 % sur tout", 80); ad("bloque@liste.example", "Soldes : -50 % sur tout", 1);
            st = new Store(null); var now = DateTime.UtcNow; st.D.Unsubscribed["Tetu@liste.example"] = now.AddDays(-30); st.D.Unsubscribed["frais@liste.example"] = now.AddDays(-4); st.D.Unsubscribed["muet@liste.example"] = now.AddDays(-30); st.D.Unsubscribed["bloque@liste.example"] = now.AddDays(-30); st.D.Unsubscribed["disparu@liste.example"] = now.AddDays(-30);
            st.SetRule("bloque@liste.example", Category.Promo); var r = Scan(a, st); var fo = Engine.Follow(r, st.D); Func<string, Followed> fw = e => fo.Single(x => x.Email.StartsWith(e, StringComparison.OrdinalIgnoreCase));
            Check("suivi : insiste, en tete", fo[0].Email == "Tetu@liste.example" && fo[0].Late == 2 && fo[0].CanBlock, fo[0].Email + " " + fo[0].Late); Check("suivi : delai", fw("frais").State == FollowState.Waiting && fw("frais").Early == 1 && fw("frais").CanBlock);
            Eq("suivi : muet", fw("muet").State, FollowState.Quiet); Eq("suivi : bloque", fw("bloque").State, FollowState.Blocked); Eq("suivi : disparu", fw("disparu").State, FollowState.Quiet);
            st = new Store(null); st.D.Unsubscribed["tetu@liste.example"] = now.AddDays(-30); r = Scan(a, st); var su = r.Subscriptions.Single(x => x.Email == "tetu@liste.example"); Check("liste qui insiste : a bloquer, pas a redemander", su.Insists && su.CanBlock && !su.Selected && !su.Done);

            // Messages utiles mis a l'abri avant le vidage
            var bin = r.Items.Where(i => i.Folder.Role == FolderRole.Trash).ToList(); var good = bin.Where(i => i.Category == Category.Essential).ToList(); foreach (var i in good) st.D.Tossed.Add(Store.Key(a, i)); int total = r.Items.Count;
            var j = Engine.Shelter(a, r, good, st, new P<double>(), CancellationToken.None); Check("abri : deplaces et notes", good.Count == 2 && j.Moves.Sum(m => m.Count) == 2 && j.CanUndo && srv[Folder.Shelter].Msgs.Count == 2, good.Count + ""); Check("abri : plus consideres comme jetes", st.D.Tossed.Count == 0);
            Engine.EmptyTrash(a, r, r.Items.Where(i => i.Folder.Role == FolderRole.Trash).ToList(), st, new P<double>(), CancellationToken.None); r = Scan(a, st); foreach (var i in r.Items) Plan.Adopt(i);
            var safe = r.Items.Where(i => i.Folder.IsShelter).ToList(); Check("abri : intacts apres vidage", safe.Count == 2 && r.Items.All(i => i.Folder.Role != FolderRole.Trash) && r.Items.Count == total - bin.Count + 2); Check("abri : a garder, jamais proposes", safe.All(i => Plan.Of(i) == Bucket.Keep && !i.Selected && !AutoClean.Sure(i)));
            srv.Add(Folder.Shelter, "Tetu", "tetu@liste.example", "Soldes : -50 % sur tout", 1, "List-Unsubscribe: <https://x.example/u>"); r = Scan(a, st); foreach (var i in r.Items) { bool auto = AutoClean.Sure(i); Plan.Adopt(i); if (i.Folder.IsShelter) Check("abri : meme une pub y reste", !auto && !i.HasAction && Plan.Of(i) == Bucket.Keep); }
            Eq("abri : second passage, meme dossier", Engine.Undo(a, j, st), 2); r = Scan(a, st); Engine.Shelter(a, r, r.Items.Where(i => i.Folder.Role == FolderRole.Trash).ToList(), st, new P<double>(), CancellationToken.None); Check("abri : dossier unique", srv.Boxes.Count(b => b.Name == Folder.Shelter) == 1 && srv[Folder.Shelter].Msgs.Count == 3);
            bool no = false; try { Engine.Shelter(a, r, r.Items.Take(1).ToList(), st, new P<double>(), CancellationToken.None); } catch (InvalidOperationException) { no = true; } Check("abri : seulement la corbeille", no);
        }
        {
            // Conseils de regles
            Func<string, Category, bool, bool, MailItem> mk = (mail, c, seen, pass) => { var v = new Verdict { Category = c, AuthPass = pass }; return new MailItem { Folder = new Folder { Role = FolderRole.Inbox }, From = new Address { Email = mail, Name = mail }, Auto = v, Verdict = v, Category = c, Seen = seen }; };
            Func<int, Func<int, MailItem>, IEnumerable<MailItem>> many = (n, f) => Enumerable.Range(0, n).Select(f); var res = new ScanResult { Context = new Context { Me = "moi@ici.example" } }; var sto = new Store(null);
            res.Items.AddRange(many(6, i => mk("pub@divan.example", Category.Promo, i == 0, true)));                                   // jeter
            res.Items.AddRange(many(6, i => mk("lue@divers.example", Category.Promo, i > 1, true)));                                   // souvent lue : rien
            res.Items.AddRange(many(9, i => mk("mixte@boutique.example", i == 0 ? Category.Purchase : Category.Promo, false, true)));  // une commande : rien
            res.Items.AddRange(many(3, i => mk("a@reseau.example", Category.Promo, false, true))); res.Items.AddRange(many(3, i => mk("b@reseau.example", Category.Promo, false, true)));   // tout le site
            res.Items.AddRange(many(6, i => mk("quelqu.un@gmail.com", Category.Promo, false, true)));
            res.Items.AddRange(many(4, i => mk("info@assur.example", i == 0 ? Category.Doubt : Category.Essential, true, true)));      // garder
            res.Items.AddRange(many(4, i => mk("info@faux.example", i == 0 ? Category.Doubt : Category.Essential, true, false)));      // non authentifie : rien
            res.Items.AddRange(many(7, i => mk("quitte@liste.example", Category.Promo, false, true))); sto.D.Unsubscribed["quitte@liste.example"] = DateTime.UtcNow;
            res.Items.AddRange(many(9, i => mk("moi@ici.example", Category.Promo, false, true)));
            Func<string> adv = () => string.Join(" ", Engine.Advise(res, sto.D).Select(x => (x.Category == Category.Promo ? "-" : "+") + x.Pattern));
            Eq("conseils", adv(), "+info@assur.example -pub@divan.example -quelqu.un@gmail.com -@reseau.example");
            sto.Refuse("pub@divan.example", Category.Promo); sto.Refuse("@reseau.example", Category.Promo); Eq("conseil refuse, plus propose", adv(), "+info@assur.example -quelqu.un@gmail.com");
            sto.SetRule("info@assur.example", Category.Essential); sto.SetRule("quelqu.un@gmail.com", Category.Promo); Eq("conseil suivi, plus propose", adv(), "");
            sto.Learn("lue@divers.example", "m1", Category.Promo); Eq("une correction : conseil", adv(), "-lue@divers.example"); sto.Learn("lue@divers.example", "m2", Category.Essential); Eq("corrections contraires : rien", adv(), "");
        }
        {
            // Parametres et copie des regles
            var st = new Store(null); st.SetRule("a@b.example", Category.Promo); st.SetRule("@c.example", Category.Essential); var txt = st.ExportRules();
            var to = new Store(null); to.SetRule("a@b.example", Category.Essential); var add = to.ImportRules(txt); Check("regles importees, les tiennes gardees", add.Count == 1 && to.D.Rules.Count == 2 && to.D.Rules[0].Category == Category.Essential && add[0].Pattern == "@c.example" && add[0].Category == Category.Essential);
            Eq("reimport sans doublon", to.ImportRules(txt).Count, 0);
            foreach (var bad in new[] { "pas du json", "{\"a\":1}", "[{\"Adresse\":\"x@y.example\"}]", "[{\"Adresse\":\"x@y.example\",\"Categorie\":\"99\"}]", "[{\"Adresse\":\"ok@y.example\",\"Categorie\":\"Promo\"},{\"Adresse\":\"@gmail.com\",\"Categorie\":\"Promo\"}]", "[null]" })
            { bool no = false; try { to.ImportRules(bad); } catch (MailException) { no = true; } Check("import refuse : " + bad, no && to.D.Rules.Count == 2); }
            var js = new System.Web.Script.Serialization.JavaScriptSerializer(); var d = js.Deserialize<Store.Data>("{\"Rules\":[]}"); Check("reglages d'avant : valeurs par defaut", d.Prefs.TextSize == 100 && d.Prefs.Suggest && !d.Prefs.ScanAtStart && d.Prefs.Months == 0);
            d.Prefs.TextSize = 120; d.Prefs.ByMail = true; d = js.Deserialize<Store.Data>(js.Serialize(d)); Check("parametres relus", d.Prefs.TextSize == 120 && d.Prefs.ByMail);
        }
        Func<Category, int, FolderRole, MailItem> make = (c, phish, role) => { var it = new MailItem { Folder = new Folder { Role = role, Name = "x" }, From = new Address { Email = "a@b.example" } }; it.Judge(new Verdict { Category = c, Phish = phish }, new Context()); Plan.Adopt(it); return it; };
        Check("indesirables : arnaque probable a verifier", Plan.Of(make(Category.Phishing, 4, FolderRole.Junk)) == Bucket.Verify && !make(Category.Phishing, 4, FolderRole.Junk).Selected);
        Check("indesirables : arnaque nette a jeter", Plan.Of(make(Category.Phishing, 7, FolderRole.Junk)) == Bucket.Toss);
        var unsure = make(Category.Doubt, 4, FolderRole.Inbox); Eq("doute a verifier", Plan.Of(unsure), Bucket.Verify); unsure.Safe = true; Eq("doute laisse par choix", Plan.Of(unsure), Bucket.Keep);
        using (var srv = new DemoServer())
        {
            var a = srv.Account(); var st = new Store(null); var r = Scan(a, st); var before = r.Items; int n = before.Count; var some = before.Where(i => i.HasAction && i.Selected).Take(3).ToList();
            Engine.Apply(a, r, some, st, new P<double>(), CancellationToken.None); Check("liste remplacee, jamais modifiee pendant l'affichage", before.Count == n && r.Items.Count == n - 3);
        }
        Check("texte suspect sans autre indice", Old(N, "Votre document", 5, "", new Classifier.Signs { Mismatch = true, Threat = true }).Phish < 4);
        var sg = Classifier.Signs.Load(new Classifier.Signs { Unsub = true, Risky = "a.exe" }.Save()); Check("indices relus", sg.Unsub && sg.Risky == "a.exe" && !sg.Mismatch);
        using (var srv = new DemoServer())
        {
            for (int i = 0; i < 6; i++) srv.Add("INBOX", "Marchand", "bonjour@marchand.example", "Soldes n°" + i, i, L); srv.Add("INBOX", "Marchand", "bonjour@marchand.example", "Coucou toi", 1); srv.Add("INBOX", "Marchand", "bonjour@marchand.example", "Votre facture", 1);
            srv.Add("INBOX", "X", "info@menteur.example", "Vous avez gagné un kit", 2); srv.Add("INBOX", "X", "info@menteur.example", "Vous avez gagné un robot", 2); srv.Add("INBOX", "X", "info@menteur.example", "Votre friteuse arrive", 2);
            srv.Add("INBOX", "Zik", "mail@zik.example", "Ton mix est prêt", 2, "", "", "<p>" + new string('x', 40000) + "</p><a href=\"https://zik.example/u\">Se désabonner</a>", "pass", "text/html");
            var r = Scan(srv.Account(), new Store(null)); Func<string, Category> of = x => r.Items.Single(i => i.Subject == x && !i.From.Email.Contains("energieclaire")).Category;
            Eq("habitude : vendeur", of("Coucou toi"), Category.Promo); Eq("habitude : facture gardee", of("Votre facture"), Category.Purchase); Eq("habitude : escroc", of("Votre friteuse arrive"), Category.Phishing); Eq("lien en bas d'un long mail", of("Ton mix est prêt"), Category.Promo);
        }
    }

    static T Fails<T>(Action work) where T : Exception { try { work(); } catch (T e) { return e; } catch (AggregateException e) { return e.InnerException as T; } return null; }

    /// <summary>Espace Courrier : lire, ranger, ecrire, envoyer.</summary>
    static void Courrier()
    {
        using (var srv = new DemoServer())
        {
            var a = srv.Account(); a.DisplayName = "Démo Élan"; var d = new Desk(a); d.Folders = d.Do(c => c.ListFolders()).Result; Func<FolderRole, Folder> f = r => d.Folders.First(x => x.Role == r); var inbox = f(FolderRole.Inbox); var none = new P<double>();
            Func<Folder, List<Note>> list = x => d.Do(c => { x.UidValidity = c.Open(x.Raw, true); return c.Notes(c.Newest(c.Search("ALL"))); }).Result; Func<Folder, uint, Letter> read = (x, id) => d.Do(c => { c.Open(x.Raw, true); return c.Read(id); }).Result;
            Func<string, List<string>> find = q => d.Do(c => { c.Open(inbox.Raw, true); return c.Notes(c.Find(q)); }).Result.Select(n => n.Subject).ToList();
            var all = list(inbox); Eq("tous les messages listes", all.Count, srv["INBOX"].Msgs.Count); var photo = all.Single(n => n.Subject == "Photos du week-end"); Check("trombone, lu, expediteur", photo.HasFile && photo.Seen && photo.Who == "Camille Roux" && all.Any(n => !n.Seen));
            Eq("recherche simple", string.Join("|", find("camille")), "Photos du week-end"); Eq("recherche accentuee", string.Join("|", find("énergie cl")), "Votre facture de décembre"); Check("recherche sans resultat", find("zzz \"x\\").Count == 0);
            var l = read(inbox, photo.Uid); Eq("piece jointe accentuee", string.Join("|", l.Joined.Select(x => x.Name)), "liste des photos à imprimer.txt"); Check("contenu de la piece jointe", System.Text.Encoding.UTF8.GetString(l.Joined.Single().Data).StartsWith("1. Le lac")); Check("image du texte a part", l.Files.Count == 2 && l.Files.Single(x => x.Inline).Cid == "vue@demo" && l.Files.Single(x => x.Inline).Data[0] == 0xFF); Check("texte", l.Html.Contains("dis-moi lesquelles") && l.From.Email == "camille.roux@exemple.org");

            // Etats
            var fresh = all.First(n => !n.Seen); int un = d.Do(c => c.Unread(inbox.Raw)).Result; d.Do(c => { c.Open(inbox.Raw, false); c.Mark(new[] { fresh.Uid }, "\\Seen", true); c.Mark(new[] { fresh.Uid }, "\\Flagged", true); return 0; }).Wait(); Check("lu et suivi", list(inbox).Single(n => n.Uid == fresh.Uid).Seen && list(inbox).Single(n => n.Uid == fresh.Uid).Flagged && d.Do(c => c.Unread(inbox.Raw)).Result == un - 1);
            d.Do(c => { c.Open(inbox.Raw, false); c.Mark(new[] { fresh.Uid }, "\\Seen", false); return 0; }).Wait(); Check("non lu", !list(inbox).Single(n => n.Uid == fresh.Uid).Seen); Check("lecture seule respectee", Fails<InvalidOperationException>(() => d.Do(c => { c.Open(inbox.Raw, true); c.Mark(new[] { fresh.Uid }, "\\Seen", true); return 0; }).Wait()) != null);

            // Deplacer, annuler, effacer
            var bin = f(FolderRole.Trash); int nb = list(bin).Count, ni = all.Count; var j = d.Move(all.Take(3).ToList(), inbox, bin).Result; Check("trois a la corbeille", list(inbox).Count == ni - 3 && list(bin).Count == nb + 3 && j.Moves.Sum(m => m.Count) == 3); Engine.Undo(a, j, new Store(null)); Check("annule", list(inbox).Count == ni && list(bin).Count == nb);
            var gone = list(bin)[0]; d.Do(c => { c.Open(bin.Raw, false); c.Erase(new[] { gone.Uid }); return 0; }).Wait(); Check("efface un seul message", list(bin).Count == nb - 1);
            srv["INBOX"].Validity = 8; Check("dossier renumerote : rien ne bouge", Fails<MailException>(() => d.Move(list(bin).Take(1).ToList(), new Folder { Raw = "INBOX", UidValidity = 7 }, bin).Wait()) != null); srv["INBOX"].Validity = 7;

            // Adresses
            Eq("adresses", string.Join("|", Courier.Parse("\"Roux, Camille\" <c@x.fr>; T@y.fr, t@y.fr").Select(x => x.Name + "/" + x.Email)), "Roux, Camille/c@x.fr|/T@y.fr"); foreach (var bad in new[] { "pierre", "a@b", "a@b.fr\r\nBcc: z@z.fr x", "<a b@c.fr>" }) Check("adresse refusee : " + bad.Replace("\r\n", " "), Fails<MailException>(() => Courier.Parse(bad)) != null);
            Check("adresses affichees puis relues", Courier.Parse(Courier.Show(Courier.Parse("\"Roux, Camille\" <c@x.fr>; t@y.fr"))).Count == 2);

            // Envoyer
            var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "été " + Guid.NewGuid().ToString("N") + ".bin"); var bytes = new byte[300000]; new Random(4).NextBytes(bytes); System.IO.File.WriteAllBytes(file, bytes);
            var m1 = new Outgoing { Kind = LetterKind.Reply, SourceUid = photo.Uid, SourceRaw = inbox.Raw, To = Courier.Parse("Zoé <zoe@exemple.org>; b@exemple.org"), Cc = Courier.Parse("c@exemple.org"), Bcc = Courier.Parse("secret@exemple.org"), Subject = "Été à la mer : une très longue ligne d'objet avec des accents éèà, et un emoji 🌊 pour finir\r\nBcc: pirate@x.fr", InReplyTo = l.MessageId, References = "<vieux@x>", Html = "<div>Ça marche.<br>.<img src=\"cid:vue@demo\"></div><blockquote>x</blockquote>", Files = new List<Attachment> { new Attachment { Name = "été.bin", Path = file, Size = bytes.Length }, l.Files.Single(x => x.Inline) } };
            Check("envoi sans reserve", Courier.Send(d, m1, none) == null && srv.Mails.Count == 1); Eq("tous les destinataires", string.Join("|", srv.Rcpts), "zoe@exemple.org|b@exemple.org|c@exemple.org|secret@exemple.org");
            var raw = srv.Mails[0]; var h = Headers.Parse(raw); var got = Letter.Parse(raw); Check("copie cachee invisible", !raw.Contains("secret@exemple.org") && !h.Has("Bcc")); Check("objet entier, sans en-tete injecte", got.Subject.StartsWith("Été à la mer") && got.Subject.Contains("🌊 pour finir Bcc: pirate")); Check("fil de discussion", h["In-Reply-To"] == l.MessageId && h["References"] == "<vieux@x> " + l.MessageId); Eq("expediteur", got.From.Name + "/" + got.From.Email, "Démo Élan/" + a.Email);
            Check("texte et html", got.Html.Contains("Ça marche.") && got.Text.Contains("Ça marche.")); Check("piece jointe intacte", got.Joined.Single().Name == "été.bin" && got.Joined.Single().Data.SequenceEqual(bytes)); Check("lignes courtes, en ASCII", raw.Split('\n').All(x => x.Length < 500) && raw.All(c => c < 128));
            var sent = list(f(FolderRole.Sent)).First(n => n.Subject.StartsWith("Été")); Check("copie dans Envoyes, avec la copie cachee", sent.Seen && read(f(FolderRole.Sent), sent.Uid).Bcc.Single().Email == "secret@exemple.org"); Check("marque repondu", list(inbox).Single(n => n.Uid == photo.Uid).Answered);
            int before = srv.Mails.Count, copies = list(f(FolderRole.Sent)).Count; Check("adresse refusee : rien ne part", Fails<MailException>(() => Courier.Send(d, new Outgoing { To = Courier.Parse("a@exemple.org; refuse@exemple.org"), Html = "x" }, none)) != null && srv.Mails.Count == before && list(f(FolderRole.Sent)).Count == copies); Check("sans destinataire", Fails<MailException>(() => Courier.Send(d, new Outgoing { Html = "x" }, none)) != null);

            // Brouillons
            var box = Courier.Drafts(d.Folders); var dr = new Outgoing { To = Courier.Parse("zoe@exemple.org"), Bcc = Courier.Parse("secret@exemple.org"), Subject = "À finir", Html = "<div>un</div>" }; Courier.Draft(d, dr); var one = list(box).Single(); Check("brouillon garde", read(box, one.Uid).Bcc.Count == 1 && read(box, one.Uid).Html.Contains("un"));
            dr.Kind = LetterKind.Draft; dr.SourceUid = one.Uid; dr.SourceRaw = box.Raw; dr.Html = "<div>deux</div>"; Courier.Draft(d, dr); one = list(box).Single(); Check("brouillon remplace", read(box, one.Uid).Html.Contains("deux")); dr.SourceUid = one.Uid; Courier.Send(d, dr, none); Check("brouillon envoye, puis retire", list(box).Count == 0 && srv.Mails.Count == before + 1); System.IO.File.Delete(file);

            // Reconnexion
            srv.DropEvery = 1; Check("coupure signalee", Fails<LostException>(() => list(inbox)) != null); srv.DropEvery = 0; Check("connexion retablie", list(inbox).Count == ni); d.Dispose();
        }
        // Dossiers
        foreach (bool move in new[] { true, false }) using (var srv = new DemoServer { SupportsMove = move })
        {
            var a = srv.Account(); var d = new Desk(a); var st = new Store(null); Func<List<Folder>> dirs = () => d.Do(c => c.ListFolders()).Result; Func<string, Folder> get = n => dirs().FirstOrDefault(x => x.Name == n); Func<Journal> jr = () => new Journal { AccountId = a.Id, Kind = "courrier" };
            Eq("nom accentue aller-retour", ImapClient.DecodeUtf7(ImapClient.EncodeUtf7("Été & 日本 🌊")), "Été & 日本 🌊"); Eq("nom code", ImapClient.EncodeUtf7("Envoyés"), "Envoy&AOk-s");
            var all = dirs(); d.Do(c => c.Add(null, "Été & mer", all)).Wait(); all = dirs(); var top = get("Été & mer"); d.Do(c => c.Add(top, "Reçus", all)).Wait(); all = dirs(); var sub = get("Été & mer/Reçus"); Check("sous-dossier cree", sub != null && sub.Leaf == "Reçus" && sub.Parent == top.Raw && sub.Under(top) && !top.Under(sub) && sub.Role == FolderRole.Normal);
            Check("noms refuses", new[] { "", "a/b", "a*", "x\ny", "Corbeille", "spam", "inbox", "été & MER", new string('x', 61) }.All(n => Shelf.NameError(n, null, all) != null) && Shelf.NameError("reçus", null, all) == null && Shelf.NameError("REÇUS", top.Raw, all) != null && Shelf.NameError("été & MER", null, all, top) == null);
            for (int i = 0; i < 700; i++) srv.Add(top.Raw, "Ami", "ami@exemple.org", "Souvenir " + i, i % 300); for (int i = 0; i < 3; i++) srv.Add(sub.Raw, "Boutique", "b@boutique.example", "Reçu " + i, i); int bin = srv["Corbeille"].Msgs.Count;
            var raw = d.Do(c => c.Rename(top, "Vacances")).Result; Check("renomme, sous-dossier compris", get("Vacances") != null && get("Vacances/Reçus") != null && get("Été & mer") == null && srv[raw].Msgs.Count == 700); all = dirs(); top = get("Vacances");
            raw = d.Do(c => c.Place(top, all.First(f => f.Name == "Voyages"), all)).Result; Check("deplace dans un autre", get("Voyages/Vacances/Reçus") != null); all = dirs(); top = get("Voyages/Vacances"); d.Do(c => c.Place(top, null, all)).Wait(); all = dirs(); top = get("Vacances"); Check("revenu a la racine", top != null && top.Parent == null);
            d.Do(c => { c.Open(top.Raw, false); c.Mark(c.Unseen(), "\\Seen", true); return 0; }).Wait(); Check("tout lu", srv[top.Raw].Msgs.All(m => m.Flags.Contains("\\Seen")));

            var trash = all.First(f => f.Role == FolderRole.Trash); var j = jr(); d.Do(c => Shelf.Empty(c, j, top, trash), false).Wait(); Check("vide vers la corbeille", srv[top.Raw].Msgs.Count == 0 && srv["Corbeille"].Msgs.Count == bin + 700 && j.Moves.Count == 2); Eq("vidage annule", Engine.Undo(a, j, st), 700); Check("messages revenus", srv[top.Raw].Msgs.Count == 700 && srv["Corbeille"].Msgs.Count == bin);
            j = jr(); d.Do(c => { Shelf.Delete(c, j, top, all, trash); return 0; }, false).Wait(); Check("dossier et sous-dossier supprimes, rien de perdu", get("Vacances") == null && get("Vacances/Reçus") == null && srv["Corbeille"].Msgs.Count == bin + 703 && j.Lost.Count == 2);
            j = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Journal>(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(j)); Eq("suppression annulee apres redemarrage", Engine.Undo(a, j, st), 703); Check("arborescence recreee", srv[get("Vacances").Raw].Msgs.Count == 700 && srv[get("Vacances/Reçus").Raw].Msgs.Count == 3 && srv["Corbeille"].Msgs.Count == bin && j.Lost.Count == 0);
            all = dirs(); top = get("Vacances"); srv.NoDelete = true; j = jr(); Check("suppression refusee : signalee", Fails<MailException>(() => d.Do(c => { Shelf.Delete(c, j, top, all, trash); return 0; }, false).Wait()) != null && j.Lost.Count == 0); Engine.Undo(a, j, st); Check("et messages remis", srv[top.Raw].Msgs.Count == 700); srv.NoDelete = false;
            j = jr(); Check("sans corbeille : rien ne bouge", Fails<MailException>(() => d.Do(c => { Shelf.Delete(c, j, top, all, null); return 0; }, false).Wait()) != null && srv[top.Raw].Msgs.Count == 700);

            // Balai : un seul dossier, juge avec le reste de la boite
            for (int i = 0; i < 6; i++) srv.Add(sub.Raw == "" ? "" : top.Raw, "Soldeur", "promo@soldeur.example", "Soldes -50 % n°" + i, 400 + i, L); st = new Store(null); int calls = srv.Commands.Count;
            var r = Engine.Scan(a, st.D, 0, new P<ScanProgress>(), CancellationToken.None, null, top.Raw); Check("seul ce dossier est propose", r.Only.Raw == top.Raw && r.Items.Count == 706 && r.Items.All(i => i.Folder.Raw == top.Raw) && r.Whole.Count > 706); Check("vieux messages compris", r.Items.Count(i => i.Category == Category.Promo) == 6);
            foreach (var i in r.Items) Plan.Adopt(i); int inb = srv["INBOX"].Msgs.Count; Engine.Apply(a, r, r.Items.Where(i => i.Selected).ToList(), st, new P<double>(), CancellationToken.None); Check("les autres dossiers ne bougent pas", srv["INBOX"].Msgs.Count == inb && srv[top.Raw].Msgs.Count == 700);
            Check("dossier disparu signale", Fails<MailException>(() => Engine.Scan(a, st.D, 0, new P<ScanProgress>(), CancellationToken.None, null, "nulle part")) != null); d.Dispose();
        }
        // Messages pieges ou inhabituels
        var safe = Courier.Safe("<html><head><meta http-equiv=refresh content='0;url=x'></head><body onload=\"a()\"><p onclick='b()' style=\"color:red\">ok</p><script>c()</script><iframe src=x></iframe><a href=\"javascript:d()\">l</a><img src=x onerror=e()><form action=y><input></form></body>");
        Check("html dangereux retire", !System.Text.RegularExpressions.Regex.IsMatch(safe, "script|onload|onclick|onerror|iframe|<form|<input|<meta", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && safe.Contains("color:red") && safe.Contains(">ok<"));
        Eq("nom en morceaux", Mime.Body("Content-Type: application/pdf\r\nContent-Disposition: attachment; filename*0*=UTF-8''rapport%20d%27; filename*1*=%C3%A9t%C3%A9; filename*2=\".pdf\"\r\n\r\nx", true).Parts.Single().Name, "rapport d'été.pdf");
        var inv = Letter.Parse("Content-Type: multipart/alternative; boundary=b\r\n\r\n--b\r\nContent-Type: text/plain\r\n\r\nReunion\r\n--b\r\nContent-Type: text/calendar\r\n\r\nBEGIN:VCALENDAR\r\n--b--"); Check("invitation en piece jointe", inv.Text.Trim() == "Reunion" && inv.Files.Single().Name == "invitation.ics");
        var eml = Letter.Parse("Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: text/plain\r\n\r\nVoir\r\n--b\r\nContent-Type: message/rfc822\r\n\r\nSubject: x\r\n\r\ncache\r\n--b--"); Check("message joint a part", eml.Text.Trim() == "Voir" && eml.Files.Single().Name == "message.eml");
        Eq("nom de fichier sans danger", Attachment.Clean("..\\..\\a/b:c\u202Egpj.exe"), "b_cgpj.exe"); Check("fichier risque", Attachment.IsRisky("facture.pdf.exe") && Attachment.IsRisky("x.LNK") && !Attachment.IsRisky("photo.jpg")); Eq("nom reserve", Attachment.Clean("con.txt"), "_con.txt");
        Eq("prefixes", Courier.Prefix("Re: ", "RE: a") + "|" + Courier.Prefix("Re: ", "a") + "|" + Courier.Prefix("Tr : ", "Fwd: a"), "RE: a|Re: a|Fwd: a"); Check("texte brut protege", Courier.FromText("<b> https://x.fr/a.\nfin") == "&lt;b&gt; <a href=\"https://x.fr/a\">https://x.fr/a</a>.<br>fin");
        var qt = Courier.Quote(new Letter { From = new Address { Name = "<i>Z</i>", Email = "z@z.fr" }, Date = new DateTime(2026, 12, 1, 9, 5, 0), Text = "a<b" }, false); Check("citation", WebUtility.HtmlDecode(qt).Contains("Le 1 décembre 2026 à 09:05") && qt.Contains("&lt;i&gt;Z") && qt.Contains("a&lt;b"));
    }

    static void Auto()
    {
        var d = new DateTime(2026, 12, 21); Func<int, DateTime> at = h => d.AddHours(h);
        var set = new AutoSettings { Enabled = true, Minute = 720, Baseline = at(9).ToUniversalTime() };
        Check("horaire : pas avant l'heure", !set.Due(at(11))); Check("horaire : a l'heure", set.Due(at(12))); Check("horaire : rattrape le lendemain matin", set.Due(at(32)));
        set.Baseline = at(13).ToUniversalTime(); Check("horaire : une fois par jour", !set.Due(at(23)) && !set.Due(at(35)) && set.Due(at(36))); set.Enabled = false; Check("horaire : desactive", !set.Due(at(60)));
        System.Xml.Linq.XDocument.Parse(Scheduler.Xml(@"C:\Té & st\Clear Mail.exe", 720, true).Substring(41));

        using (var srv = new DemoServer())
        {
            var a = srv.Account(); var s = new Store(null); var l = new List<Account> { a };
            Func<AutoReport> run = () => AutoClean.Run(l, s, null, new P<string>(), CancellationToken.None);
            srv.Add("INBOX", "Vieille pub", "promo@vieux.example", "Soldes -50 %", 60, L); srv.Add("INBOX", "Favori", "promo@favori.example", "Soldes -50 %", 2, L, "\\Flagged");
            srv.Add("INBOX", "Tiede", "noreply@tiede.example", "Bonjour", 2, L); srv.Add("INBOX", "Regle", "x@regle.example", "Bonjour", 2); s.SetRule("x@regle.example", Category.Promo);
            var manual = Scan(a, s, 1); int total = srv.Boxes.Sum(b => b.Msgs.Count);
            var r = run(); Console.WriteLine("resume : " + r.Text); var inbox = srv["INBOX"].Msgs;
            Func<string, bool> stays = m => inbox.Any(x => x.Raw.Contains(m));
            Check("auto : range", r.Trash > 10 && r.Junk >= 3 && r.Inbox == 1 && r.Errors.Count == 0, r.Text); Eq("auto : rien de perdu", srv.Boxes.Sum(b => b.Msgs.Count), total);
            Check("auto : prudent", r.Moved < manual.Items.Count(i => i.Selected)); Check("auto : vieux, favori et tiede restent", stays("vieux.example") && stays("favori.example") && stays("tiede.example")); Check("auto : regle suivie", !stays("x@regle.example"));
            Check("auto : essentiels restent", stays("commande@voltco") && stays("rdv@cabinet") && stays("camille.roux") && stays("livraison-express"));
            Check("auto : aucun desabonnement", srv.Posts.Count == 0 && srv.Mails.Count == 0); Check("auto : note dans l'historique", s.D.History[0].Kind == "auto" && s.D.History[0].Detail.StartsWith("Automatique"));
            Eq("auto : second passage calme", run().Moved, 0);
            var moved = s.D.History[0].Moves.Sum(m => m.Count); Eq("auto : annulable", Engine.Undo(a, s.D.History[0], s), moved); Eq("auto : ne recommence pas apres annulation", run().Moved, 0);
            srv.Add("INBOX", "Maison Verlaine", "news@maison-verlaine.example", "Nouveautés -20 %", 0, L); Eq("auto : nouveau message traite", run().Moved, 1);

            srv.Add("INBOX", "Choix", "news@choix.example", "Promo -20 %", 0, L); s.Remember(a, Scan(a, s, 1).Items.Where(i => i.From.Email == "news@choix.example")); Eq("auto : choix manuel respecte", run().Moved, 0);
            s.D.Handled["vieux"] = DateTime.UtcNow.AddDays(-90); run(); Check("auto : vieux souvenirs effaces", !s.D.Handled.ContainsKey("vieux"));
            var broken = srv.Account(); broken.Id = "2"; broken.SetSecret("faux"); l.Insert(0, broken); srv.Add("INBOX", "Autre", "news@autre.example", "Promo -20 %", 0, L);
            r = run(); Check("auto : un compte en panne n'arrete pas l'autre", r.Errors.Count == 1 && r.Moved == 1 && s.D.Auto.LastFailed, r.Text);
        }
        var old = Path.Combine(Path.GetTempPath(), "trimail-" + Guid.NewGuid().ToString("N") + ".json"); File.WriteAllText(old, "{\"Accounts\":[],\"Rules\":[],\"History\":[],\"Unsubscribed\":{}}");
        var up = new Store(old); Check("auto : anciens reglages compatibles", up.D.Auto != null && up.D.Handled != null && !up.D.Auto.Enabled); File.Delete(old);
    }

    static void Volume()
    {
        using (var srv = new DemoServer())
        {
            for (int i = 0; i < 20000; i++) srv.Add("INBOX", "Liste " + i % 90, "n" + i % 90 + "@liste.example", "Offre " + i, i % 900, L);
            var w = System.Diagnostics.Stopwatch.StartNew(); var a = srv.Account(); var s = new Store(null); var r = Scan(a, s);
            Console.WriteLine("20 000 messages analyses en " + w.ElapsedMilliseconds + " ms"); w.Restart();
            var n = r.Items.Count(i => i.Selected); Engine.Apply(a, r, r.Items.Where(i => i.Selected).ToList(), s, new P<double>(), CancellationToken.None);
            Console.WriteLine(n + " deplaces en " + w.ElapsedMilliseconds + " ms"); Check("volume", n >= 20000);
            Check("filtre periode", Scan(srv.Account(), s, 3).Items.All(i => i.Date >= DateTime.Today.AddMonths(-3)));
        }
    }
}
