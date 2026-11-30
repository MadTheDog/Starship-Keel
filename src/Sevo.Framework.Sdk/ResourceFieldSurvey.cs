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
    /// <summary>Descriptor of one celestial body passed to deterministic resource field providers.</summary>
    public sealed class ResourceBodyDescriptor
    {
        public ulong SystemSeed { get; }
        public ulong BodyId { get; }
        public string BodyName { get; }
        public double RadiusMeters { get; }
        public bool HasOcean { get; }
        public string BodyTypeTag { get; }

        public ResourceBodyDescriptor(ulong systemSeed, ulong bodyId, string bodyName, double radiusMeters,
            bool hasOcean = false, string bodyTypeTag = "telluric")
        {
            if (!double.IsFinite(radiusMeters) || radiusMeters <= 0d)
                throw new ArgumentOutOfRangeException(nameof(radiusMeters), "Body radius must be finite and positive.");
            SystemSeed = systemSeed;
            BodyId = bodyId;
            BodyName = string.IsNullOrWhiteSpace(bodyName) ? bodyId.ToString() : bodyName;
            RadiusMeters = radiusMeters;
            HasOcean = hasOcean;
            BodyTypeTag = string.IsNullOrWhiteSpace(bodyTypeTag) ? "unknown" : bodyTypeTag;
        }
    }

    /// <summary>Deterministic body-level resource site returned by a field provider.</summary>
    public sealed class ResourceSiteRecord
    {
        private static readonly Regex SiteKeyPattern = new Regex(@"\A[a-z0-9]+(?:[._-][a-z0-9]+)*\z", RegexOptions.CultureInvariant);

        public string SiteKey { get; }
        public string ProviderKey { get; }
        public string ResourceClassKey { get; }
        public ulong SystemSeed { get; }
        public ulong BodyId { get; }
        public double LocalX { get; }
        public double LocalY { get; }
        public double LocalZ { get; }
        public float DepthMeters { get; }
        public bool IsUnderwater { get; }
        public float Richness { get; }
        public double InitialReserve { get; }
        public bool IsInfiniteReserve => InitialReserve <= 0d;

        public ResourceSiteRecord(
            string siteKey,
            string providerKey,
            string resourceClassKey,
            ulong systemSeed,
            ulong bodyId,
            double localX,
            double localY,
            double localZ,
            float depthMeters,
            bool isUnderwater,
            float richness,
            double initialReserve = 0d)
        {
            if (string.IsNullOrWhiteSpace(siteKey) || siteKey.Length > 128 || !SiteKeyPattern.IsMatch(siteKey))
                throw new InvalidOperationException("Invalid site key: " + siteKey);
            ContentAllocator.ValidateKey(providerKey);
            ContentAllocator.ValidateKey(resourceClassKey);
            if (!double.IsFinite(localX) || !double.IsFinite(localY) || !double.IsFinite(localZ))
                throw new ArgumentOutOfRangeException(nameof(localX), "Site coordinates must be finite.");
            if (!float.IsFinite(depthMeters) || depthMeters < 0f || depthMeters > 100_000f)
                throw new ArgumentOutOfRangeException(nameof(depthMeters), "Depth must be finite and within [0, 100000] meters.");
            if (!float.IsFinite(richness) || richness <= 0f || richness > 100f)
                throw new ArgumentOutOfRangeException(nameof(richness), "Richness must be finite and within (0, 100].");
            if (!double.IsFinite(initialReserve) || initialReserve < 0d)
                throw new ArgumentOutOfRangeException(nameof(initialReserve), "InitialReserve must be finite and non-negative (0 means infinite).");

            SiteKey = siteKey;
            ProviderKey = providerKey;
            ResourceClassKey = resourceClassKey;
            SystemSeed = systemSeed;
            BodyId = bodyId;
            LocalX = localX;
            LocalY = localY;
            LocalZ = localZ;
            DepthMeters = depthMeters;
            IsUnderwater = isUnderwater;
            Richness = richness;
            InitialReserve = initialReserve;
        }
    }

    /// <summary>System-level broad scan summary per body and resource class (omits exact coordinates).</summary>
    public sealed class SystemBroadScanEntry
    {
        public ulong SystemSeed { get; }
        public ulong BodyId { get; }
        public string BodyName { get; }
        public string ResourceClassKey { get; }
        public int SiteCount { get; }
        public int DiscoveredSiteCount { get; }
        public float MaxRichness { get; }
        public bool AnyUnderwater { get; }
        public bool AnySubsurface { get; }

        public SystemBroadScanEntry(ulong systemSeed, ulong bodyId, string bodyName, string resourceClassKey,
            int siteCount, int discoveredSiteCount, float maxRichness, bool anyUnderwater, bool anySubsurface)
        {
            SystemSeed = systemSeed;
            BodyId = bodyId;
            BodyName = bodyName;
            ResourceClassKey = resourceClassKey;
            SiteCount = siteCount;
            DiscoveredSiteCount = discoveredSiteCount;
            MaxRichness = maxRichness;
            AnyUnderwater = anyUnderwater;
            AnySubsurface = anySubsurface;
        }
    }

    /// <summary>Directional local/orbital scan contact with bearing, distance, signal falloff, and live persistent state.</summary>
    public sealed class DirectionalSurveyContact
    {
        public string ProviderKey { get; }
        public string SiteKey { get; }
        public string ResourceClassKey { get; }
        public ulong SystemSeed { get; }
        public ulong BodyId { get; }
        public double DistanceMeters { get; }
        public double BearingX { get; }
        public double BearingY { get; }
        public double BearingZ { get; }
        public float SignalStrength { get; }
        public float DepthMeters { get; }
        public bool IsUnderwater { get; }
        public float Richness { get; }
        public bool Discovered { get; }
        public int AnchoredExtractors { get; }
        public double RemainingReserve { get; }
        public bool IsInfiniteReserve { get; }

        public DirectionalSurveyContact(
            ResourceSiteRecord site,
            double distanceMeters,
            double bearingX,
            double bearingY,
            double bearingZ,
            float signalStrength,
            bool discovered,
            int anchoredExtractors,
            double remainingReserve)
        {
            ProviderKey = site.ProviderKey;
            SiteKey = site.SiteKey;
            ResourceClassKey = site.ResourceClassKey;
            SystemSeed = site.SystemSeed;
            BodyId = site.BodyId;
            DistanceMeters = distanceMeters;
            BearingX = bearingX;
            BearingY = bearingY;
            BearingZ = bearingZ;
            SignalStrength = signalStrength;
            DepthMeters = site.DepthMeters;
            IsUnderwater = site.IsUnderwater;
            Richness = site.Richness;
            Discovered = discovered;
            AnchoredExtractors = anchoredExtractors;
            RemainingReserve = remainingReserve;
            IsInfiniteReserve = site.IsInfiniteReserve;
        }
    }

    /// <summary>Immutable snapshot of persistent per-save state for one deterministic resource site.</summary>
    public sealed class ResourceSiteStateSnapshot
    {
        public ulong SystemSeed { get; }
        public ulong BodyId { get; }
        public string ProviderKey { get; }
        public string SiteKey { get; }
        public bool Discovered { get; }
        public int AnchoredExtractorCount { get; }
        public double ExtractedTotal { get; }
        public string? CustomTag { get; }

        public ResourceSiteStateSnapshot(ulong systemSeed, ulong bodyId, string providerKey, string siteKey,
            bool discovered, int anchoredExtractorCount, double extractedTotal, string? customTag)
        {
            SystemSeed = systemSeed;
            BodyId = bodyId;
            ProviderKey = providerKey;
            SiteKey = siteKey;
            Discovered = discovered;
            AnchoredExtractorCount = anchoredExtractorCount;
            ExtractedTotal = extractedTotal;
            CustomTag = customTag;
        }
    }

    [DataContract]
    public sealed class ResourceSiteStateRecord
    {
        [DataMember(Name = "systemSeed", IsRequired = true, Order = 1)] public ulong SystemSeed { get; set; }
        [DataMember(Name = "bodyId", IsRequired = true, Order = 2)] public ulong BodyId { get; set; }
        [DataMember(Name = "providerKey", IsRequired = true, Order = 3)] public string ProviderKey { get; set; } = "";
        [DataMember(Name = "siteKey", IsRequired = true, Order = 4)] public string SiteKey { get; set; } = "";
        [DataMember(Name = "discovered", IsRequired = true, Order = 5)] public bool Discovered { get; set; }
        [DataMember(Name = "anchoredExtractors", IsRequired = true, Order = 6)] public int AnchoredExtractors { get; set; }
        [DataMember(Name = "extractedTotal", IsRequired = true, Order = 7)] public double ExtractedTotal { get; set; }
        [DataMember(Name = "customTag", IsRequired = false, Order = 8)] public string? CustomTag { get; set; }
    }

    [DataContract]
    public sealed class ResourceSiteStoreDocument
    {
        [DataMember(Name = "schemaVersion", IsRequired = true, Order = 1)] public int SchemaVersion { get; set; } = 1;
        [DataMember(Name = "lineage", IsRequired = true, Order = 2)] public string Lineage { get; set; } = Guid.NewGuid().ToString("D");
        [DataMember(Name = "sites", IsRequired = true, Order = 3)] public List<ResourceSiteStateRecord> Sites { get; set; } = new List<ResourceSiteStateRecord>();
    }

    /// <summary>
    /// Durable per-save store keyed by <c>(systemSeed, bodyId, providerKey, siteKey)</c> tracking discovery,
    /// anchored extractor counts, and extracted reserve totals without mutating terrain voxels.
    /// </summary>
    public sealed class ResourceSiteStateStore
    {
        private readonly Dictionary<(ulong SystemSeed, ulong BodyId, string ProviderKey, string SiteKey), MutableState> entries =
            new Dictionary<(ulong, ulong, string, string), MutableState>();

        public Guid Lineage { get; }

        public ResourceSiteStateStore(Guid? lineage = null)
        {
            Lineage = lineage ?? Guid.NewGuid();
            if (Lineage == Guid.Empty) throw new InvalidOperationException("Resource site store lineage cannot be empty.");
        }

        public ResourceSiteStateSnapshot GetState(ulong systemSeed, ulong bodyId, string providerKey, string siteKey)
        {
            ValidateSiteIdentity(providerKey, siteKey);
            if (entries.TryGetValue((systemSeed, bodyId, providerKey, siteKey), out var state))
                return new ResourceSiteStateSnapshot(systemSeed, bodyId, providerKey, siteKey,
                    state.Discovered, state.AnchoredExtractors, state.ExtractedTotal, state.CustomTag);
            return new ResourceSiteStateSnapshot(systemSeed, bodyId, providerKey, siteKey, false, 0, 0d, null);
        }

        public ResourceSiteStateSnapshot MarkDiscovered(ulong systemSeed, ulong bodyId, string providerKey, string siteKey, string? customTag = null)
        {
            if (customTag != null) customTag = ValidateTag(customTag);
            var entry = GetOrCreate(systemSeed, bodyId, providerKey, siteKey);
            entry.Discovered = true;
            if (customTag != null) entry.CustomTag = customTag;
            return ToSnapshot(systemSeed, bodyId, providerKey, siteKey, entry);
        }

        public ResourceSiteStateSnapshot SetAnchoredExtractors(ulong systemSeed, ulong bodyId, string providerKey, string siteKey, int count)
        {
            if (count < 0 || count > 10_000) throw new ArgumentOutOfRangeException(nameof(count), "Anchored extractor count must be within [0, 10000].");
            var entry = GetOrCreate(systemSeed, bodyId, providerKey, siteKey);
            entry.AnchoredExtractors = count;
            return ToSnapshot(systemSeed, bodyId, providerKey, siteKey, entry);
        }

        public ResourceSiteStateSnapshot RecordExtraction(ulong systemSeed, ulong bodyId, string providerKey, string siteKey, double extractedAmount)
        {
            if (!double.IsFinite(extractedAmount) || extractedAmount < 0d)
                throw new ArgumentOutOfRangeException(nameof(extractedAmount), "Extracted amount must be finite and non-negative.");
            var entry = GetOrCreate(systemSeed, bodyId, providerKey, siteKey);
            double total = entry.ExtractedTotal + extractedAmount;
            if (!double.IsFinite(total)) throw new ArgumentOutOfRangeException(nameof(extractedAmount), "Accumulated yield must be finite.");
            entry.ExtractedTotal = total;
            return ToSnapshot(systemSeed, bodyId, providerKey, siteKey, entry);
        }

        public string SaveToJson()
        {
            var doc = new ResourceSiteStoreDocument
            {
                SchemaVersion = 1,
                Lineage = Lineage.ToString("D"),
                Sites = entries
                    .OrderBy(p => p.Key.SystemSeed).ThenBy(p => p.Key.BodyId)
                    .ThenBy(p => p.Key.ProviderKey, StringComparer.Ordinal)
                    .ThenBy(p => p.Key.SiteKey, StringComparer.Ordinal)
                    .Select(pair => new ResourceSiteStateRecord
                    {
                        SystemSeed = pair.Key.SystemSeed,
                        BodyId = pair.Key.BodyId,
                        ProviderKey = pair.Key.ProviderKey,
                        SiteKey = pair.Key.SiteKey,
                        Discovered = pair.Value.Discovered,
                        AnchoredExtractors = pair.Value.AnchoredExtractors,
                        ExtractedTotal = pair.Value.ExtractedTotal,
                        CustomTag = pair.Value.CustomTag
                    }).ToList()
            };
            using var stream = new MemoryStream();
            new DataContractJsonSerializer(typeof(ResourceSiteStoreDocument)).WriteObject(stream, doc);
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        public void LoadFromJson(string json)
        {
            var doc = ParseDocument(json, Lineage);
            var restored = new Dictionary<(ulong, ulong, string, string), MutableState>();
            foreach (var rec in doc.Sites)
            {
                ValidateSiteIdentity(rec.ProviderKey, rec.SiteKey);
                if (rec.AnchoredExtractors < 0 || rec.AnchoredExtractors > 10_000 || !double.IsFinite(rec.ExtractedTotal) || rec.ExtractedTotal < 0d)
                    throw new InvalidOperationException("Invalid resource site record for " + rec.ProviderKey + "/" + rec.SiteKey);
                if (!restored.TryAdd((rec.SystemSeed, rec.BodyId, rec.ProviderKey, rec.SiteKey), new MutableState
                {
                    Discovered = rec.Discovered,
                    AnchoredExtractors = rec.AnchoredExtractors,
                    ExtractedTotal = rec.ExtractedTotal,
                    CustomTag = rec.CustomTag != null ? ValidateTag(rec.CustomTag) : null
                })) throw new InvalidOperationException("Duplicate resource site state record.");
            }
            entries.Clear();
            foreach (var pair in restored) entries.Add(pair.Key, pair.Value);
        }

        public static ResourceSiteStoreDocument ParseDocument(string json, Guid expectedLineage)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 8 * 1024 * 1024)
                throw new InvalidOperationException("Missing or oversized resource site store JSON.");
            try
            {
                using var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(json), XmlDictionaryReaderQuotas.Max);
                var doc = (ResourceSiteStoreDocument?)new DataContractJsonSerializer(typeof(ResourceSiteStoreDocument)).ReadObject(reader)
                    ?? throw new InvalidOperationException("Null resource site store JSON.");
                if (doc.SchemaVersion != 1 || !Guid.TryParse(doc.Lineage, out var actual) || actual != expectedLineage || doc.Sites == null)
                    throw new InvalidOperationException("Resource site store schema or lineage mismatch.");
                return doc;
            }
            catch (Exception exception) when (!(exception is InvalidOperationException))
            {
                throw new InvalidOperationException("Invalid resource site store JSON.", exception);
            }
        }

        private MutableState GetOrCreate(ulong systemSeed, ulong bodyId, string providerKey, string siteKey)
        {
            ValidateSiteIdentity(providerKey, siteKey);
            var key = (systemSeed, bodyId, providerKey, siteKey);
            if (!entries.TryGetValue(key, out var entry))
                entries[key] = entry = new MutableState();
            return entry;
        }

        private static ResourceSiteStateSnapshot ToSnapshot(ulong systemSeed, ulong bodyId, string providerKey, string siteKey, MutableState entry)
            => new ResourceSiteStateSnapshot(systemSeed, bodyId, providerKey, siteKey,
                entry.Discovered, entry.AnchoredExtractors, entry.ExtractedTotal, entry.CustomTag);

        private static void ValidateSiteIdentity(string providerKey, string siteKey)
        {
            ContentAllocator.ValidateKey(providerKey);
            if (string.IsNullOrWhiteSpace(siteKey) || siteKey.Length > 128)
                throw new InvalidOperationException("Invalid site key.");
        }

        private static string ValidateTag(string tag)
        {
            if (tag.Length > 128) throw new ArgumentOutOfRangeException(nameof(tag), "Custom tag cannot exceed 128 characters.");
            return tag;
        }

        private sealed class MutableState
        {
            internal bool Discovered;
            internal int AnchoredExtractors;
            internal double ExtractedTotal;
            internal string? CustomTag;
        }
    }

    /// <summary>
    /// Deterministic body/system resource field provider registry and bounded multi-range survey query engine.
    /// </summary>
    public sealed class ResourceFieldRegistry
    {
        public const int MaxSitesPerBodyPerProvider = 64;
        public const int MaxBroadScanEntries = 256;
        public const int MaxDirectionalResults = 64;

        private readonly SortedDictionary<string, Func<ResourceBodyDescriptor, IReadOnlyList<ResourceSiteRecord>>> providers =
            new SortedDictionary<string, Func<ResourceBodyDescriptor, IReadOnlyList<ResourceSiteRecord>>>(StringComparer.Ordinal);

        public void RegisterProvider(string ownerId, string localName,
            Func<ResourceBodyDescriptor, IReadOnlyList<ResourceSiteRecord>> generator)
        {
            string key = ownerId + ":" + localName;
            ContentAllocator.ValidateKey(key);
            if (generator == null) throw new ArgumentNullException(nameof(generator));
            if (providers.ContainsKey(key))
                throw new InvalidOperationException("Duplicate resource field provider: " + key);
            providers.Add(key, generator);
        }

        public IReadOnlyList<ResourceSiteRecord> GenerateSitesForBody(ResourceBodyDescriptor body, Action<string>? warn = null)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            var all = new List<ResourceSiteRecord>();
            foreach (var pair in providers.ToArray())
            {
                try
                {
                    var produced = pair.Value(body);
                    if (produced == null) continue;
                    if (produced.Count > MaxSitesPerBodyPerProvider)
                        throw new InvalidOperationException("Provider exceeded the site limit per body.");
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    int accepted = 0;
                    foreach (var site in produced.OrderBy(s => s?.SiteKey ?? "", StringComparer.Ordinal))
                    {
                        if (site == null || !string.Equals(site.ProviderKey, pair.Key, StringComparison.Ordinal)
                            || site.SystemSeed != body.SystemSeed || site.BodyId != body.BodyId
                            || !seen.Add(site.SiteKey))
                            continue;
                        all.Add(site);
                        if (++accepted >= MaxSitesPerBodyPerProvider) break;
                    }
                }
                catch (Exception exception)
                {
                    warn?.Invoke("Resource field provider '" + pair.Key + "' failed for body " + body.BodyId + ": " + exception.Message);
                }
            }
            return Array.AsReadOnly(all.ToArray());
        }

        /// <summary>
        /// Broad system scan: reports which resource classes exist on which bodies without revealing exact coordinates.
        /// </summary>
        public IReadOnlyList<SystemBroadScanEntry> QuerySystemBroadScan(
            ulong systemSeed,
            IReadOnlyList<ResourceBodyDescriptor> bodies,
            ResourceSiteStateStore? stateStore = null,
            string? resourceClassFilter = null,
            Action<string>? warn = null)
        {
            if (bodies == null) throw new ArgumentNullException(nameof(bodies));
            var results = new List<SystemBroadScanEntry>();
            foreach (var body in bodies.Where(b => b != null && b.SystemSeed == systemSeed).OrderBy(b => b.BodyId))
            {
                var sites = GenerateSitesForBody(body, warn);
                foreach (var group in sites
                    .Where(s => resourceClassFilter == null || string.Equals(s.ResourceClassKey, resourceClassFilter, StringComparison.Ordinal))
                    .GroupBy(s => s.ResourceClassKey, StringComparer.Ordinal)
                    .OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    int discovered = 0;
                    float maxRichness = 0f;
                    bool underwater = false;
                    bool subsurface = false;
                    int count = 0;
                    foreach (var s in group)
                    {
                        count++;
                        if (s.Richness > maxRichness) maxRichness = s.Richness;
                        if (s.IsUnderwater) underwater = true;
                        if (s.DepthMeters > 0f) subsurface = true;
                        if (stateStore != null && stateStore.GetState(s.SystemSeed, s.BodyId, s.ProviderKey, s.SiteKey).Discovered)
                            discovered++;
                    }
                    results.Add(new SystemBroadScanEntry(systemSeed, body.BodyId, body.BodyName, group.Key,
                        count, discovered, maxRichness, underwater, subsurface));
                    if (results.Count >= MaxBroadScanEntries)
                        return Array.AsReadOnly(results.ToArray());
                }
            }
            return Array.AsReadOnly(results.ToArray());
        }

        /// <summary>
        /// Local or orbital directional scan returning bearing, distance, and signal-strength falloff for nearby sites
        /// without requiring resident terrain leaf chunks.
        /// </summary>
        public IReadOnlyList<DirectionalSurveyContact> QueryDirectionalScan(
            ResourceBodyDescriptor body,
            double originLocalX,
            double originLocalY,
            double originLocalZ,
            double maxRangeMeters,
            ResourceSiteStateStore? stateStore = null,
            string? resourceClassFilter = null,
            int maxResults = 32,
            Action<string>? warn = null)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (!double.IsFinite(originLocalX) || !double.IsFinite(originLocalY) || !double.IsFinite(originLocalZ))
                throw new ArgumentOutOfRangeException(nameof(originLocalX), "Scan origin must be finite.");
            if (!double.IsFinite(maxRangeMeters) || maxRangeMeters <= 0d)
                throw new ArgumentOutOfRangeException(nameof(maxRangeMeters), "Scan range must be finite and positive.");
            int limit = Math.Clamp(maxResults, 1, MaxDirectionalResults);

            var sites = GenerateSitesForBody(body, warn);
            var contacts = new List<DirectionalSurveyContact>();
            foreach (var site in sites)
            {
                if (resourceClassFilter != null && !string.Equals(site.ResourceClassKey, resourceClassFilter, StringComparison.Ordinal))
                    continue;
                double dx = site.LocalX - originLocalX;
                double dy = site.LocalY - originLocalY;
                double dz = site.LocalZ - originLocalZ;
                double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (dist > maxRangeMeters) continue;

                double bx = dist > 1e-9 ? dx / dist : 0d;
                double by = dist > 1e-9 ? dy / dist : 0d;
                double bz = dist > 1e-9 ? dz / dist : 0d;

                double falloff = 1d - (dist / maxRangeMeters);
                float signal = (float)Math.Clamp(falloff * falloff * Math.Min(1d, site.Richness), 0.0001d, 1d);

                var state = stateStore?.GetState(site.SystemSeed, site.BodyId, site.ProviderKey, site.SiteKey);
                double remaining = site.IsInfiniteReserve
                    ? double.PositiveInfinity
                    : Math.Max(0d, site.InitialReserve - (state?.ExtractedTotal ?? 0d));

                contacts.Add(new DirectionalSurveyContact(
                    site, dist, bx, by, bz, signal,
                    state?.Discovered ?? false,
                    state?.AnchoredExtractorCount ?? 0,
                    remaining));
            }

            return Array.AsReadOnly(contacts
                .OrderByDescending(c => c.SignalStrength)
                .ThenBy(c => c.DistanceMeters)
                .ThenBy(c => c.SiteKey, StringComparer.Ordinal)
                .Take(limit)
                .ToArray());
        }
    }
}
