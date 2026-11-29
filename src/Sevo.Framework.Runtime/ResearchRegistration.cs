using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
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
                return IsAvailable && graph != null && graph.IsUnlocked(nodeKey, minLevel);
            }
        }

        public static ResearchProgressSnapshot? GetProgress(string nodeKey)
        {
            lock (Gate)
            {
                if (!IsAvailable || graph == null) return null;
                return graph.GetProgress(nodeKey, IsStockResearchUnlocked);
            }
        }

        public static IReadOnlyList<ResearchNodeDefinition> GetNodes()
        {
            lock (Gate)
            {
                return graph != null ? graph.Nodes.ToArray() : Array.Empty<ResearchNodeDefinition>();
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
                if (!IsAvailable || graph == null || activeProfile == null)
                {
                    result = new ResearchFeedResult(0, false, 0, "Research unlock service is unavailable.");
                    return false;
                }
                result = graph.FeedItem(nodeKey, itemKey, quantity, IsStockResearchUnlocked);
                if (result.AcceptedQuantity <= 0)
                    return false;
                try
                {
                    activeProfile.WriteResearchState(graph.SaveToJson());
                }
                catch (Exception exception)
                {
                    warn?.Invoke("Could not persist research progress for '" + nodeKey + "': " + exception.Message);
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

        internal static void Install(Harmony harmony, ProfileSession profile, Action<string> logWarning)
        {
            var isAvailable = AccessTools.DeclaredMethod(typeof(ResearchCommon), nameof(ResearchCommon.IsSchematicAvailable), new[] { typeof(int) })
                ?? throw new MissingMethodException("ResearchCommon.IsSchematicAvailable");

            lock (Gate)
            {
                sealedDeclarations = true;
                activeProfile = profile;
                warn = logWarning;
                var built = new ResearchGraph(profile.ProfileId);
                Callbacks.Clear();
                foreach (var (definition, onCompleted) in Pending)
                {
                    built.RegisterNode(definition);
                    if (onCompleted != null) Callbacks[definition.Key] = onCompleted;
                }
                built.ValidateGraph();
                var saved = profile.ReadResearchState();
                if (saved != null)
                {
                    try { built.LoadFromJson(saved); }
                    catch (Exception exception)
                    {
                        logWarning("Starting with clean research progress because saved state was invalid: " + exception.Message);
                    }
                }
                graph = built;
            }

            harmony.Patch(isAvailable, postfix: new HarmonyMethod(typeof(ResearchRegistration), nameof(GateSchematicAvailability)));
            IsAvailable = true;
        }

        internal static void Disable()
        {
            lock (Gate)
            {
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

        private static void GateSchematicAvailability(int __0, ref bool __result)
        {
            if (!__result || !IsAvailable) return;
            if (PlayerState.gameMode == PlayerState.GameMode.creative) return;
            lock (Gate)
            {
                if (graph == null) return;
                string? schematicKey = ResolveKeelSchematicKey(__0);
                if (graph.IsSchematicLocked(schematicKey, __0))
                    __result = false;
            }
        }

        private static string? ResolveKeelSchematicKey(int schematicId)
        {
            if (schematicId <= 0) return null;
            foreach (var node in graph!.Nodes)
            {
                foreach (var key in node.GatedSchematicKeys)
                    if (RecipeRegistration.TryGetSchematicId(key, out int id) && id == schematicId)
                        return key;
            }
            return null;
        }
    }
}
