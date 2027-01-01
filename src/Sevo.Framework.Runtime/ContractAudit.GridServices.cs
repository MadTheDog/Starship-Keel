using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        // Compare the exact native references compiled into each adapter, including its nested callbacks.
        private static void CheckAdapter(ModuleDefinition runtime, ModuleDefinition game, ModuleDefinition mirror,
            params string[] adapters)
        {
            string Signature(TypeReference type) => type switch
            {
                GenericParameter parameter => (parameter.Type == GenericParameterType.Method ? "!!" : "!") + parameter.Position,
                GenericInstanceType instance => instance.ElementType.FullName + "<" + string.Join(",", instance.GenericArguments.Select(Signature)) + ">",
                _ => type.FullName
            };
            IEnumerable<TypeDefinition> Types(TypeDefinition type) =>
                new[] { type }.Concat(type.NestedTypes.SelectMany(Types));
            foreach (var type in adapters.SelectMany(name => Types(runtime.GetType("Sevo.Framework.Runtime." + name))))
            foreach (var method in type.Methods.Where(m => m.HasBody))
            foreach (var instruction in method.Body.Instructions)
            {
                if (!(instruction.Operand is MemberReference member) || member.DeclaringType == null) continue;
                var owner = member.DeclaringType.GetElementType();
                var module = owner.Scope.Name == "Assembly-CSharp" ? game : owner.Scope.Name == "Mirror" ? mirror : null;
                if (module == null) continue;
                var native = module.GetType(owner.FullName) ?? throw new MissingMemberException(owner.FullName);
                if (member is MethodReference call)
                {
                    var signature = call.GetElementMethod();
                    if (!native.Methods.Any(m => m.IsPublic && m.Name == signature.Name && m.HasThis == signature.HasThis
                        && m.GenericParameters.Count == signature.GenericParameters.Count
                        && Signature(m.ReturnType) == Signature(signature.ReturnType)
                        && m.Parameters.Select(p => Signature(p.ParameterType)).SequenceEqual(
                            signature.Parameters.Select(p => Signature(p.ParameterType)))))
                        throw new MissingMethodException(signature.FullName);
                }
                if (member is FieldReference field && !native.Fields.Any(f => f.Name == field.Name && f.IsPublic
                    && f.IsStatic == (instruction.OpCode.Code is Code.Ldsfld or Code.Stsfld or Code.Ldsflda)
                    && Signature(f.FieldType) == Signature(field.FieldType)))
                    throw new MissingFieldException(field.FullName);
            }
        }

        public static CapabilityResult[] EvaluateGridServices(ModuleDefinition game, ModuleDefinition mirror)
        {
            using var runtime = ModuleDefinition.ReadModule(typeof(ContractAudit).Assembly.Location);
            const string v = "VoxelEngine.", data = v + "EntitySystemResources/EntitySystemData";
            const string none = "System.Void", single = "System.Single", boolean = "System.Boolean";
            MethodDefinition Target(string type, string name, bool stat, string result, params string[] args) =>
                Method(game, type, name, stat, result, args) ?? throw new MissingMethodException(type, name);
            void Calls(MethodDefinition method, string owner, string name)
            {
                if (!method.HasBody || !method.Body.Instructions.Any(i => i.OpCode.Code is Code.Call or Code.Callvirt
                    && i.Operand is MethodReference m && m.DeclaringType.FullName == owner && m.Name == name))
                    throw new InvalidOperationException(method.Name + " no longer calls " + owner + "." + name);
            }
            CapabilityResult Check(string key, Action validate, params string[] adapters)
            {
                try
                {
                    CheckAdapter(runtime, game, mirror, adapters);
                    validate();
                    return new CapabilityResult(key, true, "Native adapter contracts validated.");
                }
                catch (Exception error) { return new CapabilityResult(key, false, error.Message); }
            }
            void Flow()
            {
                var entries = game.GetType(v + "FlowStockEntry/Type");
                foreach (var name in new[] { "flowIn", "flowOut", "maxStock" })
                    if (!entries.Fields.Any(f => f.Name == name && f.HasConstant &&
                        Convert.ToInt32(f.Constant) == Array.IndexOf(new[] { "flowIn", "flowOut", "maxStock" }, name)))
                        throw new InvalidOperationException("Flow entry kind changed: " + name);
            }
            return new[]
            {
                Check("gridPower", () =>
                {
                    var callback = Target(v + "SystemsDataResources", "DisposeJobCallback", true, none);
                    var registry = Target("Manager.BurstJobsRegistry", ".cctor", true, none);
                    if (!registry.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldftn &&
                        i.Operand is MethodReference target && target.FullName == callback.FullName))
                        throw new InvalidOperationException("Resource callback no longer registered.");
                    var render = Target("Manager.GameloopManager", "OnAfterRendering", true, none);
                    var order = render.Body.Instructions.Where(i => i.OpCode.Code == Code.Call
                        && i.Operand is MethodReference target && target.DeclaringType.FullName == "Manager.GameloopManager"
                        && (target.Name == "CompleteJobs" || target.Name == "DisposeJobs"))
                        .Select(i => ((MethodReference)i.Operand).Name);
                    if (!order.SequenceEqual(new[] { "CompleteJobs", "DisposeJobs" }))
                        throw new InvalidOperationException("Job completion and disposal order changed.");
                    var schedule = Target(v + "SystemsDataResources", "ScheduleFromGraph", true,
                        "Unity.Jobs.JobHandle", "Unity.Jobs.JobHandle");
                    Calls(schedule, "UnityEngine.Time", "get_deltaTime");
                    if (!schedule.Body.Instructions.Any(i => i.OpCode.Code == Code.Call &&
                        i.Operand is GenericInstanceMethod call && call.Name == "Schedule" &&
                        call.GenericArguments.SingleOrDefault()?.FullName == v + "SystemsDataResources/UpdateJob"))
                        throw new InvalidOperationException("Resource job scheduling changed.");
                    var prior = Target(v + "EntitySystemResources/UpdateJob", "Execute", false, none);
                    if (!prior.Body.Instructions.Any(i => i.OpCode.Code == Code.Stfld && i.Operand is FieldReference f
                        && f.Name == "powerStoredPrevious" && i.Previous?.OpCode.Code == Code.Ldfld
                        && i.Previous.Operand is FieldReference previous && previous.Name == "powerStored"))
                        throw new InvalidOperationException("Previous power rollover changed.");
                    var job = Target(v + "SystemsDataResources/UpdateJob", "Execute", false, none);
                    Calls(job, v + "SystemsDataResources", "ComputePowerConsumed");
                    var consume = Target(v + "SystemsDataResources", "ComputePowerConsumed", true, single, data, single, single);
                    Calls(consume, data, "get_AreSystemOnline");
                    Calls(consume, data, "get_IsStalled");
                    foreach (string name in new[] { "powerStoredPrevious", "powerConsumed", "powerConsumedFromJobsPrevious" })
                        if (!consume.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldfld &&
                            i.Operand is FieldReference f && f.DeclaringType.FullName == data && f.Name == name))
                            throw new MissingFieldException(name);
                    var writes = job.Body.Instructions.Where(i => i.OpCode.Code == Code.Stfld &&
                        i.Operand is FieldReference f && f.DeclaringType.FullName == data)
                        .Select(i => ((FieldReference)i.Operand).Name).ToArray();
                    if (!writes.SequenceEqual(new[] { "powerStored", "powerConsumedFromJobsPrevious", "powerConsumedFromJobs" }))
                        throw new InvalidOperationException("Power job rollover changed.");
                    foreach (var (name, type) in new[]
                    {
                        ("reactorDatas", v + "SystemsDataResources/SystemReactorData"),
                        ("solarPanelDatas", v + "SystemSolarPanel"),
                        ("turbineDatas", v + "WindTurbineCommandData"),
                        ("powerCellDatas", v + "PowerCellBaseCommandData"),
                        ("entitySystemDatas", data)
                    })
                        if (!Field(game, job.DeclaringType.FullName, name, "Unity.Collections.NativeArray`1<" + type + ">", false)
                            || !job.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldflda && i.Operand is FieldReference f
                                && f.DeclaringType.FullName == job.DeclaringType.FullName && f.Name == name))
                            throw new MissingFieldException(name);
                    foreach (var getter in new[] { "get_PowerLevel", "get_IsStalled", "get_AreSystemOnline" })
                        Target(data, getter, false, getter == "get_PowerLevel" ? single : boolean);
                    var update = Target(v + "EntitySystems", "UpdateSystems", false, none, data + "*",
                        v + "BrickEntityResources/ParentData*", v + "CommandStateData/StateData*");
                    Calls(update, data, "get_powerCapacity");
                    foreach (string name in new[] { "powerOutput", "powerStored" })
                        if (!update.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldfld &&
                            i.Operand is FieldReference f && f.DeclaringType.FullName == data && f.Name == name))
                            throw new MissingFieldException(name);
                }, "GridAccess", "GridPowerSource", "GridPowerService"),
                Check("gridThermal", () =>
                {
                    Flow();
                    Calls(Target(v + "EntitySystems", "AddHeat", false, none, single), v + "FlowBalance", "AddStock");
                }, "GridAccess", "GridFlowHandle", "GridFlowSnapshot", "GridThermalService"),
                Check("gridShield", Flow, "GridAccess", "GridFlowHandle", "GridFlowSnapshot", "GridShieldService"),
                Check("functionalBlockHealth", () =>
                {
                    Target(v + "Brick", "OnHealthUpdated", false, none, v + "BrickCoord", single,
                        "System.Byte", "System.Byte", "Manager.ProjectileDamage");
                    Calls(Target(v + "Brick", "OnHealthUpdate", false, "System.Byte", v + "BrickCoord",
                        "System.Int32", "Manager.ProjectileDamage"), v + "Brick", "OnHealthUpdated");
                    Target(v + "EntityBricks", "OnEntityIsGameplayDestroyed", false, none, boolean);
                    Calls(Target(v + "EntityBricks", "DamageBrick", false, none, "System.Int32", single,
                        boolean, "Manager.ProjectileDamage"), v + "Brick", "OnHealthUpdate");
                }, "GridAccess", "FunctionalBlockHealth"),
                Check("repairHook", () =>
                {
                    Calls(Target(v + "ActionRepair", "LeftClick", false, none), "Player_NetworkSetup", "CmdRepair");
                    var beam = game.GetType(v + "BeamCommon").Methods.Single(m => m.IsStatic && m.Name == "OnBeamHit"
                        && m.ReturnType.FullName == none && m.Parameters.Select(p => p.ParameterType.FullName)
                        .SequenceEqual(new[] { v + "VoxelRaycastHit", v + "BeamData&" }));
                    Calls(beam, "Player_NetworkSetup", "CmdRepair");
                    Target("Player_NetworkSetup", "CmdRepair", false, none, v + "VoxelEntityID", "UnityEngine.Vector3", single);
                    var args = new[] { v + "VoxelEntityID", "UnityEngine.Vector3", single };
                    Calls(Target("Player_NetworkSetup", "UserCode_CmdRepair", false, none, args), "Player_NetworkSetup", "RpcRepair");
                    Calls(Target("Player_NetworkSetup", "UserCode_RpcRepair", false, none, args), v + "EntityBricks", "OnRepair");
                    var repair = Target(v + "EntityBricks", "OnRepair", false, none, "UnityEngine.Vector3", single);
                    Calls(repair, v + "EntityBricks", "DamageBrick");
                    Calls(repair, v + "ParentEntity", "TryRecoverFromWreck");
                }, "GridAccess", "RepairHookService"),
                Check("gridTelemetry", () => { }, "GridAccess", "GridTelemetryService"),
                Check("modNetwork", () =>
                {
                    if (mirror.GetType("Mirror.NetworkMessage")?.IsInterface != true)
                        throw new InvalidOperationException("Mirror network message interface changed.");
                    foreach (var type in new[] { "Mirror.NetworkServer", "Mirror.NetworkClient" })
                        if (!mirror.GetType(type).Fields.Any(f => f.Name == "handlers" && f.IsStatic &&
                            f.FieldType.FullName == "System.Collections.Generic.Dictionary`2<System.Int32,Mirror.NetworkMessageDelegate>"))
                            throw new MissingFieldException(type, "handlers");
                }, "ModNetworkService"),
                Check("gridRecovery", () =>
                {
                    var original = EvaluateGridRecovery(game);
                    if (!original.Available) throw new InvalidOperationException(original.Reason);
                    Calls(Target(v + "ParentEntity", "RecoverFromWreckStatus", false, none), v + "ParentEntity", "SetGameplayDestroyedState");
                    var state = Target(v + "ParentEntity", "SetGameplayDestroyedState", false, none, boolean);
                    Calls(state, v + "EntitySystems", "SetIsDestroyed");
                    Calls(Target(v + "EntitySystems", "UpdateSystems", false, none, data + "*",
                        v + "BrickEntityResources/ParentData*", v + "CommandStateData/StateData*"), v + "EntitySystems", "get_HullIntegrity");
                }, "GridAccess", "GridRecoveryService")
            };
        }
    }
}
