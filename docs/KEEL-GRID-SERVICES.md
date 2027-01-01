# Grid services and multiplayer in Keel 0.2.18

This is an experimental source build. Mods using these APIs must require Keel 0.2.18 or later in the compatible series. Existing behavior subclasses inherit two empty virtual callbacks. No new blocks, items or persistent save schema are introduced.

## Enabling services

Use a disposable managed profile. Under `[Experimental]`, enable the settings needed below and check the corresponding lower-camel-case capability in runtime status. Each defaults to off. For example, `EnableGridPower` maps to `gridPower` and `SEVO_KEEL_EXPERIMENTAL_GRID_POWER=1`. Use identical versions and settings on every multiplayer peer. There is no wire negotiation with unmodified clients.

| Setting | API and intended use |
| --- | --- |
| EnableGridPower | GridPowerService registers producers, storage and consumers. Examples include auxiliary generators and battery controllers. |
| EnableGridThermal | GridThermalService controls continuous heat, cooling, heat capacity and impulses for environmental exposure or cooling equipment. |
| EnableGridShield | GridShieldService supplies extra capacity or recharge for defense modules or temporary effects. |
| EnableFunctionalBlockHealth | FunctionalBlockHealth and SDK callbacks support wear indicators and maintenance controllers. Requires functional commands for a live placement. |
| EnableRepairHook | RepairHookService can enforce payment, access rules or pulse limits. |
| EnableGridRecovery | GridRecoveryService allows an automatic veto or an explicit stock-eligible recovery. |
| EnableModNetwork | ModNetworkService routes authenticated requests and server updates. Required for networked recovery and telemetry. |
| EnableGridTelemetry | GridTelemetryService provides read-only server readings for instruments or diagnostics. Enable the corresponding power and thermal services too. |

## Usage

The runtime types live in Sevo.Framework.Runtime. Keep handles on the game thread. Release them on despawn. Native data operations refuse loading, shutdown and unsafe job phases. Retry in a safe phase after job completion. A successful submission indicates local acceptance and does not acknowledge client delivery.

```csharp
// In a server-side controller, retain handles across updates.
var source = GridPowerService.Register(grid);
source?.TryUpdate(output, capacity, initialEnergy);
source?.TryUpdate(nextOutput, capacity); // preserve remaining energy
GridPowerService.TryDrain(grid, energyForThisStep);
if (GridPowerService.TryRead(grid, out var data))
    ShowPower(data.PowerLevel, data.IsStalled, data.AreSystemOnline);

var heat = GridThermalService.Allocate(grid);
heat?.TryUpdate(heatIn, heatCapacity, cooling);
GridThermalService.TryAddHeat(grid, impulse);
var shield = GridShieldService.Allocate(grid);
shield?.TryUpdate(recharge, shieldCapacity);
GridShieldService.TryRead(grid, out var shieldFlow, out var online);

// On teardown
shield?.Dispose();
heat?.Dispose();
source?.Dispose();
```

Supply capacity for generated energy. The server merges stored energy after each completed native resource job. Output and capacity are persistent deltas. Drain is energy per submission, including when unpiloted, subject to native stall rules. Each source uses the native proportional consumption routine with the prior drain and the current frame delta. Removal takes effect at the next callback. There is no synthetic reactor, direct Burst detour, or independent persistence of external energy. Save and restore the source's PowerStored in its owner where needed. An external source cannot change a calculation already completed inside the current job.

```csharp
public override void OnHealthUpdated(float damage, byte previous, byte current)
    => DisplayHealth(current / 255f);
public override void OnEntityIsGameplayDestroyed(bool destroyed)
    => SetIndicator(destroyed);
```

FunctionalBlockHealth.TryRead(context, out factor) reads live health. TryDamage(context, points) uses positive integer HP for damage and negative HP for repair. Stock quantization and destruction apply. Avoid recursive mutations inside callbacks. These placements remain solo-only.

```csharp
int Authorize(Player_NetworkSetup player, ParentEntity grid, Vector3 point, int requested)
{
    if (!CanReachAndRepair(player, grid, point)) return 0;
    if (grid.Systems.HullPointPercent >= limit) return 0;
    int allowed = Math.Min(requested, perPulseLimit);
    return TrySpend(player, allowed) ? allowed : 0;
}
bool installed = RepairHookService.TryRegister(Authorize);
// At teardown, if installed
RepairHookService.Remove(Authorize);
```

The example uses mod-defined helpers. One policy owns the transaction to avoid charging twice across handlers. Validate sender, distance, target and resources before spending. A nonpositive return, increased amount or exception vetoes the command. Stock sends a negative HP delta and runs a sphere query on each recipient. The cap is per hit. A hull threshold checked before the pulse can be overshot. There is no exact per-brick ceiling or refund for an empty hit. Direct calls to DamageBrick and OnRepair bypass this command policy.

```csharp
GridRecoveryService.AllowAutomatic += MayRestart;
bool restored = GridRecoveryService.TryRecover(grid, clearHeat: true, clearStall: true);
GridRecoveryService.AllowAutomatic -= MayRestart;
```

Any false result or throwing gate vetoes automatic TryRecoverFromWreck. Explicit recovery bypasses the automatic policy, retains stock ownership and hull-threshold checks, verifies live SGUID identity and positive HullIntegrity, and requires the respective services for requested resets. The server sends a reliable update to ready peers. Clients apply RecoverFromWreckStatus, which calls SetGameplayDestroyedState(false). Unsafe-phase packets wait for a safe update. Unloaded entities and late joiners have no replay journal. Do not use the gate for payment.

```csharp
var route = ModNetworkService.Register("example.instruments:reading",
    (connection, bytes) => ValidateAndHandle(connection, bytes),
    bytes => DisplayUpdate(bytes));
ModNetworkService.TryRequest("example.instruments:reading", requestBytes);
ModNetworkService.TryBroadcast("example.instruments:reading", serverBytes);
route.Dispose();
```

Register once per peer after service activation. Routes use Keel content-key syntax, a 100-character key limit and an 8192-byte payload limit. Reserve transport overhead. Requests require a ready connected client. Updates use Mirror SendToReady and skip host loopback. Server handlers must authorize the actual connection, validate payloads and limit request frequency. Mirror authentication alone does not establish permission. Keel checks the message ID before registration, recreates cleared handlers and unregisters only owned handlers. The bus has no persistence, automatic interest filtering or protocol negotiation.

GridTelemetryService.TryReadServer(grid, out sample) returns power and heat for tracked grids by SGUID. Snapshots use a versioned payload twice per second and expire after two seconds. The server tracks grids touched by external power registration, drain or thermal changes until unload. This broadcasts readings to all ready peers. Use only where those values may be shared. Client readings never overwrite local native job arrays or native HUD state.

## Multiplayer audit

| Area | Current boundary and next verification |
| --- | --- |
| Destruction | Server observer now accepts multiplayer. Verify one event per destruction on a host with a remote peer. |
| Recovery | Matched profiles use an authoritative transition. Test veto, threshold, heat and stall, a second destruction, disconnect, and unloaded-grid handling. Add ordered state replay before claiming late-join support. |
| Repair | Both hand and beam commands reach the server hook. Stock RPC recipients perform the hit query. Verify host and remote spending exactly once. Dedicated-server execution needs evidence that the server applies the RPC locally. |
| Power, heat and shields | Server-only writes. Telemetry covers power and heat. Test native HUD, unpiloted drain, stalls, cell sharing, shield recharge and cleanup. Shield state and full native client simulation are not replicated by this layer. |
| WreckClaimService | IsSolo and dontListen remain. Claim journals stage a grid file, character and world identity, then publish system saves. Require an authoritative owner transaction, stable spawn IDs, reconnect replay and save rollback before enabling multiplayer. |
| Functional commands and health | CanRun and input forwarding require solo. Add replicated placement identity, authorization, input ordering and durable state before allowing remote activation or mutation. |
| MultiIoMachineRegistration | NativeMachinePort and StockMultiIoMachines restrict stock access and save-extension extraction to solo. Synchronize recipe and item IDs, job ownership and input/output reservations first. |
| FluidRegistration | Solo live storage mutation lacks negotiated fluid IDs and authoritative quantity reconciliation. Require matching catalogs and serialized server transfers. |
| StorageConnectorRegistration | Definitions alone do not establish client placement and binding agreement. FlushStoragePlacement is solo-gated. Validate identical port geometry, connection IDs and placement acknowledgments. |
| TransferLinkService | Solo link mutation lacks replicated endpoint identity, permissions and conflict handling. Add a server link graph, versioned snapshots and ordered removal. |

## Evidence

The reference pair is Steam build ID 27825896 / 26w53a experimental. The local Steam manifest and game log identify the target. The private game assembly SHA-256 is A48EBF66D86CC627A6499E965C00CB70A09D268F901B777727A65E1C0D68199E. These values are diagnostic only. The local checkout began at 0.2.17. GitHub's latest-release endpoint returned v0.2.5 during inspection.

ContractAudit.EvaluateGridServices compares compiled game and Mirror member references against Cecil metadata. Additional checks cover job scheduling, generation array types, power rollover and consumption, flow kinds, health callbacks, command and RPC routing, Mirror handler tables, and the recovery transition. The test suite mutates individual dependencies and MVIDs, verifies lifetime dispatch, pulse limits, energy arithmetic and snapshot decoding. Run Sevo.Framework.Tests with the grid argument for focused checks or without arguments for the full suite.

The clean Release build produced SDK and runtime version 0.2.18.0 with zero warnings and zero errors. Sevo.Framework.Tests reported 913 passing checks and zero failures, including the 41 checks repeated in focused grid mode. All eight new capability evaluations admitted the reference assemblies.

No current game launch, Harmony execution, native job timing, network transport, Uplink import or save round trip was verified. Use isolated matching profiles and disposable saves for the runtime matrix above.
