---
source_hash: 0bb68eeaef69b30dbc4a674510f4eb965bb21f23
---
<a id="managed-kernel-lifecycle"></a>

# Cycle de vie du noyau managé

Cette page suit votre noyau depuis l'appel de son `Start()` par le [point d'entrée généré](startup-entry-point.md) jusqu'à l'arrêt du CPU.

`Cosmos.Kernel.System.Kernel` est la classe de base abstraite de tout noyau utilisateur. Son `Start()` pilote l'ensemble du cycle de vie :

1. Active les interruptions matérielles (tout ce qui précède s'est exécuté avec les interruptions désactivées).
2. Démarre le thread des finaliseurs lorsque `CosmosEnableFinalizerThread` est activé, ce qui est le cas par défaut dès que l'ordonnanceur l'est : à partir de là, les finaliseurs s'exécutent sur leur propre thread plutôt que sur le thread qui a effectué la collecte ou l'allocation ([Finalisation](../dev/garbage-collector.md#finalization)).
3. Exécute l'étape des pilotes : le kit journalise son manifeste, publie le framebuffer du firmware enregistré en phase 3 comme écran du firmware (l'écran principal du gestionnaire d'affichage jusqu'à ce qu'un pilote d'affichage en publie un), puis chaque nœud publié par les bus est proposé aux pilotes listés dans le manifeste du noyau, d'abord les nœuds de plateforme placés en phase 3 (le pilote 8042 publie ses deux nœuds de port PS/2 depuis son sondage, et les pilotes clavier et souris les lient pendant l'étape), puis chaque fonction PCI trouvée par le pilote de l'hôte PCI et chacune de celles qu'un pilote de port racine a trouvées derrière son emplacement de branchement à chaud, puis chaque périphérique virtio qu'un pilote de transport a publié sous une fonction ou un emplacement, et l'étape rend la main une fois que chaque nœud, enfants compris, a été proposé ; les pilotes AHCI, NVMe, virtio-blk et stockage de masse USB publient ici les disques qu'ils trouvent (les pilotes de contrôleurs hôtes énumèrent leurs ports racines pendant leur sondage, si bien qu'une clé présente au démarrage est elle aussi publiée pendant l'étape), et le gestionnaire de stockage enregistre et analyse chacun d'eux au cours de la publication : `StorageManager.Partitions` est donc rempli au moment où l'étape rend la main. Le thread de branchement à chaud de chaque pilote de contrôleur hôte USB, démarré pendant son sondage, suit ensuite les périphériques branchés ou retirés ; il a besoin de l'ordonnanceur. Le thread d'emplacement du pilote de port racine fait de même pour un périphérique branché dans un emplacement de branchement à chaud PCI Express ou retiré de celui-ci, en plaçant les registres de celui qui arrive ; il a lui aussi besoin de l'ordonnanceur.
4. Appelle `OnBoot()`, dont l'implémentation par défaut initialise la `KernelConsole` graphique sur l'écran devenu principal à ce moment-là, ce qui fait fonctionner `Console.WriteLine`.
5. Désactive le moteur de rendu de texte du démarrage précoce : jusqu'ici, le journal de démarrage que vous voyez à l'écran est le journal série recopié par un module minimal d'écriture dans le framebuffer ; désormais, l'écran appartient à `Console` et au [Canvas](graphics.md). Vous pouvez désactiver cette recopie du journal série à l'écran pendant le démarrage en définissant `CosmosEnableBootConsole` à `false`.
6. Appelle `BeforeRun()` une fois.
7. Appelle `Run()` en boucle jusqu'à ce que `Stop()` soit appelé.
8. Appelle `AfterRun()` une fois.
9. Arrête le CPU. Il n'y a aucun système d'exploitation auquel revenir : un noyau ne se termine jamais.
