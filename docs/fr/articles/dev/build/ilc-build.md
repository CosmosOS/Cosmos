---
source_hash: 4d4fa5035dfc785490b003ab3a9c1e69abc54411
---
<a id="overview"></a>

## Vue d'ensemble

`Cosmos.ilc.Build` intègre le compilateur AOT natif [ILCompiler](https://github.com/dotnet/runtime/blob/main/docs/design/coreclr/botr/ilc-architecture.md) au pipeline MSBuild. Il consomme les assemblies patchés produits par [`Cosmos.Build.Patcher`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.Patcher) et les transforme en fichiers objets natifs, liés ensuite aux bibliothèques de la plateforme pour CosmosOS.

---

<a id="flow-chart"></a>

## Diagramme de flux

```mermaid
flowchart TD
    A[ResolveIlcToolsPath] --> B[WriteIlcRsp]
    B --> C[CompileWithIlc]
    C --> D[Native binary]
```

---

<a id="parameters"></a>

## Paramètres

| Nom | Description | Valeur par défaut |
| --- | --- | --- |
| `IlcToolsPath` | Chemin de l'exécutable `ilc`, résolu à partir du pack du compilateur hôte lorsqu'il n'est pas défini. | résolu automatiquement |
| `IlcIntermediateOutputPath` | Répertoire dans lequel les fichiers `.ilc.rsp` et `.o` sont écrits. | `$(IntermediateOutputPath)/cosmos/native/` |
| `IlcSystemModule` | Module système utilisé comme point d'entrée d'ILCompiler. | `System.Private.CoreLib` |
| `UnmanagedEntryPointsAssembly` | Assemblies dont les méthodes sont exportées via `--generateunmanagedentrypoints`. | `Cosmos.Kernel.Runtime` |
| `IlcResilient` | Passe `--resilient` à `ilc`, pour qu'une méthode de bibliothèque qu'il ne peut pas compiler n'arrête pas le build. Avec `false`, toute méthode de ce genre est une erreur. | `true` |

---

<a id="tasks"></a>

## Tâches

| Tâche | Description | Dépend de |
| --- | --- | --- |
| `ResolveIlcToolsPath` | Résout le pack ILCompiler de l'hôte uniquement si `IlcToolsPath` n'est pas défini. | `ResolvePackageAssets` |
| `WriteIlcRsp` | Produit le fichier de réponse d'ILCompiler, qui liste les entrées, les références et les options. | `ResolveIlcToolsPath` |
| `CheckIlcCache` | Calcule l'empreinte des entrées, des références et du fichier de réponse, et la compare à celle de la dernière compilation. | `WriteIlcRsp` |
| `CompileWithIlc` | Exécute `ilc` avec le fichier de réponse pour produire un fichier objet natif, sauf si `CheckIlcCache` a constaté que l'objet est à jour. | `WriteIlcRsp`, `CheckIlcCache` |

---

<a id="detailed-workflow"></a>

## Déroulement détaillé

1. **ResolveIlcToolsPath** résout le pack `Microsoft.DotNet.ILCompiler` de l'hôte et définit `IlcToolsPath` uniquement si cette propriété n'est pas déjà définie.
2. **WriteIlcRsp** crée `$(IlcIntermediateOutputPath)$(AssemblyName).ilc.rsp` en rassemblant les assemblies patchés depuis `$(IntermediateOutputPath)/cosmos`, les références depuis `cosmos/ref` et des options d'ILCompiler telles que `--runtimeknob` et les options `--feature`.
3. **CheckIlcCache** calcule une seule empreinte SHA-256 sur les assemblies d'entrée, les assemblies de référence et le fichier de réponse, et la compare à `.ilc-hash`, issu de la dernière compilation. Le fichier de réponse fait partie de la clé à dessein : un commutateur de fonctionnalité basculé dans le `.csproj` du noyau ne modifie aucun assembly, seulement les arguments `--runtimeknob` du fichier de réponse, et une clé calculée sur les seuls assemblies conserverait l'objet compilé pour l'ancienne valeur.
4. **CompileWithIlc** exécute `ilc` avec le fichier de réponse généré, produit `$(AssemblyName).o` dans `$(IlcIntermediateOutputPath)` et écrit la nouvelle empreinte. Lorsque l'empreinte correspondait, l'étape est sautée et le journal affiche `ILC cache hit`.
5. **CheckThrowingMethods**, une tâche de la même étape, lit ce que `ilc` a affiché sur les méthodes qu'il n'a pas pu compiler, par exemple une méthode qui a besoin d'un assembly absent du noyau. `ilc` donne à une telle méthode un corps qui lève une exception quand on l'appelle. Dans une bibliothèque référencée par le noyau, c'est l'avertissement `IL1005`, car un noyau qui n'appelle jamais la méthode fonctionne sans elle. Dans le noyau, un assembly de plugs, un assembly de Cosmos ou un assembly de .NET, c'est l'erreur `IL1005`, et le build échoue. Un build qui saute la compilation ne répète pas les avertissements.
6. Le binaire natif est alors prêt pour la suite de l'empaquetage, par exemple l'intégration au chargeur d'amorçage.

---

<a id="outputs"></a>

## Sorties

- Fichier de réponse : `$(IntermediateOutputPath)/cosmos/native/$(AssemblyName).ilc.rsp`, qui liste les entrées, les références et les options d'ILCompiler.
- Objet natif : `$(IntermediateOutputPath)/cosmos/native/$(AssemblyName).o`, produit par `CompileWithIlc` pour l'édition de liens.
- Clé de cache : `$(IntermediateOutputPath)/cosmos/native/.ilc-hash`, l'empreinte des entrées à partir desquelles l'objet a été compilé.

Remarques :
- Les assemblies de référence résolus par ILC se trouvent sous `$(IntermediateOutputPath)/cosmos/ref/` et proviennent de l'étape du Patcher.

---

<a id="related-components"></a>

## Composants associés

- [`Cosmos.Build.Ilc`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.Ilc)
- [`Cosmos.Build.Patcher`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.Patcher)
- [`Cosmos.Patcher`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher)
