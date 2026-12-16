---
source_hash: 7d4d4d0f3e70ba104eeee7d3e77aab6e570bc3d1
---
<a id="console-sessions-and-telnet"></a>

# Sessions de console et Telnet

Dans cet article, nous verrons les sessions de console sur Cosmos Gen3 : exécuter plusieurs shells côte à côte sur l'écran local, passer de l'un à l'autre comme Linux passe d'un tty à l'autre, colorer leur texte au-delà des seize couleurs de console, et servir un shell à des terminaux distants par Telnet.

Une session de console est une console à laquelle `System.Console` peut être liée : un écran, et les touches qui y sont tapées. `Console` suit le thread appelant. Un thread démarré sur une session lit les touches de cette session et écrit sur son écran, si bien que le même code `Console.ReadLine()` et `Console.WriteLine()` s'exécute sans modification sur chaque session, locale ou distante.

| Type | Touches venant de | Écran affiché sur | Créée par |
|---|---|---|---|
| Console principale, `tty1` | Clavier local | L'écran | Le noyau, sur `KernelConsole.Default` |
| Console virtuelle, à partir de `tty2` | Clavier local | L'écran, tant qu'elle est la session active | `SessionManager.CreateVirtualConsole()` |
| Session Telnet | Le client Telnet | Le terminal du client, et l'écran tant qu'elle est la session active | `TelnetServer` du package [Cosmos.Network.Telnet](https://github.com/CosmosOS/Cosmos.Network.Telnet), un par connexion |

Les extraits ci-dessous supposent `using Cosmos.Kernel.System.Sessions;`.

Les sessions ont besoin de l'ordonnanceur (`CosmosEnableScheduler`), puisque chaque session autre que la console principale s'exécute sur son propre thread. Elles ont aussi besoin de la console du noyau, puisque chaque écran est une grille sur le canvas de l'écran. Le serveur Telnet a en plus besoin du réseau (`CosmosEnableNetwork`).

<a id="the-primary-console"></a>

## La console principale

`tty1` est la console que tout noyau possède déjà. La boucle principale du noyau (`Run()`) s'exécute dessus, tout comme chaque thread qui n'a pas été démarré sur une autre session, et elle ne peut pas être fermée. Un noyau qui n'ouvre jamais de session se comporte exactement comme avant : `Console` et `KeyboardManager` lisent directement le clavier.

<a id="virtual-consoles"></a>

## Consoles virtuelles

`SessionManager.CreateVirtualConsole()` ouvre une console locale de la taille de la console principale. Elle démarre masquée, et `SessionManager.Start` démarre un thread dessus :

```csharp
ConsoleSession session = SessionManager.CreateVirtualConsole();

SessionManager.Start(session, () =>
{
    Console.WriteLine("Hello from " + session.Name);

    while (Console.ReadLine() is { } line)
    {
        Console.WriteLine("You typed: " + line);
    }
});
```

La `Console` du thread est la session. Quand le corps se termine, la session se ferme : une console virtuelle disparaît, et une session distante raccroche. Une exception qui s'échappe du corps est journalisée sur le port série et met fin à la session de la même façon.

Les threads que le corps démarre ne sont pas liés à la session : leur `Console` est la console principale. Liez-les avec `SessionManager.Start` s'ils doivent écrire sur la session.

<a id="switching-sessions"></a>

## Changer de session

Les sessions sont numérotées de 1 à 12 (`SessionManager.MaxSessions`), et le numéro est aussi celui de la touche de fonction qui l'affiche :

| Touches | Affiche |
|---|---|
| Alt+F1 … Alt+F12 | La session 1 … 12 |
| Alt+Gauche, Alt+Droite | La session ouverte précédente ou suivante |

La session à l'écran est `SessionManager.Active`. Ce qui est tapé au clavier local va dans cette session, qu'elle soit locale ou distante : vous pouvez donc prendre la main sur une session Telnet depuis la machine elle-même. Depuis le code :

```csharp
foreach (ConsoleSession session in SessionManager.GetSessions())
{
    Console.WriteLine(session.Id + "  " + session.Name + (session.IsActive ? "  (on the display)" : ""));
}

SessionManager.Switch(2);   // show tty2
```

Dès qu'une deuxième session existe, le clavier est aiguillé : chaque touche va directement à la session à l'écran. À partir de là, les membres de lecture de `KeyboardManager` (`KeyAvailable`, `TryReadKey`, `ReadKey`, `Peek`) lisent eux aussi la session du thread appelant, comme `Console`.

Quand QEMU s'exécute dans une fenêtre, le bureau de l'hôte peut intercepter Alt avec une touche de fonction avant que l'invité ne la voie ; Alt+F4 en particulier peut fermer la fenêtre. Alt avec les flèches, ou `SessionManager.Switch` depuis une commande du shell, évitent ce problème.

<a id="console-colours"></a>

## Couleurs de la console

Une session dessine son texte sur le canvas de l'écran, pas en mode texte VGA : ses couleurs ne se limitent donc pas aux seize de `ConsoleColor`. `Console.ForegroundColor`, `Console.BackgroundColor` et `Console.ResetColor()` fonctionnent comme partout ailleurs en .NET, et la classe `ConsoleExtensions` de `Cosmos.Kernel.System` ajoute à `Console` quatre membres qui prennent et renvoient un `System.Drawing.Color` :

```csharp
using System.Drawing;
using Cosmos.Kernel.System;

Console.SetBackgroundColor(Color.FromArgb(18, 18, 18));
Console.SetForegroundColor(Color.FromArgb(212, 212, 212));
Console.Clear();   // fills the screen with the background
Console.WriteLine("Charcoal and soft white");

Console.SetForegroundColor(Color.Orange);
Console.WriteLine("A colour ConsoleColor does not have");

Color text = Console.GetForegroundColor();
Console.ResetColor();   // white on black again
```

Ces quatre membres sont des membres d'extension : il leur faut `using Cosmos.Kernel.System;` lui-même, car l'alias `using Sys = Cosmos.Kernel.System;` qu'un nouveau noyau contient au départ ne les rend pas visibles.

Après un tel appel, `Console.ForegroundColor` et `Console.BackgroundColor` lisent toujours l'une des seize couleurs, la plus proche. Le code qui sauvegarde une couleur puis la remet continue donc de fonctionner, et rétablit cette couleur la plus proche plutôt que la couleur exacte. Affecter à l'une de ces deux propriétés une valeur hors des seize lève `ArgumentException`, comme en .NET.

`GetForegroundColor()` et `GetBackgroundColor()` renvoient la couleur par valeur. Comparez-la avec `ToArgb()`, car une couleur nommée comme `Color.Orange` n'est égale qu'à elle-même : `Console.GetForegroundColor() == Color.Orange` est faux après l'appel ci-dessus. L'alpha d'une couleur de texte compte aussi : `Color.FromArgb(67, 37, 21)` est opaque, alors que `Color.FromArgb(0x432515)` a un alpha de 0 et le texte de cette couleur n'est pas dessiné.

Les couleurs appartiennent à la session, comme le reste de `Console` : un thread change les couleurs de sa propre session et laisse celles des autres telles quelles.

<a id="serving-a-shell-over-telnet"></a>

## Servir un shell par Telnet

Le serveur Telnet est un package à part entière, [Cosmos.Network.Telnet](https://github.com/CosmosOS/Cosmos.Network.Telnet). Ajoutez-le à votre noyau :

```xml
<ItemGroup>
    <PackageReference Include="Cosmos.Network.Telnet" Version="1.0.0" />
</ItemGroup>
```

`TelnetServer` écoute sur un port TCP et donne à chaque client sa propre session, avec un thread qui exécute le shell que vous lui passez :

```csharp
using Cosmos.Network.Telnet;

TelnetServer server = new(session =>
{
    Console.WriteLine("Welcome, " + session.Name);

    while (Console.ReadLine() is { } line && line != "exit")
    {
        Console.WriteLine("You typed: " + line);
    }
});

server.Start();   // port 23 by default: new TelnetServer(shell, 2323) picks another
```

`Start()` retourne immédiatement ; le serveur accepte les connexions sur son propre thread jusqu'à `Stop()`, qui laisse connectées les sessions déjà ouvertes. Affectez `Log` pour recevoir une ligne à chaque connexion, déconnexion et échec, par exemple `Log = message => Cosmos.Kernel.System.Diagnostics.Log.WriteString(message + "\n")`. Le réseau doit être configuré, par DHCP ou à la main ([Réseau](network.md#configure-ipv4)), pour qu'un client puisse atteindre le serveur.

Le serveur négocie de la manière qu'attend un terminal :

- Il renvoie en écho ce qui est tapé et supprime le go-ahead, ce qui place le client en mode caractère par caractère, si bien que l'éditeur de ligne fonctionne à distance : flèches, Début et Fin, Retour arrière et Suppr.
- Il demande la taille de la fenêtre (NAWS), si bien que `Console.WindowWidth` et `WindowHeight` de la session sont ceux du client, et suivent ses changements quand la fenêtre est redimensionnée.
- La sortie est envoyée sous forme de séquences VT100 : les couleurs, les déplacements du curseur et `Console.Clear()` s'affichent sur le client comme sur l'écran. Une couleur hors des seize couleurs de console fait exception : le client affiche la plus proche des seize.

Avec le réseau utilisateur de QEMU, redirigez un port de l'hôte vers le port 23 de l'invité, puis connectez-vous depuis l'hôte :

```
$ cosmos run --nic e1000e --hostfwd tcp::2323-:23
$ telnet localhost 2323
```

Avec QEMU lancé directement, la redirection est une option de la carte réseau en mode utilisateur : `-nic user,model=e1000e,hostfwd=tcp::2323-:23`.

> [!WARNING]
> Telnet envoie tout en clair, et le serveur ne demande aucun mot de passe : quiconque atteint le port obtient un shell. Servez-le sur un réseau de confiance, comme le réseau utilisateur privé de QEMU.

<a id="current-limitations"></a>

## Limitations actuelles

- Il n'y a pas d'authentification : un client Telnet obtient un shell dès qu'il se connecte.
- Il n'y a pas encore de SSH. Telnet est un premier transport au-dessus des mêmes sessions ; SSH demande un échange de clés, un algorithme de chiffrement et une source d'aléa dont le noyau ne dispose pas.
- La pile TCP ne retransmet pas. Sur le réseau utilisateur de QEMU rien ne se perd, mais sur un vrai réseau un segment perdu bloque la session.
- L'écran d'une session vit sur le canvas de l'écran, si bien qu'un noyau sans écran n'a aucune session, distantes comprises.
- Ctrl+C parvient à la session comme une simple touche ; rien n'interrompt une commande en cours.

<a id="remote-sessions-in-a-library"></a>

## Sessions distantes dans une bibliothèque

Un serveur pour un autre type de terminal distant est une classe dérivée de `ConsoleSession`, comme l'est celle du serveur Telnet :

- Le constructeur `ConsoleSession(int cols, int rows)` donne à la session son écran, masqué jusqu'à ce qu'il soit affiché. Redéfinissez `Name`, le nom sous lequel elle est listée, et `IsRemote`, qui doit valoir true.
- `EnqueueInput(KeyEvent)` met en file une touche envoyée par le terminal et réveille le lecteur de la session ; elle peut être appelée depuis n'importe quel thread. `Resize(cols, rows)` suit la fenêtre du terminal.
- Les hooks `On` signalent chaque changement à envoyer au terminal : `OnWritten` pour chaque caractère, `OnCleared`, `OnCursorMoved`, `OnCursorVisibilityChanged`, `OnColorsChanged`, avec `CursorLeft`, `CursorTop`, `ExplicitForeground` et `ExplicitBackground` pour en lire l'état. Ces deux couleurs font toujours partie des seize couleurs de console, les plus proches quand un programme a choisi une couleur hors de celles-ci, et peuvent donc indexer une table de seize codes de terminal ; `ExplicitForegroundColor` et `ExplicitBackgroundColor` contiennent les couleurs exactes, pour un terminal capable de les afficher. Les hooks s'exécutent au sein du changement, interruptions masquées : enregistrez ce qui a changé et retournez, sans bloquer ni faire d'E/S. `OnFlush` et `OnClosed` s'exécutent sans masquage.
- `SessionManager.TryRegister(session)` inscrit la session dans la liste, puis `SessionManager.Start(session, body)` exécute un thread dessus.

Les sockets du noyau ne peuvent pas être utilisés sans risque par deux threads à la fois, si bien que le serveur Telnet lit et écrit toutes ses connexions sur un seul thread qui lui est propre : ses hooks ajoutent leurs données à un tampon que ce thread envoie.

<a id="how-it-works"></a>

## Fonctionnement

Chaque session conserve son écran sous la forme d'une grille `KernelConsole` sur le canvas de l'écran. Seule la grille de la session active peint le canvas ; les autres tiennent leurs cellules à jour et repeignent tout l'écran quand elles sont affichées. Une session Telnet envoie aussi chaque changement à son client au moment où il se produit : chaque caractère, et la séquence d'échappement de chaque déplacement du curseur et de chaque changement de couleur, tirés de la grille. Les deux s'accordent donc sur l'endroit où chaque ligne est coupée : la grille passe à la ligne dès qu'une ligne est pleine, et la session termine explicitement la ligne sur le client.

Le lecteur d'une session se bloque sur un `InterruptEvent` qui est signalé quand une touche est mise en file pour elle. Les touches viennent soit du décodeur du clavier, qui les met en file sur la session active, éventuellement en contexte d'interruption, soit du serveur d'une session distante : le thread du serveur Telnet examine ses connexions toutes les 10 ms tant qu'elles sont inactives, et met en file les touches qu'un client a envoyées. Une touche de changement de session réveille un thread qui resterait sinon bloqué. Le lecteur de la console principale s'exécute sur le thread inactif de l'ordonnanceur : il attend donc l'interruption suivante au lieu de se bloquer, comme le clavier l'a toujours fait.

<a id="summary"></a>

## Résumé

| Tâche | Appel |
|---|---|
| Ouvrir une console virtuelle | `SessionManager.CreateVirtualConsole()` |
| Exécuter un thread sur une session | `SessionManager.Start(session, body)` |
| Lire et écrire sur la session depuis son thread | `Console.ReadLine()`, `Console.WriteLine()` |
| Lister les sessions ouvertes | `SessionManager.GetSessions()` |
| Trouver la session à l'écran | `SessionManager.Active` |
| Afficher une session à l'écran | `SessionManager.Switch(id)` |
| Choisir une couleur de console hors des seize | `Console.SetForegroundColor(color)`, `Console.SetBackgroundColor(color)` |
| Lire les couleurs exactes de la console | `Console.GetForegroundColor()`, `Console.GetBackgroundColor()` |
| Servir un shell par Telnet | `new TelnetServer(shell)`, `server.Start()`, `server.Stop()` |
| Écrire une classe de session pour un terminal distant | `ConsoleSession(cols, rows)`, `Name`, `IsRemote` |
| Mettre en file une touche envoyée par le terminal | `EnqueueInput(key)` |
| Suivre la taille de la fenêtre du terminal | `Resize(cols, rows)` |
| Repérer les changements à envoyer au terminal | `OnWritten`, `OnCleared`, `OnCursorMoved`, `OnCursorVisibilityChanged`, `OnColorsChanged` |
| Lire la position du curseur et les couleurs | `CursorLeft`, `CursorTop`, `ExplicitForeground`, `ExplicitBackground`, `ExplicitForegroundColor`, `ExplicitBackgroundColor` |
| Inscrire une session distante dans la liste et démarrer son thread | `SessionManager.TryRegister(session)`, `SessionManager.Start(session, body)` |
