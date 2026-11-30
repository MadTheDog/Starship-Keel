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

Prerequisites accept namespaced mod nodes and exact stock research enum names prefixed with `stock:`. Declare nodes in dependent plugin Awake. The resource-ready callback closes registration after plugins have loaded. Keel validates dependencies when the solo character opens its research graph.

Both item consumption and hardware analysis accept delivered samples. `TryFeedFromStorage(placement, nodeKey, itemKey, maximum, out result)` takes up to the outstanding requirement from a matching stack in a live stock research station or a selected storage block. The caller selects the active node and tick cadence. The native port resolves registered item keys and stock crafting-part prefab IDs. Use `TryFeedItem` for a mod-owned inventory, debit exactly `AcceptedQuantity`, and preserve the stack on refusal. A completed level invokes the registered callback after the research write succeeds. Repeatable nodes accept further deliveries up to `maxLevel`.

Use `gatedSchematicKeys` for Keel recipe keys, `gatedStockSchematicIds` for native schematic IDs, and `gatedBrickKeys` for a managed brick key or `stock:<brickId>`. In solo survival, a locked brick gates its recipes and the player's native placement check. The stock schematic lookup continues to apply its own prerequisites. Creative mode keeps its normal availability. Query mod nodes with `IsUnlocked(key, minLevel)` or `GetProgress(key)`.

Each managed profile keeps separate `research-state-<save lineage>.json` files for its character and world seed. Keep these files with the matching save backup. Reads validate lineage and the document before installing progress. Keel holds an exclusive per-save lock and replaces the completed file atomically. If a file is unreadable or malformed, declared gates stay closed for that character. A failed write rolls back the feed and returns zero accepted items. Per-profile files from unpublished prototypes have no character identity and require a manually established destination before migration.
