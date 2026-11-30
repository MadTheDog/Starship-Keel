# Starship Keel Paint, Keybind, and Modal Menu Services (0.2.4)

Keel 0.2.4 adds three reusable, opt-in client services validated by per-feature contract audits (`paintTools`, `keybinds`, and `modalMenus`). None of these services allocate content IDs or alter save schemas; they remain dormant unless a mod registers with them and degrade cleanly per capability if a future game update changes an underlying native contract.

## 1. Paint tools and palettes (`PaintToolService`)

Starship EVO stores full 24-bit RGB `Color32` paint values directly on bricks, world items, hotbar items, and network paint actions. `PaintToolService` exposes four reusable capabilities over that native paint pipeline:

- **Palette contributions (`RegisterPaletteProvider`)**: Register named `PaintPaletteDefinition` palettes (using engine-neutral `PaintColor32` from `Sevo.Framework.Sdk`). Whenever Starship EVO loads player palettes (`ItemPaint.LoadPlayerPaintPalette`), Keel appends each registered provider's palettes to both `ItemPaint.PaintPalettes` and `ItemPaint.CodexTabs`, making them natively available in **Codex → Paints** and the quick `PaintSelection` menu without overwriting the player's `PaintPalettes.xml`.
- **Paint quick-selection interception (`RegisterSelectionOpeningHandler`)**: Observe or cancel (`args.Cancel = true`) the stock quick paint menu when the player triggers `ActionPaint.PrimaryActionKeyDown` / `SecondaryActionKeyDown` while holding a paint item. `TryOpenVanillaPaintSelection` lets mods open the stock palette popup on demand.
- **Arbitrary RGB paint application (`TryApplyPaintColor` / `TryGetActivePaint`)**: Read the active paint tool color or apply any 24-bit `Color32` into the player's hotbar paint slot (reusing an existing paint slot or an empty hotbar slot without overwriting non-paint items) and sync `ActionPaint.color`.
- **Crosshair color sampling (`TrySampleAimedColor`)**: Sample the paint or bare material color of the brick or world item currently under the player's crosshair (`PlayerActions.hitDecal`).

### Distinct use cases

1. **Interactive color wheel & custom swatch manager**: Intercepts quick paint selection or binds a hotkey to let builders pick arbitrary HSV/RGB/Hex colors, sample colors from existing hulls, and publish user-saved swatches into **Codex → Paints**.
2. **Faction livery or theme pack**: Registers curated color palettes (e.g., industrial hazard, stealth hull, corporate liveries) into **Codex → Paints** with a few lines of code and no Harmony patches.
3. **Hull color inspector / re-painter**: Samples aimed brick colors with `TrySampleAimedColor` and applies matched or shifted colors with `TryApplyPaintColor`.

## 2. Native control keybinds (`KeybindService`)

`KeybindService.TryRegister(ownerId, localName, sectionTitle, actionLabel, defaultKey, out handle)` registers rebindable keys directly in Starship EVO's **Settings → Controls** menu with deduplicated section headers and native `keys.cfg` persistence. Mods poll `handle.IsDown`, `handle.IsHeld`, `handle.IsUp`, and read `handle.DisplayBinding`.

### Distinct use cases

1. **QoL / builder overlays**: Register hotkeys for a color wheel (`P`), eyedropper (`K`), or QoL control hub (`F8`).
2. **Simulation / camera / debug tools**: Register a debug console, camera bookmark cycle, or telemetry toggle directly inside native Controls instead of hardcoded keys.

## 3. Native modal menu ownership (`ModalMenuService`)

`ModalMenuService.TryAcquire(ownerId, menuName, out lease, blockActivate, allowMultiplayer)` coordinates custom overlay focus with Starship EVO's `PlayerState.SetInMenu`, cursor lock, camera look freeze, `BlockActivate`, and `PlayerActions.WasInWindows` handoff, ensuring at most one mod modal owns focus at a time and cleaning up safely on `lease.Release()` or plugin teardown.

### Distinct use cases

1. **Interactive color picker or radial palette**: Unlocks the cursor while preventing camera movement or accidental brick painting while dragging HSV controls.
2. **Ship telemetry, blueprint utility, or simulation control panel**: Safely hosts interactive IMGUI/uGUI panels without competing with stock Escape/pause menus or other mods.

## 4. Ship piloting targeting & contextual actions (`ShipInteractionService`)

`ShipInteractionService` exposes reusable, contract-audited capabilities for cockpit/piloting HUD mods (`shipInteraction` audit):

- **Crosshair target selection (`TryFindCrosshairTarget` / `TrySelectCrosshairTarget`)**: Scans live `HUD_TrackingWidgetResources.datas` (ships, grids, stations, wrecks, ground structures, fuel/gas clouds, ring habitats, waypoints, and warp targets) and selects the visible target closest to the player's crosshair without cycling through unrelated objects.
- **Native ship contextual F-menu actions (`GetNativeContextualActions`)**: Calls `TrackingData.BuildContextualMenu` dynamically for the piloted ship and selected target, returning clean labels paired with invokable delegates (Hailing, Contact Station/Fuel Hub, Request Landing Pad, Request Shipyard, Request Docking, Request Parking, Undock, Cancel Landing/Docking, Autopilot, Warp, Force Auto-Fire, and mission actions). Invocation rebuilds the menu and checks the ship, target identity, action method, position, and label. An action that has gone stale does nothing.
- **Piloting utilities, direct subsystem targeting, & keyboard flight during modals**: `TryOpenHolomap`, `TryGetSubsystemTarget`, `TrySetSubsystemTarget`, `TryCycleSubsystemTarget`, `TryClearTarget`, `TryToggleFreeLook`, `TryExitSpaceshipControl`, `RegisterFreeLookSuppressor` (keeps `PlayerState.ViewLocked` steady when Middle Mouse is shared), and `RegisterKeyboardFlightDuringModal` (keeps WASD/Space/Ctrl/Q/E/Boost/Lightcruise active while a piloting radial wheel holds cursor focus).

### Distinct use cases

1. **Expandable ship radial wheel & 1-click crosshair targeter**: Reuses the action-wheel style while piloting to trigger F-menu actions, flight helpers, and mod-contributed cockpit actions, plus single-click target locking.
2. **HOTAS / macro / cockpit HUD companion mod**: Binds dedicated cockpit switches or macros to "Hail Station", "Request Landing Pad", or "Lock Crosshair Target" without duplicating `HUD_TargetManager`/`TrackingData` internals.

