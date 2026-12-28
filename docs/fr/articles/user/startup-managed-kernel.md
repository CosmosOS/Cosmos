---
source_hash: 168c8bfd0a6bffc5785657438c186817aad17896
---
<a id="how-the-managed-kernel-comes-up"></a>

# Comment le noyau managé démarre

Cette page détaille la phase 3 de la [chaîne de démarrage](startup-boot-chain.md), celle où démarre la partie C# de Cosmos. Elle vient après la préparation du CPU et de la plateforme par `kmain()`, le code d'amorçage en C, et avant l'exécution du code de votre noyau.

Cosmos n'est pas une seule bibliothèque C# : il est découpé en plusieurs packages empilés en couches, chacun s'appuyant sur ceux du dessous. La page [Organisation des projets du noyau](../dev/kernel-project-layout.md) les présente.

Chaque package a son propre petit code de démarrage, son *initialiseur de bibliothèque*, que le runtime Dotnet exécute avant la moindre ligne de votre code. Ces initialiseurs s'exécutent de la couche du bas vers celle du haut, si bien que chaque package trouve déjà en place ce dont il a besoin :

1. **Cosmos.Kernel.Core** met en place la mémoire, avec le tas et le ramasse-miettes, puis le système de types de C#. Rien ne peut être alloué avant cette étape.
2. **Le runtime Dotnet** termine sa propre initialisation, sur laquelle reposent des fonctionnalités de C# comme les exceptions et les constructeurs statiques.
3. **Cosmos.Kernel.HAL** prépare la machine : le contrôleur d'interruptions et les minuteurs. Il recense aussi les endroits où les pilotes chercheront des périphériques, comme le bus PCI. Les pilotes eux-mêmes démarrent plus tard, avec votre noyau ([Cycle de vie du noyau managé](startup-lifecycle.md)).
4. **Cosmos.Kernel** met en route la gestion des exceptions du CPU et l'ordonnanceur, qui partage le CPU entre les threads.
5. **Cosmos.Kernel.System** crée les gestionnaires avec lesquels votre noyau travaille : minuteurs, clavier, souris, réseau, affichage, audio et stockage. À part le gestionnaire des minuteurs, ils démarrent vides et se remplissent une fois les pilotes démarrés, à mesure que le clavier, l'écran ou les disques sont trouvés.

Les lignes `[KERNEL]` du journal de démarrage, présentées dans [Observer un démarrage](startup.md#watching-a-boot), suivent ces étapes.

> [!NOTE]
> L'essentiel de ce que démarrent les étapes 3 à 5 peut être retiré de votre noyau. Chaque partie a un commutateur de fonctionnalité, activé par défaut : un noyau qui n'a pas besoin du réseau, par exemple, définit `CosmosEnableNetwork` à `false` dans son `.csproj`. L'étape est alors sautée, et son code n'est pas compilé dans le noyau. La page [Trimming et commutateurs de fonctionnalité](driver-concepts/trimming.md) explique ce mécanisme.
