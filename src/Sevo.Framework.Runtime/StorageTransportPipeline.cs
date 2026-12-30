using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Network;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>Snapshot of native containers passed into a storage transport tick.</summary>
    public readonly struct StorageTransportFrame
    {
        public StorageContext Context { get; }
        public object? InventorySync { get; }
        public NativeArray<Vector4> VectorDatas { get; }
        public NativeArray<float> FloatDatas { get; }
        public NativeArray<EntitySystemResources.EntitySystemData> EntitySystemDatas { get; }
        public float Time { get; }
        public float DeltaTime { get; }
        public int FrameCount { get; }
        public int DebugStorageId { get; }

        public StorageTransportFrame(
            StorageContext context,
            object? inventorySync,
            NativeArray<Vector4> vectorDatas,
            NativeArray<float> floatDatas,
            NativeArray<EntitySystemResources.EntitySystemData> entitySystemDatas,
            float time,
            float deltaTime,
            int frameCount,
            int debugStorageId)
        {
            Context = context;
            InventorySync = inventorySync;
            VectorDatas = vectorDatas;
            FloatDatas = floatDatas;
            EntitySystemDatas = entitySystemDatas;
            Time = time;
            DeltaTime = deltaTime;
            FrameCount = frameCount;
            DebugStorageId = debugStorageId;
        }
    }

    /// <summary>
    /// Reusable hook over the single-caller StorageJobs.ScheduleFromGraph entry point.
    /// Allows mods to replace the Burst TransferJob with a managed transport implementation
    /// while falling back safely to stock behavior if no handler claims the tick or on error.
    /// </summary>
    public static class StorageTransportPipeline
    {
        private sealed class HandlerEntry
        {
            internal string OwnerId { get; }
            internal Func<StorageTransportFrame, bool> Handler { get; }
            internal HandlerEntry(string ownerId, Func<StorageTransportFrame, bool> handler)
            {
                OwnerId = ownerId;
                Handler = handler;
            }
        }

        private sealed class GuardEntry
        {
            internal string OwnerId { get; }
            internal Func<StorageContainerData, int, StorageContainerData, bool> Guard { get; }
            internal GuardEntry(string ownerId, Func<StorageContainerData, int, StorageContainerData, bool> guard)
            {
                OwnerId = ownerId;
                Guard = guard;
            }
        }

        private sealed class DisposableLease : IDisposable
        {
            private readonly Action onDispose;
            private bool disposed;
            internal DisposableLease(Action onDispose) => this.onDispose = onDispose;
            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                onDispose();
            }
        }

        private static readonly object Gate = new object();
        private static readonly List<HandlerEntry> Handlers = new List<HandlerEntry>();
        private static readonly List<GuardEntry> Guards = new List<GuardEntry>();
        private static readonly HashSet<string> LoggedErrors = new HashSet<string>(StringComparer.Ordinal);

        private static FieldInfo? mddJobField;
        private static FieldInfo? mddVectorField;
        private static FieldInfo? mddFloatField;
        private static MethodInfo? invSyncBatchGetter;
        private static bool enabled;
        private static Action<string>? warnLog;

        public static bool IsAvailable => enabled;

        public static IDisposable RegisterTransportHandler(string ownerId, Func<StorageTransportFrame, bool> handler)
        {
            if (string.IsNullOrWhiteSpace(ownerId)) throw new ArgumentException("Owner ID is required.", nameof(ownerId));
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            var entry = new HandlerEntry(ownerId, handler);
            lock (Gate) Handlers.Add(entry);
            return new DisposableLease(() => { lock (Gate) Handlers.Remove(entry); });
        }

        public static IDisposable RegisterQueryTraversalGuard(string ownerId, Func<StorageContainerData, int, StorageContainerData, bool> canTraverse)
        {
            if (string.IsNullOrWhiteSpace(ownerId)) throw new ArgumentException("Owner ID is required.", nameof(ownerId));
            if (canTraverse == null) throw new ArgumentNullException(nameof(canTraverse));
            var entry = new GuardEntry(ownerId, canTraverse);
            lock (Gate) Guards.Add(entry);
            return new DisposableLease(() => { lock (Gate) Guards.Remove(entry); });
        }

        public static bool CanTraverseEdge(StorageContainerData fromData, int neighborPortIndex, StorageContainerData toData)
        {
            GuardEntry[] snapshot;
            lock (Gate)
            {
                if (Guards.Count == 0) return true;
                snapshot = Guards.ToArray();
            }
            for (int i = 0; i < snapshot.Length; i++)
            {
                try
                {
                    if (!snapshot[i].Guard(fromData, neighborPortIndex, toData))
                        return false;
                }
                catch (Exception ex)
                {
                    if (LoggedErrors.Add("guard:" + snapshot[i].OwnerId))
                        warnLog?.Invoke($"StorageTransportPipeline guard '{snapshot[i].OwnerId}' failed: {ex.GetBaseException().Message}");
                }
            }
            return true;
        }

        internal static void Install(Harmony harmony, Action<string> warn)
        {
            warnLog = warn;
            var schedule = typeof(StorageJobs).GetMethod(
                "ScheduleFromGraph",
                BindingFlags.Static | BindingFlags.Public,
                null,
                new[] { typeof(JobHandle) },
                null) ?? throw new InvalidOperationException("Missing StorageJobs.ScheduleFromGraph.");

            mddJobField = typeof(MaterialDynamicData).GetField("job", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Missing MaterialDynamicData.job.");
            var updateJobType = mddJobField.FieldType;
            mddVectorField = updateJobType.GetField("vectorDatas", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Missing MaterialDynamicData.UpdateJob.vectorDatas.");
            mddFloatField = updateJobType.GetField("floatDatas", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Missing MaterialDynamicData.UpdateJob.floatDatas.");
            invSyncBatchGetter = typeof(InventorySynchronization).GetMethod("get_StorageBatch", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

            harmony.Patch(schedule, prefix: new HarmonyMethod(typeof(StorageTransportPipeline), nameof(BeforeScheduleFromGraph)));
            enabled = true;
        }

        internal static void Disable()
        {
            enabled = false;
            lock (Gate)
            {
                Handlers.Clear();
                Guards.Clear();
            }
            LoggedErrors.Clear();
        }

        private static bool BeforeScheduleFromGraph(JobHandle dependency, ref JobHandle __result)
        {
            if (!enabled || PlayerState.InLoadingScreen)
                return true;

            HandlerEntry[] snapshot;
            lock (Gate)
            {
                if (Handlers.Count == 0)
                    return true;
                snapshot = Handlers.ToArray();
            }

            try
            {
                dependency.Complete();

                object? jobObj = mddJobField?.GetValue(null);
                var vecDatas = jobObj != null && mddVectorField != null
                    ? (NativeArray<Vector4>)mddVectorField.GetValue(jobObj)
                    : default;
                var fltDatas = jobObj != null && mddFloatField != null
                    ? (NativeArray<float>)mddFloatField.GetValue(jobObj)
                    : default;
                var sysList = EntitySystemResources.datas;
                var sysDatas = sysList.IsCreated ? sysList.AsArray() : default;

                var frame = new StorageTransportFrame(
                    StorageCommon.CONTEXT,
                    invSyncBatchGetter?.Invoke(null, null),
                    vecDatas,
                    fltDatas,
                    sysDatas,
                    UnityEngine.Time.timeSinceLevelLoad,
                    UnityEngine.Time.deltaTime,
                    UnityEngine.Time.frameCount,
                    StorageJobs.DebugStorageId);

                for (int i = 0; i < snapshot.Length; i++)
                {
                    try
                    {
                        if (snapshot[i].Handler(frame))
                        {
                            StorageJobs.handle = default;
                            __result = default;
                            return false;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (LoggedErrors.Add("handler:" + snapshot[i].OwnerId))
                            warnLog?.Invoke($"StorageTransportPipeline handler '{snapshot[i].OwnerId}' failed; falling back to stock TransferJob: {ex.GetBaseException().Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                if (LoggedErrors.Add("pipeline"))
                    warnLog?.Invoke($"StorageTransportPipeline dispatch failed; falling back to stock TransferJob: {ex.GetBaseException().Message}");
            }

            return true;
        }
    }
}
