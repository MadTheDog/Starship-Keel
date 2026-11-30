using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace Sevo.Framework.Runtime
{
    // Uplink installs a package's payload, while keeping its manifest data in the workspace catalog.
    internal static class UplinkBrickClaims
    {
        [DataContract] private sealed class Owner
        {
            [DataMember(Name="schemaVersion", IsRequired=true)] public int Schema { get; set; }
            [DataMember(Name="profileId", IsRequired=true)] public string Id { get; set; } = "";
            [DataMember(Name="workspaceRoot", IsRequired=true)] public string Root { get; set; } = "";
        }
        [DataContract] private sealed class Profiles
        {
            [DataMember(Name="schemaVersion", IsRequired=true)] public int Schema { get; set; }
            [DataMember(Name="items", IsRequired=true)] public Profile[] Items { get; set; } = Array.Empty<Profile>();
        }
        [DataContract] private sealed class Profile
        {
            [DataMember(Name="id", IsRequired=true)] public string Id { get; set; } = "";
            [DataMember(Name="gameDirectory", IsRequired=true)] public string Game { get; set; } = "";
            [DataMember(Name="mods", IsRequired=true)] public Mod[] Mods { get; set; } = Array.Empty<Mod>();
        }
        [DataContract] private sealed class Mod
        {
            [DataMember(Name="packageId", IsRequired=true)] public string Id { get; set; } = "";
            [DataMember(Name="version", IsRequired=true)] public string Version { get; set; } = "";
            [DataMember(Name="enabled", IsRequired=true)] public bool Enabled { get; set; }
        }
        [DataContract] private sealed class Catalog
        {
            [DataMember(Name="schemaVersion", IsRequired=true)] public int Schema { get; set; }
            [DataMember(Name="packages", IsRequired=true)] public Package[] Packages { get; set; } = Array.Empty<Package>();
        }
        [DataContract] private sealed class Package
        {
            [DataMember(Name="id", IsRequired=true)] public string Id { get; set; } = "";
            [DataMember(Name="version", IsRequired=true)] public string Version { get; set; } = "";
            [DataMember(Name="fixedBrickIds", IsRequired=true)] public int[] BrickIds { get; set; } = Array.Empty<int>();
        }

        internal static Dictionary<int,string> Read(ProfileSession session, string gameDirectory, int capacity)
        {
            var claims = new Dictionary<int,string>();
            var game = ProfileProtocol.Canonical(gameDirectory);
            var ownerPath = Path.Combine(game, "BepInEx", "sevo-profile-owner.json");
            ProfileProtocol.NoReparse(ownerPath);
            if (!File.Exists(ownerPath)) return claims; // Independent marked test/launcher profile.
            var owner = Load<Owner>(ownerPath);
            var state = new DirectoryInfo(session.DirectoryPath);
            var root = state.Parent?.Parent?.FullName;
            if (root == null || !SamePath(Path.Combine(root,"runtime",state.Name), session.DirectoryPath)
                || !Guid.TryParse(state.Name,out var stateId) || stateId != session.ProfileId
                || owner.Schema != 1 || !Guid.TryParse(owner.Id,out var ownerId) || ownerId != session.ProfileId
                || !SamePath(root,owner.Root))
                throw new InvalidOperationException("Uplink ownership and marked runtime profile disagree.");
            var profiles = Load<Profiles>(Path.Combine(root,"profiles.json"));
            if (profiles.Schema != 1) throw new InvalidOperationException("Unsupported Uplink profile schema.");
            var selected = profiles.Items.SingleOrDefault(p => Guid.TryParse(p.Id,out var id) && id == ownerId);
            if (selected == null || !SamePath(selected.Game,game))
                throw new InvalidOperationException("The Uplink profile does not own this game directory.");
            var active = selected.Mods.Where(m => m.Enabled).ToArray();
            if (active.Length == 0) return claims;
            var catalog = Load<Catalog>(Path.Combine(root,"catalog.json"));
            if (catalog.Schema != 1) throw new InvalidOperationException("Unsupported Uplink package catalog schema.");
            var packages = catalog.Packages.ToLookup(p => (p.Id,p.Version));
            foreach (var mod in active)
            {
                var package = packages[(mod.Id,mod.Version)].SingleOrDefault()
                    ?? throw new InvalidOperationException("Missing enabled Uplink package: " + mod.Id + " " + mod.Version);
                foreach (var id in package.BrickIds)
                {
                    if (id < 0 || id >= capacity) throw new InvalidOperationException("Fixed BrickID outside the native space: " + id + " (" + mod.Id + ")");
                    if (claims.TryGetValue(id,out var previous))
                        throw new InvalidOperationException("Fixed BrickID " + id + " is claimed by both " + previous + " and " + mod.Id + ".");
                    claims.Add(id,mod.Id);
                }
            }
            return claims;
        }

        private static bool SamePath(string a,string b) =>
            string.Equals(ProfileProtocol.Canonical(a),ProfileProtocol.Canonical(b),StringComparison.OrdinalIgnoreCase);

        private static T Load<T>(string path) where T:class
        {
            ProfileProtocol.NoReparse(path);
            using var stream = File.OpenRead(path);
            if (stream.Length == 0 || stream.Length > 32 * 1024 * 1024)
                throw new InvalidOperationException("Invalid Uplink metadata length: " + Path.GetFileName(path));
            return (T?)new DataContractJsonSerializer(typeof(T)).ReadObject(stream)
                ?? throw new InvalidOperationException("Empty Uplink metadata: " + Path.GetFileName(path));
        }
    }
}
