using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Sevo.Framework.Sdk
{
    public enum ResearchRequirementKind
    {
        ItemConsumption = 1,
        HardwareAnalysis = 2
    }

    public sealed class ResearchRequirement
    {
        private static readonly Regex StockItemPattern = new Regex(@"\Astock:[1-9][0-9]*\z", RegexOptions.CultureInvariant);

        public string ItemKey { get; }
        public int Quantity { get; }
        public ResearchRequirementKind Kind { get; }

        public ResearchRequirement(string itemKey, int quantity, ResearchRequirementKind kind = ResearchRequirementKind.ItemConsumption)
        {
            ValidateItemKey(itemKey);
            if (quantity < 1 || quantity > 1_000_000)
                throw new ArgumentOutOfRangeException(nameof(quantity), "Requirement quantity must be between 1 and 1,000,000.");
            if (!Enum.IsDefined(typeof(ResearchRequirementKind), kind))
                throw new ArgumentOutOfRangeException(nameof(kind), "Unsupported research requirement kind.");
            ItemKey = itemKey;
            Quantity = quantity;
            Kind = kind;
        }

        internal static void ValidateItemKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException("Invalid research item key.");
            if (StockItemPattern.IsMatch(key)) return;
            ContentAllocator.ValidateKey(key);
        }
    }

    public sealed class ResearchNodeDefinition
    {
        private static readonly Regex StockPrereqPattern = new Regex(@"\Astock:[A-Za-z0-9_]+\z", RegexOptions.CultureInvariant);

        public string Key { get; }
        public string DisplayName { get; }
        public string Description { get; }
        public int Tier { get; }
        public IReadOnlyList<string> PrerequisiteKeys { get; }
        public IReadOnlyList<ResearchRequirement> Requirements { get; }
        public IReadOnlyList<string> GatedSchematicKeys { get; }
        public IReadOnlyList<int> GatedStockSchematicIds { get; }
        public IReadOnlyList<string> GatedBrickKeys { get; }
        public bool Repeatable { get; }
        public int MaxLevel { get; }

        public ResearchNodeDefinition(
            string ownerId,
            string localName,
            string displayName,
            string description,
            IEnumerable<ResearchRequirement> requirements,
            IEnumerable<string>? prerequisiteKeys = null,
            IEnumerable<string>? gatedSchematicKeys = null,
            IEnumerable<int>? gatedStockSchematicIds = null,
            IEnumerable<string>? gatedBrickKeys = null,
            int tier = 0,
            bool repeatable = false,
            int maxLevel = 1)
        {
            Key = ownerId + ":" + localName;
            ContentAllocator.ValidateKey(Key);
            if (string.IsNullOrWhiteSpace(displayName))
                throw new ArgumentException("Display name is required.", nameof(displayName));
            if (tier < 0 || tier > 100)
                throw new ArgumentOutOfRangeException(nameof(tier), "Research tier must be within 0..100.");
            if (maxLevel < 1 || maxLevel > 1000)
                throw new ArgumentOutOfRangeException(nameof(maxLevel), "MaxLevel must be within 1..1000.");
            if (!repeatable && maxLevel != 1)
                throw new ArgumentException("Non-repeatable research nodes must have MaxLevel == 1.", nameof(maxLevel));

            var reqs = (requirements ?? throw new ArgumentNullException(nameof(requirements))).ToArray();
            if (reqs.Length == 0 || reqs.Any(r => r == null))
                throw new ArgumentException("At least one non-null research requirement is required.", nameof(requirements));
            if (reqs.Select(r => r.ItemKey).Distinct(StringComparer.Ordinal).Count() != reqs.Length)
                throw new ArgumentException("Duplicate item keys in a research node's requirements are not allowed.", nameof(requirements));

            var prereqs = (prerequisiteKeys ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray();
            foreach (var p in prereqs)
            {
                if (p == Key) throw new InvalidOperationException("A research node cannot depend on itself: " + Key);
                if (!StockPrereqPattern.IsMatch(p)) ContentAllocator.ValidateKey(p);
            }

            var schematics = (gatedSchematicKeys ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray();
            foreach (var s in schematics) ContentAllocator.ValidateKey(s);

            var stockIds = (gatedStockSchematicIds ?? Array.Empty<int>()).Distinct().ToArray();
            if (stockIds.Any(id => id <= 0))
                throw new ArgumentOutOfRangeException(nameof(gatedStockSchematicIds), "Stock schematic IDs must be positive.");

            var bricks = (gatedBrickKeys ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray();
            foreach (var b in bricks) ResearchRequirement.ValidateItemKey(b);

            DisplayName = displayName;
            Description = description ?? "";
            Tier = tier;
            Requirements = Array.AsReadOnly(reqs);
            PrerequisiteKeys = Array.AsReadOnly(prereqs);
            GatedSchematicKeys = Array.AsReadOnly(schematics);
            GatedStockSchematicIds = Array.AsReadOnly(stockIds);
            GatedBrickKeys = Array.AsReadOnly(bricks);
            Repeatable = repeatable;
            MaxLevel = maxLevel;
        }
    }

    public sealed class ResearchProgressSnapshot
    {
        public string Key { get; }
        public bool Unlocked { get; }
        public int CompletedLevel { get; }
        public int MaxLevel { get; }
        public bool PrerequisitesMet { get; }
        public IReadOnlyDictionary<string, int> DeliveredCounts { get; }
        public IReadOnlyDictionary<string, int> RequiredCounts { get; }
        public float FractionComplete { get; }

        public ResearchProgressSnapshot(string key, int completedLevel, int maxLevel, bool prerequisitesMet,
            IReadOnlyDictionary<string, int> deliveredCounts, IReadOnlyDictionary<string, int> requiredCounts)
        {
            Key = key;
            CompletedLevel = completedLevel;
            MaxLevel = maxLevel;
            Unlocked = completedLevel > 0;
            PrerequisitesMet = prerequisitesMet;
            DeliveredCounts = deliveredCounts;
            RequiredCounts = requiredCounts;
            if (completedLevel >= maxLevel)
            {
                FractionComplete = 1f;
            }
            else
            {
                long totalRequired = 0;
                long totalDelivered = 0;
                foreach (var pair in requiredCounts)
                {
                    totalRequired += pair.Value;
                    deliveredCounts.TryGetValue(pair.Key, out int have);
                    totalDelivered += Math.Min(have, pair.Value);
                }
                FractionComplete = totalRequired <= 0 ? 1f : Math.Clamp((float)totalDelivered / totalRequired, 0f, 1f);
            }
        }
    }

    public readonly struct ResearchFeedResult
    {
        public int AcceptedQuantity { get; }
        public bool CompletedLevelNow { get; }
        public int CompletedLevel { get; }
        public string? RejectionReason { get; }

        public ResearchFeedResult(int acceptedQuantity, bool completedLevelNow, int completedLevel, string? rejectionReason = null)
        {
            AcceptedQuantity = acceptedQuantity;
            CompletedLevelNow = completedLevelNow;
            CompletedLevel = completedLevel;
            RejectionReason = rejectionReason;
        }
    }

    public sealed class ResearchCompletionEvent
    {
        public string Key { get; }
        public int CompletedLevel { get; }
        public int MaxLevel { get; }

        public ResearchCompletionEvent(string key, int completedLevel, int maxLevel)
        {
            Key = key;
            CompletedLevel = completedLevel;
            MaxLevel = maxLevel;
        }
    }

    [DataContract]
    public sealed class ResearchDeliveryRecord
    {
        [DataMember(Name = "itemKey", IsRequired = true, Order = 1)] public string ItemKey { get; set; } = "";
        [DataMember(Name = "count", IsRequired = true, Order = 2)] public int Count { get; set; }
    }

    [DataContract]
    public sealed class ResearchNodeStateRecord
    {
        [DataMember(Name = "key", IsRequired = true, Order = 1)] public string Key { get; set; } = "";
        [DataMember(Name = "completedLevel", IsRequired = true, Order = 2)] public int CompletedLevel { get; set; }
        [DataMember(Name = "delivered", IsRequired = true, Order = 3)] public List<ResearchDeliveryRecord> Delivered { get; set; } = new List<ResearchDeliveryRecord>();
    }

    [DataContract]
    public sealed class ResearchProfileState
    {
        [DataMember(Name = "schemaVersion", IsRequired = true, Order = 1)] public int SchemaVersion { get; set; } = 1;
        [DataMember(Name = "lineage", IsRequired = true, Order = 2)] public string Lineage { get; set; } = Guid.NewGuid().ToString("D");
        [DataMember(Name = "nodes", IsRequired = true, Order = 3)] public List<ResearchNodeStateRecord> Nodes { get; set; } = new List<ResearchNodeStateRecord>();
    }

    /// <summary>
    /// Durable, game-independent research graph and progress store keyed by stable namespaced node keys.
    /// </summary>
    public sealed class ResearchGraph
    {
        private readonly Dictionary<string, ResearchNodeDefinition> nodes = new Dictionary<string, ResearchNodeDefinition>(StringComparer.Ordinal);
        private Dictionary<string, NodeProgress> progress = new Dictionary<string, NodeProgress>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> nodesBySchematicKey = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private readonly Dictionary<int, List<string>> nodesByStockSchematicId = new Dictionary<int, List<string>>();
        private readonly Dictionary<string, List<string>> nodesByBrickKey = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        public Guid Lineage { get; }

        public ResearchGraph(Guid? lineage = null)
        {
            Lineage = lineage ?? Guid.NewGuid();
            if (Lineage == Guid.Empty) throw new InvalidOperationException("Research graph lineage cannot be empty.");
        }

        public IReadOnlyCollection<ResearchNodeDefinition> Nodes => nodes.Values;

        public void RegisterNode(ResearchNodeDefinition definition)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (nodes.ContainsKey(definition.Key))
                throw new InvalidOperationException("Duplicate research node key: " + definition.Key);
            nodes.Add(definition.Key, definition);
            foreach (var key in definition.GatedSchematicKeys)
            {
                if (!nodesBySchematicKey.TryGetValue(key, out var list))
                    nodesBySchematicKey[key] = list = new List<string>();
                list.Add(definition.Key);
            }
            foreach (var id in definition.GatedStockSchematicIds)
            {
                if (!nodesByStockSchematicId.TryGetValue(id, out var list))
                    nodesByStockSchematicId[id] = list = new List<string>();
                list.Add(definition.Key);
            }
            foreach (var key in definition.GatedBrickKeys)
            {
                if (!nodesByBrickKey.TryGetValue(key, out var list))
                    nodesByBrickKey[key] = list = new List<string>();
                list.Add(definition.Key);
            }
        }

        public void ValidateGraph()
        {
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);

            void Visit(string key)
            {
                if (visited.Contains(key)) return;
                if (!visiting.Add(key))
                    throw new InvalidOperationException("Cyclic research prerequisite detected involving: " + key);
                if (nodes.TryGetValue(key, out var def))
                {
                    foreach (var prereq in def.PrerequisiteKeys)
                    {
                        if (prereq.StartsWith("stock:", StringComparison.Ordinal)) continue;
                        if (!nodes.ContainsKey(prereq))
                            throw new InvalidOperationException("Missing research prerequisite '" + prereq + "' required by '" + key + "'.");
                        Visit(prereq);
                    }
                }
                visiting.Remove(key);
                visited.Add(key);
            }

            foreach (var key in nodes.Keys.OrderBy(k => k, StringComparer.Ordinal))
                Visit(key);
        }

        public bool IsUnlocked(string key, int minLevel = 1)
        {
            if (minLevel < 1) throw new ArgumentOutOfRangeException(nameof(minLevel));
            return progress.TryGetValue(key, out var state) && state.CompletedLevel >= minLevel;
        }

        public bool ArePrerequisitesMet(string key, Func<string, bool>? isStockResearchUnlocked = null)
        {
            if (!nodes.TryGetValue(key, out var def)) return false;
            foreach (var prereq in def.PrerequisiteKeys)
            {
                if (prereq.StartsWith("stock:", StringComparison.Ordinal))
                {
                    var stockName = prereq.Substring("stock:".Length);
                    if (isStockResearchUnlocked == null || !isStockResearchUnlocked(stockName))
                        return false;
                }
                else if (!IsUnlocked(prereq))
                {
                    return false;
                }
            }
            return true;
        }

        public ResearchProgressSnapshot GetProgress(string key, Func<string, bool>? isStockResearchUnlocked = null)
        {
            if (!nodes.TryGetValue(key, out var def))
                throw new InvalidOperationException("Unknown research node: " + key);
            progress.TryGetValue(key, out var state);
            int level = state?.CompletedLevel ?? 0;
            var required = def.Requirements.ToDictionary(r => r.ItemKey, r => r.Quantity, StringComparer.Ordinal);
            var delivered = new Dictionary<string, int>(StringComparer.Ordinal);
            if (state != null)
                foreach (var pair in state.Delivered)
                    delivered[pair.Key] = pair.Value;
            return new ResearchProgressSnapshot(key, level, def.MaxLevel,
                ArePrerequisitesMet(key, isStockResearchUnlocked),
                new ReadOnlyDictionary<string, int>(delivered),
                new ReadOnlyDictionary<string, int>(required));
        }

        public ResearchFeedResult FeedItem(string nodeKey, string itemKey, int quantity, Func<string, bool>? isStockResearchUnlocked = null)
        {
            if (quantity <= 0)
                return new ResearchFeedResult(0, false, 0, "Quantity must be positive.");
            if (!nodes.TryGetValue(nodeKey, out var def))
                return new ResearchFeedResult(0, false, 0, "Unknown research node: " + nodeKey);
            if (!progress.TryGetValue(nodeKey, out var state))
                progress[nodeKey] = state = new NodeProgress();
            if (state.CompletedLevel >= def.MaxLevel)
                return new ResearchFeedResult(0, false, state.CompletedLevel, "Research node is already at max level.");
            if (!ArePrerequisitesMet(nodeKey, isStockResearchUnlocked))
                return new ResearchFeedResult(0, false, state.CompletedLevel, "Research prerequisites are not met.");

            var requirement = def.Requirements.FirstOrDefault(r => string.Equals(r.ItemKey, itemKey, StringComparison.Ordinal));
            if (requirement == null)
                return new ResearchFeedResult(0, false, state.CompletedLevel, "Item is not required by this research node.");

            state.Delivered.TryGetValue(itemKey, out int current);
            int needed = requirement.Quantity - current;
            if (needed <= 0)
                return new ResearchFeedResult(0, false, state.CompletedLevel, "Requirement is already satisfied.");

            int accepted = Math.Min(quantity, needed);
            state.Delivered[itemKey] = current + accepted;

            bool allMet = def.Requirements.All(r =>
                state.Delivered.TryGetValue(r.ItemKey, out int have) && have >= r.Quantity);
            if (!allMet)
                return new ResearchFeedResult(accepted, false, state.CompletedLevel);

            state.CompletedLevel++;
            state.Delivered.Clear();
            return new ResearchFeedResult(accepted, true, state.CompletedLevel);
        }

        public bool IsSchematicLocked(string? schematicKey, int stockSchematicId)
        {
            if (schematicKey != null && nodesBySchematicKey.TryGetValue(schematicKey, out var byKey))
                foreach (var nodeKey in byKey)
                    if (!IsUnlocked(nodeKey)) return true;
            if (stockSchematicId > 0 && nodesByStockSchematicId.TryGetValue(stockSchematicId, out var byId))
                foreach (var nodeKey in byId)
                    if (!IsUnlocked(nodeKey)) return true;
            return false;
        }

        public bool IsBrickLocked(string brickKey)
        {
            if (nodesByBrickKey.TryGetValue(brickKey, out var list))
                foreach (var nodeKey in list)
                    if (!IsUnlocked(nodeKey)) return true;
            return false;
        }

        public string SaveToJson()
        {
            var payload = new ResearchProfileState
            {
                SchemaVersion = 1,
                Lineage = Lineage.ToString("D"),
                Nodes = progress.OrderBy(p => p.Key, StringComparer.Ordinal).Select(pair => new ResearchNodeStateRecord
                {
                    Key = pair.Key,
                    CompletedLevel = pair.Value.CompletedLevel,
                    Delivered = pair.Value.Delivered.OrderBy(d => d.Key, StringComparer.Ordinal)
                        .Select(d => new ResearchDeliveryRecord { ItemKey = d.Key, Count = d.Value }).ToList()
                }).ToList()
            };
            using var stream = new MemoryStream();
            new DataContractJsonSerializer(typeof(ResearchProfileState)).WriteObject(stream, payload);
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        public void LoadFromJson(string json)
        {
            var state = ParseState(json, Lineage);
            var restored = new Dictionary<string, NodeProgress>(StringComparer.Ordinal);
            foreach (var record in state.Nodes)
            {
                if (record == null || record.Delivered == null) throw new InvalidOperationException("Missing research record.");
                ContentAllocator.ValidateKey(record.Key);
                if (record.CompletedLevel < 0 || record.CompletedLevel > 1000)
                    throw new InvalidOperationException("Invalid research completedLevel for " + record.Key);
                var entry = new NodeProgress { CompletedLevel = record.CompletedLevel };
                if (nodes.TryGetValue(record.Key, out var known) && record.CompletedLevel > known.MaxLevel)
                    throw new InvalidOperationException("Saved research level exceeds declared maximum.");
                {
                    foreach (var d in record.Delivered)
                    {
                        if (d == null || d.Count < 0)
                            throw new InvalidOperationException("Invalid research delivery record for " + record.Key);
                        ResearchRequirement.ValidateItemKey(d.ItemKey);
                        if (known != null && !known.Requirements.Any(r => r.ItemKey == d.ItemKey && d.Count <= r.Quantity))
                            throw new InvalidOperationException("Saved delivery is incompatible with research requirements.");
                        if (!entry.Delivered.TryAdd(d.ItemKey, d.Count)) throw new InvalidOperationException("Duplicate research delivery.");
                    }
                }
                if (!restored.TryAdd(record.Key, entry)) throw new InvalidOperationException("Duplicate saved research node.");
            }
            progress = restored;
        }

        public static ResearchProfileState ParseState(string json, Guid expectedLineage)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 4 * 1024 * 1024)
                throw new InvalidOperationException("Missing or oversized research state JSON.");
            try
            {
                using var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(json), XmlDictionaryReaderQuotas.Max);
                var state = (ResearchProfileState?)new DataContractJsonSerializer(typeof(ResearchProfileState)).ReadObject(reader)
                    ?? throw new InvalidOperationException("Null research state JSON.");
                if (state.SchemaVersion != 1 || !Guid.TryParse(state.Lineage, out var actual) || actual != expectedLineage || state.Nodes == null)
                    throw new InvalidOperationException("Research state schema or profile lineage mismatch.");
                return state;
            }
            catch (Exception exception) when (!(exception is InvalidOperationException))
            {
                throw new InvalidOperationException("Invalid research state JSON.", exception);
            }
        }

        private sealed class NodeProgress
        {
            internal int CompletedLevel;
            internal readonly Dictionary<string, int> Delivered = new Dictionary<string, int>(StringComparer.Ordinal);
        }
    }
}
