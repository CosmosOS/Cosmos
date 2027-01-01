---
source_hash: 4146284e81bbd688eac3d1697ce706cd6ba9101b
---
`Cosmos.Build.CC` compile les sources C avec **clang** en fichiers objets, qui sont ensuite liés à la sortie de NativeAOT.

---

<a id="flow-chart"></a>

## Diagramme de flux

```mermaid
flowchart TD
    A[GetCC] --> B[FindCSourceFilesForCC]
    B --> C[BuildCC]
    C --> D[.o/.obj files under cosmos/cobj]
```

---

<a id="parameters"></a>

## Paramètres

| Nom | Description | Valeur par défaut |
| --- | --- | --- |
| `CCPath` | Chemin complet de l'exécutable `clang`. Détecté automatiquement par `GetCC` s'il n'est pas défini. | Résolu via `ResolveCosmosToolTask` (PATH du système + bundle d'outils Cosmos) |
| `GCCProject` | Un ou plusieurs répertoires dans lesquels chercher les fichiers `*.c` (sans récursion). Prend en charge la substitution par un sous-dossier d'architecture. | aucun |
| `CCOutputPath` | Répertoire des fichiers objets compilés. Défini par `BuildCC`, non redéfinissable. | `$(IntermediateOutputPath)/cosmos/cobj/` |
| `CCCompilerFlags` | Options de compilation de toutes les sources C du noyau, y compris celles des paquets Cosmos. Une valeur définie dans votre projet remplace la valeur par défaut. Les options de l'architecture cible sont toujours ajoutées. | `-O2 -fno-stack-protector -nostdinc -fno-builtin` |

Remarques :
- Lorsque `RuntimeIdentifier` est défini (par exemple `linux-x64`), `FindCSourceFilesForCC` privilégie un sous-dossier d'architecture s'il existe (par exemple `<dir>/x64/`).
- Le triplet cible dépend de `TargetArchitecture` : `x86_64-elf` pour x64 et `aarch64-none-elf` pour ARM64.

---

<a id="tasks"></a>

## Tâches

| Tâche | Description | Dépend de |
| --- | --- | --- |
| `GetCC` | Résout `CCPath` vers le binaire clang via `ResolveCosmosToolTask`. | aucune |
| `FindCSourceFilesForCC` | Nettoie les entrées de `@(GCCProject)` et applique les substitutions d'architecture. | `Build` |
| `BuildCC` | Invoque `CCBuildTask` pour compiler chaque fichier `*.c` de chaque répertoire de `@(GCCProject)`. | `FindCSourceFilesForCC; GetCC` |
| `CleanCC` | Supprime `$(IntermediateOutputPath)/cosmos/cobj/`. | `Clean` |

---

<a id="detailed-workflow"></a>

## Déroulement détaillé

1. `GetCC` résout `CCPath` vers un binaire `clang` (valeur explicite / système / bundle d'outils Cosmos).
2. `FindCSourceFilesForCC` :
   - Retire de `@(GCCProject)` les chemins qui n'existent pas (en émettant des avertissements).
   - Si `RuntimeIdentifier` est défini et qu'un sous-dossier d'architecture correspondant existe (par exemple `x64`), le dossier est remplacé par ce sous-dossier.
   - Journalise la liste finale des répertoires de projets C.
3. `BuildCC` :
   - S'assure que `CCOutputPath` (`$(IntermediateOutputPath)/cosmos/cobj/`) existe.
   - Appelle `CCBuildTask` une seule fois, avec tous les fichiers `*.c` des répertoires de `@(GCCProject)` (sans récursion).
   - Chaque fichier est compilé séparément en un objet nommé `<name>-<sha1>.(obj|o)`, dont l'empreinte est calculée à partir du contenu du fichier et des options de compilation ; l'extension est `.obj` sous Windows et `.o` ailleurs.
   - Un objet qui existe déjà sous son nom est conservé, et les objets qu'aucun fichier ne produit plus sont supprimés.
4. `CleanCC` supprime le répertoire `cosmos/cobj` pendant `Clean`.

---

<a id="outputs"></a>

## Sorties

- Fichiers objets dans `$(IntermediateOutputPath)/cosmos/cobj/`, nommés `<sourceName>-<sha1>.(obj|o)`.

---

<a id="related-components"></a>

## Composants associés

- [`Cosmos.Build.CC`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.CC)
