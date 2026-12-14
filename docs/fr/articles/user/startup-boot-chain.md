---
source_hash: 1286563722a5ccf807f882266965513b1ce27e8e
---
<a id="the-boot-chain"></a>

# La chaîne de démarrage

De la mise sous tension à la première ligne de votre noyau, la machine passe par son firmware, le chargeur d'amorçage Limine, puis `kmain()`, le code d'amorçage du noyau. `kmain()` est écrit en C et exécute lui-même les deux premières phases, puis il appelle le code C# compilé par NativeAOT, qui exécute les deux dernières :

:::row:::
:::column:::

```mermaid
flowchart TD
    firmware["UEFI firmware"]
    limine["Limine<br/>loads kernel.elf, maps it in the higher half,<br/>sets up the framebuffer"]
    subgraph native["Native C code: kmain() in Cosmos.Kernel/Bootstrap/kmain.c"]
        direction TB
        phase1["Phase 1: CPU<br/>enable SIMD, initialize the serial port"]
        phase2["Phase 2: Platform<br/>RSDP + HHDM from Limine, early ACPI parse (MADT, MCFG)"]
        phase1 --> phase2
    end
    subgraph managed["C# code, compiled by NativeAOT"]
        direction TB
        phase3["Phase 3: Managed runtime<br/>heap, GC, type system, library initializers"]
        phase4["Phase 4: User kernel<br/>Main() → Kernel.Start()"]
    end
    firmware --> limine
    limine -->|"jumps to kmain()"| phase1
    phase2 -->|"kmain() calls __managed__Startup()"| phase3
    phase3 -->|"then kmain() calls Main(argc, argv)"| phase4
```

:::column-end:::
:::column:::

À la mise sous tension, c'est le firmware de la machine qui s'exécute en premier : l'UEFI, sur un PC comme sur une machine ARM64. Le firmware trouve le chargeur d'amorçage sur l'ISO et lui passe la main.

Le chargeur d'amorçage [Limine](https://limine-bootloader.org/) charge l'ELF du noyau produit par le pipeline de build, puis saute vers `kmain()`, un petit code d'amorçage en C compilé dans chaque noyau. À partir de là :

- **Phase 1 : CPU.** [SIMD](https://fr.wikipedia.org/wiki/Single_instruction_multiple_data) est activé en premier (le code généré par NativeAOT utilise les registres XMM dès la toute première instruction) et le port série est initialisé, si bien que tout ce qui suit cette ligne est journalisé.
- **Phase 2 : Plateforme.** Le code d'amorçage demande à Limine le [ACPI RSDP](https://wiki.osdev.org/RSDP) et l'adresse du [mappage direct en moitié haute](https://wiki.osdev.org/Direct_Mapping#Higher_Half_Direct_Map), puis effectue une analyse ACPI précoce : la [MADT](https://wiki.osdev.org/MADT) (où se trouvent les contrôleurs d'interruptions et les CPU) et la [MCFG](https://wiki.osdev.org/MCFG) (où se trouve l'espace de configuration [PCIe](https://wiki.osdev.org/PCI_Express)).
- **Phase 3 : Runtime managé.** Le chemin de démarrage de NativeAOT. C'est là que le monde C# prend vie, un package Dotnet à la fois (voir [Comment le noyau managé démarre](startup-managed-kernel.md)).
- **Phase 4 : Noyau utilisateur.** Le code d'amorçage appelle le `Main()` managé, qui aboutit au `Start()` de votre noyau (voir [Le point d'entrée généré](startup-entry-point.md)).

:::column-end:::
:::row-end:::
