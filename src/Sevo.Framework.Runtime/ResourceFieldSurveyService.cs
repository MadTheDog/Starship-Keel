using System;
using System.Collections.Generic;
using Sevo.Framework.Sdk;
using UnityEngine;
using World;

namespace Sevo.Framework.Runtime
{
    /// <summary>
    /// Reusable runtime facade for deterministic body/system resource field providers,
    /// multi-range broad/directional survey queries, and durable per-save site state.
    /// </summary>
    public static class ResourceFieldSurveyService
    {
        private static readonly object Gate = new object();
        private static readonly ResourceFieldRegistry Registry = new ResourceFieldRegistry();
        private static ProfileSession? activeProfile;
        private static Action<string>? warn;
        private static bool enabled;

        public static bool IsAvailable => enabled;

        /// <summary>Registers a deterministic body/system resource field provider during dependent plugin Awake.</summary>
        public static void RegisterProvider(string ownerId, string localName,
            Func<ResourceBodyDescriptor, IReadOnlyList<ResourceSiteRecord>> generator)
        {
            lock (Gate) Registry.RegisterProvider(ownerId, localName, generator);
        }

        /// <summary>
        /// Performs a broad system-wide scan across all bodies in the currently loaded star system
        /// without revealing exact site coordinates or requiring loaded terrain leaf chunks.
        /// </summary>
        public static IReadOnlyList<SystemBroadScanEntry> QueryCurrentSystemBroadScan(string? resourceClassFilter = null)
        {
            if (!enabled || !NavigationWorld.CanRead || PlanetarySystem.InSystemTransition || PlanetarySystem.SolarBodies == null)
                return Array.Empty<SystemBroadScanEntry>();
            var star = PlanetarySystem.CurrentStarData;
            if (!star.IsValid) return Array.Empty<SystemBroadScanEntry>();

            var descriptors = DescribeCurrentBodies(star.seed);
            lock (Gate)
                return ReadStore() is { } store ? Registry.QuerySystemBroadScan(star.seed, descriptors, store, resourceClassFilter, warn) : Array.Empty<SystemBroadScanEntry>();
        }

        /// <summary>
        /// Performs a bounded directional survey from a body-local origin (surface or orbit) against a body's
        /// deterministic resource sites, working even before terrain leaf chunks load.
        /// </summary>
        public static IReadOnlyList<DirectionalSurveyContact> QueryBodyDirectionalScan(
            ulong bodyId, Vector3 originLocal, double maxRangeMeters,
            string? resourceClassFilter = null, int maxResults = 32)
        {
            if (!enabled || !NavigationWorld.CanRead || PlanetarySystem.InSystemTransition || PlanetarySystem.SolarBodies == null)
                return Array.Empty<DirectionalSurveyContact>();
            var star = PlanetarySystem.CurrentStarData;
            if (!star.IsValid) return Array.Empty<DirectionalSurveyContact>();

            var body = FindBodyDescriptor(star.seed, bodyId);
            if (body == null) return Array.Empty<DirectionalSurveyContact>();

            lock (Gate)
                return ReadStore() is { } store ? Registry.QueryDirectionalScan(body, originLocal.x, originLocal.y, originLocal.z,
                    maxRangeMeters, store, resourceClassFilter, maxResults, warn) : Array.Empty<DirectionalSurveyContact>();
        }

        public static ResourceSiteStateSnapshot? GetSiteState(ulong systemSeed, ulong bodyId, string providerKey, string siteKey)
        {
            lock (Gate)
                return ReadStore()?.GetState(systemSeed, bodyId, providerKey, siteKey);
        }

        public static ResourceSiteStateSnapshot? MarkSiteDiscovered(ulong systemSeed, ulong bodyId, string providerKey, string siteKey, string? customTag = null)
        {
            return UpdateStore(store => store.MarkDiscovered(systemSeed, bodyId, providerKey, siteKey, customTag));
        }

        public static ResourceSiteStateSnapshot? SetAnchoredExtractors(ulong systemSeed, ulong bodyId, string providerKey, string siteKey, int count)
        {
            return UpdateStore(store => store.SetAnchoredExtractors(systemSeed, bodyId, providerKey, siteKey, count));
        }

        public static ResourceSiteStateSnapshot? RecordSiteExtraction(ulong systemSeed, ulong bodyId, string providerKey, string siteKey, double amount)
        {
            return UpdateStore(store => store.RecordExtraction(systemSeed, bodyId, providerKey, siteKey, amount));
        }

        internal static void Enable(ProfileSession profile, Action<string> logWarning)
        {
            lock (Gate)
            {
                activeProfile = profile;
                warn = logWarning;
                enabled = true;
            }
        }

        internal static void Disable()
        {
            lock (Gate)
            {
                enabled = false;
                activeProfile = null;
            }
        }

        private const string StatePrefix = "resource-sites";
        private const int MaximumStateBytes = 8 * 1024 * 1024;

        private static ResourceSiteStateStore? ReadStore()
        {
            if (!enabled || activeProfile == null || !activeProfile.TryGetSaveLineage(out var lineage)) return null;
            try { return LoadStore(activeProfile, lineage); }
            catch (Exception error)
            {
                warn?.Invoke("Resource site state unavailable: " + error.Message);
                return null;
            }
        }

        internal static ResourceSiteStateStore LoadStore(ProfileSession profile, string lineage)
        {
            var store = new ResourceSiteStateStore(Guid.Parse(lineage));
            var json = profile.ReadSaveState(StatePrefix, lineage, MaximumStateBytes);
            if (json != null) store.LoadFromJson(json);
            return store;
        }

        private static ResourceSiteStateSnapshot? UpdateStore(Func<ResourceSiteStateStore, ResourceSiteStateSnapshot> update)
        {
            lock (Gate)
            {
                if (!enabled || activeProfile == null || !activeProfile.TryGetSaveLineage(out var lineage)) return null;
                try
                {
                    using var ownership = activeProfile.AcquireSaveState(StatePrefix, lineage);
                    var store = LoadStore(activeProfile, lineage);
                    var result = update(store);
                    string json = store.SaveToJson();
                    if (System.Text.Encoding.UTF8.GetByteCount(json) > MaximumStateBytes)
                        throw new InvalidOperationException("Resource site save state is full.");
                    activeProfile.WriteSaveState(StatePrefix, lineage, json);
                    return result;
                }
                catch (Exception error)
                {
                    warn?.Invoke("Resource site update failed: " + error.Message);
                    return null;
                }
            }
        }

        private static IReadOnlyList<ResourceBodyDescriptor> DescribeCurrentBodies(ulong starSeed)
        {
            var list = new List<ResourceBodyDescriptor>();
            var bodies = PlanetarySystem.SolarBodies;
            if (bodies == null) return list;
            foreach (var candidate in bodies)
            {
                if (candidate == null || candidate.parentStar.seed != starSeed) continue;
                if (ToDescriptor(starSeed, candidate) is { } descriptor) list.Add(descriptor);
            }
            return list;
        }

        private static ResourceBodyDescriptor? FindBodyDescriptor(ulong starSeed, ulong bodyId)
        {
            var bodies = PlanetarySystem.SolarBodies;
            if (bodies == null) return null;
            foreach (var candidate in bodies)
            {
                if (candidate != null && candidate.parentStar.seed == starSeed && candidate.Seed == bodyId)
                    return ToDescriptor(starSeed, candidate);
            }
            return null;
        }

        private static ResourceBodyDescriptor? ToDescriptor(ulong starSeed, SolarBody body)
        {
            double radius = body.radius;
            if (!double.IsFinite(radius) || radius <= 0d)
            {
                warn?.Invoke("Resource field survey skipped body " + body.Seed + " with invalid native radius.");
                return null;
            }
            bool hasOcean = body.parentWaterNodeIds != null && body.parentWaterNodeIds.Length > 0;
            return new ResourceBodyDescriptor(starSeed, body.Seed, body.name ?? body.Seed.ToString(),
                radius, hasOcean, body.AstronType.ToString());
        }
    }
}
