# Clear Mail

Un logiciel gratuit pour Windows qui débarrasse votre boîte mail des publicités et des arnaques, vous désabonne des listes de diffusion et vous laisse lire et écrire votre courrier au même endroit. **Vous validez chaque rangement.**

![Page d'accueil](captures/accueil.png)

## Ce qu'il fait

### Nettoyage

- **Analyse :** il lit la réception, les archives, les indésirables et la corbeille, puis classe chaque message : à jeter, à vérifier ou à garder. Chaque classement est expliqué, et chaque famille porte un indice de fiabilité.
- **Tri par expéditeur :** une ligne par expéditeur, avec les boutons Garder, Jeter ou Se désabonner. Les messages se lisent sur place, sans être marqués comme lus.
- **Vrai ou faux expéditeur :** une coche verte quand l'adresse est authentifiée, un triangle rouge quand elle est probablement fausse.
- **Désabonnement :** il envoie la demande officielle aux listes que vous cochez, et bloque celles qui écrivent encore après 7 jours, sauf si la même adresse envoie aussi des messages utiles. Il ne répond jamais aux messages suspects : cela confirmerait que votre adresse est active.
- **Corbeille :** avant de la vider, il met à l'abri les messages repérés comme utiles.
- **Historique :** un rangement peut être annulé tant que la corbeille n'a pas été vidée.
- **Règles et nettoyage quotidien :** toujours garder ou toujours jeter un expéditeur, et un passage automatique par jour si vous l'activez.

### Courrier

- Lire, répondre, transférer, joindre des fichiers et garder des brouillons.
- Créer, renommer, déplacer ou nettoyer un dossier d'un clic droit.
- Plusieurs signatures, avec image et taille de texte réglable.
- Sur demande, l'antivirus de Windows vérifie le message avant l'envoi, et une mention l'indique au destinataire.
- Les images distantes sont bloquées par défaut.

| | |
|---|---|
| ![Résultat d'une analyse](captures/resultat.png) | ![Tri par expéditeur](captures/tri.png) |
| ![Désabonnement](captures/desabonnement.png) | ![Courrier](captures/courrier.png) |

*Les captures montrent la boîte fictive fournie avec le logiciel.*

## Ce qu'il faut

- Windows 10 ou 11
- Rien à installer : le logiciel utilise .NET Framework 4.8, déjà présent dans Windows 11 et les versions récentes de Windows 10

| Messagerie | Comment se connecter |
|---|---|
| Outlook, Hotmail, Live | Outlook classique installé sur le PC, avec votre compte dedans |
| Gmail personnel, iCloud, Yahoo, AOL | Un « mot de passe d'application », à créer chez votre fournisseur |
| Orange, Free, SFR, La Poste, Bouygues, GMX | Votre mot de passe de messagerie, avec l'accès IMAP activé |
| Proton Mail | Proton Mail Bridge, réservé aux offres payantes |
| Autre adresse | Possible si l'hébergeur propose l'accès IMAP |

Gmail professionnel (Google Workspace) n'est pas pris en charge.

> [!NOTE]
> Le logiciel est jeune. Il a servi sur une vraie boîte Outlook ; les autres messageries n'ont pas encore été essayées avec un vrai compte. Votre retour est précieux.

## Le lancer

1. Téléchargez **`Clear-Mail.zip`** depuis la [dernière version](../../releases/latest).
2. **Extrayez tout le ZIP** dans un dossier que vous garderez.
3. Double-cliquez sur **`Clear Mail.exe`**.
4. Pour découvrir sans risque, choisissez **« Essayer avec une boîte fictive »**.

Si Windows affiche « Windows a protégé votre ordinateur », c'est parce que le fichier vient d'Internet et n'est pas signé. Le code est lisible en entier : vous pouvez le vérifier, ou construire le logiciel vous-même, avant de cliquer sur « Informations complémentaires », puis « Exécuter quand même ».

Le mode d'emploi est dans le logiciel, page Paramètres, et dans [`LISEZ-MOI.txt`](LISEZ-MOI.txt).

## Vos données

Tout reste sur votre PC, dans le dossier `Donnees` à côté du logiciel. **Ne partagez jamais ce dossier** : il contient votre adresse, vos règles et votre historique.

- Le mot de passe est chiffré par Windows : seule votre session, sur ce PC, peut le lire.
- Pour aller plus vite, le logiciel retient l'expéditeur, l'objet, la date et le lien de désabonnement des messages lus, jamais leur texte. Cette mémoire est chiffrée.
- Aucune statistique d'utilisation, aucun serveur intermédiaire.
- En cas de souci, le bouton « Rapport » des Paramètres crée un fichier technique où les adresses, les objets et les liens sont masqués. Il n'est jamais envoyé tout seul.

Le logiciel se connecte seulement :

| Quoi | Où |
|---|---|
| Lire, ranger et envoyer vos mails | Votre fournisseur de messagerie, ou Outlook sur votre PC |
| Chercher une mise à jour à l'ouverture (peut être coupé) | GitHub |
| Afficher le logo des expéditeurs vérifiés (peut être coupé) | Le site de la marque |
| Se désabonner, si vous le demandez | L'adresse indiquée par l'expéditeur |
| Afficher les images d'un message, si vous le demandez | Le site qui les héberge |
| Se connecter à Microsoft sans Outlook classique, si vous choisissez cette méthode | Microsoft |

## À savoir avant de l'utiliser

Le tri n'est pas infaillible : **parcourez la liste avant de ranger**, surtout la première fois. Les messages jetés vont à la corbeille, que votre fournisseur vide souvent tout seul après 30 jours.

Trois choses ne s'annulent pas : un désabonnement, un mail envoyé et une corbeille vidée. Les messages des expéditeurs bloqués, et les derniers envois des listes que vous venez de quitter, partent à la corbeille à chaque analyse, sans nouvelle confirmation.

Le logiciel est fourni tel quel, sans garantie. Avant de le supprimer, coupez « Nettoyer chaque jour » dans les Paramètres.

## Construire le logiciel

Aucun outil à installer : le compilateur est déjà dans Windows. Dans PowerShell, depuis le dossier du projet :

```powershell
powershell -ExecutionPolicy Bypass -File source\construire.ps1 -Tests
```

`Clear Mail.exe` est créé à la racine. `-Tests` lance aussi les vérifications, sur une boîte fictive : aucun compte n'est nécessaire.

## Droits

© 2026 GabiWare. Tous droits réservés.
