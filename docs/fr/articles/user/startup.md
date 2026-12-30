---
source_hash: 80879977e706d9a1e892ba517a8f186f749928e1
---
<a id="kernel-startup"></a>

# Démarrage du noyau

Dans cet article, nous verrons ce qui se passe entre la mise sous tension de votre machine jusqu'au premier appel à la méthode de votre noyau : la chaîne de démarrage, les phases d'initialisation et le cycle de vie sur lequel repose votre noyau.

Les principales différences si vous venez de Gen2 :

| | Gen2 | Gen3 |
|---|---|---|
| Compilateur | IL2CPU | .NET NativeAOT (ILC) + le patcher IL de Cosmos |
| Firmware | BIOS | UEFI, sur x64 et ARM64 |
| Chargeur d'amorçage | Limine | Limine |
| Mécanique du point d'entrée | IL2CPU émet l'appel à `Kernel.Start()` | Un générateur de source émet `CosmosEntryPoint.Main()` |
| Cycle de vie | `BeforeRun` / `Run` / `AfterRun` | `BeforeRun` / `Run` / `AfterRun` (inchangé) |

Les étapes qui mènent de la mise sous tension à la boucle principale de votre noyau ont leurs propres pages :

- [La chaîne de démarrage](startup-boot-chain.md) suit la machine de la mise sous tension jusqu'au `Start()` de votre noyau.
- [Comment le noyau managé démarre](startup-managed-kernel.md) détaille la troisième phase de cette chaîne, où démarrent le runtime C# et les packages Cosmos.
- [Le point d'entrée généré](startup-entry-point.md) détaille la quatrième phase, la méthode `Main()` que le SDK écrit pour vous et qui démarre votre noyau.
- [Cycle de vie du noyau managé](startup-lifecycle.md) suit ce que fait le `Start()` de votre noyau, de l'activation des interruptions jusqu'aux appels de vos `BeforeRun()`, `Run()` et `AfterRun()`.

<a id="a-minimal-kernel"></a>

## Un noyau minimal

Un noyau Cosmos est un projet .NET. Vous le créez et le compilez en une ISO amorçable soit avec les commandes `dotnet`, soit avec `cosmos`, le programme en ligne de commande de Cosmos, qui lance ces mêmes commandes `dotnet` pour vous. Les deux partent du modèle Cosmos mis en place par l'[installation](install.md), et créent le noyau dans un dossier qui porte son nom :

| Avec `dotnet` | Avec `cosmos` |
|---|---|
| `dotnet new cosmos-kernel-csharp -n MyKernel` | `cosmos new MyKernel` |
| `cd MyKernel` | `cd MyKernel` |
| `dotnet publish -r linux-x64 -o output-x64` | `cosmos build -a x64` |
| `dotnet publish -r linux-arm64 -o output-arm64` | `cosmos build -a arm64` |

> [!NOTE]
> Pour l'écrire en Visual Basic, consultez [Noyaux en Visual Basic](visual-basic.md).

L'ISO est `output-x64/MyKernel.iso` pour x64 et `output-arm64/MyKernel.iso` pour ARM64. `cosmos run` la démarre dans QEMU, avec `-a arm64` pour celle d'ARM64. Sans `-a`, `cosmos build` compile pour l'architecture de votre machine.

La classe du noyau se trouve dans `Kernel.cs`. Celle du modèle répond à quelques commandes. Pour partir plutôt de méthodes vides, créez le noyau avec `cosmos new MyKernel -t blank`, ou ajoutez `--blank` à la commande `dotnet new`. Le plus petit noyau se contente de répéter ce que vous tapez :

```csharp
using System;
using Sys = Cosmos.Kernel.System;

namespace MyKernel;

public class Kernel : Sys.Kernel
{
    protected override void BeforeRun()
    {
        Console.WriteLine("Cosmos booted successfully!");
    }

    protected override void Run()
    {
        Console.Write("Input: ");
        string? input = Console.ReadLine();
        Console.Write("Text typed: ");
        Console.WriteLine(input);
    }
}
```

- `BeforeRun()` : initialisation unique (monter un [système de fichiers](filesystem.md), configurer le [réseau](network.md), dessiner un écran d'accueil).
- `Run()` : le corps de votre boucle principale. Il est rappelé dès qu'il rend la main, il n'a donc pas besoin de boucler lui-même ; gardez-le réentrant.
- `Stop()` : appelez-le depuis n'importe où pour sortir de la boucle une fois le `Run()` en cours terminé.
- `AfterRun()` : nettoyage facultatif une fois la boucle terminée.

> [!WARNING]
> Une exception non interceptée dans `Run()` se propage hors de la boucle : enveloppez donc le corps dans un `try`/`catch` si l'échec d'une commande ne doit pas faire tomber le noyau.

<a id="customizing-startup"></a>

## Personnaliser le démarrage

`OnBoot()` s'exécute avant que la console n'existe : c'est le bon endroit pour vos propres initialisations précoces. Les interruptions sont déjà activées et l'étape des pilotes a eu lieu, si bien qu'un périphérique lié par un pilote est utilisable à partir d'ici ; le code qui doit s'exécuter avec les interruptions désactivées a sa place dans une redéfinition de `Start()` lui-même :

```csharp
protected override void OnBoot()
{
    base.OnBoot();   // keep the KernelConsole setup; drop this line to boot headless

    // your early initialization here
}
```

> [!NOTE]
> Un noyau headless qui veut plus tard une sortie `Console` appelle lui-même `KernelConsole.Initialize()` : `Console.WriteLine` ne fait pas apparaître la console de lui-même. L'appel est idempotent : il peut donc être fait sans risque, que `base.OnBoot()` se soit déjà exécuté ou non, et il renvoie `false` lorsque les graphismes sont exclus de la compilation, qu'aucun écran n'est publié ou que l'écran n'a aucun mode.

> [!NOTE]
> Pour un contrôle total, vous pouvez redéfinir `Start()` lui-même et prendre en main le cycle de vie : l'implémentation par défaut dans [`Cosmos.Kernel.System/Kernel.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.System/Kernel.cs) est courte et constitue un bon point de départ à copier.

<a id="the-kernel-command-line"></a>

## La ligne de commande du noyau

Limine transmet une ligne de commande au noyau : l'entrée `cmdline:` du fichier `Bootloader/limine.conf` de votre projet de noyau. Elle se récupère de la manière standard :

```csharp
foreach (string arg in Environment.GetCommandLineArgs())
{
    Console.WriteLine(arg);
}
```

<a id="watching-a-boot"></a>

## Observer un démarrage

Chacune des phases de la [chaîne de démarrage](startup-boot-chain.md) journalise sur le port série (COM1), que `cosmos run` relie à votre terminal, et c'est la première chose à lire lorsqu'un noyau ne démarre pas :

```
========================================
  CosmosOS v3.0.62 (gen3)
  Architecture: x86-64
========================================
[KMAIN] Phase 1: CPU initialization
[KMAIN] Phase 2: Platform initialization
[KMAIN]   - RSDP found at: 0xFFFF8000000F52D0
[KMAIN]   - Initializing ACPI...
[KMAIN] Phase 3: Managed kernel initialization
[KERNEL]   - Initializing heap...
[KERNEL]   - Initializing garbage collector...
[KERNEL]   - Initializing HAL...
[KERNEL]   - Recording the firmware device tree...
[Firmware] No device tree
[KERNEL]   - Initializing interrupts...
[KERNEL]   - Initializing platform hardware...
[KERNEL]   - Publishing platform nodes...
[KERNEL]   - Recording the firmware framebuffer...
[KERNEL]   - Initializing scheduler...
[KMAIN] Phase 4: User kernel
[KernelEntry] Registering kernel
[Kernel] Enabling interrupts...
[Kernel] Starting drivers...
[Drivers] manifest: HdAudioDriver(prio 0) EhciDriver(prio 0) OhciDriver(prio 0) PcieRootPortDriver(prio 0) VirtioPciTransportDriver(prio 0) XhciDriver(prio 0) AmdDcnDriver(prio 0) IntelGraphicsDriver(prio 0) VmwareSvgaDriver(prio 0) E1000EDriver(prio 0) Rtl8168Driver(prio 0) AhciDriver(prio 0) NvmeDriver(prio 0) I8042Driver(prio 0) PciHostDriver(prio 0) VirtioMmioTransportDriver(prio 0) Ps2KeyboardDriver(prio 0) Ps2MouseDriver(prio 0) UsbHubDriver(prio 0) UsbKeyboardDriver(prio 0) UsbMouseDriver(prio 0) UsbMassStorageDriver(prio 0) VirtioGpuDriver(prio 0) VirtioInputDriver(prio 0) VirtioNetDriver(prio 0) VirtioBlkDriver(prio 0)
[Display] primary: firmware "framebuffer" (the only display)
[Drivers] firmware published display "framebuffer" (consumed)
[Drivers] engine started, worker thread
...
[StorageManager] sata0 registered by AhciDriver (primary)
[Drivers] pci:0000:00:03.0 AhciDriver published block "sata0" (consumed)
...
[Kernel] Calling OnBoot()...
[Kernel] Calling BeforeRun()...
[Kernel] Entering main loop...
[Kernel] Calling Run()...
```

Les lignes qui commencent par `[Drivers]` viennent du [kit de pilotes](drivers.md), la partie de Cosmos qui associe chaque périphérique de la machine à un pilote. Une ligne qui concerne un périphérique commence par son nom, par exemple `pci:0000:00:03.0` pour le périphérique PCI à cette adresse, puis indique ce qui lui est arrivé : un pilote l'a pris en charge (`offer XhciDriver -> bound`), ou un pilote a publié ce qu'il y a trouvé, comme un disque ou un écran.

Pour un débogage interactif en plus du journal série, consultez [Déboguer avec VSCode et QEMU](debugging.md).

<a id="summary"></a>

## Résumé

| Tâche | Appel |
|---|---|
| Initialiser une fois avant la boucle principale | `BeforeRun()` |
| Écrire le corps de la boucle principale | `Run()` |
| Nettoyer une fois la boucle terminée | `AfterRun()` |
| Terminer la boucle principale | `Stop()` |
| Faire des initialisations précoces avant que la console n'existe | `OnBoot()` |
| Faire apparaître la console sur un noyau headless | `KernelConsole.Initialize()` |
| Prendre en main tout le cycle de vie | `Start()` |
| Lire la ligne de commande du noyau | `Environment.GetCommandLineArgs()` |
