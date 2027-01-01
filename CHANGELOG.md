# Starship Keel changelog

## 0.2.18 (unreleased)

- Add opt-in [grid services](docs/KEEL-GRID-SERVICES.md) for power producers, buffers, always-on drains, heat and shields. Mods using the new APIs require Keel 0.2.18.
- Add functional block health and destruction callbacks. Server repair policies can charge resources, limit each hit or veto a pulse. A pulse can still cross a hull threshold.
- Allow mods to veto automatic recovery while repairs continue. Explicit server recovery checks hull integrity and stock eligibility, then sends the transition to ready clients.
- Add namespaced Mirror messages, read-only power and heat telemetry, and multiplayer server destruction notifications. Wreck claims, functional inputs and storage transfers retain solo restrictions.
- Update gathering, pickup, mining, density and scanner contracts for Steam build ID 27825896 / 26w53a while preserving previously recognized overloads.
- The clean Release build passed with 913 automated checks, including 41 grid checks. In-game and multiplayer validation remain pending.

## 0.2.17

- Preserve dynamic native material slots selected through `VoxelVisualMaterial.FromTemplateSlot`. Custom material fallbacks still require a supported baked slot.

## 0.2.16

- Add `VoxelVisualMaterial.FromTemplateSlot` so mods can reuse a stock template's material directly.

## 0.2.15

- Add verified compatibility with Starship EVO **Steam build ID 27825896 / 26w53a** (`experimental`, Unity `6000.6.6f1`, `Assembly-CSharp.dll` MVID `2c0f3767-4d19-4154-89a8-f5557d35ce33`) while retaining compatibility with **Steam build ID 27048763 / 26w49a** (`experimental`, Unity `6000.6.6f1`):
  - Update `ContractAudit.Items` (`nativeItems`, `itemVisuals`, `tintedItemSurface`, `customItemMaterials`) to accept `26w53a`'s parameterless `ItemInstanceData.CanBePickedUp()` and `CanBePickedUp(NativeArray<PrefabData>)` overloads alongside `26w49a`'s `(StorageContext)` signature.
  - Update `ContractAudit.DynamicVisuals` (`dynamicBlockLights`, `blockParticles`) to accept `26w53a`'s 6-parameter `LightRendererResources.RegisterLight` and 3-parameter `ParticleInstanceData.GetId` overloads alongside `26w49a` signatures.
  - Update `ContractAudit.Gathering` (`gatheringHooks`) to accept `26w53a`'s 2-parameter `ItemInstanceCommon.IsMineableWorldProp(WorldItemType, int)` alongside `26w49a`.
  - Stock terrain table note: `26w53a` added a new stock terrain material at slot `55`, so `terrainMaterialRegistration` safely retains the stock table if an older `26w49a` profile persisted a mod ore at slot `55` (fresh profiles allocate cleanly from slot `56+`).
  - Optional `terrainMiningDrops` / `terrainDepositScanner` note: `26w53a` refactored `OctreeNodeResources.CheckIfDropRock` into `RollMiningDrops`; Keel safely disables those optional hooks without blocking any other capability.

## 0.2.11

- `FunctionalBlockOptions` / `FunctionalBlockContext`: add opt-in `NativeStorageType` (`ItemStorageType?`) and `NativeStorageCapacity` (`float`, default `4000f`) on `FunctionalBlockOptions` plus `FunctionalBlockContext.TryGetStorageId(out int storageId)`. Managed functional blocks that opt in instantiate a `StorageCommandBrick<T>` subclass exposing `GetItemStorageId`/`GetItemStorageType`, allocate a native `StorageContainerData`, and register/unregister with `StorageConnectionLogic.OnBrickAdded`/`OnBrickRemoved` so stock and modded conveyor tubes physically connect to any flat surface of the block with native flanges and connection lights.

## 0.2.10

- `ItemVisualDefinition` / `ItemVisualResources`: add `ItemSurfaceMode.CustomMaterials`, `ItemVisualMaterial` (solid color or readable 256x256 albedo texture, optional tint multiplier, metallic, smoothness, emission, alpha-masked emission, and optional normal map defaulting to a flat tangent-space normal), and `ContractAudit.EvaluateCustomItemMaterials`. Expands `WORLD_PROPS_DIFFUSE_TEX`, `WORLD_PROPS_NORMAL_TEX`, and `WORLD_PROPS_SPECULAR_TEX` once per session using `Graphics.CopyTexture` with material deduplication and applies a shared flat normal slice to `TintedSmooth` items so stock ingot normal maps no longer distort custom item meshes.
- `StorageConnectorRegistration`: add `CustomStorageConnectorOptions` and `RegisterCustomConnector` for multi-port (1..6) custom-geometry native `BrickPipe` connectors with optional `AddToTemplateMultiShapes` and a `StorageConnectionLogic.SetColor` guard skipping zero `pixelDataId` writes.

## 0.2.9

- `InteractiveDisplayService`: detect the thinnest brick-local axis of the resized `CommandDisplay` mesh (`+Y` for horizontal/rotated `SCREEN_FLAT` panels, `+X` for X-thin panels, `+Z` for upright wall monitors like `SCREEN_LARGE` / `SCREEN_MEDIUM`) so linked interactive touchscreens map cleanly onto every native display shape. Select `480x270` canvas resolution for panels wider than `1.2 m` or taller than `1.0 m`.

## 0.2.8

- `BlockInspectionService`: strip missing `<sprite=-1>` tokens and ensure newline separation before `Status:` / `<size=...>` lines in `UI_BrickGizmoDisplay.SetText`; add reusable `GetLinkedTargets(ICommand)` and `GetLinkedSources(ICommand)` Link Tool traversal helpers.
- `FunctionalBlock`: permit functional-to-functional Link Tool connections when `PhysicalWiringService` is available so controllers and smart blocks can wire directly into one another.
- `InteractiveDisplayService`: fix viewer-facing quad winding/orientation (`LookRotation(-worldNormal, up)` + `Vector3.back * 0.008f` + `[0, 3, 2, 0, 2, 1]`), use `Sprites/Default` as primary unlit shader, unbind removed auto-resolved displays cleanly, scale canvas resolution (`480x270` on wide/multi-block screens), and extend bitmap font symbols.

## 0.2.7

- Add `BlockInspectionService`, `BlockInspectionReport`, `IBlockInspectionProvider`, and `IBlockDeviceFieldProvider` with per-feature `blockInspection` audit so both Keel functional blocks (`Command.GetGizmo`) and native/command blocks (`RegisterInspector` via `UI_BrickGizmoDisplay` / `ActionLink`) can publish Link Tool telemetry, metrics, checklists, and device fields.
- Expand physical wiring (`physicalWiring` audit, `PhysicalWiringService`): add optional `OnPulseInput()`, `OnAnalogInput(float)`, and `OnManualActivate(float, float, float)` on `FunctionalBlockBehavior`; add `AllowMultipleInputs` and `AllowManualActivation` on `FunctionalBlockOptions`; accept `CommandButton` and `CommandManualController` links; implement `ICommandDisplayableStateSource` on `KeelLogicOutputCommand` and allow linking to `CommandGauge`, `CommandIndicator`, and `CommandDisplay`.
- Add `StorageTransportPipeline` (`storageTransportPipeline` audit, opt-in via `EnableStorageTransportPipeline` / `SEVO_KEEL_EXPERIMENTAL_STORAGE_TRANSPORT=1`) over the single-caller `StorageJobs.ScheduleFromGraph(JobHandle)` entry point with safe fallback to stock Burst `TransferJob`.
- Add `InteractiveDisplayService` (`interactiveDisplays` audit) and software-rasterized `InteractiveDisplayCanvas` for linked native `CommandDisplay` screens with crosshair `[F]` touch input (adapted from JustNeutral0/StarshipEVO-EvoCore, MIT License; see `THIRD-PARTY-NOTICES.md`).

## 0.2.6

- Share custom voxel rows and paired atlas layers across visuals. Only triangle-referenced slots consume the session budget of up to 256 extra layers per atlas.
- Add optional metallic and smoothness bytes or a readable RG surface map. Existing constructors retain zero for both channels.
- Raise ordinary and functional block meshes and their repeat sections to 16,384 input vertices and 8,192 triangles per visual. Weapon visuals keep their original limits.
- Add fixed-size repeat sections for single-axis managed blocks. The host owns the stretched collider and a separate hidden key identifies the section. See the [functional guide](docs/KEEL-FUNCTIONAL.md) for placement, preview and compatibility limits.
- Add optional `FunctionalBlockOptions.PlacementGizmo` (`BlockPlacementGizmoOptions`) to opt managed blocks into native placement-only directional gizmo arrows (`Forward`, `Up`, `Right`, `Left`).
- Support vanilla stock ores (`stock:ore:<iron|copper|coal|gold|silver|cobalt>`), ingots (`stock:ingot:<iron|copper|gold|silver|cobalt|silicon>`), and crystal `WorldPropId` items in `MachineItemStack` / `NativeMachinePort` (matching any stock ore rock variant in cargo and conveyor requests).
- Add an 8-parameter `ItemDefinition` constructor overload accepting `ItemVisualDefinition` for contextual `WorldItemType.ore` / `ingot` items, and apply custom item tints to contextual ore/ingot visuals in `ItemVisualResources`.
- Add `ItemSurfaceMode.TintedSmooth` borrowing the opaque smooth metallic `WorldPropId.ingot` donor surface for manufactured, crystal, canister, and electronic custom item meshes (leaving rocky `ItemSurfaceMode.Tinted` for raw stone/ore chunks).
- Add `ContentRegistration.RegisterVisualPart`, `DynamicBlockVisualService` (animated child `SkyTransformData` GPU-compiled sub-parts, Codex `ItemPreview` resting-part attachments, deferred dynamic point lights via `LightRendererResources`, and native GPU particle loops/bursts via `ParticleInstanceData`), and independent per-feature contract audits (`dynamicBlockVisuals`, `dynamicBlockLights`, `blockParticles`).

## 0.2.5

- Skip idle atmosphere polling once registration closes with no observers. Scan lifecycle calls without allocating an object per instruction.
- Test the region damage tree and legacy save queue separately, including missing save and replay calls and both terrain lattice sizes.

## 0.2.4

- Add managed research and schematic gates, multi-input/output machine recipes and assembly modifiers, and save-scoped resource survey state.
- Support custom visual meshes, palettes, and declared collider primitives on compatible managed blocks. Reserve legacy fixed brick IDs during allocation and retain existing saved mappings and tombstones.
- Recognize the 26w48a Creative inventory action path when auditing item Codex entries.

- Add reusable client services for paint tools and palettes (`PaintToolService`, `PaintColor32`, `PaintPaletteDefinition`), native Settings → Controls keybinds (`KeybindService`), native modal menu focus ownership (`ModalMenuService`), and ship piloting targeting & F-menu contextual actions (`ShipInteractionService`) with per-feature contract audits (`paintTools`, `keybinds`, `modalMenus`, `shipInteraction`) and unit tests. See [KEEL-PAINT-AND-UI.md](docs/KEEL-PAINT-AND-UI.md).
- Add opt-in Passive / Free-Pivot Joint Mode (`PassivePivotService`) for rotors and hinges and Two-Body Articulated Hitch Service (`ArticulatedHitchService`) with per-feature contract audits (`passivePivots`, `articulatedHitches`). See [KEEL-PASSIVE-JOINTS.md](docs/KEEL-PASSIVE-JOINTS.md).
- Add compatibility with Starship EVO **Steam build 27048763 / 26w49a** while retaining compatibility with **26882366 / 26w48a** and **26451593 / 26w45a**:
  - Replace hardcoded terrain chunk density constants (`20 / 10 / 8000`) with runtime and Cecil discovery (`TerrainDensityLayout` / `ReadTerrainDensityLayout`) so compiled IL adapts automatically to native `OctreeNodeData` lattice dimensions (`16 / 8 / 4096` on 26w49a, `20 / 10 / 8000` on 26w48a/26w45a).
  - Discover the native render culling struct (`RenderableCullingData` / `RenderData`) and culling buffer (`RenderableCullingBuffer` / `BrickCullingBuffer`) dynamically in `ContractAudit.AttachmentVisuals` and `ContractAudit.ModularReceiverRendering`, and update `ReceiverModularRendering` for `RenderableCullingData` and `Brick.RegisterRenderData(..., bool checkFrame)`.
  - Support the 26w49a octree region/damage-tree terrain edit persistence (`OctreeNodeResources.AccumulateDamage`, `RecordMiningDamage`, `RefreshMiningDamage`, `ApplyTerrainEdits`, `MarkAsteroidWithSaveData`, `PropNodeItems.RemoveGrassAndPlants` returning `bool`) alongside the legacy chunk-save queue.
  - Support 26w49a async readback publication (`DensityComputeJob.CompleteDensityReadback`), 1-parameter `DensityComputeJob.Dispatch(JobNodeData)`, 2-parameter `OctreeNodeJobs.OnComputeGeoJobFinished(Job_GeoCompute, float)`, 7-parameter `StorageConnectionLogic.SetConnector(..., bool checkFrame)`, and `OctreeNodeData.hasSavedProps`.
- Use `AccessTools.StructFieldRefAccess` for `CrusherCommandData` and `FurnaceCommandData` slot ID fields in `MachineNativeState` so `Sevo.Framework.Runtime` builds cleanly against Steam builds 26882366 / 26w48a and 27048763 / 26w49a while keeping 0.2.x compatibility.

## 0.2.3

- Add an experimental station buy-price hook for mods that sell inventory items to NPC stations. Existing markets keep their stock pricing unless one declaration supplies a quote.
- Add experimental station stock and kiosk access, service actions, patrol pools, custom mission boards and save tags, faction definitions and reputation, orbital points, surface buildings, and generated POI loot.
- Use `Release.Large-change.Minor-change` versioning. The station buy-price hook adds an API within the 0.2 compatibility series.
- Includes the previously unpublished 0.2.2 work on atmosphere sampling and forces, terrain anchors, persistent waypoints and Orrery integration, stock terrain wreck claiming, connected rails, and asteroid terrain editing. See the 0.2.2 development record for verification limits.
- The station and site hooks passed contract checks and installed together at startup on Steam build 26451593 / 26w45a. In-world transactions, generated sites and fresh-process reload remain unverified. Surface sites use native terrain buildings. Full native station behavior on those sites is still open.

## 0.2.1

- Add experimental deterministic custom deposits on fresh planet and asteroid terrain using registered material identities.
- Add experimental stock-backed native ore and ingot registration with contextual material identity and save validation.

- Add high-contrast scanner badges for admitted resident deposits and preserve native sample highlights for ore-backed materials on a stock pulse.
- List registered item identities under native Codex Bricks → Crafting, with stock Creative hotbar interaction.

- Honor native terrain mining scale ranges for replacement drops.
- Support optional compact material symbols in native ore and ingot slots.

- Add independent stock terrain art selection and diffuse tint for registered material identities.

## 0.2.0

- Added opt-in rocky-body environment declarations and bounded planet and ring-asteroid generation parameters.
- Added experimental terrain texture overrides that preserve stock material IDs and atlas layers.
- Added an experimental celestial layout provider for targeted radius and orbit overrides and append-only rocky planets and moons. Native mission and point-of-interest lookups resolve the same body IDs.
- Added experimental terrain material registration with optional custom layers, deterministic material remaps, and material-to-item mining drop bindings.
- Added a bounded custom ore discovery feed for accepted stock scanner pulses.
- Added a read-only galaxy catalog planner and native-format preview for mod-supplied candidates.
- Added opt-in galaxy publication for a dedicated solo save root, with native map and gate data and a persistent catalog identity check before stock character entry.
- Added experimental native storage connectors, temporary hose links, and audited Mag-Lock and seat variants.
- Added experimental context actions, cargo views, seated pose targets, dismount poses, and solo player-owned grid recovery.
- Added an experimental [wreck claim hook](docs/KEEL-WRECK-CLAIM.md) for mod-owned, pilotless transient NPC wrecks in solo Creative and Survival. Keel stages a recovery journal and transfers the defeated ship to the local player with its original persistent ID.
- Added experimental native surface queries, bounded terrain edits, block assemblies, shipyard requirements, and machine work-rate modifiers.
- Added experimental grid physics timing and force application and fixed-facing slider path providers.
- Added experimental HUD markers, native target selection, and Event Gate output publication for declared functional blocks.
- Released Keel logic outputs now detach their native Event Gate jobs while preserving the pulse edge bit.
- Added opt-in grid attachment and release requests through stock Mag-Lock acquisition.
- Added an opt-in read-only observer for authoritative gameplay grid destruction.
- Added experimental local vehicle assistance and bounded native waypoint approach leases, with manual input precedence.
- Added an opt-in sublight input lease for the local player's last piloted ship after stock exit completes.
- Added a separate acquisition method for earlier piloted, locally owned ships within 250 m that retain their native flight controls. A two-ship fixture verified native movement on the earlier ship while it remained unoccupied.
- Added an opt-in sublight lease for nearby powered ships whose stock flight controls have never been initialized by a pilot. Mods provide the input. Keel applies native force and torque without occupying the seat.
- Added an opt-in local camera-follow lease for a loaded grid, with stock action suppression until the ordinary view returns.
- Detect native definitions occupying inactive managed brick IDs during admission and resource checks.
- Added a separate HoverRail guide sample and geometry checks.
- Added opt-in planet and moon material bands relative to the native nominal body radius.
- Added read-only galaxy catalog checks for installed asset references, loaded aliases, and selected save identity.
- Added opt-in solo flush placement of registered item fittings against stock cargo faces. The build cursor can target the seam between two touching cargo units in Creative and Survival. Survival charges the native hotbar after the placement recheck, so an occupied seam leaves the inventory intact.
- Added opt-in selectable pass-through geometry for stock-backed item and fluid fittings and passive hull shapes. Native placement overlap, targeting, and conveyor routing remain available.
- Keep the expanded attachment specular atlas alive across stock world loading so native blocks and mod-authored palettes retain their specular and emission data.
- Reproduced stock glow on a fixed native camera by removing only the specular binding. The Direct3D 11 draw then used a one-layer fallback. With the retained atlas, stock emission matched the stock specular control in the sampled pipe, furnace, and reactor regions.
- Added depth bands against a deterministic, mod-supplied surface for fresh solid planet and moon samples.
- Verified a bounded stock terrain survey reproduced its canonical density after restart and applied depth bands across two terrain detail levels.
- Verified native terrain atlas replacement at GPU mips 0 and 4. The separate starter-planet color bake retained identical coarse face textures.
- Verified that a flush cargo fitting and its bidirectional routes survived stock character reload, then transferred items after reopening.
- Verified that the native movement capsule passes through a selectable fitting and is stopped by a solid cargo control. The separate cargo inventories and their item routes survived a fresh-process reload.
- Verified live Arc Furnace module changes against stock progress. The opt-in module doubled the rate, removal restored the stock rate, and both batches completed with the expected output.
- Verified a clear custom seat exit, stock fallback for an obstructed exit, and unchanged exit behavior on an unrelated seat.
- Verified seated foot targets reach the native Animator alongside stock yoke hand targets and clear on exit.
- Verified native cargo opening through a fresh context action and rejection of a stale action. Verified a cornering slider stops at an obstacle and resumes after its removal.
- Verified native shipyard eligibility follows assembly presence, and a short stock waypoint approach releases at the requested boundary.
- Verified public terrain and nominal ocean queries against native ray results, including explicit water inclusion and exclusion.
- Verified native HUD marker movement and cleanup and selection of a separate tracked contact.
- Verified simultaneous camera follow and sublight input, then stock pilot re-entry, exit and exact grid cleanup.
- Verified native destination loading and fresh-process character reload reproduce the same appended planet and moon layout.
- Verified a stock ship under native thrust crossed a published galaxy gate route, cleared the generated destination gate, and saved the destination star.
- Verified that stock Survival character creation publishes an authored galaxy catalog and resolves its gate route in both directions. The native save retained the Survival mode.
- Verified a disposable ordinary NPC wreck handoff. The test retired its source and restored a single player-owned wreck with the same persistent ID and defeat state after a fresh-process reload.
- Verified recovery from a deliberate stop after removing an ordinary NPC wreck in Survival. A new process restored the staged wreck and a third launch found exactly one live wreck and one stock save entry with the original identity.
- Verified the public wreck claim hook in Creative and Survival. It rejected duplicate requests, and a fresh stock load in each mode found one locally owned defeated wreck with the original ID. A separate Survival run resumed a pending public claim after restart and confirmed the replacement on a further stock reload.

### Current limits

- Galaxy publication is solo-only and requires a dedicated marked save root. Gate transit was verified in one direction.
- Surface depth uses a supplied or surveyed field. Keel does not infer a global stock height field from streamed terrain.
- Camera follow and sublight control support a loaded ship within the documented local-player bounds. Full remote cockpit control is a separate capability.
- Wreck claiming currently covers caller-owned transient NPC sources. Stock terrain wrecks have an independent respawn lifecycle.

## 0.1.9

- Validate Keel-owned material rows and texture mip contents so compatible atlas extensions can coexist with custom attachments.
- Preserve stock initialization after a material conflict and block stock world entry with a diagnostic naming the affected content.
- Document [custom block and texture authoring requirements](docs/KEEL-MATERIAL-COMPATIBILITY.md).
- Known limitation: with EvoCore 0.9.53 and Tractor Beam 0.3.6, the world can load but the Lua Computer can show the wrong main texture.

## 0.1.8 candidate

- Added an opt-in item representation for caller-owned meshes, tint through the stock item material, and separate box colliders. The native 3D inventory preview and dropped item use the same representation.
- Added a selectable tint-responsive native surface for registered items. Mods can give a shared mesh distinct colors in the stock inventory and world render paths.
- Added opt-in exact-item processing recipes for the stock Crusher and Arc Furnace. Recipes use native machine power, output storage, and conveyor requests.

## 0.1.7 preview

- Added opt-in registration of distinct, namespaced crafting items backed by validated stock assets. Mods can use registered items as native crafting inputs or outputs.
- Added opt-in gathering rules that award registered items when selected mineable world props break and emit stock loot.
- Documented how mods can give their blocks survival recipes through the existing recipe API. Added a native assembler picker probe for a mod-owned block.
- The item and gathering preview is for disposable solo profiles. Stock crusher, furnace, and crucible recipe routing requires separate native integration.

## 0.1.6

- Added an experimental recipe registration API for player inventory crafting, crafting benches, and assemblers. Recipes use persistent namespaced IDs and publish into the game’s managed and native tables.
- Added experimental fluid definitions and post-job tank access for mod-owned producers and consumers. Compatible stock tanks and pipes carry the assigned fluid IDs.
- Added opt-in rules for existing planet and asteroid ore slots, visual overrides for existing named terrain materials, and immutable snapshots of native ore scanner groups.
- Added capability-specific contract checks, profile ID maps for recipes and fluids, and separate sample plugins. Each capability starts disabled.
- Stock furnace and crucible recipes, new native terrain slots and scanner symbols, and new fluid behavior for existing stock machines require further game integration. This preview targets disposable solo profiles.

## [0.1.5](https://github.com/MadTheDog/Starship-Keel/releases/tag/v0.1.5)

- Added named native Codex category selection for managed hulls, functional blocks, receivers, and attachments. The solo lab verified visible entries in Weapons, Construction, and Interior, default-category fallback, and hidden owned repeats.
- Fixed the half-bay offset in modular receivers. Centered section meshes, previews, and renderer culling bounds now align with the native bay and socket.
- Added mod-owned solid colors and albedo textures for custom attachment visuals, with optional colored glow and per-material stock paint.
- Added independent native placement and item-preview paint defaults for accepted custom visuals. Saved bricks retain their player-applied colors.
- Added custom receiver host meshes and separately identified repeat meshes. The opt-in modular layout renders one full section at each native repeat position while preserving stock collision, resize rules, and attachment sockets.
- Modular receivers retain the saved IDs of older stock repeat records and use a renderer-only substitution for their section geometry. Rejected section meshes fall back to stock visuals under the same registered IDs.
- Verified single and stretched placements, section culling, saved paint, repeat reconstruction, and stock fallback in the solo lab on Steam build 26451593 / 26w45a.

## [0.1.4](https://github.com/MadTheDog/Starship-Keel/releases/tag/v0.1.4)

- Added generic receiver and addon registration for native weapon side slots on vertically stretched stock templates. Mods declare compatible addon keys and read live slot snapshots with the installed attachment's key and placement.
- Added an optional custom render mesh with per-triangle baked materials. Keel preserves the selected stock collider, placement bounds, and content key. A rejected custom visual falls back to the stock template.
- Added independent checks for native attachment placement, lifecycle, mesh layout, and material packing. A changed visual contract can fall back to the stock visual while the attachment remains registered.
- Verified native placement, custom visuals and stock fallback, in-memory reconstruction, cleanup, registry continuity, and coexistence with Hull Filler's native registration on Steam build 26451593 / 26w45a.
- Confirmed all five Tractor Beam 0.3.0 upgrade meshes loaded through the native renderer and Codex preview with stock collider bounds. Tractor Beam's live mounting and towing checks remain pending.

## [0.1.2](https://github.com/MadTheDog/Starship-Keel/releases/tag/v0.1.2)

- Added experimental functional-block registration using mod-selected native templates.
- Added placement, load, sustained input, and cleanup callbacks. Stock Switch and Event Gate Toggle links can drive functional blocks in solo play.
- Reused validated stock materials without advancing the game's material cursor. Keel skips unsupported templates individually.
- Verified two templates, rejection of an unsupported template, placement, held input, in-memory reconstruction, and cleanup on Steam build 26451593 / 26w45a.

## [0.1.0](https://github.com/MadTheDog/Starship-Keel/releases/tag/v0.1.0)

- First prerelease. Added stable namespaced content IDs, persistent assignments, managed-profile audit and readiness, and experimental stock hull registration.
- Published the SDK and runtime ZIP and a BepInEx-layout ZIP for manual installation.
