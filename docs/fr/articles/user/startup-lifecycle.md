---
source_hash: 5349044a3de30ac925cc1b04613eda3c5e86d2af
---
<a id="managed-kernel-lifecycle"></a>

# Cycle de vie du noyau managé

Cette page suit votre noyau depuis l'appel de son `Start()` par le [point d'entrée généré](startup-entry-point.md) jusqu'à l'arrêt du CPU.

La classe de votre noyau dérive de `Cosmos.Kernel.System.Kernel`, dont la méthode `Start()` déroule toute la vie de votre noyau, dans cet ordre :

1. Active les interruptions matérielles. Tout ce qui précède s'est exécuté sans elles.
2. Démarre le thread qui exécute les finaliseurs, le code de nettoyage des objets que le ramasse-miettes libère ([Finalisation](../dev/garbage-collector.md#finalization)). Ce thread est activé par défaut ; définissez `CosmosEnableFinalizerThread` à `false` pour vous en passer.
3. Démarre les pilotes : chaque pilote que votre noyau embarque cherche ses périphériques, comme les disques, le clavier, la carte réseau ou l'écran, et les confie à leur gestionnaire. À la fin de cette étape, les périphériques présents au démarrage sont prêts à l'emploi, et un périphérique branché plus tard, en USB par exemple, est pris en charge dès son arrivée.
4. Appelle `OnBoot()`. Par défaut, cette méthode met en place la console à l'écran, ce qui fait fonctionner `Console.WriteLine`.
5. Cesse d'afficher le journal de démarrage à l'écran : jusqu'ici, l'écran montrait le journal série ; désormais, il appartient à `Console` et au [Canvas](graphics.md). Pour ne pas afficher ce journal à l'écran pendant le démarrage non plus, définissez `CosmosEnableBootConsole` à `false` dans votre `.csproj`.
6. Appelle `BeforeRun()` une fois.
7. Appelle `Run()` encore et encore, jusqu'à ce que `Stop()` soit appelé.
8. Appelle `AfterRun()` une fois.
9. Arrête le CPU. Il n'y a aucun système d'exploitation auquel revenir : un noyau ne se termine jamais.
