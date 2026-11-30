using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using System.IO;
using Game;
using Manager;
using VoxelEngine;
using Sevo.Framework.Sdk;
using VoxelEngine.Crafting;

namespace Sevo.Framework.Runtime
{
    /// <summary>
    /// Reusable, opt-in research node registration and schematic unlock gate service.
    /// Mods register namespaced research nodes during Awake; progress persists per managed profile using durable keys.
    /// </summary>
    public static class ResearchRegistration
    {
        private static readonly object Gate = new object();
        private static readonly List<(ResearchNodeDefinition Definition, Action<ResearchCompletionEvent>? OnCompleted)> Pending =
            new List<(ResearchNodeDefinition, Action<ResearchCompletionEvent>?)>();
        private static readonly Dictionary<string, Action<ResearchCompletionEvent>> Callbacks =
            new Dictionary<string, Action<ResearchCompletionEvent>>(StringComparer.Ordinal);
        private static ResearchGraph? graph;
        private static ProfileSession? activeProfile;
        private static Action<string>? warn;
        private static bool sealedDeclarations;

        private static readonly Dictionary<int, (string Key, object Native)> BrickKeys = new Dictionary<int, (string, object)>();
        private static Harmony? pendingPatches;
        private static Harmony? buildPatches;
        public static bool PlacementGateAvailable { get; private set; }
        private static FileStream? storageLock;
        private static string? currentLineage;
        private static bool loadFailed;

        internal static void PublishBrickKeys(ContentAllocator allocator, NativeRegistrationSession session)
        {
            if (!IsAvailable && pendingPatches == null) return;
            lock (Gate)
            {
                BrickKeys.Clear();
                var owned = session.Owned;
                foreach (var mapping in RegistryJson.Read(allocator.ToJson()).Mappings)
                    if (!mapping.Tombstone && mapping.Kind == ResourceKind.Brick && owned.TryGetValue(mapping.Id, out var brick))
                        BrickKeys[mapping.Id] = (mapping.Key, brick);
            }
        }

        public static bool IsAvailable { get; private set; }

        /// <summary>Declares a namespaced research node before native resource initialization.</summary>
        public static void Register(ResearchNodeDefinition definition, Action<ResearchCompletionEvent>? onCompleted = null)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            lock (Gate)
            {
                if (sealedDeclarations)
                    throw new InvalidOperationException("Research node declarations are closed for this process.");
                if (Pending.Any(item => string.Equals(item.Definition.Key, definition.Key, StringComparison.Ordinal)))
                    throw new InvalidOperationException("Duplicate research node declaration: " + definition.Key);
                Pending.Add((definition, onCompleted));
            }
        }

        public static bool IsUnlocked(string nodeKey, int minLevel = 1)
        {
            lock (Gate)
            {
                return EnsureWorld() && graph!.IsUnlocked(nodeKey, minLevel);
            }
        }

        public static ResearchProgressSnapshot? GetProgress(string nodeKey)
        {
            lock (Gate)
            {
                if (!EnsureWorld()) return null;
                return graph!.GetProgress(nodeKey, IsStockResearchUnlocked);
            }
        }

        public static IReadOnlyList<ResearchNodeDefinition> GetNodes()
        {
            lock (Gate)
            {
                return Pending.Select(node => node.Definition).ToArray();
            }
        }

        /// <summary>
        /// Feeds item stacks (crafted packs or hardware analysis items) into an active research node,
        /// persisting durable progress and invoking completion callbacks when a level finishes.
        /// </summary>
        public static bool TryFeedItem(string nodeKey, string itemKey, int quantity, out ResearchFeedResult result)
        {
            Action<ResearchCompletionEvent>? callback = null;
            ResearchCompletionEvent? completionEvent = null;
            lock (Gate)
            {
                if (!EnsureWorld() || graph == null || activeProfile == null || currentLineage == null)
                {
                    result = new ResearchFeedResult(0, false, 0, "Research unlock service is unavailable.");
                    return false;
                }
                var previous = graph.SaveToJson();
                result = graph.FeedItem(nodeKey, itemKey, quantity, IsStockResearchUnlocked);
                if (result.AcceptedQuantity <= 0)
                    return false;
                try
                {
                    activeProfile.WriteResearchState(currentLineage, graph.SaveToJson());
                }
                catch (Exception exception)
                {
                    graph.LoadFromJson(previous);
                    result = new ResearchFeedResult(0, false, 0, "Research state could not be saved.");
                    warn?.Invoke("Could not persist research progress for '" + nodeKey + "': " + exception.Message);
                    return false;
                }
                if (result.CompletedLevelNow && Callbacks.TryGetValue(nodeKey, out var registered))
                {
                    var node = graph.Nodes.First(n => n.Key == nodeKey);
                    callback = registered;
                    completionEvent = new ResearchCompletionEvent(nodeKey, result.CompletedLevel, node.MaxLevel);
                }
            }
            if (callback != null && completionEvent != null)
            {
                try { callback(completionEvent); }
                catch (Exception exception) { warn?.Invoke("Research completion callback failed for '" + nodeKey + "': " + exception.Message); }
            }
            return true;
        }

        /// <summary>Offer one native inventory stack from a research station or a separately selected cargo block.</summary>
        public static bool TryFeedFromStorage(BrickCoord storage, string nodeKey, string itemKey, int maximum,
            out ResearchFeedResult result)
        {
            result = new ResearchFeedResult(0, false, 0, "No eligible research input.");
            if (maximum < 1 || !IsAvailable || !NativeMachinePort.TryStorageAt(storage, out var container)
                || !NativeMachinePort.TryItem(itemKey, 1, out var identity)) return false;
            var progress = GetProgress(nodeKey);
            if (progress == null || !progress.PrerequisitesMet || progress.CompletedLevel >= progress.MaxLevel
                || !progress.RequiredCounts.TryGetValue(itemKey, out var required)) return false;
            progress.DeliveredCounts.TryGetValue(itemKey, out var delivered);
            int room = Math.Min(maximum, required - delivered);
            if (room <= 0) return false;
            var context = StorageCommon.CONTEXT;
            foreach (var stack in NativeMachinePort.Stacks(container, identity))
            {
                int quantity = (int)Math.Min(room, Math.Floor(stack.quantity));
                if (quantity < 1) continue;
                var reserved = StorageCommon.PopupItemQuantity(container.id, stack.id, quantity, context);
                if (reserved.id <= 0) return false;
                bool consumed = false;
                try
                {
                    if (reserved.quantity != quantity) return false;
                    consumed = TryFeedItem(nodeKey, itemKey, quantity, out result);
                    return consumed;
                }
                finally
                {
                    if (consumed) context.ReleaseItemData(reserved, 7624, ItemOperationType.releaseData);
                    else if (!NativeMachinePort.Restore(container.id, reserved, context))
                        throw new InvalidOperationException("Could not restore reserved research input.");
                }
            }
            return false;
        }

        internal static void Install(Harmony harmony, ProfileSession profile, Action<string> logWarning)
        {
            activeProfile = profile;
            warn = logWarning;
            pendingPatches = harmony;
        }

        internal static void Activate()
        {
            var harmony = pendingPatches;
            if (harmony == null) return;
            pendingPatches = null;
            try
            {
                harmony.Patch(AccessTools.DeclaredMethod(typeof(ResearchCommon), nameof(ResearchCommon.IsSchematicAvailable), new[] { typeof(int) }),
                    postfix: new HarmonyMethod(typeof(ResearchRegistration), nameof(GateSchematicAvailability)));
                harmony.Patch(AccessTools.DeclaredMethod(typeof(SaveManager), "ResetGame"),
                    prefix: new HarmonyMethod(typeof(ResearchRegistration), nameof(ResetWorld)));
                if (Pending.Any(node => node.Definition.GatedBrickKeys.Count > 0))
                    harmony.Patch(AccessTools.DeclaredMethod(typeof(NetworkedBuilder), nameof(NetworkedBuilder.LocalVoxelAction)),
                        prefix: new HarmonyMethod(typeof(ResearchRegistration), nameof(AllowBuildRequest)));
                IsAvailable = true;
                sealedDeclarations = true;
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                Disable();
                throw new InvalidOperationException("Research unlock gates unavailable. " + ex, ex);
            }
            if (Pending.Any(node => node.Definition.GatedBrickKeys.Count > 0)) InstallBuildObservers();
        }

        private static void InstallBuildObservers()
        {
            var patches = new Harmony(Plugin.Id + ".researchBrickPlacement");
            buildPatches = patches;
            try
            {
                // Detouring CanBuild also JITs the game's UI help repository; that constructor indexes
                // AssetRepoIcons.ActionsSpritesMapping. Observe the producer before touching CanBuild.
                patches.Patch(AccessTools.DeclaredMethod(typeof(AssetRepoIcons), nameof(AssetRepoIcons.LoadResources), new[] { typeof(bool) }),
                    postfix: new HarmonyMethod(typeof(ResearchRegistration), nameof(ActivateBuildWhenReady)));
                patches.Patch(AccessTools.DeclaredMethod(typeof(ActionBuild), "Start", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(ResearchRegistration), nameof(ActivateBuildWhenReady)));
                ActivateBuildWhenReady();
            }
            catch (Exception ex) { ReportBuildFailure(ex); }
        }

        private static void ActivateBuildWhenReady()
        {
            var icons = AssetRepoIcons.ActionsSpritesMapping;
            if (buildPatches == null || PlacementGateAvailable || icons == null
                || ((AssetRepoIcons.IconType[])Enum.GetValues(typeof(AssetRepoIcons.IconType))).Any(icon => (uint)(int)icon >= (uint)icons.Length)) return;
            try
            {
                buildPatches.Patch(AccessTools.DeclaredMethod(typeof(ActionBuild), "CanBuild", Type.EmptyTypes),
                    postfix: new HarmonyMethod(typeof(ResearchRegistration), nameof(GatePlayerBuild)));
                PlacementGateAvailable = true;
            }
            catch (Exception ex) { ReportBuildFailure(ex); }
        }

        private static void ReportBuildFailure(Exception exception)
        {
            var patches = buildPatches;
            buildPatches = null;
            try { patches?.UnpatchSelf(); }
            finally { warn?.Invoke("Survival brick placement research gate unavailable: " + exception); }
        }

        private static void ResetWorld()
        {
            lock (Gate)
            {
                graph = null;
                currentLineage = null;
                storageLock?.Dispose();
                storageLock = null;
                loadFailed = false;
            }
        }

        private static bool EnsureWorld()
        {
            if (!IsAvailable || activeProfile == null || !GameloopManager.IsMainThread ||
                !FunctionalCommandState.IsSolo || !activeProfile.TryGetSaveLineage(out var lineage))
                return false;
            if (lineage == currentLineage) return !loadFailed && graph != null;
            ResetWorld();
            currentLineage = lineage;
            sealedDeclarations = true;
            try
            {
                var built = new ResearchGraph(Guid.Parse(lineage));
                Callbacks.Clear();
                foreach (var (definition, onCompleted) in Pending)
                {
                    built.RegisterNode(definition);
                    if (onCompleted != null) Callbacks.Add(definition.Key, onCompleted);
                }
                built.ValidateGraph();
                storageLock = activeProfile.AcquireSaveState("research-state", lineage);
                var saved = activeProfile.ReadResearchState(lineage);
                if (saved != null) built.LoadFromJson(saved);
                graph = built;
                return true;
            }
            catch (Exception exception)
            {
                loadFailed = true;
                warn?.Invoke("Research progress unavailable for this save. " + exception.Message);
                return false;
            }
        }

        internal static void Disable()
        {
            lock (Gate)
            {
                pendingPatches = null;
                buildPatches?.UnpatchSelf();
                buildPatches = null;
                PlacementGateAvailable = false;
                ResetWorld();
                IsAvailable = false;
                graph = null;
                activeProfile = null;
                Callbacks.Clear();
            }
        }

        private static bool IsStockResearchUnlocked(string stockResearchName)
        {
            if (Enum.TryParse<ResearchId>(stockResearchName, ignoreCase: false, out var id))
                return ResearchCommon.IsUnlocked(id);
            return false;
        }

        private static string? ManagedBrickKey(int id)
        {
            return BrickKeys.TryGetValue(id, out var managed) && Brick.BRICK_INDEX != null
                && (uint)id < (uint)Brick.BRICK_INDEX.Length && ReferenceEquals(Brick.BRICK_INDEX[id], managed.Native)
                ? managed.Key : null;
        }

        private static bool GatesBrick(ResearchNodeDefinition node, int id, string? managedKey)
            => id > 0 && (managedKey != null ? node.GatedBrickKeys.Contains(managedKey)
                : node.GatedBrickKeys.Contains("stock:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        private static bool AllowBuildRequest(VoxelActionData __0)
            => __0.type != VoxelActionType.build || MayBuild(__0.brickData.brickId);

        private static void GatePlayerBuild(Brick ___brick, ref bool __result)
        {
            if (__result && ___brick != null) __result = MayBuild(___brick.brickID);
        }

        private static bool MayBuild(int id)
        {
            if (!IsAvailable || !FunctionalCommandState.IsSolo || PlayerState.gameMode == PlayerState.GameMode.creative) return true;
            lock (Gate)
            {
                string? key = ManagedBrickKey(id);
                foreach (var (node, _) in Pending)
                {
                    if (!GatesBrick(node, id, key)) continue;
                    if (!EnsureWorld() || !graph!.IsUnlocked(node.Key)) return false;
                }
                return true;
            }
        }

        private static void GateSchematicAvailability(int __0, ref bool __result)
        {
            if (!__result || !IsAvailable) return;
            if (PlayerState.gameMode == PlayerState.GameMode.creative) return;
            lock (Gate)
            {
                if (!FunctionalCommandState.IsSolo || Pending.Count == 0) return;
                bool ready = EnsureWorld();
                string? brickKey = null;
                int brickId = 0;
                var table = CraftingSchematic.Index;
                if (table != null && (uint)__0 < (uint)table.Length && table[__0].id == __0
                    && table[__0].output.itemType == WorldItemType.brick)
                {
                    brickId = table[__0].output.id;
                    brickKey = ManagedBrickKey(brickId);
                }
                foreach (var (node, _) in Pending)
                {
                    if (ready && graph!.IsUnlocked(node.Key)) continue;
                    if (node.GatedStockSchematicIds.Contains(__0)
                        || GatesBrick(node, brickId, brickKey)
                        || node.GatedSchematicKeys.Any(key => RecipeRegistration.TryGetSchematicId(key, out var id) && id == __0))
                    {
                        __result = false;
                        return;
                    }
                }
            }
        }
    }
}
