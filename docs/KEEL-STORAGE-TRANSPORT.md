# Storage Transport Pipeline (Keel 0.2.7)

Opt-in via `EnableStorageTransportPipeline = true` (or `SEVO_KEEL_EXPERIMENTAL_STORAGE_TRANSPORT=1`).

- Audits `StorageJobs.ScheduleFromGraph`, `StorageCommon`, `StorageContext`, `StorageContainerData`, `InventorySynchronization.StorageBatch`, `MaterialDynamicData.job`, and `EntitySystemResources.datas`.
- `StorageTransportPipeline.RegisterTransportHandler(ownerId, frame => handled)`: intercepts the single-caller `StorageJobs.ScheduleFromGraph(JobHandle)` entry point. Returning `true` skips the stock Burst `TransferJob`; returning `false` or throwing logs once and falls back safely to stock behavior.
- `StorageTransportPipeline.RegisterQueryTraversalGuard(ownerId, (from, portIndex, to) => canTraverse)`: opt-in edge traversal filter exposed for directional/valve-aware storage queries.
- Saves remain vanilla-compatible; `StorageContainerData` is runtime-only.
