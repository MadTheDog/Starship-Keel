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

        // 1. Persisted active key whose slot becomes occupied is relocated to a free ID while untouched keys keep their IDs.
        var initial = new ContentAllocator(12, new[] { 0, 1 }, new[] { 2, 3 });
        var first = initial.Apply(new[]
        {
            new ContentRequest("example.mod:alpha", ResourceKind.Brick, 1),
            new ContentRequest("example.mod:beta", ResourceKind.Brick, 1),
            new ContentRequest("example.mod:gamma", ResourceKind.Brick, 1)
        });
        Check(first["example.mod:alpha"] == 4 && first["example.mod:beta"] == 5 && first["example.mod:gamma"] == 6,
            "initial allocation assigns 4, 5, 6");

        // Now suppose an external legacy mod occupies IDs 4 and 5, while 6 remains free.
        var reloaded = ContentAllocator.FromJson(initial.ToJson(), 12, new[] { 0, 1 }, new[] { 2, 3, 4, 5 });
        var resolved = reloaded.ApplyResolvingConflicts(new[]
        {
            new ContentRequest("example.mod:alpha", ResourceKind.Brick, 1),
            new ContentRequest("example.mod:beta", ResourceKind.Brick, 1),
            new ContentRequest("example.mod:gamma", ResourceKind.Brick, 1)
        });
        Check(resolved.Assignments["example.mod:gamma"] == 6, "non-conflicting persisted key retains its original ID");
        Check(resolved.Assignments["example.mod:alpha"] == 7 && resolved.Assignments["example.mod:beta"] == 8,
            "conflicting persisted keys relocate deterministically to free IDs");
        Check(resolved.Relocated.Count == 2
            && resolved.Relocated[0].Key == "example.mod:alpha" && resolved.Relocated[0].PreviousId == 4 && resolved.Relocated[0].NewId == 7
            && resolved.Relocated[1].Key == "example.mod:beta" && resolved.Relocated[1].PreviousId == 5 && resolved.Relocated[1].NewId == 8,
            "relocation report records previous and new IDs");
        Check(resolved.DisplacedTombstones.Count == 0, "no tombstones displaced when all keys remain active");

        // 2. Inactive tombstone whose slot becomes occupied externally is cleared without dropping active mods.
        var withTombstone = ContentAllocator.FromJson(reloaded.ToJson(), 12, new[] { 0, 1 }, new[] { 2, 3, 4, 5 });
        withTombstone.Apply(new[]
        {
            new ContentRequest("example.mod:alpha", ResourceKind.Brick, 1),
            new ContentRequest("example.mod:gamma", ResourceKind.Brick, 1)
        }); // beta (8) is now tombstoned
        var afterExternalTakesTombstone = ContentAllocator.FromJson(withTombstone.ToJson(), 12, new[] { 0, 1 }, new[] { 2, 3, 4, 5, 8 });
        var tombstoneResult = afterExternalTakesTombstone.ApplyResolvingConflicts(new[]
        {
            new ContentRequest("example.mod:alpha", ResourceKind.Brick, 1),
            new ContentRequest("example.mod:gamma", ResourceKind.Brick, 1)
        });
        Check(tombstoneResult.Assignments["example.mod:alpha"] == 7 && tombstoneResult.Assignments["example.mod:gamma"] == 6,
            "active keys remain stable when an inactive tombstone is displaced");
        Check(tombstoneResult.DisplacedTombstones.Count == 1
            && tombstoneResult.DisplacedTombstones[0].Key == "example.mod:beta"
            && tombstoneResult.DisplacedTombstones[0].PreviousId == 8,
            "displaced tombstone is reported and cleared");

        // 3. Real errors (revision mismatch, exhaustion) still reject atomically without mutating state.
        var snapshotBeforeError = afterExternalTakesTombstone.ToJson();
        Reject(() => afterExternalTakesTombstone.ApplyResolvingConflicts(new[]
        {
            new ContentRequest("example.mod:alpha", ResourceKind.Brick, 2)
        }), "revision mismatch still rejects");
        Check(afterExternalTakesTombstone.ToJson() == snapshotBeforeError, "revision mismatch leaves allocator state untouched");

        var full = ContentAllocator.FromJson(initial.ToJson(), 7, new[] { 0, 1 }, new[] { 2, 3, 4, 5 });
        Reject(() => full.ApplyResolvingConflicts(new[]
        {
            new ContentRequest("example.mod:alpha", ResourceKind.Brick, 1),
            new ContentRequest("example.mod:beta", ResourceKind.Brick, 1),
            new ContentRequest("example.mod:gamma", ResourceKind.Brick, 1)
        }), "true ID exhaustion still rejects");

        // 4. NativeRegistrationSession.CommitResolvingConflicts keeps BOTH legacy occupant and relocated managed blocks alive.
        var nativeRegistry = new FakeRegistry(12);
        var legacyA = new FakeBlock(4);
        var legacyB = new FakeBlock(5);
        nativeRegistry.Slots[4] = legacyA;
        nativeRegistry.Slots[5] = legacyB;
        var catalog = new RegistrationCatalog();
        catalog.Register("example.mod", "alpha", 1, id => nativeRegistry.Slots[id] = new FakeBlock(id));
        catalog.Register("example.mod", "beta", 1, id => nativeRegistry.Slots[id] = new FakeBlock(id));
        catalog.Register("example.mod", "gamma", 1, id => nativeRegistry.Slots[id] = new FakeBlock(id));
        string savedJson = "";
        var session = new NativeRegistrationSession(nativeRegistry);
        session.CommitResolvingConflicts(catalog.Seal(),
            ContentAllocator.FromJson(initial.ToJson(), 12, new[] { 0, 1 }, new[] { 2, 3, 4, 5 }),
            json => savedJson = json, out var sessionRes);
        Check(!session.Failed && session.Owned.Count == 3 && sessionRes.Relocated.Count == 2,
            "all managed blocks register alongside occupying legacy blocks instead of being dropped");
        Check(ReferenceEquals(nativeRegistry.Slots[4], legacyA) && ReferenceEquals(nativeRegistry.Slots[5], legacyB),
            "occupying legacy blocks remain untouched");
        Check(nativeRegistry.Slots[6] is FakeBlock && nativeRegistry.Slots[7] is FakeBlock && nativeRegistry.Slots[8] is FakeBlock,
            "relocated managed blocks occupy free slots");
        session.VerifyOwnership();
        Check(!session.Failed && savedJson.Contains("\"id\":7") && savedJson.Contains("\"id\":8"),
            "relocated IDs are persisted and pass ownership verification");

        // 5. FixedBrickIdDiscovery safely reads sevo.mod.json manifests and ignores corrupt or out-of-range values.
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
            File.WriteAllText(Path.Combine(modB, "sevo.mod.json"), "{\"schemaVersion\":1,\"id\":\"local.legacy.b\",\"fixedBrickIds\":[1004,1005,-1,2048]}");
            File.WriteAllText(Path.Combine(badMod, "sevo.mod.json"), "{not-valid-json");
            var warnings = new List<string>();
            var discovered = FixedBrickIdDiscovery.Discover(temp, 1024, warnings.Add);
            Check(discovered.SequenceEqual(new[] { 1002, 1003, 1004, 1005 }),
                "manifest discovery collects deduplicated in-range fixedBrickIds");
            Check(warnings.Count == 1, "malformed manifest logs a warning without failing discovery");
        }
        finally
        {
            Directory.Delete(temp, true);
        }

        // 6. Verify Plugin.InstallBrickLifecycle patches Brick.LoadAllResourcesRuntime AfterBricks with Priority.Last (0).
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
