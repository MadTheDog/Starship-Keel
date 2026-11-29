# Keel research nodes and schematic unlock gates

Opt-in capability (`[Experimental] EnableResearchUnlockGates` or `SEVO_KEEL_EXPERIMENTAL_RESEARCH_UNLOCK_GATES=1`) for registering namespaced research nodes and gating mod-registered or stock schematics behind structured progression.

## Declare research nodes

Register nodes during the dependent plugin's `Awake`:

```csharp
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;

ResearchRegistration.Register(
    new ResearchNodeDefinition(
        ownerId: "example.progression",
        localName: "advanced-smelting",
        displayName: "Advanced Smelting",
        description: "Unlocks multi-stage refining schematics.",
        requirements: new[]
        {
            new ResearchRequirement("example.progression:science-pack-1", 10, ResearchRequirementKind.ItemConsumption),
            new ResearchRequirement("example.progression:prototype-core", 1, ResearchRequirementKind.HardwareAnalysis)
        },
        prerequisiteKeys: new[] { "example.progression:basic-metallurgy" },
        gatedSchematicKeys: new[] { "example.progression:arc-refinery-recipe" },
        tier: 2),
    onCompleted: evt => Logger.LogInfo($"Completed {evt.Key} level {evt.CompletedLevel}/{evt.MaxLevel}"));
```

- **Prerequisites:** Reference other Keel research keys (`owner:local`) or stock research enum names via `"stock:<ResearchIdName>"`. Cyclic or missing Keel prerequisites are rejected at install time.
- **Requirements:** Declare one or more item/pack consumption (`ItemConsumption`) or hardware/item analysis (`HardwareAnalysis`) requirements using Keel item keys or `"stock:<prefabId>"`.
- **Repeatable nodes:** Pass `repeatable: true, maxLevel: N` to allow multi-tier repeatable progression.
- **Unlock gating:** In Survival mode, `ResearchCommon.IsSchematicAvailable(int)` returns `false` for any schematic gated by an incomplete Keel research node. Creative mode retains full schematic availability.
- **Feeding items & querying progress:** Mod-owned or stock research blocks call `ResearchRegistration.TryFeedItem(nodeKey, itemKey, quantity, out var result)`, `ResearchRegistration.IsUnlocked(nodeKey, minLevel)`, and `ResearchRegistration.GetProgress(nodeKey)`.
- **Persistence:** Progress is persisted atomically per managed profile in `research-state.json` using durable namespaced keys and profile lineage validation (no fragile numeric ID coupling).
