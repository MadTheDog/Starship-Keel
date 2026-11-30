# Keel deterministic resource fields and multi-range survey queries

Opt-in capability (`[Experimental] EnableResourceFieldSurvey` or `SEVO_KEEL_EXPERIMENTAL_RESOURCE_FIELD_SURVEY=1`) complementing Keel's voxel-level ore and deposit hooks with body/system-scale deterministic resource sites that work cleanly across orbit, unloaded terrain chunks, and save/reload.

## Overview

- **Deterministic providers (`ResourceFieldSurveyService.RegisterProvider`):** Register body/system generators keyed by `ownerId:localName` that accept a `ResourceBodyDescriptor` (`SystemSeed`, `BodyId`, `RadiusMeters`, `HasOcean`, `BodyTypeTag`) and return up to 64 deterministic `ResourceSiteRecord` sites per body (body-local coordinates, depth/underwater flags, richness, optional finite or infinite reserve).
- **System-level broad scans (`QueryCurrentSystemBroadScan`):** Returns `SystemBroadScanEntry` summaries per `(BodyId, ResourceClassKey)` (site counts, discovered count, max richness, underwater/subsurface presence) **without revealing exact coordinates**.
- **Local / orbital directional scans (`QueryBodyDirectionalScan`):** Returns bounded `DirectionalSurveyContact` hits with distance, normalized bearing `(BearingX, BearingY, BearingZ)`, quadratic signal-strength falloff, depth/underwater flags, and live persistent site state — without requiring resident terrain leaf chunks.
- **Persistent site state store (`ResourceSiteStateStore`):** Persists discovered status, anchored extractor counts, extracted totals, and optional tags per `(SystemSeed, BodyId, ProviderKey, SiteKey)` atomically in a save-specific file keyed by managed profile, character, and world seed. Back up the managed profile state with the save. Concurrent writers take an exclusive lock. Failed writes return no result and preserve the previous file.
