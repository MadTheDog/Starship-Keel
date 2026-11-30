using Mono.Cecil;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;

internal static class ResourceFieldSurveyTests
{
    internal static int Run(ModuleDefinition module)
    {
        int checks = 0;
        void Check(bool ok, string message) { checks++; if (!ok) throw new Exception("ResourceFieldSurveyTests: " + message); }
        void Reject(Action action, string message)
        {
            checks++;
            try { action(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return; }
            throw new Exception("ResourceFieldSurveyTests expected rejection: " + message);
        }

        // 1. Contract audit passes, survives MVID change, and isolates failures cleanly.
        var audit = ContractAudit.EvaluateResourceFieldSurvey(module);
        Check(audit.Available, "resourceFieldSurvey contract audit passes: " + audit.Reason);
        var originalMvid = module.Mvid;
        module.Mvid = Guid.NewGuid();
        try { Check(ContractAudit.EvaluateResourceFieldSurvey(module).Available, "resourceFieldSurvey survives MVID change"); }
        finally { module.Mvid = originalMvid; }

        var solarBody = module.GetType("World.SolarBody");
        var waterField = solarBody.Fields.Single(f => f.Name == "parentWaterNodeIds");
        waterField.Name = "RenamedWaterNodes";
        try
        {
            Check(!ContractAudit.EvaluateResourceFieldSurvey(module).Available,
                "missing SolarBody.parentWaterNodeIds disables resourceFieldSurvey");
            Check(ContractAudit.EvaluateOreDiscovery(module).Available,
                "resourceFieldSurvey failure stays isolated from oreDiscovery");
        }
        finally { waterField.Name = "parentWaterNodeIds"; }

        // 2. Deterministic providers, broad system scan (no exact coordinates), and directional orbital/local scan.
        var lineage = Guid.NewGuid();
        var store = new ResourceSiteStateStore(lineage);
        var beforeInvalid = store.SaveToJson();
        Reject(() => store.MarkDiscovered(777, 101, "example.deepmining:seams", "bad-tag", new string('x', 1024)),
            "oversized discovery tag");
        Check(store.SaveToJson() == beforeInvalid, "rejected discovery leaves the save unchanged");
        var registry = new ResourceFieldRegistry();
        registry.RegisterProvider("example.deepmining", "seams", body =>
        {
            if (body.BodyId == 101UL)
            {
                return new[]
                {
                    new ResourceSiteRecord("seam-north", "example.deepmining:seams", "example.deepmining:deep-sulfur",
                        body.SystemSeed, body.BodyId, 0d, 1000d, 400d, depthMeters: 120f, isUnderwater: true, richness: 0.9f, initialReserve: 5000d),
                    new ResourceSiteRecord("seam-far", "example.deepmining:seams", "example.deepmining:deep-sulfur",
                        body.SystemSeed, body.BodyId, 0d, 1000d, 9000d, depthMeters: 80f, isUnderwater: false, richness: 0.5f, initialReserve: 2000d)
                };
            }
            return Array.Empty<ResourceSiteRecord>();
        });
        registry.RegisterProvider("example.geo", "vents", body => new[]
        {
            new ResourceSiteRecord("vent-alpha", "example.geo:vents", "example.geo:thermal-vent",
                body.SystemSeed, body.BodyId, 0d, 1000d, 200d, depthMeters: 0f, isUnderwater: false, richness: 1.0f, initialReserve: 0d)
        });

        var bodyA = new ResourceBodyDescriptor(777UL, 101UL, "Kepler-IV", 1000d, hasOcean: true, bodyTypeTag: "telluric");
        var bodyB = new ResourceBodyDescriptor(777UL, 202UL, "Kepler-V", 800d, hasOcean: false, bodyTypeTag: "telluric");

        // Mark one site discovered & record extraction + anchored extractors.
        store.MarkDiscovered(777UL, 101UL, "example.deepmining:seams", "seam-north", "rig-alpha");
        store.SetAnchoredExtractors(777UL, 101UL, "example.deepmining:seams", "seam-north", 2);
        store.RecordExtraction(777UL, 101UL, "example.deepmining:seams", "seam-north", 1250d);

        var broad = registry.QuerySystemBroadScan(777UL, new[] { bodyA, bodyB }, store);
        Check(broad.Count == 3, "broad system scan aggregates by (body, resourceClass) across all providers");
        var sulfurSummary = broad.Single(e => e.BodyId == 101UL && e.ResourceClassKey == "example.deepmining:deep-sulfur");
        Check(sulfurSummary.SiteCount == 2 && sulfurSummary.DiscoveredSiteCount == 1
            && sulfurSummary.AnyUnderwater && sulfurSummary.AnySubsurface && Math.Abs(sulfurSummary.MaxRichness - 0.9f) < 0.001f,
            "broad scan reports counts, flags, richness, and discovered progress without leaking coordinates");

        // Directional scan from (0, 1000, 0) with 2000m range hits vent-alpha (200m) and seam-north (400m), excluding seam-far (9000m).
        var contacts = registry.QueryDirectionalScan(bodyA, 0d, 1000d, 0d, maxRangeMeters: 2000d, stateStore: store);
        Check(contacts.Count == 2, "directional scan respects range bound without requiring loaded terrain chunks");
        Check(contacts[0].SiteKey == "vent-alpha" && Math.Abs(contacts[0].DistanceMeters - 200d) < 0.01d
            && Math.Abs(contacts[0].BearingZ - 1d) < 0.001d && contacts[0].IsInfiniteReserve,
            "nearest strongest contact ranked first with accurate unit bearing");
        Check(contacts[1].SiteKey == "seam-north" && contacts[1].Discovered && contacts[1].AnchoredExtractors == 2
            && Math.Abs(contacts[1].RemainingReserve - 3750d) < 0.01d && contacts[0].SignalStrength > contacts[1].SignalStrength,
            "directional contact reflects persistent discovery, extractor count, reserve decay, and signal falloff");

        // Resource class filter scopes directional query cleanly.
        var filtered = registry.QueryDirectionalScan(bodyA, 0d, 1000d, 0d, 2000d, store, resourceClassFilter: "example.deepmining:deep-sulfur");
        Check(filtered.Count == 1 && filtered[0].SiteKey == "seam-north", "directional scan filters by resourceClassKey");

        // 3. Persistent site state JSON round-trip and ProfileSession lineage-guarded storage.
        var json = store.SaveToJson();
        var restored = new ResourceSiteStateStore(lineage);
        restored.LoadFromJson(json);
        var state = restored.GetState(777UL, 101UL, "example.deepmining:seams", "seam-north");
        Check(state.Discovered && state.AnchoredExtractorCount == 2
            && Math.Abs(state.ExtractedTotal - 1250d) < 0.01d && state.CustomTag == "rig-alpha",
            "persistent site state survives JSON save/reload");
        Reject(() => new ResourceSiteStateStore(Guid.NewGuid()).LoadFromJson(json), "mismatched lineage site JSON rejected");

        var temp = Path.GetFullPath(Path.Combine("tests", "Sevo.Framework.Tests", "test-output", "res-sites-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(temp);
        try
        {
            var stateDir = Path.Combine(temp, "state");
            Directory.CreateDirectory(stateDir);
            File.WriteAllText(Path.Combine(stateDir, "sevo-runtime-profile.json"),
                "{\"schemaVersion\":1,\"profileId\":\"" + lineage.ToString("D") + "\",\"gameDirectory\":\"" + temp.Replace("\\", "\\\\") + "\"}");
            var session = ProfileProtocol.Open(stateDir, temp, "survey-nonce");
            string saveA = ProfileSession.SaveLineage(lineage, 17, "Ada");
            string saveB = ProfileSession.SaveLineage(lineage, 17, "Bryn");
            string saveC = ProfileSession.SaveLineage(lineage, 18, "Ada");
            Check(saveA != saveB && saveA != saveC, "character and seed each isolate resource site state");
            var sites = new ResourceSiteStateStore(Guid.Parse(saveA));
            sites.MarkDiscovered(777, 101, "example.deepmining:seams", "seam-north");
            session.WriteSaveState("resource-sites", saveA, sites.SaveToJson());
            var reopened = ProfileProtocol.Open(stateDir, temp, "new-nonce");
            Check(ResourceFieldSurveyService.LoadStore(reopened, saveA).GetState(777, 101, "example.deepmining:seams", "seam-north").Discovered,
                "reopened save retains discoveries");
            Check(!ResourceFieldSurveyService.LoadStore(reopened, saveB).GetState(777, 101, "example.deepmining:seams", "seam-north").Discovered,
                "second character with same seed and provider starts undiscovered");
            session.WriteSaveState("resource-sites", saveC, sites.SaveToJson());
            Reject(() => ResourceFieldSurveyService.LoadStore(reopened, saveC), "reject state copied from another save");
        }
        finally { Directory.Delete(temp, true); }

        return checks;
    }
}
