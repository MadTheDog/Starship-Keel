# Keel functional blocks

This API is available in Starship Keel 0.1.2. It was tested on the Windows x64 Mono player on Steam build **26451593 / 26w45a**, Unity 6000.6.6f1. Keel validates the native contracts at startup and records the build identity for diagnostics.

## Declare a block

Reference `Sevo.Framework.Sdk.dll` and `Sevo.Framework.Runtime.dll` from the [Keel release](https://github.com/MadTheDog/Starship-Keel/releases/tag/v0.1.2). Declare a minimum BepInEx dependency of `0.1.2` on `Sevo.Framework.Runtime.Plugin.Id`. Register during the dependent plugin's `Awake`.

```csharp
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;
using VoxelEngine;

ContentRegistration.RegisterFunctionalBlock(
    "example.signal-lamp", "indicator", 1, "Signal Indicator",
    () => TabHull.HULL_A,
    context => new IndicatorBehavior(context));
```

`IndicatorBehavior` derives from `FunctionalBlockBehavior`. The factory creates one behavior per placement. Use `OnSpawn()` to initialize it, `OnLoad()` for a restored placement, `OnSustainedInput(bool enabled)` to receive held input changes, and `OnDespawn()` to release owned resources. Restored placements receive `OnSpawn()` before `OnLoad()`. A placement starts off. An active placement receives `false` before cleanup. If a callback throws, Keel stops that placement and logs its content key.

Use `context.TryGetPlacement(out BrickCoord placement)` on the game thread to resolve the current grid, position, orientation and scale. A false result means that the context has expired or the placement is unavailable. Keep physics and rendering in the mod's own verified update path and use the callback to maintain its enabled state.

Keel stores the assigned numeric brick ID under `ownerId:localName` in the managed profile. Keep the same key and revision when switching from the 0.1.1 preview registration method to `RegisterFunctionalBlock` with equivalent geometry and behavior. Use a new key when replacing an ordinary brick with a command block. A removed definition retains its reservation so another mod cannot inherit that ID.

## Model and logic

The mod chooses an existing native brick using a read-only selector. Keel calls it after the stock resource pass and before reserving content IDs. Keel can reuse single meshes with a static collider and baked materials, along with their placement facing, grid limits and resize settings. Stock templates with compound or repeated shapes, dynamic colliders or materials, and transport templates are outside this API's current contract. A failed selector or an incompatible template skips that definition and logs its content key and reason. The mod owns the effect, rendering, physics, and configuration.

Each block accepts one directly linked stock Switch or Event Gate on the same entity. Set the Event Gate to **Input Signal / Toggle** with a compatible native event source, such as the Yoke's primary fire input. High enables the behavior. Low, unlinking or rebinding the gate disables it. Pulse, numeric and fire-group output modes do not drive the sustained input. After load, a linked Event Gate must deliver low before it can enable the placement. A player can also reconnect the output link. Restored Switch links wait for a fresh state transition.

The managed resource pass reuses baked stock materials after the normal stock pass. This preserves the native material cursor and keeps existing assigned IDs stable. Keel reports shared input and resource capabilities in `runtime-status.json`. The resource-ready report concerns resource initialization only.

## Custom visuals, compound colliders, and grid/resize options

Pass a `FunctionalBlockOptions` instance to `ContentRegistration.RegisterFunctionalBlock(...)` or `ContentRegistration.RegisterBlock(...)` (for ordinary non-command blocks) to opt into:

- **Custom render meshes & `VoxelVisualMaterial` palettes (`BlockVisualDefinition`):** Reuses Keel's validated render mesh substitution, UV material slot encoding, expanded BC3 atlas, native Paint Tool support (`PaintMode.on`), emissive surfaces (`AlphaMode.glowDiffuse`), and automatic baked-material fallback when custom atlases are unavailable. Supply `renderEnvelope` for multi-meter silhouettes larger than the stock template's default bounds.
- **Compound `SubShape[]` colliders (`CompoundColliderDefinition` / `CompoundColliderSubShape`):** Declare up to 16 validated stock `ColliderShapeCommon.Shape` primitives with finite positive bounds and optional `boundsOverride` / `boundsCulling`. The default collider envelope encloses the declared primitives. For a single primitive, `boundsOverride` must match its bounds because the native constructor takes the root shape and bounds as its final collision geometry. For multiple primitives, an explicit envelope must contain every part. Keel checks free native collider rows before loading, then verifies each published row's shape, bounds, collision flag, and links against the declaration.
- **Grid & resize bounds (`BlockGridOptions` / `BlockResizeOptions`):** Configure fixed `gridLevel` / `minGridSize` / `maxGridSize` and optional single-axis or biaxial resize bounds independently of the stock template.
- **Placement-only directional gizmos (`BlockPlacementGizmoOptions`):** Set `PlacementGizmo = new BlockPlacementGizmoOptions(forward: true, ...)` to enable Starship EVO's native `Brick.GizmoDisplayForward` / `Up` / `Right` / `Left` arrows while placing or previewing directional blocks (such as conveyors, pipes, thrusters, screens, or ports) without adding arrow geometry to the placed mesh. Validated under `functionalBlockVisuals`.

## Block visuals in Keel 0.2.6

Declare a minimum Keel dependency of `0.2.6` when using these additions. Existing 0.2.x constructors and registration overloads remain available. The options apply to both `RegisterBlock` and `RegisterFunctionalBlock`. Check the individual capabilities in `runtime-status.json` after launching an opted-in managed solo profile.

### Meshes and shared palettes

Each `BlockVisualDefinition` accepts up to 16,384 input vertices and 8,192 triangles, including each separately authored section. This accommodates multi-meter reactor housings and cargo cranes. Weapon attachments, receivers and their segments retain 4,096 vertices and 2,048 triangles. Use a single readable triangle submesh, finite positions inside the local envelope, unit normals and tangents with handedness ?1, normalized UV0, non-degenerate faces and one valid slot per triangle.

Declare up to 32 slots per visual. Every slot needs a supported static opaque baked fallback, even if unused. Only slots referenced by triangles allocate rows. Keel compacts the local indices and shares matching rows and diffuse/specular layer pairs across all staged visuals. Matching includes albedo content, surface data, effective paintability, emission and masking, and inherited stock row fields. A trim pack and a pipe family can each reuse one palette across dozens of shapes. For example, 75 blocks referencing the same 21 surfaces and equivalent stock rows need 21 layer pairs.

The session limit is the smaller of 256 and the device array limit minus the deeper stock atlas depth. A rejected palette releases its own additions and uses baked fallbacks. Keel checks every published row and all mips of each owned layer, including shared layers. See [material compatibility](KEEL-MATERIAL-COMPATIBILITY.md).

### Metallic and smoothness

```csharp
var trim = new VoxelVisualMaterial(0, new Color32(150, 155, 160, 255))
    .WithSurface(metallic: 220, smoothness: 170);
var panel = new VoxelVisualMaterial(0, albedo, paintable: true,
    emission: 160, useAlphaAsEmissionMask: true).WithSurfaceMap(surfaceMap);
```

`WithSurface(byte metallic, byte smoothness)` and `WithSurfaceMap(Texture2D map)` return a new `VoxelVisualMaterial`. The last call selects constants or a map. Read-only properties are `byte Metallic`, `byte Smoothness` and `Texture2D? SurfaceMap`. Defaults are 0, 0 and null. Use constants for polished armor trim or a brushed metal map for cockpit panels. Supply a readable linear data texture matching the stock atlas (256 ? 256 on the inspected build). Only mip-zero R and G participate. Map B and A are ignored.

| SPECULAR_TEX channel | Value before BC3 compression |
| --- | --- |
| R | Metallic, 0 dielectric to 255 metal |
| G | Smoothness, 0 rough to 255 smooth |
| B | Native paint mask, 255 when paintable and admitted, otherwise 0 |
| A | Glow strength, `(Emission * mask + 127) / 255`, where mask is albedo alpha if enabled, otherwise 255 |

On Steam build ID 27048763 / 26w49a, the installed D3D11 `Custom/Voxel` pixel shader samples the specular layer and uses R to blend dielectric reflectance (0.04) toward albedo. The reflection mip calculation uses 1 ? G as perceptual roughness. Native paint can modify the surface response. The table describes Keel?s static opaque and diffuse-glow modes.

### Fixed host and repeated sections

Set `FunctionalBlockOptions.RepeatVisual` to a `BlockRepeatVisualOptions` instance. Omission preserves ordinary stretching. The constructor is `BlockRepeatVisualOptions(string repeatLocalName, Func<BlockVisualDefinition?> selectRepeatVisual, int repeatStart = 1, int repeatEndOffset = 0)`. Its read-only properties are `RepeatLocalName`, `SelectRepeatVisual`, `RepeatStart` and `RepeatEndOffset`.

```csharp
// Both visual factories return a BlockVisualDefinition in the same one-bay local coordinates.
var bay = new Bounds(new Vector3(0, 0.5f, 0), new Vector3(2, 1, 1));
var options = new FunctionalBlockOptions
{
    SelectVisual = MakeBase,
    RepeatVisual = new BlockRepeatVisualOptions("rack_bay", MakeBay),
    Collider = new CompoundColliderDefinition(new[] {
        new CompoundColliderSubShape(Manager.ColliderShapeCommon.Shape.box, bay)
    }),
    Grid = new BlockGridOptions(3, 3, 3, false,
        new BlockResizeOptions(true, vertical: true, maxScaleY: 15, unit: 1f))
};
ContentRegistration.RegisterBlock("example.storage", "rack", 1, "Cargo Rack",
    () => TabHull.HULL_A, options);
```

For a 2 ? 1 ? 1 m base stretched to 4 m, the packed Y extension is 3. The base remains at Y = 0?1 m. Three unscaled sections occupy 1?2, 2?3 and 3?4 m. The host box covers 2 ? 4 ? 1 m. Use the same pattern for extendable solar arrays, flanged pipes or catwalks. Author the bay at the base origin. Keel applies the step before native rotation. A render envelope alone does not change collision geometry.

- Use one free local X, Y or Z resize axis with a maximum of 1?15 extension steps, unit collision scale and a step that maps to whole studs at every supported grid level. Set vertical mode for Y. Multi-axis and linked scaling are unsupported for repeat hosts.
- The inclusive range is `RepeatStart..extension + RepeatEndOffset`. Start is 1?15 and end offset is ?14 through 0. The first section must be reachable at maximum scale. Skipped bays leave space inside the host collider.
- Give the section a permanent, distinct local key. Keel reserves the hidden ID before the visible host. Only the host appears in the Codex. Keep keys, axis and section layout stable for saved instances. Existing placements do not gain missing children on load.
- Native placement uses local Y and the single-ID clipboard path normally starts at zero. For opted-in hosts Keel corrects the range and direction and selects the owned definition during recursive render updates. The GPU record gets a copy with zero extension. Physics and saved data retain the original scale. The native single-transform preview shows the base only.
- An incompatible `blockRepeats` audit or missing section visual skips that registration with a diagnostic. Stock bricks and weapon receiver registrations keep their own contracts.

The 0.2.6 automated checks cover managed math and native IL contracts. A separate x64 Mono fixture used an identity rotation and synthetic host bindings to check clipboard positions, scale submission and collision bounds. Verify Codex discovery, placement, paint, actual GPU rendering, copy/paste, removal and save reload in a disposable game profile before shipping a mod.

## Test in an isolated profile

Launch the disposable lab through a managed Uplink ticket with `SEVO_KEEL_EXPERIMENTAL_FUNCTIONAL=1`, or enable `[Experimental] EnableFunctionalBlocks` in `local.sevo.modplatform.cfg` for the lab. Either enables experimental content in that managed session. In audit mode, Keel collects declarations without assigning IDs or creating blocks.

The earlier functional lab probe passed on the target build in a rendered creative-solo session. It covered two caller-selected templates, isolated rejection of an unsupported template, native placement, Switch and Event Gate input, in-memory reconstruction, and cleanup. Keep experimental registration scoped to managed disposable solo profiles. Disk saves across processes, Event Gate save restoration, blueprints, and multiplayer need separate acceptance tests.
