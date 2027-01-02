---
source_hash: f8e6392928ff2a4225f52e725d2c25a701f850fb
---
<a id="network"></a>

# Réseau

Dans cet article, nous verrons le réseau sur Cosmos Gen3 : comment mettre en route la pile réseau, puis envoyer et recevoir des paquets. Les protocoles disponibles sont **ARP**, **IPv4**, **IPv6**, **UDP**, **TCP**, **DHCP** et **DNS**, et trois paquets s'appuient sur TCP : un serveur **Telnet**, un serveur **FTP**, et un client et un serveur **HTTP**, `https://` compris.

Les principales différences si vous venez de Gen2 :

| | Gen2 | Gen3 |
|---|---|---|
| TCP | `System.Net.Sockets` standard (via des plugs) | `System.Net.Sockets` standard (via des plugs) |
| UDP | Classe `UdpClient` propre à Cosmos | `System.Net.Sockets.UdpClient` standard (via des plugs) |
| DHCP | Classe cliente Cosmos | Classe cliente Cosmos (`Cosmos.Kernel.System.Network`) |
| DNS | Classe cliente Cosmos | `System.Net.Dns` standard (via des plugs), ou le `DnsClient` de Cosmos |
| Pilotes de carte réseau | RTL8168, E1000, PCNET | Intel E1000E via le kit de pilotes (toute machine dotée d'un nœud hôte PCI ; la carte réseau q35 par défaut de QEMU sur x64), qui lie aussi la carte e1000 8254x de QEMU et VirtualBox (82540EM) et de VMware (82545EM), Realtek RTL8168 et RTL8169 via le kit de pilotes (dont les puces gigabit vendues sous les noms RTL8111, RTL8110 et RTL8411), virtio-net via le kit de pilotes (PCI sur les deux architectures, MMIO sur ARM64) |

Aucun de ces protocoles n'implémente toutes les fonctionnalités de sa RFC. Si vous trouvez des bugs ou quelque chose d'anormal, merci de [soumettre une issue](https://github.com/CosmosOS/Cosmos/issues/new/choose) sur notre dépôt.

<a id="enable-networking-in-your-kernel"></a>

## Activer le réseau dans votre noyau

La prise en charge du réseau dépend d'un commutateur de fonctionnalité. Assurez-vous que le `.csproj` de votre noyau ne la désactive pas (sa valeur par défaut est `true`) :

```xml
<PropertyGroup>
  <CosmosEnableNetwork>true</CosmosEnableNetwork>
</PropertyGroup>
```

Au démarrage, une carte réseau parvient à `NetworkManager` par le kit de pilotes, quelle qu'elle soit ; les trois pilotes sont livrés dans `Cosmos.Kernel.Drivers`, que tout noyau embarque. Une **Intel E1000E** est liée par `E1000EDriver` : le pilote hôte PCI publie la fonction, le pilote l'initialise et publie une interface nommée `e1000e`, puis le consommateur du gestionnaire l'enregistre ([Écrire un pilote](drivers.md#pci-devices)). Une **Realtek RTL8168 ou RTL8169**, le contrôleur gigabit de nombreuses cartes mères et de nombreux portables, est liée de la même façon par `Rtl8168Driver`, sous la forme d'une interface nommée `rtl8168` ; QEMU ne l'émule pas, vous ne la rencontrerez donc que sur une vraie machine. Un périphérique **virtio-net** est lié par `VirtioNetDriver` sur l'un ou l'autre transport : le pilote de transport virtio PCI publie un nœud virtio sous la fonction, le pilote de transport virtio MMIO en publie un sous l'emplacement de la machine virt, et le même pilote feuille lie les deux et publie une interface nommée `virtio-net` ([Périphériques virtio](drivers.md#virtio-devices)). La première interface publiée par un pilote du kit est l'interface principale, dans l'ordre où l'étape des pilotes les lie. Sur x64, `cosmos run` n'a besoin d'aucune option supplémentaire : la carte réseau q35 par défaut de QEMU est une e1000e. Sur ARM64, attachez explicitement une carte réseau virtio :

```console
$ cosmos run                          # x64: default e1000e NIC, user-mode networking
$ cosmos run --nic virtio-net-pci     # x64 or arm64: virtio NIC over PCI
$ cosmos run --nic virtio-net-device  # arm64: virtio NIC over MMIO
```

Une fonction virtio PCI délivre ses interruptions sous forme de messages MSI-X, que l'ITS du GICv3 route sur ARM64 (`-M virt,gic-version=3`) ; `cosmos run` lance ARM64 avec le GICv2 par défaut de QEMU, qui n'a pas d'ITS : la carte réseau PCI y est donc publiée sans entrée d'interruption et `VirtioNetDriver` la fait fonctionner en scrutation, en vidant sa file de réception toutes les 50 ms. `--nic virtio-net-pci` fonctionne donc aussi avec le lancement ARM64 par défaut, tandis que la carte réseau MMIO fonctionne sur sa ligne GIC et constitue là le choix piloté par interruptions.

Avec le *réseau en mode utilisateur* de QEMU (le mode par défaut), votre noyau vit dans un réseau privé `10.0.2.0/24` : l'hôte est joignable à l'adresse **10.0.2.2**, le serveur DHCP intégré de QEMU attribue les adresses, et le trafic UDP/TCP sortant est traduit par NAT vers le réseau réel.

Voici les directives `using` sur lesquelles s'appuient les extraits ci-dessous :

```csharp
using System.Net;
using System.Net.Sockets;
using System.Text;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Timers;
```

<a id="the-network-device"></a>

## Le périphérique réseau

`NetworkManager` possède les cartes réseau détectées. Vérifiez qu'un périphérique est présent et prêt avant de configurer quoi que ce soit :

```csharp
if (NetworkManager.DeviceCount > 0)
{
    Console.WriteLine("Device:  " + NetworkManager.Name);
    Console.WriteLine("MAC:     " + NetworkManager.MacAddress?.ToString());
    Console.WriteLine("Link up: " + NetworkManager.LinkUp);
    Console.WriteLine("Ready:   " + NetworkManager.Ready);
}
```

Ces propriétés décrivent l'adaptateur principal, celui qu'utilise l'anneau supporté quand aucun autre n'est désigné. Avec plusieurs cartes réseau, énumérez-les et choisissez-en une autre comme principale :

```csharp
for (int i = 0; i < NetworkManager.DeviceCount; i++)
{
    NetworkAdapter adapter = NetworkManager.GetAdapter(i);
    Console.WriteLine($"[{i}] {adapter.Name}  {adapter.MacAddress}  link={adapter.LinkUp}");
}

NetworkAdapter second = NetworkManager.GetAdapter(1);
if (second.IsValid)
{
    NetworkManager.Primary = second;
}
```

Un `NetworkAdapter` est un handle, pas le périphérique : il porte l'index d'enregistrement, si bien qu'un handle construit par défaut ne désigne rien et que `IsValid` vaut false. `GetAdapter` renvoie un tel handle pour un index qu'aucun périphérique n'occupe, c'est pourquoi l'affectation ci-dessus est protégée : le setter de `Primary` lève `ArgumentException` sur un handle qui ne désigne rien, et QEMU ne donne par défaut qu'une seule carte réseau au noyau, si bien que `GetAdapter(1)` n'y désigne rien.

<!-- screenshot: la console affiche "Device: e1000e", l'adresse MAC, "Link up: True", "Ready: True" -->
![Périphérique réseau](images/network-device.png)

<a id="configure-ipv4"></a>

## Configurer IPv4

Comme sur tout système d'exploitation, le noyau a besoin d'une configuration IPv4 (adresse, masque de sous-réseau, passerelle) avant de pouvoir communiquer avec le réseau. Elle peut être obtenue dynamiquement par DHCP ou définie manuellement.

Il n'y a pas d'étape distincte d'initialisation de la pile. C'est la configuration d'une adresse qui met la pile en route : elle associe l'adresse et l'adresse MAC au périphérique. `NetworkStack.RemoveAllConfigIP()` l'annule.

<a id="dynamically-through-dhcp"></a>

### Dynamiquement par DHCP

`DhcpClient.SendDiscoverPacket()` effectue tout l'échange DISCOVER → OFFER → REQUEST → ACK et applique la configuration obtenue. Elle renvoie le nombre de millisecondes écoulées, ou `-1` si le délai expire :

```csharp
DhcpClient dhcpClient = new();

if (dhcpClient.SendDiscoverPacket() != -1)
{
    IPConfig? config = NetworkManager.Primary.IPConfig;
    if (config is not null)
    {
        Console.WriteLine("IP address: " + config.Address.ToString());
        Console.WriteLine("Subnet:     " + config.SubnetMask.ToString());
        Console.WriteLine("Gateway:    " + config.DefaultGateway.ToString());
    }
}
else
{
    Console.WriteLine("DHCP timed out");
}
```

<!-- screenshot: la console affiche l'adresse 10.0.2.15 attribuée par DHCP, le masque de sous-réseau et la passerelle 10.0.2.2 -->
![DHCP](images/network-dhcp.png)

<a id="manually"></a>

### Manuellement

```csharp
if (!IPConfig.Enable(
        new Address4(192, 168, 1, 69),     // local address
        new Address4(255, 255, 255, 0),    // subnet mask
        new Address4(192, 168, 1, 254)))   // gateway
{
    Console.WriteLine("No adapter to configure");
}
```

Cela configure l'adaptateur principal. Pour en configurer un en particulier, passez son handle. `Enable` renvoie `false` quand le handle ne désigne aucun périphérique, ce que vous obtenez avec un index situé au-delà du dernier adaptateur :

```csharp
NetworkAdapter second = NetworkManager.GetAdapter(1);

if (second.IsValid
    && IPConfig.Enable(second,
        new Address4(192, 168, 2, 69),
        new Address4(255, 255, 255, 0),
        new Address4(192, 168, 2, 254)))
{
    Console.WriteLine("Configured the second adapter");
}
```

DHCP configure un adaptateur à la fois. `new DhcpClient()` effectue l'échange sur l'adaptateur principal et `new DhcpClient(adapter)` sur celui que désigne le handle ; dans les deux cas, les autres adaptateurs conservent leur configuration. Vous pouvez créer d'avance un client par adaptateur, puis lancer leurs échanges l'un après l'autre : `SendDiscoverPacket()` lève une `SocketException` si un autre échange est encore en cours dans un autre thread. `SendReleasePacket()` rend l'adresse de cet adaptateur au serveur et le laisse non configuré :

```csharp
NetworkAdapter second = NetworkManager.GetAdapter(1);

if (second.IsValid && new DhcpClient(second).SendDiscoverPacket() != -1)
{
    Console.WriteLine("Second adapter: " + second.IPConfig?.Address.ToString());
}
```

<a id="read-the-configuration-back"></a>

### Relire la configuration

Chaque adaptateur porte la configuration qui y est en vigueur, ou `null` tant qu'il n'est pas configuré :

```csharp
Console.WriteLine(NetworkManager.Primary.IPConfig?.Address.ToString());
Console.WriteLine(NetworkManager.GetAdapter(1).IPConfig?.SubnetMask.ToString());
```

## IPv6

La configuration IPv4 active aussi une adresse IPv6 lien-local sur le périphérique : `fe80::/64` avec l'identifiant d'interface dérivé de son adresse MAC (RFC 4291, annexe A). Sur la carte réseau par défaut de QEMU, c'est `fe80::5054:ff:fe12:3456`. Neighbor Discovery résout les adresses du lien comme ARP le fait pour IPv4, et l'écho ICMPv6 fonctionne dans les deux sens.

```csharp
Address6? linkLocal = NetworkManager.Primary.LinkLocalAddress;   // null until the device is configured

Icmpv6Client ping = new();
ping.Connect(new Address6(0xFEC0_0000, 0, 0, 2));               // QEMU user networking answers on fec0::2
ping.SendEcho();

Cosmos.Kernel.System.Network.EndPoint from = new(Address6.Zero, 0);
int elapsedMs = ping.Receive(ref from, 5000);                  // -1 on timeout
ping.Close();
```

| | IPv4 | IPv6 |
|---|---|---|
| Adresse | `IPConfig.Enable` ou DHCP | Lien-local, dérivée de l'adresse MAC |
| Résolution | ARP | Neighbor Discovery (sollicitation et annonce) |
| Ping | `IcmpClient` | `Icmpv6Client` |
| UDP et TCP | `UdpPacket`, `TcpPacket` | Les deux mêmes classes, avec une somme de contrôle calculée sur le pseudo-en-tête IPv6 |
| DNS | `DnsClient`, enregistrements A | Le même client, enregistrements AAAA |

Ce qu'IPv6 ne couvre pas encore : les adresses au-delà du lien-local (les Router Advertisements sont ignorés, il n'y a ni SLAAC ni DHCPv6, si bien que seules les destinations du lien sont joignables), et `AddressFamily.InterNetworkV6` sur les classes de socket .NET.

## UDP

UDP passe par la classe .NET standard `System.Net.Sockets.UdpClient` ; aucune classe propre à Cosmos n'est nécessaire. `Cosmos.Kernel.System.Network` a son propre `UdpClient` (le client au niveau des paquets), donc lorsque les deux espaces de noms sont importés, comme plus haut, nommez celui de .NET en entier. Les envois partent immédiatement ; pour les réceptions, scrutez `Available` (une réception sans rien en attente bloquerait) :

```csharp
var udpClient = new System.Net.Sockets.UdpClient(4242);

/* Send data: 10.0.2.2 is the host under QEMU user networking */
byte[] message = Encoding.ASCII.GetBytes("Hello from CosmosOS!");
udpClient.Send(message, message.Length, new IPEndPoint(IPAddress.Parse("10.0.2.2"), 4242));

/* Receive data */
IPEndPoint remote = new(IPAddress.Any, 0);
while (udpClient.Available == 0)
{
    TimerManager.Wait(100);
}

byte[] data = udpClient.Receive(ref remote);
Console.WriteLine("Received '" + Encoding.ASCII.GetString(data) + "' from " + remote.Address);

udpClient.Close();
```

<!-- screenshot: la console affiche l'écho UDP renvoyé par l'hôte -->
![UDP](images/network-udp.png)

Le constructeur, `Connect` et `Send` acceptent aussi un nom d'hôte, comme dans `udpClient.Send(message, message.Length, "example.com", 4242)`. Les datagrammes partent vers la première adresse du nom.

Un port n'appartient qu'à un client à la fois. Créer un second client sur un port déjà pris lève une `SocketException` (`SocketError.AddressAlreadyInUse`), comme le fait .NET sur un PC. Le port reste pris jusqu'à l'appel de `Close` : fermez donc chaque client dont vous n'avez plus besoin.

Passez le port 0, comme dans `new UdpClient(0)`, pour obtenir n'importe quel port libre : `((IPEndPoint)udpClient.Client.LocalEndPoint!).Port` indique lequel. Un client créé sans port, avec `new UdpClient()`, en prend un libre à son premier envoi ou à son premier `Connect`.

Deux clients peuvent partager un port si chacun est lié à sa propre adresse, avec `new UdpClient(new IPEndPoint(address, port))`. Chacun reçoit alors ce qui est envoyé à son adresse.

<a id="tcp-client"></a>

## Client TCP

TCP passe lui aussi par les classes .NET standard : `TcpClient`, `TcpListener` et `NetworkStream`.

```csharp
var tcpClient = new TcpClient();
tcpClient.Connect(IPAddress.Parse("10.0.2.2"), 4343);

NetworkStream stream = tcpClient.GetStream();

/* Send data */
byte[] message = Encoding.ASCII.GetBytes("Hello from CosmosOS!");
stream.Write(message, 0, message.Length);

/* Receive data */
while (!stream.DataAvailable)
{
    TimerManager.Wait(100);
}

byte[] buffer = new byte[tcpClient.ReceiveBufferSize];
int bytesRead = stream.Read(buffer, 0, buffer.Length);
Console.WriteLine("Received '" + Encoding.ASCII.GetString(buffer, 0, bytesRead) + "'");

tcpClient.Close();
```

`Read` attend les données comme dans .NET : il rend la main dès que des octets sont arrivés, et ne renvoie 0 qu'une fois que le pair a fermé la connexion, si bien que la boucle sur `DataAvailable` est facultative. Définissez `ReadTimeout` (le `ReceiveTimeout` du socket) pour borner l'attente, au-delà de laquelle `Read` lève une `IOException`.

Les octets envoyés par le serveur attendent dans le tampon de réception de la connexion que `Read` les prenne. Ce tampon contient 32 Kio, la taille que renvoie `ReceiveBufferSize`, et la connexion indique au serveur la place qui y reste : une connexion ne garde donc jamais plus de 32 Kio d'octets non lus, quelle que soit la vitesse du serveur. Une fois le tampon plein, le serveur attend, puis reprend l'envoi dès que `Read` a libéré la place d'un segment complet, environ 1,4 Kio. Rien n'est perdu pendant cette attente.

`Write` rend la main dès que les octets sont dans le tampon d'envoi de la connexion, et non quand le serveur les a reçus. Ce tampon contient 32 Kio : la connexion y puise aussi vite que le serveur dit pouvoir accepter les octets, et renvoie tout ce que le réseau perd. Quand le tampon est plein, `Write` attend que le serveur fasse de la place. Un serveur qui cesse de lire le garde plein aussi longtemps qu'il le veut sans que la connexion échoue : définissez donc `WriteTimeout` (le `SendTimeout` du socket) pour borner l'appel entier, au-delà duquel `Write` lève une `IOException`. Les octets déjà mis en file partent quand même. `Close` garde lui aussi ce que le tampon contient encore : les octets partent avant la fin de la connexion, et `Close` attend jusqu'à 5 secondes que le serveur en accuse réception, puis laisse le reste à la pile.

`Connect` lève une `SocketException` quand le serveur refuse la connexion (`SocketError.ConnectionRefused`) ou ne répond pas dans les 5 secondes (`SocketError.TimedOut`). Un serveur qui envoie sa réponse et ferme aussitôt, comme le fait un serveur HTTP qui répond à `Connection: close`, se lit de la même façon : `Read` renvoie ce qu'il a envoyé, puis 0. Fermez ensuite le client, car la connexion ne prend fin que lorsque votre côté ferme aussi.

`Connect` et le constructeur acceptent aussi un nom d'hôte, comme dans `new TcpClient("example.com", 80)`. Le nom est résolu comme avec `Dns.GetHostAddresses` ([DNS](#dns) ci-dessous) : le noyau a donc besoin d'un serveur de noms. Un nom peut avoir plusieurs adresses : elles sont essayées l'une après l'autre jusqu'à ce qu'une connexion aboutisse et, si aucune n'aboutit, vous recevez l'exception de la dernière. Un nom qui n'existe pas lève lui aussi une `SocketException` (`SocketError.HostNotFound`).

Par défaut, une connexion part d'un port libre. Quand un serveur ou un pare-feu n'accepte qu'un port précis, passez-le au constructeur, comme dans `new TcpClient(new IPEndPoint(IPAddress.Any, 5000))`, puis appelez `Connect`. Le constructeur lève une `SocketException` (`SocketError.AddressAlreadyInUse`) quand un listener occupe le port.

Plusieurs clients peuvent se connecter depuis le même port, à condition que chacun s'adresse à un autre serveur, ou à un autre port du même serveur. Tant que l'un d'eux est connecté, un deuxième `Connect` vers la même destination lève une `SocketException` (`SocketError.AddressNotAvailable`). Après un `Connect` qui a échoué, le client part d'un port libre à l'essai suivant, comme en .NET. Pour réessayer depuis votre port, créez un nouveau client.

Une fois connectée, la connexion échoue quand le serveur la réinitialise, ou cesse d'accuser réception des octets que vous avez écrits pendant une centaine de secondes sur un réseau local (davantage sur un lien lent). Dès lors `Write` lève une `IOException`, et `Read` renvoie ce qui était déjà arrivé, puis en lève une aussi. Une connexion qui n'a rien à envoyer ne remarque pas qu'un serveur a disparu : définissez `ReadTimeout` pour borner un `Read` qui l'attend. Une boucle sur `DataAvailable` comme celle ci-dessus ne se termine jamais sur une connexion qui a échoué, puisque plus rien n'arrive : appelez `Read` pour apprendre l'échec.

<!-- screenshot: la console affiche l'écho TCP renvoyé par l'hôte -->
![Client TCP](images/network-tcp-client.png)

<a id="tcp-server"></a>

## Serveur TCP

`TcpListener` accepte les connexions entrantes. Scrutez `Pending()` pour éviter de bloquer dans `AcceptTcpClient()` :

```csharp
var listener = new TcpListener(IPAddress.Any, 4444);
listener.Start();
Console.WriteLine("Listening on port 4444...");

while (!listener.Pending())
{
    TimerManager.Wait(100);
}

TcpClient client = listener.AcceptTcpClient();
Console.WriteLine("Client connected!");

NetworkStream stream = client.GetStream();
while (!stream.DataAvailable)
{
    TimerManager.Wait(100);
}

byte[] buffer = new byte[client.ReceiveBufferSize];
int bytesRead = stream.Read(buffer, 0, buffer.Length);
Console.WriteLine("Received '" + Encoding.ASCII.GetString(buffer, 0, bytesRead) + "'");

/* Echo it back */
stream.Write(buffer, 0, bytesRead);

client.Close();
listener.Stop();
```

Certains clients envoient leur requête, puis ferment leur côté émission en attendant la réponse. `Read` renvoie 0 une fois la requête lue, et `Write` envoie toujours la réponse : la connexion prend fin quand vous appelez `Close`. Le flux d'un client accepté attend et échoue comme celui d'un client ([Client TCP](#tcp-client)), les rôles des deux bouts étant inversés.

Un port en écoute répond à plusieurs clients à la fois. Le handshake de chaque client ouvre une connexion à part, qui attend que `AcceptTcpClient` la rende, dans l'ordre d'arrivée des clients, et garde d'ici là ce que son client a envoyé. `Start(backlog)` fixe combien de connexions le port garde, handshakes en cours compris, 64 au plus (`Start()` demande le maximum). Un client qui arrive quand le port en garde autant ne reçoit pas de réponse, et sa pile réessaie une seconde ou plus tard. Celui qui se connecte à un port que personne n'écoute est refusé aussitôt. `Stop` réinitialise les connexions que personne n'a acceptées, et un `AcceptTcpClient` bloqué dans un autre thread lève une `SocketException`.

Deux listeners ne peuvent pas occuper le même port, sauf si chacun est lié à sa propre adresse. Tant que l'un écoute, appeler `Start` sur l'autre lève une `SocketException` (`SocketError.AddressAlreadyInUse`). Une fois le premier arrêté, un nouveau listener peut démarrer aussitôt sur ce port, même si des clients du premier sont encore connectés. Le listener arrêté peut aussi redémarrer : appelez `Start` sur le même objet, et il écoute sur le même port.

Avec le port 0, `Start` choisit un port libre. Une fois le listener démarré, `((IPEndPoint)listener.LocalEndpoint).Port` indique lequel. Après un `Stop`, le `Start` suivant choisit de nouveau un port libre, qui peut être différent.

Pour atteindre depuis votre hôte un listener situé dans le réseau en mode utilisateur de QEMU, redirigez un port de l'hôte vers l'invité avec `cosmos run --hostfwd tcp::4444-:4444` (option répétable ; QEMU seul l'écrit `-nic user,model=e1000e,hostfwd=tcp::4444-:4444`), puis connectez-vous à `localhost:4444` sur l'hôte. C'est QEMU qui accepte cette connexion : tant que rien n'écoute sur le port de l'invité, le client se connecte, puis voit la connexion se fermer aussitôt.

Pour un shell interactif sur le réseau, le `TelnetServer` du paquet [Cosmos.Network.Telnet](https://github.com/CosmosOS/Cosmos.Network.Telnet) donne à chaque client sa propre session de console ([Sessions de console et Telnet](sessions.md)).

<!-- screenshot: la console affiche "Listening on port 4444...", "Client connected!" et le message reçu -->
![Serveur TCP](images/network-tcp-server.png)

<a id="ftp-server"></a>

## Serveur FTP

Le paquet [Cosmos.Network.Ftp](https://github.com/CosmosOS/Cosmos.Network.Ftp) sert un répertoire du VFS par FTP. La version 2 est celle de Gen3 ; la 1.x est destinée à Gen2. Ajoutez `<PackageReference Include="Cosmos.Network.Ftp" Version="2.0.0" />` à votre noyau et démarrez le serveur une fois le réseau configuré et un système de fichiers monté :

```csharp
using System.Threading;
using Cosmos.Network.Ftp;

FtpServer server = new("/mnt");
new Thread(server.Listen).Start(); // Listen() serves every client until server.Close()
```

Les clients voient `/mnt` comme `/` et ne peuvent pas en sortir. Laisser `Authenticate` non défini admet n'importe quel nom d'utilisateur avec n'importe quel mot de passe ; définissez-le pour vérifier les identifiants. Les transferts sont passifs, sur les ports 50000 à 50009 par défaut (`PassivePortMin` et `PassivePortMax`) ; avec le réseau en mode utilisateur de QEMU, redirigez donc ces ports en plus du port de contrôle : `cosmos run --hostfwd tcp::2121-:21 --hostfwd tcp::50000-:50000 ...`, puis `curl ftp://localhost:2121/`. Une réponse `PASV` désigne l'adresse propre de l'invité, 10.0.2.15, que l'hôte ne peut pas joindre : curl l'ignore, mais FileZilla s'y connecte, alors définissez `PassiveAddress = IPAddress.Loopback` pour que `PASV` désigne 127.0.0.1 à la place.

<a id="http-and-https"></a>

## HTTP et HTTPS

HTTP est le protocole du web et de la plupart des API accessibles sur Internet, et la quasi-totalité de ce trafic circule désormais chiffré, en `https://`. Le paquet [Cosmos.Network.Http](https://github.com/CosmosOS/Cosmos.Network.Http) donne à votre noyau un client et un serveur HTTP/1.1 pour l'un comme pour l'autre. C'est le [System.Net.Http de .NET nanoFramework](https://github.com/nanoframework/System.Net.Http) porté sur Gen3 : son `HttpClient` attend donc la réponse à l'intérieur d'appels comme `Get` et `GetString`, les équivalents nanoFramework des `GetAsync` et `GetStringAsync` du .NET de bureau.

Ajoutez le paquet avec une deuxième ligne qui retire `System.Net.Http` des directives `using` implicites, car le SDK Cosmos active `ImplicitUsings`, et le `HttpClient` de .NET qu'apporte cet espace de noms ferait de chaque utilisation du `HttpClient` du paquet une référence ambiguë (CS0104) :

```xml
<ItemGroup>
  <PackageReference Include="Cosmos.Network.Http" Version="3.0.0" />
  <Using Remove="System.Net.Http" />
</ItemGroup>
```

Le paquet déclare aussi ses propres `HttpListener`, `HttpStatusCode` et d'autres types qui existent dans `System.Net` ; pour la même raison, un fichier qui utilise le paquet n'importe pas `System.Net`, même si la liste des directives `using` en haut de cette page l'importe.

<a id="fetch-a-page"></a>

### Récupérer une page

Un nom d'hôte a besoin d'un serveur de noms, que DHCP enregistre quand l'acquittement du serveur en désigne un ; avec une configuration manuelle, ajoutez-en un comme le montre la section [DNS](#dns) plus bas. Une fois le réseau configuré, le client récupère une page en un seul appel :

```csharp
using Cosmos.Network.Http;

using HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

using HttpResponseMessage response = client.Get("https://example.com/");
Console.WriteLine("GET https://example.com/: " + (int)response.StatusCode + " " + response.ReasonPhrase);
Console.WriteLine("Content-Type: " + response.Content.Headers.ContentType);

string html = response.Content.ReadAsString();
int start = html.IndexOf("<title>") + "<title>".Length;
Console.WriteLine("Title: " + html.Substring(start, html.IndexOf("</title>") - start));
```

<!-- screenshot: la console affiche "GET https://example.com/: 200 OK", "Content-Type: text/html; charset=utf-8" et "Title: Example Domain" -->
![Client HTTPS](images/network-http.png)

`Get` renvoie la réponse quel que soit son code d'état, comme le font `Post`, `Put`, `Patch`, `Delete` et `Send`, et cela vaut aussi pour une redirection : le client n'en suit aucune, si bien qu'une réponse 3xx est renvoyée telle quelle, avec son `Location` dans ses en-têtes. `GetString` et `GetByteArray` ne renvoient que le corps, ce qui ne leur laisse aucun moyen de signaler le code d'état : ils lèvent donc une `HttpRequestException` pour un code d'erreur comme 404. Libérez chaque réponse, comme le fait la déclaration `using`, pour que sa connexion soit fermée ou retourne dans le pool pour la requête suivante.

Tout autre échec est lui aussi une `HttpRequestException`, quel que soit l'appel qui a fait la requête : une connexion refusée, un nom qui ne se résout pas, un certificat refusé ou une réponse tronquée. Son exception la plus interne en donne la raison.

**Définissez `Timeout`.** Sa valeur par défaut est infinie, comme sur nanoFramework, si bien qu'un serveur qui cesse de répondre retient le thread appelant pendant les cinq minutes que chaque lecture du socket peut attendre. `Timeout` raccourcit cette attente pour chaque lecture, celles des en-têtes de la réponse comme celles de son corps : un serveur qui se tait fait donc échouer l'appel avec une `HttpRequestException` une fois ce délai écoulé sans données. Un serveur qui continue d'envoyer, aussi lentement soit-il, n'est pas coupé.

Pour une adresse `https://`, TLS s'exécute à l'intérieur du paquet, dans le code managé de BouncyCastle, car le `SslStream` de la BCL appelle OpenSSL, dont un noyau ne dispose pas. Le client ne poursuit qu'avec un serveur dont la chaîne de certificats remonte à l'un des certificats racines de Mozilla, que le paquet embarque, et dont le certificat nomme l'hôte que le client a demandé. La première négociation TLS prend plus de temps que les suivantes, car elle commence par analyser ces certificats racines.

Trois propriétés du client changent ce qu'il propose et à qui il fait confiance. `SslProtocols` vaut TLS 1.2 seul, comme sur nanoFramework, et `SslProtocols.None` propose aussi TLS 1.3 ; la propriété prend l'énumération `SslProtocols` de .NET elle-même, le fichier a donc besoin de `using System.Security.Authentication;`. `HttpsAuthentCert` prend le certificat de votre propre autorité de certification, sous la forme du `X509Certificate` du paquet (PEM ou DER), et ce client fait alors confiance aux serveurs qu'elle a signés au lieu des racines de Mozilla. `SslVerification = SslVerification.NoVerification` supprime complètement la vérification, ce qui permet à quiconque se trouve entre le noyau et le serveur de se faire passer pour ce dernier et de lire le trafic : réservez ce réglage aux tests.

Quels que soient les réglages, le noyau fournit deux choses à l'échange. Les clés de session viennent du générateur de BouncyCastle, qui tire sa graine de `RandomNumberGenerator`, le CSPRNG du noyau dans Cosmos ([Nombres aléatoires](random.md)). Les dates des certificats sont comparées à `DateTime.UtcNow`, l'horloge du noyau doit donc être juste. Sous QEMU, elle l'est, car la RTC de QEMU est à l'heure UTC.

<a id="serve-requests"></a>

### Servir des requêtes

`HttpListener` est la moitié serveur. `GetContext` accepte les connexions et renvoie la requête suivante, et ne rend pas la main tant qu'une requête n'est pas arrivée ou que le listener ne s'est pas arrêté, si bien que la boucle s'exécute sur son propre thread plutôt que dans `Run()`, que `GetContext` monopoliserait sinon tant qu'aucune requête n'arrive :

```csharp
using System.Text;
using System.Threading;
using Cosmos.Network.Http;

HttpListener listener = new HttpListener("http", 8080);
listener.Start();

new Thread(() =>
{
    while (listener.IsListening)
    {
        HttpListenerContext context = listener.GetContext();
        if (context == null)
        {
            break; // Stop() or Close() was called from another thread
        }

        byte[] body = Encoding.UTF8.GetBytes("Hello from Cosmos! You asked for " + context.Request.RawUrl + "\n");
        HttpListenerResponse response = context.Response;
        response.ContentType = "text/plain";
        response.ContentLength64 = body.Length;
        response.OutputStream.Write(body, 0, body.Length);
        response.Close();
    }
}).Start();
```

Le thread qui appelle `GetContext` sert toutes les connexions, négociations TLS comprises, sans attendre aucun client en particulier. Traitez chaque requête que `GetContext` renvoie sur ce même thread, car le listener réserve ses sockets au thread qui le sert : fermer une réponse rend une connexion persistante (keep-alive) à la liste que surveille `GetContext`.

`Stop()` peut être appelé depuis un autre thread. Un `GetContext` qui attend une requête renvoie alors `null` dans les 50 ms, et un thread occupé à en traiter une constate que `IsListening` vaut false une fois qu'il y a répondu : la boucle se termine donc dans les deux cas.

Pour atteindre le serveur avec le réseau en mode utilisateur de QEMU, redirigez son port et interrogez-le depuis votre hôte :

```console
$ cosmos run --hostfwd tcp::8080-:8080    # in one terminal
$ curl http://localhost:8080/hello        # in another
Hello from Cosmos! You asked for /hello
```

Un listener créé avec le préfixe `"https"` sert `https://` dès que `HttpsCert` contient un certificat et sa clé privée, en PEM ou en DER, et il propose TLS 1.3 et 1.2 par défaut. Avec le certificat et sa clé dans deux chaînes de texte PEM, le listener se crée ainsi, puis il est démarré et servi par la même boucle que plus haut :

```csharp
HttpListener listener = new HttpListener("https", 443)
{
    HttpsCert = new X509Certificate2(certificatePem, privateKeyPem, null),
};
```

Ce `X509Certificate2` est la classe du paquet, et non celle de `System.Security.Cryptography.X509Certificates`, car celle de .NET analyse elle aussi les certificats par OpenSSL. Son constructeur prend la clé en deuxième argument et le mot de passe de la clé en troisième, `null` pour une clé non chiffrée. Son port redirigé de la même façon (`--hostfwd tcp::8443-:443`), le listener répond à `curl --cacert cert.pem https://localhost:8443/` quand `cert.pem` est un certificat qui nomme `localhost`.

## DNS

Deux API résolvent un nom : la classe standard `System.Net.Dns`, et le `DnsClient` de Cosmos. Enregistrez un serveur de noms avec l'une ou l'autre, car il n'existe pas de `resolv.conf` où en lire un, et c'est normalement DHCP qui le fournit :

```csharp
DnsConfig.Add(new Address4(1, 1, 1, 1));   // Cloudflare public DNS

IPAddress[] addresses = Dns.GetHostAddresses("github.com");
Console.WriteLine("github.com resolved to " + addresses[0].ToString());
```

`System.Net.Dns` atteint le résolveur de Cosmos par un plug sur la couche de plateforme, vers laquelle convergent tous ses points d'entrée, si bien que toutes les surcharges bloquantes fonctionnent grâce à ce seul plug. Deux détails diffèrent d'un runtime de bureau : une recherche qui échoue lève `SocketException` là où le client Cosmos renvoie null, et `Dns.GetHostName()` renvoie `DnsConfig.HostName`, que rien ne définit à votre place.

Le `DnsClient` de Cosmos est l'autre voie d'accès, et celle à utiliser quand vous voulez le paquet de réponse ou la liste complète des réponses :

```csharp
DnsConfig.Add(new Address4(1, 1, 1, 1));   // Cloudflare public DNS

var dnsClient = new DnsClient();
dnsClient.Connect(new Address4(1, 1, 1, 1));

/* Query a single domain name */
dnsClient.SendQuery("github.com");

/* Receive the answer (5 s timeout) */
Address? address = dnsClient.Receive(5000);
if (address != null)
{
    Console.WriteLine("github.com resolved to " + address.ToString());
}

dnsClient.Close();
```

Plusieurs recherches peuvent se dérouler en même temps, depuis plusieurs threads ou avec plusieurs instances de `DnsClient` : chaque client envoie ses requêtes depuis un port UDP qui lui est propre. Un client ne suit qu'une recherche à la fois : après un second `SendQuery`, il ne lit plus que la réponse à cette requête.

DNS est un seul et même protocole pour les deux versions d'IP, `DnsClient` sert donc les deux. Deux choses varient indépendamment : l'adresse du serveur passée à `Connect` décide de la version qui transporte la requête, et le type d'enregistrement passé à `SendQuery` décide de la famille d'adresses que contient la réponse. Une requête IPv4 peut demander une adresse IPv6, et inversement :

```csharp
using Cosmos.Kernel.System.Network.Protocols.Dns;   // DnsRecordType, part of the packet seam (COSMOS0002)

/* Ask for the IPv6 address, over whichever version reaches the server */
dnsClient.SendQuery("github.com", DnsRecordType.AAAA);

/* Every address record for the name, after any CNAME chain */
List<Address>? all = dnsClient.ReceiveAll(5000);
```

DHCP est le cas inverse et reste limité à IPv4 : DHCPv6 est un protocole différent, et non celui-ci transporté sur IPv6 ; il n'en partage ni les ports, ni les types de messages, ni les codes d'option.

<!-- screenshot: la console affiche github.com résolu en une adresse IP -->
![DNS](images/network-dns.png)

<a id="crafting-packets"></a>

## Fabriquer des paquets

Les types de paquets qui se trouvent derrière les clients sont publics en tant que point d'extension expérimental : un noyau peut construire lui-même des paquets de protocole, les transmettre par la pile, et recevoir les objets paquets analysés au lieu des octets de charge utile. Le point d'extension porte le diagnostic `COSMOS0002` ([Suivi de l'API publique](../dev/public-api.md)) ; y faire référence est une erreur de build tant que le projet du noyau n'a pas pris acte de l'absence de promesse de compatibilité :

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);COSMOS0002</NoWarn>
</PropertyGroup>
```

Le point d'extension comporte trois parties :

| Partie | Membres |
|------|---------|
| Types de paquets | `EthernetPacket`, `ArpRequestEthernet`/`ArpReplyEthernet`, `InternetPacket`, `IPPacket`, `IcmpEchoRequest`/`IcmpEchoReply`, `UdpPacket`, `DhcpDiscover`/`DhcpRequest`/`DhcpRelease`, `DnsPacketQuery`/`DnsPacketAnswer`, `TcpPacket` |
| Transmission et injection | `NetworkStack.Send(InternetPacket)` met en file un paquet construit et résout l'adresse de son voisin ; `NetworkStack.HandlePacket` injecte une trame brute dans le chemin de réception |
| E/S client au niveau des paquets | `UdpClient.Send(UdpPacket)` / `UdpClient.ReceivePacket(timeout)`, `IcmpClient.Send(IcmpPacket)` / `IcmpClient.ReceivePacket(timeout)` |

Les types de paquets forment la sous-arborescence `Cosmos.Kernel.System.Network.Protocols` : `EthernetPacket` et `InternetPacket` à sa racine, puis un espace de noms par protocole (`Arp`, `Dns`, `IPv4` avec `IPv4.Dhcp` en dessous, `Tcp`, `Udp`). Les membres de transmission, d'injection et des clients restent sur leurs types stables dans `Cosmos.Kernel.System.Network`.

Le point d'extension sert à construire et à lire les types de paquets que la pile parle déjà, pas à en ajouter de nouveaux : leurs champs de trame, leurs fonctions d'aide pour la somme de contrôle de l'en-tête et le hook d'analyse `InitializeFields` sont internes à la pile, si bien qu'un noyau construit un paquet et lit ses propriétés plutôt que d'en dériver son propre type.

`UdpPacket` et `TcpPacket` servent les deux versions d'IP avec une seule classe. Ils ne dérivent pas de `IPPacket` ; ils conservent le paquet qui les transporte dans une propriété `Network`, typée comme le `InternetPacket` indépendant de la version. Construisez-en un en passant deux adresses de la même version, et remettez `packet.Network` à `NetworkStack.Send` :

```csharp
using Cosmos.Kernel.System.Network.Protocols.Udp;

UdpPacket datagram = new UdpPacket(localIp, remoteIp, 5000, 4242, payload);
NetworkStack.Send(datagram.Network);
```

Une paire d'adresses de versions différentes lève `ArgumentException` plutôt que de tronquer l'une d'elles.

Une requête d'écho fabriquée à la main, mise en correspondance avec sa réponse par l'identifiant et le numéro de séquence choisis par l'appelant :

```csharp
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Network.Protocols.IPv4;

IPConfig? config = NetworkManager.Primary.IPConfig;
if (config is null)
{
    Console.WriteLine("The primary adapter has no IPv4 configuration.");
    return;
}

Address localIp = config.Address;
Address gateway = config.DefaultGateway;

IcmpClient icmp = new IcmpClient();
icmp.Connect(gateway);

IcmpEchoRequest request = new IcmpEchoRequest(localIp, gateway, id: 0x1234, sequence: 7);

if (!NetworkStack.Send(request))
{
    Console.WriteLine("No interface carries " + localIp.ToString());
    return;
}

if (icmp.ReceivePacket(5000) is IcmpEchoReply reply
    && reply.IcmpId == 0x1234 && reply.IcmpSequence == 7)
{
    Console.WriteLine("reply from " + reply.SourceIP.ToString());
}

icmp.Close();
```

Le contrat que les types de paquets implémentent réellement :

- Un constructeur de fabrication écrit la trame complète, longueurs et sommes de contrôle comprises, au moment de la construction ; rien n'est recalculé ensuite, les octets d'en-tête ne doivent donc pas être modifiés après la construction.
- Les propriétés d'en-tête sont des instantanés analysés à partir de `RawData` lors de la construction ; écrire dans `RawData` ne les met pas à jour.
- Un constructeur d'analyse (`new XxxPacket(byte[])`) référence le tableau de l'appelant sans le copier.
- `NetworkStack.Send` détermine le périphérique émetteur à partir de l'IP source du paquet et renvoie `false` quand aucune interface configurée ne lui correspond ; l'adresse MAC de destination est résolue par ARP sur IPv4 et par Neighbor Discovery sur IPv6, sauf si la destination est une diffusion ou un groupe multicast.
- La somme de contrôle UDP diffère selon la version, et c'est le seul champ dans ce cas. Un constructeur de fabrication qui reçoit la charge utile écrit la somme de contrôle ; un constructeur qui ne prend qu'une longueur laisse le champ à zéro, ce qui signifie « non calculée » sur IPv4 et est interdit sur IPv6, appelez donc `WriteChecksum()` une fois la charge utile en place.
- Un protocole que seul IPv4 transporte est une sous-classe de `IPPacket` : passez le numéro de protocole et la longueur de la charge utile à un constructeur de fabrication et écrivez la charge utile à `DataOffset`. Un protocole que les deux versions transportent compose plutôt un `InternetPacket`, comme le font `UdpPacket` et `TcpPacket`.

<a id="current-limitations"></a>

## Limitations actuelles

- `System.Net.Dns` ne résout que les enregistrements A. Les classes de socket .NET ne se connectent qu'à des adresses IPv4 : une réponse AAAA désignerait un hôte qu'elles ne peuvent pas joindre, et `AddressFamily.InterNetworkV6` est refusé d'emblée. Le `DnsClient` de Cosmos n'a pas cette limite et renvoie une `Address6` pour un enregistrement AAAA.
- Les recherches inverses ne sont pas prises en charge. `Dns.GetHostEntry(IPAddress)` nécessite une requête PTR sur `in-addr.arpa`, que le résolveur n'envoie pas, si bien qu'elle lève une exception plutôt que de renvoyer un nom.
- Les surcharges asynchrones de `Dns` ne sont pas vérifiées. `GetHostAddressesAsync` et les paires `Begin`/`End` atteignent le même plug, mais elles y parviennent en mettant l'appel bloquant en file dans le pool de threads, avec lequel ce noyau n'a pas été éprouvé. Les surcharges bloquantes constituent le chemin testé.
- IPv6 s'arrête au lien. Il y a une adresse lien-local, Neighbor Discovery, l'écho ICMPv6, et UDP et TCP circulent désormais sur IPv6 par les mêmes classes de paquets qu'IPv4, mais il n'y a pas de table de routage, si bien que toute destination doit se trouver sur le lien. Pas de SLAAC ni de DHCPv6, pas de configuration d'adresse au-delà de l'adresse lien-local. Les classes de socket .NET standard ne se connectent qu'en IPv4 : `Connect` lève une `SocketException` (`SocketError.AddressFamilyNotSupported`) pour une adresse IPv6. Un `TcpListener` ou un `UdpClient` reçoit tout de même ce que les hôtes IPv6 du lien envoient à son port, et peut leur répondre.
- TLS ne fait pas partie du noyau, car le `SslStream` de la BCL appelle OpenSSL, dont un noyau ne dispose pas. `https://` passe à la place par le paquet Cosmos.Network.Http ([HTTP et HTTPS](#http-and-https)), qui ne parle que HTTP/1.1, ne vérifie pas la révocation des certificats et n'atteint qu'IPv4, comme les classes de socket standard sur lesquelles il repose.
- Il n'y a pas de table de routage. Avec plusieurs cartes réseau, un paquet part par l'adaptateur auquel appartient son adresse source. La réponse à un client TCP ou à un ping vient de l'adresse que le client a jointe : elle part donc par cet adaptateur, et passe par sa propre passerelle quand le client est hors de son lien. Un adaptateur configuré sans passerelle (`Address4.Zero`) ne répond ainsi qu'aux hôtes de son lien.
- Ce que le noyau envoie de lui-même choisit son adresse source selon des règles plus simples. Sur IPv4, un datagramme UDP ou un ping prend l'adaptateur dont le sous-réseau contient la destination, ou le premier configuré quand aucun ne la contient, et la réponse d'un serveur UDP est un datagramme comme les autres. Le `Connect` d'un socket TCP prend toujours l'adresse de `NetworkManager.Primary`, tout comme un datagramme UDP ou un ping sur IPv6. `NetworkManager.Send` et le `IPConfig.Enable` sans handle passent eux aussi par l'adaptateur principal.
- Une interface que le kit de pilotes retire quitte la table du gestionnaire, mais sa configuration IP n'est pas supprimée et les handles `NetworkAdapter` restent positionnels, si bien qu'un handle obtenu avant le retrait peut désigner le périphérique qui a pris sa place.
- Sur les `UdpClient` et `IcmpClient` de Cosmos, `Close()` et `Dispose()` ne sont pas la même porte. `Close()` arrête la remise au client, et un `IcmpClient` se rouvre avec un nouveau `Connect()` ; `Dispose()` (y compris celui qu'exécute un bloc `using`) met le client hors service définitivement, et tous les autres membres lèvent ensuite `ObjectDisposedException`.
- TCP n'a ni contrôle de congestion ni accusé de réception sélectif. Une connexion envoie autant que le pair dit pouvoir en accueillir, quelle que soit la lenteur du lien entre eux. Quand un segment se perd à l'arrivée, la connexion garde ceux qui arrivent après lui, dans la limite de son tampon de réception de 32 Kio, et en accuse réception d'un coup dès que le segment perdu arrive. Elle ne peut pas dire au pair lesquels elle détient déjà : un pair qui a perdu plusieurs segments d'une même fenêtre les découvre donc un aller-retour à la fois.

<a id="how-it-works"></a>

## Fonctionnement

Votre code appelle les classes de socket .NET standard, dont la PAL aboutit à des [plugs](../dev/plugs.md) au niveau de `Socket` dans `Cosmos.Kernel.Plugs` (`SocketPlug`, `TcpClientPlug`, `TcpListenerPlug`, `UdpClientPlug`, `NetworkStreamPlug`, et `NameResolutionPalPlug` pour `Dns`). Ceux-ci délèguent à la pile réseau de Cosmos (la machine à états TCP et la couche UDP sur les deux versions d'IP, avec ARP et Ethernet sous IPv4, et ICMPv6 et Neighbor Discovery sous IPv6), qui envoie et reçoit les trames par le périphérique réseau enregistré auprès de `NetworkManager` : une interface publiée par un pilote du kit de pilotes, celle de l'E1000E ou celle du virtio-net. Une trame que reçoit le pilote du kit est remise à la pile sur le thread de travail du kit, interruptions actives. La pile se protège avec un verrou à elle, que le chemin de réception tient pendant le traitement d'une trame et que tous les autres points d'entrée (les clients, les plugs de socket) prennent autour de ce qu'ils partagent avec ce chemin. C'est un verrou bloquant, jamais tenu pendant que la pile attend le réseau : un verrou déjà pris sous lui donne une attente ordinaire. Les `DhcpClient` et `DnsClient` de Cosmos reposent directement sur la couche UDP de Cosmos, `DhcpClient` sur IPv4 uniquement.

```
TcpClient / TcpListener / UdpClient / NetworkStream     (stock BCL)
        │
Socket plugs                                            (Cosmos.Kernel.Plugs)
        │
Cosmos TCP state machine / UDP                          (Cosmos.Kernel.System.Network)
        │                                    DhcpClient / DnsClient ride UDP directly
IPv4 / ARP and IPv6 / Neighbor Discovery / Ethernet
        │
Network device                                          (e1000e, rtl8168 or virtio-net, over the driver kit)
```

<a id="summary"></a>

## Résumé

| Tâche | Appel |
|---|---|
| Vérifier qu'une carte réseau est prête | `NetworkManager.DeviceCount`, `NetworkManager.Ready` |
| Lister les adaptateurs | `NetworkManager.GetAdapter(index)` |
| Choisir l'adaptateur principal | `NetworkManager.Primary` |
| Configurer IPv4 par DHCP | `DhcpClient.SendDiscoverPacket()` |
| Configurer IPv4 manuellement | `IPConfig.Enable(address, subnetMask, defaultGateway)` |
| Lire la configuration d'un adaptateur | `NetworkAdapter.IPConfig` |
| Lire l'adresse IPv6 lien-local | `NetworkAdapter.LinkLocalAddress` |
| Envoyer un ping à une adresse IPv6 | `Icmpv6Client.Connect(dest)`, `SendEcho()`, `Receive(ref source, timeout)` |
| Envoyer et recevoir des datagrammes UDP | `System.Net.Sockets.UdpClient` |
| Se connecter à un serveur TCP | `TcpClient.Connect(address, port)`, `TcpClient.GetStream()` |
| Se connecter à un serveur TCP par son nom | `TcpClient.Connect(hostname, port)` |
| Se connecter depuis un port choisi | `new TcpClient(new IPEndPoint(IPAddress.Any, port))`, `TcpClient.Connect(address, port)` |
| Accepter des connexions TCP | `TcpListener.Start()`, `Pending()`, `AcceptTcpClient()` |
| Récupérer une page en HTTP ou HTTPS | `HttpClient.Get(requestUri)`, `HttpClient.GetString(requestUri)` |
| Servir des requêtes HTTP | `new HttpListener("http", port)`, `Start()`, `GetContext()` |
| Servir en HTTPS | `new HttpListener("https", port)`, `HttpListener.HttpsCert` |
| Enregistrer un serveur de noms | `DnsConfig.Add(nameserver)` |
| Résoudre un nom | `Dns.GetHostAddresses(hostNameOrAddress)` |
| Lire tous les enregistrements d'adresse d'un nom | `DnsClient.SendQuery(url)`, `DnsClient.ReceiveAll(timeout)` |
| Envoyer un paquet fabriqué à la main | `NetworkStack.Send(packet)` |
