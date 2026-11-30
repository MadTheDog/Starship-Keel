using System;
using System.Collections.Generic;
using Sevo.Framework.Sdk;
using UnityEngine;
using World;

namespace Sevo.Framework.Runtime
{
    /// <summary>
    /// Reusable runtime facade for deterministic body/system resource field providers,
    /// multi-range broad/directional survey queries, and durable per-profile site state.
    /// </summary>
    public static class ResourceFieldSurveyService
    {
        private static readonly object Gate = new object();
        private static readonly ResourceFieldRegistry Registry = new ResourceFieldRegistry();
        private static ResourceSiteStateStore? stateStore;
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
            if (!enabled || PlanetarySystem.InSystemTransition || PlanetarySystem.SolarBodies == null)
                return Array.Empty<SystemBroadScanEntry>();
            var star = PlanetarySystem.CurrentStarData;
            if (!star.IsValid) return Array.Empty<SystemBroadScanEntry>();

            var descriptors = DescribeCurrentBodies(star.seed);
            lock (Gate)
                return Registry.QuerySystemBroadScan(star.seed, descriptors, stateStore, resourceClassFilter, warn);
        }

        /// <summary>
        /// Performs a bounded directional survey from a body-local origin (surface or orbit) against a body's
        /// deterministic resource sites, working even before terrain leaf chunks load.
        /// </summary>
        public static IReadOnlyList<DirectionalSurveyContact> QueryBodyDirectionalScan(
            ulong bodyId, Vector3 originLocal, double maxRangeMeters,
            string? resourceClassFilter = null, int maxResults = 32)
        {
            if (!enabled || PlanetarySystem.InSystemTransition || PlanetarySystem.SolarBodies == null)
                return Array.Empty<DirectionalSurveyContact>();
            var star = PlanetarySystem.CurrentStarData;
            if (!star.IsValid) return Array.Empty<DirectionalSurveyContact>();

            var body = FindBodyDescriptor(star.seed, bodyId);
            if (body == null) return Array.Empty<DirectionalSurveyContact>();

            lock (Gate)
                return Registry.QueryDirectionalScan(body, originLocal.x, originLocal.y, originLocal.z,
                    maxRangeMeters, stateStore, resourceClassFilter, maxResults, warn);
        }

        public static ResourceSiteStateSnapshot? GetSiteState(ulong systemSeed, ulong bodyId, string providerKey, string siteKey)
        {
            lock (Gate)
                return enabled && stateStore != null ? stateStore.GetState(systemSeed, bodyId, providerKey, siteKey) : null;
        }

        public static ResourceSiteStateSnapshot? MarkSiteDiscovered(ulong systemSeed, ulong bodyId, string providerKey, string siteKey, string? customTag = null)
        {
            lock (Gate)
            {
                if (!enabled || stateStore == null) return null;
                var snap = stateStore.MarkDiscovered(systemSeed, bodyId, providerKey, siteKey, customTag);
                PersistLocked();
                return snap;
            }
        }

        public static ResourceSiteStateSnapshot? SetAnchoredExtractors(ulong systemSeed, ulong bodyId, string providerKey, string siteKey, int count)
        {
            lock (Gate)
            {
                if (!enabled || stateStore == null) return null;
                var snap = stateStore.SetAnchoredExtractors(systemSeed, bodyId, providerKey, siteKey, count);
                PersistLocked();
                return snap;
            }
        }

        public static ResourceSiteStateSnapshot? RecordSiteExtraction(ulong systemSeed, ulong bodyId, string providerKey, string siteKey, double amount)
        {
            lock (Gate)
            {
                if (!enabled || stateStore == null) return null;
                var snap = stateStore.RecordExtraction(systemSeed, bodyId, providerKey, siteKey, amount);
                PersistLocked();
                return snap;
            }
        }

        internal static void Enable(ProfileSession profile, Action<string> logWarning)
        {
            lock (Gate)
            {
                activeProfile = profile;
                warn = logWarning;
                var store = new ResourceSiteStateStore(profile.ProfileId);
                var saved = profile.ReadResourceSiteState();
                if (saved != null)
                {
                    try { store.LoadFromJson(saved); }
                    catch (Exception exception)
                    {
                        logWarning("Starting with clean resource site state because saved data was invalid: " + exception.Message);
                    }
                }
                stateStore = store;
                enabled = true;
            }
        }

        internal static void Disable()
        {
            lock (Gate)
            {
                enabled = false;
                stateStore = null;
                activeProfile = null;
            }
        }

        private static void PersistLocked()
        {
            if (activeProfile == null || stateStore == null) return;
            try { activeProfile.WriteResourceSiteState(stateStore.SaveToJson()); }
            catch (Exception exception) { warn?.Invoke("Could not persist resource site state: " + exception.Message); }
        }

        private static IReadOnlyList<ResourceBodyDescriptor> DescribeCurrentBodies(ulong starSeed)
        {
            var list = new List<ResourceBodyDescriptor>();
            var bodies = PlanetarySystem.SolarBodies;
            if (bodies == null) return list;
            foreach (var candidate in bodies)
            {
                if (candidate == null || candidate.parentStar.seed != starSeed) continue;
                list.Add(ToDescriptor(starSeed, candidate));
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

        private static ResourceBodyDescriptor ToDescriptor(ulong starSeed, SolarBody body)
        {
            double radius = body.radius > 0f && float.IsFinite(body.radius) ? body.radius : 1000d;
            bool hasOcean = body.parentWaterNodeIds != null && body.parentWaterNodeIds.Length > 0;
            return new ResourceBodyDescriptor(starSeed, body.Seed, body.name ?? body.Seed.ToString(),
                radius, hasOcean, body.AstronType.ToString());
        }
    }
}
