# Keel 0.2.4 integration verification

## Automated checks

The Release framework test executable passed 662 checks on Windows x64 Mono reference sets across **Steam builds 26451593 / 26w45a, 26882366 / 26w48a, and 27048763 / 26w49a** (built against 27048763 / 26w49a with zero warnings and zero errors), and all 103 `ContractAudit` capability evaluations passed on all three builds. The suite includes native contract mutations, changed assembly identities, dynamic terrain density lattice invariants, renamed render culling types, dual terrain persistence paths (region damage tree on 26w49a and chunk save queue on 26w48a/26w45a), passive pivot and articulated hitch contracts, conflicting saved slots, singleton collider construction, stale menu actions, save isolation, and interrupted machine jobs. The save isolation test changes the character while keeping the seed constant, then changes the seed while keeping the character constant.

Note: in-game isolated runtime observations below were collected on 26w45a/26w48a; 26w49a verification for this release covers compilation, all 103 `ContractAudit` evaluations, 662 automated framework checks, modular receiver contract checks, and Starship Uplink **Add from GitHub** end-to-end installation.

## Isolated game observations

| Capability | Observation |
| --- | --- |
| Fixed and managed brick IDs | On 26w45a, the published Hull Filler 0.1.2 and Tractor Beam 0.3.6 packages loaded together. Hull Filler occupied 1002–1005. Tractor Beam occupied 344–350, including six Codex entries and one hidden repeat. All eleven had native meshes and colliders. In a separate saved profile, a deliberate claim for the Tractor Beam emitter at the occupied ID 1004 caused Keel to reject admission, identify the saved key and preserve the registry byte for byte. On 26w48a, published Hull Filler 0.1.2 rejected the game's assembly hash during its own startup. A separate run with the unpublished Hull Filler 0.1.3 candidate and published Tractor Beam admitted all eleven. |
| Managed block geometry | On 26w48a the fixture inspected an offset cylinder and the linked box/wedge rows of a compound collider after native resource initialization. It verified the second primitive's collision flag and the custom triangle mesh. |
| Resource fields | Three 26w48a solo processes opened save A, save B and save A again. Both saves used the same provider and site keys. A recorded 7 units of extraction and B recorded 11. The fresh process read 7 from A. Both worlds returned five broad-scan results and a directional contact at 10 metres. |
| Research | A dependent plugin declared a node in its own `Awake`. Save A accepted one sample toward a two-sample level. Save B started empty. The fresh process recovered A's partial delivery and completed the level with another sample. A separate Survival run also recovered one delivered sample after a fresh-process reload and unlocked the node on the second sample. Stock schematic 42 remained unavailable after the mod node unlocked. A separate Survival fixture placed an adjacent ungated control while managed brick 344 was locked. After research completion, the same managed brick could be placed and registered schematic 196 changed from unavailable to available. |
| Multi-input/output machines | The Assembler, Crusher and Arc Furnace stock hooks installed on 26w48a. A stock Arc Furnace on an unattended grid retained two construction components and one mechanical component while stalled. With 8,000 units of native power it consumed those inputs and deposited three electric components and one construction byproduct in native storage. The fixture observed the stock machine without calling the processing helper. The Assembler and Crusher were checked for hook installation. |
| Client hooks | A dependent mod registered F9, registered and removed a free-look handler, and acquired and released a native modal lease. In Survival mode, the mod published a native palette and Codex swatch, equipped the colour on the hotbar and read back RGB (31, 72, 119). |

Multi-fluid production, a fresh-process reload of an in-flight stock machine batch, and a piloted ship F-menu action were not exercised in-game during this integration.

The test fixture declarations live under `tests/`; the installable framework contains no fixture blocks, palettes, or progression choices.

For the native limits on free-swinging stock hinges and rotors, see the [passive joint investigation](KEEL-PASSIVE-PIVOT-INVESTIGATION.md).
