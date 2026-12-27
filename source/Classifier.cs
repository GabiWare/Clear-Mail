// Clear Mail - classement des messages. Tout se passe sur ce PC, aucun contenu n'est envoye ailleurs.
using System;
using System.Net;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TriMail
{
    // L'ordre compte : il est enregistre dans les regles. Ajouter seulement a la fin.
    public enum Category { Essential, Promo, Phishing, Doubt, Expired, Purchase }

    /// <summary>Ce dont parle un message automatique, d'apres son objet.</summary>
    public enum Topic { None, Code, Confirm, Login, Delivery, Order, Subscription, Appointment, Booking, Admin, Nudge, Notice, Welcome }
    public enum MailAction { None, Trash, Junk, Inbox }

    public class Rule
    {
        public string Pattern { get; set; }     // "adresse@domaine" ou "@domaine"
        public Category Category { get; set; }
        public DateTime Created { get; set; }

        public bool Matches(string email)
        {
            if (Pattern.StartsWith("@"))
                return email.EndsWith(Pattern, StringComparison.OrdinalIgnoreCase)
                    || email.EndsWith("." + Pattern.Substring(1), StringComparison.OrdinalIgnoreCase);
            return string.Equals(email, Pattern, StringComparison.OrdinalIgnoreCase);
        }
    }

    public class Context
    {
        public string Me = "";
        public HashSet<string> Contacts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<Rule> Rules = new List<Rule>();
        internal ConcurrentDictionary<string, Sender> Senders = new ConcurrentDictionary<string, Sender>();
        public Dictionary<string, DateTime> Unsubscribed = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Marque affichee, proprietaire du domaine et marque imitee : calcules une fois par expediteur.</summary>
    class Sender { public Brand Shown, Owner, Fake; }

    class Brand { public Regex Name; public string Label, Token; public string[] Domains; }

    public class Verdict
    {
        public Category Category;
        public int Phish, Promo;
        public Topic Topic;
        public bool Contact, ByRule, AuthPass, AuthFail, Official, Transactional;
        public List<string> Reasons = new List<string>();
        public Verdict Copy() { var v = (Verdict)MemberwiseClone(); v.Reasons = Reasons.ToList(); return v; }
    }

    public static class Classifier
    {
        static Brand B(string label, string name, string token, string domains)
        {
            return new Brand { Label = label, Name = new Regex(@"(?<![\w])(?:" + name + @")(?![\w])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), Token = token, Domains = domains.Split(' ') };
        }

        // Marques et services les plus imites. "Token" sert a reperer les domaines ressemblants.
        static readonly Brand[] Brands =
        {
            B("PayPal", "paypal", "paypal", "paypal.com paypal.fr paypal.be paypal.ch"),
            B("Amazon", "amazon|prime ?video", "amazon", "amazon.com amazon.fr amazon.de amazon.co.uk amazon.es amazon.it amazon.be amazonses.com amazonaws.com aboutamazon.com primevideo.com audible.fr"),
            B("Netflix", "netflix", "netflix", "netflix.com"),
            B("Apple", "apple|icloud|app store", "icloud", "apple.com icloud.com me.com mac.com"),
            B("Microsoft", "microsoft|outlook|office 365", "microsoft", "microsoft.com outlook.com live.com hotmail.com microsoftonline.com office.com office365.com xbox.com linkedin.com github.com skype.com onmicrosoft.com windows.com"),
            B("Google", "google|gmail", "google", "google.com gmail.com youtube.com googlemail.com google.fr"),
            B("Meta", "facebook|instagram|whatsapp", "facebook", "facebook.com facebookmail.com instagram.com meta.com whatsapp.com metamail.com"),
            B("La Poste", "la ?poste|colissimo|digiposte", "laposte", "laposte.fr laposte.net labanquepostale.fr colissimo.fr digiposte.fr notif-laposte.info mediapost.fr"),
            B("La Banque Postale", "banque postale", "banquepostale", "labanquepostale.fr"),
            B("Chronopost", "chronopost", "chronopost", "chronopost.fr"),
            B("DHL", "dhl", null, "dhl.com dhl.fr dhl.de"),
            B("UPS", "^ups(?![\\w-]).*", null, "ups.com"),
            B("FedEx", "fedex", "fedex", "fedex.com"),
            B("Mondial Relay", "mondial relay", "mondialrelay", "mondialrelay.fr mondialrelay.com inpost.fr"),
            B("Assurance Maladie", "ameli|assurance maladie|carte vitale|cpam", null, "ameli.fr assurance-maladie.fr applicartevitale.fr"),
            B("Impôts", "imp[oô]ts?|dgfip|tr[eé]sor public|finances publiques", "impots", "gouv.fr"),
            B("ANTAI", "antai", null, "antai.gouv.fr gouv.fr"),
            B("CAF", "caf|allocations familiales", null, "caf.fr"),
            B("France Travail", "france travail|p[oô]le emploi", "francetravail", "francetravail.fr francetravail.net pole-emploi.fr pole-emploi.net"),
            B("Crédit Agricole", "cr[eé]dit agricole", "creditagricole", "credit-agricole.fr credit-agricole.com ca-cib.com ca-alpesprovence.fr ca-alsace-vosges.fr ca-anjou-maine.fr ca-aquitaine.fr ca-atlantique-vendee.fr ca-briepicardie.fr ca-centrefrance.fr ca-centreloire.fr ca-centreouest.fr ca-centrest.fr ca-cb.fr ca-charente-perigord.fr ca-cmds.fr ca-corse.fr ca-cotesdarmor.fr ca-des-savoie.fr ca-finistere.fr ca-franchecomte.fr ca-guadeloupe.fr ca-illeetvilaine.fr ca-languedoc.fr ca-loirehauteloire.fr ca-lorraine.fr ca-martinique.fr ca-morbihan.fr ca-nmp.fr ca-nord-est.fr ca-norddefrance.fr ca-normandie.fr ca-normandie-seine.fr ca-paris.fr ca-pca.fr ca-pyrenees-gascogne.fr ca-reunion.fr ca-sudmed.fr ca-sudrhonealpes.fr ca-toulouse31.fr ca-tourainepoitou.fr ca-valdefrance.fr"),
            B("BNP Paribas", "bnp paribas|bnp", "bnpparibas", "bnpparibas.com bnpparibas.net bnpparibas mabanque.bnpparibas hellobank.fr"),
            B("Société Générale", "soci[eé]t[eé] g[eé]n[eé]rale", "societegenerale", "societegenerale.fr socgen.com sg.fr societegenerale.com"),
            B("Caisse d'Épargne", "caisse d['’ ]?[eé]pargne", "caisseepargne", "caisse-epargne.fr"),
            B("Banque Populaire", "banque populaire", "banquepopulaire", "banquepopulaire.fr"),
            B("Crédit Mutuel", "cr[eé]dit mutuel", "creditmutuel", "creditmutuel.fr creditmutuel.com cmb.fr arkea.com"),
            B("CIC", "cic", null, "cic.fr"),
            B("LCL", "lcl", null, "lcl.fr"),
            B("Boursorama", "boursorama|boursobank", "bourso", "boursorama.fr boursorama.com boursobank.com boursobank.fr"),
            B("Revolut", "revolut", "revolut", "revolut.com"),
            B("N26", "n26", null, "n26.com"),
            B("Orange", "^orange(?: sa| bank| france| service client)?$", null, "orange.fr orange.com wanadoo.fr orangebank.fr orange-business.com"),
            B("SFR", "sfr", null, "sfr.fr sfr.com red-by-sfr.fr"),
            B("Bouygues Telecom", "bouygues", "bouygues", "bouyguestelecom.fr bouygues.com bbox.fr bouygues-immobilier.com"),
            B("Free", "^free(?: mobile)?$", null, "free.fr free-mobile.fr iliad.fr proxad.net"),
            B("EDF", "edf", null, "edf.fr edf.com"),
            B("Engie", "engie", null, "engie.com engie.fr"),
            B("Leboncoin", "leboncoin|le bon coin", "leboncoin", "leboncoin.fr"),
            B("Vinted", "vinted", "vinted", "vinted.fr vinted.com"),
            B("SNCF", "sncf|oui\\.sncf", "sncf", "sncf.com sncf.fr sncf-connect.com sncfconnect.com oui.sncf"),
            B("Steam", "steam", "steampowered", "steampowered.com steamcommunity.com valvesoftware.com"),
            B("Disney+", "disney\\+?|disney plus", "disneyplus", "disney.com disneyplus.com disney.fr go.com"),
            B("Spotify", "spotify", "spotify", "spotify.com"),
            B("Coinbase", "coinbase", "coinbase", "coinbase.com"),
            B("Binance", "binance", "binance", "binance.com"),
            B("DocuSign", "docusign", "docusign", "docusign.com docusign.net"),
        };

        static readonly HashSet<string> FreeMail = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "gmail.com","googlemail.com","outlook.com","outlook.fr","hotmail.com","hotmail.fr","live.com","live.fr","msn.com","yahoo.com","yahoo.fr",
            "icloud.com","me.com","mac.com","proton.me","protonmail.com","pm.me","orange.fr","wanadoo.fr","free.fr","sfr.fr","laposte.net","bbox.fr","gmx.com","gmx.fr","aol.com","mail.ru","yandex.com"
        };

        static readonly string[] Suffix2 = { "co.uk", "com.au", "co.jp", "com.br", "gouv.fr", "asso.fr", "co.nz", "com.tr", "com.cn", "co.za", "co.in", "org.uk" };

        const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

        static readonly Regex Threat = new Regex(
            @"compte.{0,30}supprim|compte.{0,25}(suspendu|bloqu[eé]|limit[eé]|restreint|d[eé]sactiv|ferm[eé])|(v[eé]rifi|confirm|mett(re|ez)).{0,20}(votre|vos).{0,20}(compte|identit|informations|coordonn|paiement)|colis.{0,30}(attente|bloqu|frais|retenu|non livr)|frais de (livraison|douane)|dernier (avertissement|rappel)|derni[eè]re relance|amende.{0,20}(impay|majo)|vous avez (gagn[eé]|[eé]t[eé] (s[eé]lectionn|tir))|remboursement.{0,25}(attente|disponible|en votre faveur)|carte vitale|activit[eé] (inhabituelle|suspecte)|acc[eè]s.{0,15}(suspendu|expire)|mot de passe.{0,15}expire|r[eé]gularis|action (imm[eé]diate|requise)|sous (24|48) ?h|account.{0,20}(suspended|locked|limited|disabled)|verify your|unusual (activity|sign)|you('ve| have) won|payment (failed|declined)|final (notice|warning)|act now|password.{0,10}expir", Rx);

        static readonly Regex Scam = new Regex(
            @"bitcoin|\bcrypto\b.{0,20}(gain|offert|gratuit)|h[eé]ritage|loterie|lottery|inheritance|webcam|j'ai pirat[eé]|(have )?hacked|viagra|cialis|casino|gains? garanti|argent facile|jackpot|cadeau.{0,15}(attend|offert)|iphone.{0,15}(gratuit|gagn)", Rx);

        static readonly Regex PromoWords = new Regex(
            @"bon d'achat|cadeau|offert(e|s|es)?\b|gratuit|d[eé]couvre\b|profite\b|rat(e|ez) pas|boostez|remise|d[eé]stockage|-?\d{1,2} ?%|\bpromo|\bsoldes?\b|offres?\b|r[eé]duction|\bcode avantage|black friday|cyber monday|ventes? (priv[eé]e|flash)|bons? plans?|livraison (gratuite|offerte)|newsletter|nouvelle collection|nouveaut[eé]s|derni[eè]re chance|profitez|[aà] ne pas (manquer|rater)|\bdeals?\b|\bsale\b|discount|% off|limited time|save \$|exclusi(f|ve|vit)|d[eé]couvrez|jusqu'[aà] minuit|votre s[eé]lection|webinar|prix (cass|mini|bas)", Rx);

        class Subject { public Topic Topic; public Regex Match; public int Days; public string Gone; }
        static Subject T(Topic t, int days, string gone, string rx) { return new Subject { Topic = t, Days = days, Gone = gone, Match = new Regex(rx, Rx) }; }

        // Le premier qui correspond gagne. Days : age a partir duquel le message ne sert plus (0 : jamais).
        static readonly Subject[] Topics =
        {
            T(Topic.Nudge, 0, null, @"next purchase|prochain achat|prochaine commande|est de nouveau disponible|aidez-nous [àa] am[eé]liorer|avantage (carburant|est activ)|nouvelles opportunit[eé]s|terminer la configuration|nous manqu|panier.{0,20}(attend|oubli)|(donne[rz]?|laisse[rz]?|partage[rz]?).{0,12}(votre|ton) avis|votre avis (compte|nous|sur)|qu'est-ce que t'as pens|rate your|rating reminder|leave (your|a) (feedback|review)|problem checking out|toujours d'actualit|invit[eé] [àa] passer commande|demande d'invitation|nouvelle annonce de|compl[eé]tez votre inscription|installez .{0,25} sur vos|exploitez la puissance|ne passez pas [àa] c[oô]t[eé]|unable to reach you|r[eé]activez-l"),
            T(Topic.Code, 2, "Code à usage unique déjà expiré", @"\bcode\b(?! (promo|avantage|cadeau|postal|de r[eé]compense|de r[eé]duc)).{0,45}(v[eé]rif|s[eé]curi|connexion|connecter|confirm|valid|acc[eè]s|acc[eé]der|authentif|usage unique|temporaire)|(votre|ton|your)\b.{0,25}\bcode\b(?! (promo|avantage|cadeau)).{0,12}(\best\b|\bis\b|:)|code suivant|(confirmation|login) code|^ne pas partager ?:|\b\d{4,8}\b.{0,30}\bcode\b|\bcode d'authentification|verification code|one-?time (code|password)|\botp\b|s[eé]curicl[eé]|c[oó]digo de acceso"),
            T(Topic.Confirm, 14, "Lien de confirmation qui n'est plus valable", @"(v[eé]rifi|valid|confirm)\w*.{0,20}(adresse|e-?mail\b)|verif\w+.{0,12}e-?mail|e-?mail verification|confirm your|(r[eé]initialis|oubli|recr[eé])\w*.{0,25}mot de passe|mot de passe.{0,15}(r[eé]init|oubli)|(reset|forgot).{0,12}password|password reset|activ(er|ez) votre compte|v[eé]rification de votre compte|identifiant de compte|nom d'utilisateur|demande de partage"),
            T(Topic.Login, 30, "Ancienne alerte de connexion", @"(nouvelle|nouveau|new|information de).{0,15}(connexion|appareil|sign-?in|login|device)|alerte de s[eé]curit|security alert|depuis un nouvel appareil|application\(?s?\)? connect[eé]e|utilis[eé] pour se connecter|acc[eé]d[eé] depuis|mot de passe.{0,20}(modifi|chang)|password.{0,15}changed|application autoris[eé]e|^connectez-vous\W*$"),
            T(Topic.Delivery, 30, "Suivi d'une livraison terminée", @"^\W*(exp[eé]di[eé]e?|livraison)\s*:|\bcolis\b|en (cours de )?livraison(?! (offerte|gratuite))|a [eé]t[eé] (livr|exp[eé]di|remis)|est (livr|en route|exp[eé]di|pr[eê]te?\b.{0,20}retir|en cours de pr[eé]paration)|\blivreur\b|bordereau d'envoi|mise [àa] jour de la livraison|en attente de retrait|has shipped|been (shipped|delivered)|out for delivery|on its way"),
            T(Topic.Order, 0, null, @"^\W*command[eé]e?\s*:|granted access to|claiming your|\bfactures?\b|(votre|ton|un|nouveau|le) re[çc]u\b|re[çc]u (de paiement|n|[eé]lectr|pour)|ticket de caisse|\binvoice\b|\breceipt\b|(votre|ta|la|de) (pr[eé])?commande\b(?!.{0,12}[%€])|commande.{0,30}(confirm|n[°o]|\d{4}|enregistr)|merci pour (votre|ton) achat|order (confirm|number|#)|your .{0,40}(order|purchase)\b|you (paid|bought)|paiement (re[çc]u|confirm|accept|effectu)|payment (received|history)|r[eé]capitulatif de paiement|s'est vendu|la transaction|transfert bancaire"),
            T(Topic.Subscription, 60, "Ancien avis d'abonnement", @"(abonnement|acc[eè]s|premium|nitro|essai|forfait|\bplan\b).{0,40}(suspendu|annul|r[eé]sili|expir|se termine|est termin|pas renouvel|prend fin|renouvel)|perdez pas votre acc|paiement.{0,20}[eé]chou|probl[eè]me de paiement|payment (failed|declined)|your subscription|confirmation de (ton|votre) abonnement"),
            T(Topic.Appointment, 120, "Rendez-vous passé depuis longtemps", @"(rappel|confirm|annul|d[eé]plac|report|replanifi)\w*.{0,60}(rendez-vous|\brdv\b)|(rendez-vous|\brdv\b).{0,60}(confirm|annul|d[eé]plac|report|demain|le \w+ \d)|cr[eé]neau s'est lib|appointment|absence [àa] venir"),
            T(Topic.Booking, 0, null, @"r[eé]servation|\bbillets? (de|d'|[eé]lectr|pour)|vos billets|e-?billet|booking|itinerary|convocation|convoqu"),
            T(Topic.Admin, 0, null, @"mensualit[eé]|pr[eé]lev[eé]e?\b|\bcontrat\b(?! d'utilisation)|\brelev[eé]\b|virement|pr[eé]l[eè]vement|remboursement|[eé]ch[eé]anc|attestation|\bbulletin\b|imp[oô]ts?\b|candidature|r[eé]sili|\bdevis\b|sinistre|pr[eé]contractuel"),
            T(Topic.Notice, 30, "Ancien avis de changement de conditions", @"conditions (g[eé]n[eé]rales|d'utilisation|playstation|et de notre)|politique (de|d') ?(confidentialit|protection|cookies)|privacy (policy|notice)|terms (of|and)|contrats d'utilisation|mise [àa] jour des tarifs|mis(e|es)? [àa] jour .{0,30}(politique|conditions|d[eé]clarations? de confid|avis sur les donn|pr[eé]f[eé]rences)|(suivi|mesure d'ouverture) de nos e-?mails|relative [àa] nos e-?mails|compte.{0,12} a [eé]t[eé] mis [àa] jour"),
            T(Topic.Welcome, 30, "Ancien message de bienvenue", @"^\W*(\[[^\]]*\]\W*)?bienvenue|welcome to|merci (de|pour) votre (inscription|signature)|cr[eé]ation (du|de votre) compte|enregistrement de votre appareil|confirmation (de votre )?inscription"),
        };

        static readonly HashSet<Topic> Strong = new HashSet<Topic> { Topic.Code, Topic.Confirm, Topic.Login, Topic.Delivery, Topic.Order, Topic.Subscription, Topic.Appointment, Topic.Booking, Topic.Admin };
        static readonly string[] PublicBodies = { "gouv.fr", "ameli.fr", "assurance-maladie.fr", "applicartevitale.fr", "caf.fr", "francetravail.fr", "francetravail.net", "urssaf.fr", "service-public.fr", "doctolib.fr" };
        static readonly Regex Win = new Regex(@"vous avez (gagn|[eé]t[eé] (s[eé]lectionn|tir[eé]))|you('ve| have) won|medicare|\busd[ct]\b|\bairdrop\b|solana|\$[a-z]{3,5} (oil|token|allocation)|toutes vos photos", Rx);
        // Le lien de desabonnement seul ne suffit pas quand l'objet parle de ton compte ou repond a un echange.
        static readonly Regex Mine = new Regex(@"^(re|tr|fwd?) ?:|(votre|vos|ton|tes) .{0,12}(demande|dossier|compte|formule|abonnement|identit|donn[eé]es)|confirmation contact|\br[eé]f[eé]rence\b", Rx);
        /// <summary>Offre payante evoquee par un inconnu : ni gardee sans rien dire, ni jetee.</summary>
        public static readonly Regex Billing = new Regex(@"abonnement|renouvellement|facturation|votre formule|aper[çc]u du plan|adh[eé]sion", Rx);
        static readonly Regex Robot = new Regex(@"no.?reply|ne.?pas|donot|notif|^(info|contact|hello|service|admin|support|team|mail|automated)", Rx);
        static readonly Regex PromoDomain = new Regex(@"(^|[.-])(news(letters?)?|promos?|marketing|offres?|mailing|e?mailings?|campaigns?|crm)([.-])", Rx);

        /// <summary>Message automatique garde faute d'indice : son texte peut trancher.</summary>
        public static bool WorthReading(MailItem i)
        {
            return i.Auto.Category == Category.Essential && !Strong.Contains(i.Auto.Topic) && !i.HasUnsub && !i.Auto.Contact && !i.Flagged && !i.Answered && i.From.Domain.Length > 0 && !FreeMail.Contains(i.From.Domain) && !Belongs(i.From.Domain, PublicBodies);
        }

        static readonly Regex PromoLocal = new Regex(@"^(news|newsletter|promo|promotions?|marketing|offres?|offers?|deals?|hello|bonjour|info-?news|campaign|mailing|crm|email|e-?mail|actu|actualites|boutique|shop|club)([.\-_+\d]|$)", Rx);
        static readonly Regex BadTld = new Regex(@"\.(xyz|top|click|icu|buzz|rest|cam|gq|tk|ml|cf|ga|monster|sbs|cfd|quest|bond|lol|zip|mov|ru)$", Rx);

        public static string OrgDomain(string domain)
        {
            var p = domain.Trim('.').ToLowerInvariant().Split('.');
            if (p.Length <= 2) return string.Join(".", p);
            var two = p[p.Length - 2] + "." + p[p.Length - 1];
            // gouv.fr est traite comme un seul organisme : seul l'Etat peut y publier.
            if (two == "gouv.fr") return two;
            return Suffix2.Contains(two) ? p[p.Length - 3] + "." + two : two;
        }

        public static bool IsFreeMail(string domain) { return FreeMail.Contains(domain); }

        static bool Belongs(string domain, IEnumerable<string> owners)
        {
            return owners.Any(o => domain == o || domain.EndsWith("." + o, StringComparison.OrdinalIgnoreCase));
        }

        static string Normalize(string s)
        {
            return s.ToLowerInvariant().Replace("rn", "m").Replace("vv", "w").Replace('0', 'o').Replace('1', 'l').Replace('3', 'e').Replace('5', 's').Replace("-", "").Replace(".", "");
        }

        static readonly Regex Dmarc = AuthRx("dmarc"), Spf = AuthRx("spf"), Dkim = AuthRx("dkim");
        static Regex AuthRx(string method) { return new Regex(@"\b" + method + @"\s*=\s*(\w+)", Rx); }
        static string Auth(string results, Regex method)
        {
            var m = method.Match(results);
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : "";
        }

        public static Verdict Classify(Headers h, FolderRole folder, bool flagged, bool answered, Context ctx, Classifier.Signs body, DateTime date)
        {
            var from = Mime.Addresses(h["From"]).FirstOrDefault() ?? new Address();
            return WithRules(Judge(h, folder, flagged, answered, ctx, body, date), from.Email, ctx);
        }

        /// <summary>Applique les regles sans relire le message. La plus precise gagne : une adresse passe avant un domaine.</summary>
        public static Verdict WithRules(Verdict auto, string email, Context ctx)
        {
            Rule rule = null;
            foreach (var r in ctx.Rules)
                if (r.Matches(email) && (rule == null || Weight(r) > Weight(rule))) rule = r;
            if (rule == null) return auto;
            var v = auto.Copy();
            v.ByRule = true; v.Category = rule.Category;
            // Garder un expediteur ne fait pas perdre l'etiquette de ses factures.
            if (rule.Category == Category.Essential && auto.Category == Category.Purchase) v.Category = Category.Purchase;
            if (rule.Category == Category.Essential && v.AuthFail && v.Phish >= 6) v.Category = Category.Doubt;
            v.Reasons.Insert(0, "Ta règle : " + rule.Pattern);
            return v;
        }

        static Sender Identify(Address from, string dom, Context ctx)
        {
            Sender s; var key = from.Email + "\n" + from.Name;
            if (ctx.Senders.TryGetValue(key, out s)) return s;
            s = new Sender { Shown = Brands.FirstOrDefault(b => b.Name.IsMatch(from.Name)), Owner = Brands.FirstOrDefault(b => Belongs(dom, b.Domains)) };
            if (s.Owner == null && dom.Length > 0)
            {
                var norm = Normalize(OrgDomain(dom));
                s.Fake = Brands.FirstOrDefault(b => b.Token != null && norm.Contains(Normalize(b.Token)));
            }
            return ctx.Senders[key] = s;
        }

        static int Weight(Rule r) { return (r.Pattern.StartsWith("@") ? 0 : 10000) + r.Pattern.Length; }

        /// <summary>Classement automatique, sans les regles.</summary>
        public static Verdict Judge(Headers h, FolderRole folder, bool flagged, bool answered, Context ctx, Classifier.Signs body, DateTime date)
        {
            var v = new Verdict();
            var from = Mime.Addresses(h["From"]).FirstOrDefault() ?? new Address();
            var subject = Mime.Decode(h["Subject"]);
            var dom = from.Domain;
            var auth = h["Authentication-Results"];
            string dmarc = Auth(auth, Dmarc), spf = Auth(auth, Spf), dkim = Auth(auth, Dkim);
            v.AuthPass = dmarc == "pass" || dmarc == "bestguesspass";
            v.AuthFail = dmarc == "fail" || (dmarc != "pass" && spf == "fail" && dkim != "pass");
            v.Contact = ctx.Contacts.Contains(from.Email);
            bool person = dom.Length == 0 || FreeMail.Contains(dom) || v.Contact, state = !v.AuthFail && Belongs(dom, PublicBodies);
            var topic = Topics.FirstOrDefault(x => x.Match.IsMatch(subject));
            v.Topic = topic == null ? Topic.None : topic.Topic; v.Transactional = Strong.Contains(v.Topic);
            bool list = h.Has("List-Unsubscribe");

            // ---- Hameconnage
            var who = Identify(from, dom, ctx);
            Brand brand = who.Shown, owner = who.Owner, fake = who.Fake;
            // Une adresse @gmail.com ou @orange.fr est celle d'un particulier, pas de la marque.
            v.Official = owner != null && !FreeMail.Contains(dom) && !v.AuthFail;
            if (from.Email.Length == 0) { v.Phish += 3; v.Reasons.Add("Expéditeur absent ou illisible"); }
            if (brand != null && !Belongs(dom, brand.Domains))
            {
                v.Phish += list && v.AuthPass ? 2 : 5;
                v.Reasons.Add("Se présente comme " + brand.Label + " mais écrit depuis " + dom);
            }
            else if (brand != null && FreeMail.Contains(dom) && Threat.IsMatch(subject))
            {
                v.Phish += 5; v.Reasons.Add("Se présente comme " + brand.Label + " avec une adresse de particulier");
            }
            if (fake != null) { v.Phish += v.AuthPass && list ? 1 : 4; v.Reasons.Add("Le domaine " + dom + " imite celui de " + fake.Label); }
            var shown = Regex.Match(from.Name, @"[\w.+-]+@([\w-]+\.[\w.-]+)");
            if (shown.Success && OrgDomain(shown.Groups[1].Value) != OrgDomain(dom)) { v.Phish += 4; v.Reasons.Add("Affiche une adresse différente de la vraie"); }
            if (from.Email.Length > 0 && string.Equals(from.Email, ctx.Me, StringComparison.OrdinalIgnoreCase) && v.AuthFail)
            { v.Phish += 5; v.Reasons.Add("Usurpe ta propre adresse"); }
            if (v.AuthFail) { v.Phish += 3; v.Reasons.Add("Le serveur n'a pas pu confirmer l'expéditeur"); }
            var reply = Mime.Addresses(h["Reply-To"]).FirstOrDefault();
            if (reply != null && FreeMail.Contains(reply.Domain) && !FreeMail.Contains(dom)) { v.Phish += 2; v.Reasons.Add("Les réponses partent vers une adresse personnelle"); }
            if (dom.Contains("xn--")) { v.Phish += 2; v.Reasons.Add("Domaine écrit avec des caractères trompeurs"); }
            if (BadTld.IsMatch(dom)) { v.Phish += 1; v.Reasons.Add("Extension de domaine souvent utilisée pour les arnaques"); }
            if (Threat.IsMatch(subject))
            {
                v.Phish += 2; if (!v.Official) v.Reasons.Add("Ton alarmant ou pressant");
                var about = list || owner != null || person ? null : Brands.FirstOrDefault(b => b.Name.IsMatch(subject));
                if (about != null && brand == null) { v.Phish += 4; v.Reasons.Add("Parle au nom de " + about.Label + " mais écrit depuis " + dom); }
            }
            if (Win.IsMatch(subject)) { v.Phish += list && v.AuthPass ? 1 : 6; v.Reasons.Add("Promesse ou menace typique d'une arnaque"); }
            if (Scam.IsMatch(subject)) { v.Phish += 3; v.Reasons.Add("Sujet typique d'une arnaque"); }
            if (folder == FolderRole.Junk) v.Phish += 1;
            if (body != null)
            {
                // Les newsletters passent par des liens de suivi : signe retenu seulement hors liste authentifiee.
                bool suspect = v.Phish >= 2;
                if (body.Mismatch && suspect && !(list && v.AuthPass)) { v.Phish += 4; v.Reasons.Add("Un lien affiche un site et en ouvre un autre"); }
                if (body.Ip) { v.Phish += 3; v.Reasons.Add("Un lien mène à une adresse IP brute"); }
                if (body.Risky.Length > 0) { v.Phish += 3; v.Reasons.Add("Pièce jointe risquée : " + body.Risky); }
                if (body.Threat && suspect) v.Phish += 1;
                if (body.Broken) { v.Phish = Math.Max(v.Phish, 4); v.Reasons.Insert(0, "Contenu anormal, impossible à contrôler"); }
            }
            if (v.Official && v.AuthPass) v.Phish = 0;
            else if (v.Contact && !v.AuthFail) v.Phish = Math.Max(0, v.Phish - 4);

            // ---- Publicite
            if (list) { v.Promo += 3; v.Reasons.Add("Contient un lien de désabonnement"); }
            if (h.Has("List-Id")) { v.Promo += 2; if (!list) v.Reasons.Add("Envoyé par une liste de diffusion"); }
            if (Regex.IsMatch(h["Precedence"], "bulk|list|junk", RegexOptions.IgnoreCase)) v.Promo += 1;
            if (h.Has("Feedback-ID") || h.Has("X-Campaign-Id") || h.Has("X-CSA-Complaints")) v.Promo += 1;
            if (!list && body != null && body.Unsub && !person) { v.Promo += 3; v.Reasons.Add("Propose de se désabonner dans le texte"); }
            if (PromoLocal.IsMatch(from.Local)) v.Promo += 1;
            if (PromoDomain.IsMatch(dom)) { v.Promo += 3; v.Reasons.Add("Adresse réservée aux envois publicitaires"); }
            if (PromoWords.IsMatch(subject)) { v.Promo += v.Transactional ? 1 : Robot.IsMatch(from.Local) && !person ? 3 : 2; v.Reasons.Add("Vocabulaire commercial"); }
            if (v.Topic == Topic.Nudge && !person) { v.Promo += 3; v.Reasons.Add("Relance commerciale ou demande d'avis"); }
            if (v.Transactional) v.Promo -= v.Topic == Topic.Admin || v.Topic == Topic.Order || v.Topic == Topic.Booking || v.Topic == Topic.Appointment ? 6 : 4;
            if (state) v.Promo -= 4;
            if (v.Contact) v.Promo -= 4;

            // ---- Decision
            DateTime left;
            if (ctx.Unsubscribed.TryGetValue(from.Email, out left) && date > left.AddDays(Followed.Grace))
            { v.Promo += 4; v.Reasons.Insert(0, "Continue d'écrire malgré ton désabonnement"); }

            if (v.Phish >= (folder == FolderRole.Junk ? 4 : 6)) v.Category = Category.Phishing;
            else if (flagged || answered) { v.Category = Category.Essential; v.Reasons.Insert(0, flagged ? "Message marqué important" : "Tu as répondu à ce message"); }
            else if (v.Phish >= 4) v.Category = Category.Doubt;
            else if (v.Promo >= 3 && v.Promo <= 4 && !list && body != null && body.Unsub && v.Topic == Topic.None && Mine.IsMatch(subject) && !PromoWords.IsMatch(subject))
            { v.Category = Category.Doubt; v.Reasons.Insert(0, "Peut-être une pub, peut-être un message sur ton compte"); }
            else if (v.Promo >= 3) v.Category = Category.Promo;
            else if (topic != null && topic.Days > 0 && !person && !v.AuthFail && date != DateTime.MinValue && date < DateTime.Now.AddDays(-topic.Days)
                && (!state || v.Topic == Topic.Code || v.Topic == Topic.Confirm || v.Topic == Topic.Login))
            { v.Category = Category.Expired; v.Reasons.Clear(); v.Reasons.Add(topic.Gone); }
            else if (!person && !state && (v.Topic == Topic.Order || v.Topic == Topic.Delivery))
            { v.Category = Category.Purchase; v.Reasons.Clear(); v.Reasons.Add(v.Topic == Topic.Order ? "Commande, reçu ou facture" : "Livraison récente"); }
            else
            {
                v.Category = Category.Essential;
                v.Reasons.Clear();
                if (v.Contact) v.Reasons.Add("Tu as déjà écrit à cette personne");
                if (v.Transactional) v.Reasons.Add(v.Topic == Topic.Appointment || v.Topic == Topic.Booking ? "Rendez-vous ou réservation" : v.Topic == Topic.Admin ? "Document ou démarche" : "Message de service récent");
                if (v.Official) v.Reasons.Add("Expéditeur officiel vérifié");
                if (v.Reasons.Count == 0) v.Reasons.Add("Aucun signe de publicité ni d'arnaque");
            }
            return v;
        }

        static readonly Regex Link = new Regex(@"<a\b[^>]*?href\s*=\s*[""']?\s*(https?://[^""'\s>]+)[^>]*>(.{0,400}?)</a>", Rx | RegexOptions.Singleline);

        static readonly Regex LeaveWord = new Regex(@"d[eé]s(abonn|inscri)|unsubscri|opt.?out|ne (plus|pas) (souhaite[rz]? )?recevoir|stop receiving", Rx);

        /// <summary>Lien de desabonnement ecrit dans le texte du mail, ou null.</summary>
        public static string UnsubLink(string html)
        {
            try
            {
                Func<Match, string> url = m =>
                {
                    Uri u; var h = WebUtility.HtmlDecode(m.Groups[1].Value);
                    return Uri.TryCreate(h, UriKind.Absolute, out u) && (u.Scheme == "https" || u.Scheme == "http") && u.HostNameType == UriHostNameType.Dns ? u.AbsoluteUri : null;
                };
                var links = Link.Matches(html).Cast<Match>().Where(m => url(m) != null).ToList();
                // Le bon lien est en bas du message : on garde le dernier.
                var best = links.LastOrDefault(m => LeaveWord.IsMatch(WebUtility.HtmlDecode(Regex.Replace(m.Groups[2].Value, "<[^>]*>", " ")))) ?? links.LastOrDefault(m => LeaveWord.IsMatch(m.Groups[1].Value));
                if (best != null) return url(best);
                // "Pour vous désabonner, cliquez ici" : le lien suit la phrase.
                var plain = html.Replace("&eacute;", "é").Length == html.Length ? html : null;
                foreach (Match w in LeaveWord.Matches(plain ?? "").Cast<Match>().Reverse())
                {
                    var next = links.FirstOrDefault(m => m.Index >= w.Index && m.Index < w.Index + 400);
                    if (next != null) return url(next);
                }
                if (plain == null) return UnsubLink(html.Replace("&eacute;", "é"));
            }
            catch (RegexMatchTimeoutException) { }
            return null;
        }

        /// <summary>Indices releves dans le contenu. Seul ce resume est memorise, jamais le texte du mail.</summary>
        public class Signs
        {
            public bool Mismatch, Ip, Threat, Broken, Unsub; public string Risky = "";
            static readonly Regex Leave = new Regex(@"d[eé]s(abonn|inscri)|d&eacute;s(abonn|inscri)|unsubscribe|opt.?out|ne (plus|pas) (souhaite[rz]? )?recevoir", Rx);

            public static Signs Of(string raw, string fromDomain) { return Of(() => Mime.Body(raw), fromDomain); }

            public static Signs Of(Func<Mime.Content> read, string fromDomain)
            {
                var s = new Signs();
                try
                {
                    var body = read();
                    s.Unsub = Leave.IsMatch(body.Html.Length > 0 ? body.Html : Mime.Preview(body, 100000));
                    foreach (Match m in Link.Matches(body.Html))
                    {
                        Uri u;
                        if (!Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out u)) continue;
                        if (u.HostNameType == UriHostNameType.IPv4 || u.HostNameType == UriHostNameType.IPv6) s.Ip = true;
                        var shown = Regex.Match(Regex.Replace(m.Groups[2].Value, "<[^>]*>", "").Trim(), @"^(?:https?://)?((?:[\w-]+\.)+[a-z]{2,})(?:/\S*)?$", RegexOptions.IgnoreCase);
                        if (shown.Success && OrgDomain(shown.Groups[1].Value) != OrgDomain(u.Host) && OrgDomain(u.Host) != OrgDomain(fromDomain)) s.Mismatch = true;
                    }
                    s.Risky = body.Files.FirstOrDefault(f => Regex.IsMatch(f, @"\.(exe|scr|js|vbs|bat|cmd|iso|img|lnk|hta|html?|jar|msi|ps1)$", RegexOptions.IgnoreCase)) ?? "";
                    s.Threat = Classifier.Threat.IsMatch(Mime.Preview(body, 3000));
                }
                catch (RegexMatchTimeoutException) { s.Broken = true; }     // contenu construit pour bloquer un logiciel
                return s;
            }

            public string Save() { return (Mismatch ? "1" : "0") + (Ip ? "1" : "0") + (Threat ? "1" : "0") + (Broken ? "1" : "0") + (Unsub ? "1" : "0") + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Risky)); }
            public static Signs Load(string d) { return new Signs { Mismatch = d[0] == '1', Ip = d[1] == '1', Threat = d[2] == '1', Broken = d[3] == '1', Unsub = d[4] == '1', Risky = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(d.Substring(5))) }; }
        }

        /// <summary>Action proposee. "sure" indique si elle peut etre cochee d'avance.</summary>
        public static MailAction Propose(Verdict v, FolderRole folder, bool seen, out bool sure)
        {
            sure = true;
            bool inTrash = folder == FolderRole.Trash, inJunk = folder == FolderRole.Junk;
            switch (v.Category)
            {
                case Category.Phishing: return inJunk || inTrash ? MailAction.None : MailAction.Junk;
                case Category.Promo: return inJunk || inTrash ? MailAction.None : MailAction.Trash;
                case Category.Expired: return inJunk || inTrash ? MailAction.None : MailAction.Trash;
                case Category.Purchase:
                case Category.Essential:
                    if (inJunk)
                    {
                        sure = v.ByRule || (v.Contact && !v.AuthFail) || (v.Official && v.AuthPass);
                        // Un message quelconque dans les indesirables y reste, sauf indice solide.
                        return sure || (v.AuthPass && v.Transactional) ? MailAction.Inbox : MailAction.None;
                    }
                    if (inTrash)
                    {
                        // Un message supprime l'a sans doute ete expres : on suggere sans cocher.
                        sure = false;
                        bool paper = v.Topic == Topic.Admin || v.Topic == Topic.Booking || v.Topic == Topic.Appointment || v.Topic == Topic.Order;
                        return !v.AuthFail && v.Phish < 2 && ((v.Contact && !seen) || (v.AuthPass && paper)) ? MailAction.Inbox : MailAction.None;
                    }
                    return MailAction.None;
                default: return MailAction.None;
            }
        }
    }
}
