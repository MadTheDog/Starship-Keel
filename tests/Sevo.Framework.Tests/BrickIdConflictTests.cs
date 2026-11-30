using Mono.Cecil;
using Mono.Cecil.Cil;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;

internal static class BrickIdConflictTests
{
    private sealed class FakeBlock
    {
        public int Id { get; }
        public FakeBlock(int id) => Id = id;
    }

    private sealed class FakeRegistry : INativeRegistry
    {
        public object?[] Slots { get; }
        public FakeRegistry(int capacity) => Slots = new object?[capacity];
        public int Capacity => Slots.Length;
        public object? Read(int id) => Slots[id];
        public int IdOf(object definition) => ((FakeBlock)definition).Id;
        public bool IsSupported(object definition) => definition is FakeBlock;
    }

    internal static int Run()
    {
        int checks = 0;
        void Check(bool ok, string message) { checks++; if (!ok) throw new Exception("BrickIdConflictTests: " + message); }
        void Reject(Action action, string message)
        {
            checks++;
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("BrickIdConflictTests expected rejection: " + message);
        }

        var requests = new[] { new ContentRequest("example.mod:part", ResourceKind.Brick, 1) };
        var initial = new ContentAllocator(10, new[] { 0, 1 }, new[] { 2 });
        Check(initial.Apply(requests)["example.mod:part"] == 3, "fresh profile skips externally claimed IDs");
        foreach (bool tombstone in new[] { false, true })
        {
            if (tombstone) initial.Apply(Array.Empty<ContentRequest>());
            var saved = initial.ToJson();
            var reloaded = ContentAllocator.FromJson(saved, 10, new[] { 0, 1 }, new[] { 2, 3 });
            var native = new FakeRegistry(10);
            var session = new NativeRegistrationSession(native);
            var catalog = new RegistrationCatalog();
            bool constructed = false, persisted = false;
            if (!tombstone)
                catalog.Register("example.mod", "part", 1, id => { constructed = true; return native.Slots[id] = new FakeBlock(id); });
            // Slot 3 is still empty at this callback. The late plugin declared it through Uplink.
            Reject(() => session.Commit(catalog.Seal(), reloaded, _ => persisted = true), "persisted claim rejects admission");
            Check(session.Failed && !constructed && !persisted && native.Slots.All(slot => slot == null)
                && reloaded.ToJson() == saved, "active and inactive IDs remain intact on preflight conflict");
        }

        // FixedBrickIdDiscovery safely reads sevo.mod.json manifests and ignores corrupt or out-of-range values.
        var temp = Path.GetFullPath(Path.Combine("tests", "Sevo.Framework.Tests", "test-output", "fixed-ids-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(temp);
        try
        {
            var modA = Path.Combine(temp, "SevoManaged", "local.legacy.a");
            var modB = Path.Combine(temp, "SevoManaged", "local.legacy.b");
            var badMod = Path.Combine(temp, "SevoManaged", "local.bad");
            Directory.CreateDirectory(modA);
            Directory.CreateDirectory(modB);
            Directory.CreateDirectory(badMod);
            File.WriteAllText(Path.Combine(modA, "sevo.mod.json"), "{\"schemaVersion\":1,\"id\":\"local.legacy.a\",\"fixedBrickIds\":[1002,1003,1004,1005]}");
            File.WriteAllText(Path.Combine(modB, "sevo.mod.json"), "{\"schemaVersion\":1,\"id\":\"local.legacy.b\",\"fixedBrickIds\":[1006,-1,2048]}");
            File.WriteAllText(Path.Combine(badMod, "sevo.mod.json"), "{not-valid-json");
            var warnings = new List<string>();
            var discovered = FixedBrickIdDiscovery.Discover(temp, 1024, warnings.Add);
            Check(discovered.SequenceEqual(new[] { 1002, 1003, 1004, 1005, 1006 }),
                "manifest discovery collects deduplicated in-range fixedBrickIds");
            Check(warnings.Count == 1, "malformed manifest logs a warning without failing discovery");

            // A real Uplink deployment copies only the DLL payload; fixed ID declarations live in its library.
            var profileId = Guid.NewGuid().ToString("N");
            var state = Directory.CreateDirectory(Path.Combine(temp,"runtime",profileId)).FullName;
            var game = Directory.CreateDirectory(Path.Combine(temp,"game")).FullName;
            var loader = Directory.CreateDirectory(Path.Combine(game,"BepInEx")).FullName;
            void Json(string path, object value) => File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(value));
            Json(Path.Combine(state,"sevo-runtime-profile.json"),new { schemaVersion=1, profileId, gameDirectory=game });
            Json(Path.Combine(loader,"sevo-profile-owner.json"),new { schemaVersion=1, profileId, workspaceRoot=temp });
            var session = ProfileProtocol.Open(state,game,"test");
            var profilePath = Path.Combine(temp,"profiles.json");
            void Configure(bool enableSecond) => Json(profilePath,new { schemaVersion=1, items=new[] { new {
                id=profileId, gameDirectory=game, mods=new[] {
                    new {packageId="legacy.a",version="2.0",enabled=true},
                    new {packageId="legacy.b",version="1.0",enabled=enableSecond}
                } } } });
            Configure(false);
            Json(Path.Combine(temp,"catalog.json"),new { schemaVersion=1, packages=new[] {
                new {id="legacy.a",version="1.0",fixedBrickIds=new[] { 4 }},
                new {id="legacy.a",version="2.0",fixedBrickIds=new[] { 5 }},
                new {id="legacy.b",version="1.0",fixedBrickIds=new[] { 5 }}
            } });
            var claims = UplinkBrickClaims.Read(session,game,10);
            Check(claims.Count == 1 && claims[5] == "legacy.a","only selected enabled package versions reserve slots");
            Configure(true);
            Reject(() => UplinkBrickClaims.Read(session,game,10),"two enabled legacy packages claim the same ID");
            Json(Path.Combine(loader,"sevo-profile-owner.json"),new { schemaVersion=1, profileId=Guid.NewGuid(), workspaceRoot=temp });
            Reject(() => UplinkBrickClaims.Read(session,game,10),"cross-profile claims refused");
        }
        finally
        {
            Directory.Delete(temp, true);
        }

        // Verify Plugin.InstallBrickLifecycle patches Brick.LoadAllResourcesRuntime AfterBricks with Priority.Last (0).
        using (var runtime = AssemblyDefinition.ReadAssembly(typeof(ContractAudit).Assembly.Location))
        {
            var install = runtime.MainModule.GetType("Sevo.Framework.Runtime.Plugin")
                .Methods.Single(m => m.Name == "InstallBrickLifecycle");
            var loadBricksString = install.Body.Instructions.Single(ins =>
                ins.OpCode.Code == Code.Ldstr && Equals(ins.Operand, "LoadAllResourcesRuntime"));
            var patchCall = install.Body.Instructions.Skip(install.Body.Instructions.IndexOf(loadBricksString))
                .First(ins => ins.Operand is MethodReference mr && mr.Name == "Patch");
            var argBeforeCall = patchCall.Previous;
            Check(argBeforeCall.OpCode.Code == Code.Newobj
                && argBeforeCall.Operand is MethodReference ctor
                && ctor.DeclaringType.FullName == "System.Nullable`1<System.Int32>"
                && argBeforeCall.Previous.OpCode.Code == Code.Ldc_I4_0,
                "Brick.LoadAllResourcesRuntime AfterBricks postfix uses Priority.Last (0) so legacy postfixes run first");
        }

        return checks;
    }
}
