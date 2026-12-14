---
source_hash: f58838b30477c5b06c74a47283e7a78e193c3df6
---
<a id="stopping-the-machine"></a>

# Arrêter la machine

La dernière étape de [`Start()`](startup-lifecycle.md), l'arrêt du CPU, est l'endroit où un noyau aboutit de lui-même. `Power` vous permet d'y arriver délibérément, et ses trois membres diffèrent par la portée de leur effet :

```csharp
using Cosmos.Kernel.System;

Power.Halt();      // park this CPU until an interrupt wakes it
Power.Reboot();    // restart the machine; does not return
Power.Shutdown();  // power off; does not return
```

`Halt()` est le seul qui rend la main. Il met le CPU en attente plutôt que de le faire tourner à vide : c'est donc ce qu'une boucle inactive doit appeler au lieu de `while (true) { }`, qui consume un cœur et, sur un noyau à un seul CPU, empêche l'ordonnanceur de progresser.

`Reboot()` et `Shutdown()` ne rendent pas la main en cas de succès. Tous deux passent par les opérations d'alimentation de la plateforme et, lorsque le firmware n'en propose aucune, se rabattent sur la mise en attente définitive du CPU plutôt que de continuer, ce qui explique que le compilateur les considère comme ne retournant jamais.

Pour terminer la boucle principale sans arrêter la machine, appelez `Stop()` sur votre noyau. `Run()` cesse d'être appelé, `AfterRun()` s'exécute une fois, et le CPU s'arrête.

Le code statique, qui n'a pas de `this` sur lequel l'appeler, atteint l'instance en cours d'exécution par `Kernel.Current`, que le [point d'entrée généré](startup-entry-point.md) définit avant le démarrage de votre noyau (il vaut `null` jusque-là, y compris dans le constructeur de votre noyau) :

```csharp
using Cosmos.Kernel.System;

Kernel.Current?.Stop();
```

<a id="summary"></a>

## Résumé

| Tâche | Appel |
|---|---|
| Mettre le CPU en attente jusqu'à une interruption | `Power.Halt()` |
| Redémarrer la machine | `Power.Reboot()` |
| Éteindre la machine | `Power.Shutdown()` |
| Terminer la boucle principale | `Stop()` |
| Atteindre le noyau en cours d'exécution depuis du code statique | `Kernel.Current` |
