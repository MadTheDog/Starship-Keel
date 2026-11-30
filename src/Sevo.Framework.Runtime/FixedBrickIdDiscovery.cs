using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace Sevo.Framework.Runtime
{
    /// <summary>
    /// Discovers fixed numeric brick IDs declared in installed <c>sevo.mod.json</c> manifests so Keel can avoid
    /// allocating managed blocks into slots claimed by legacy plugins that register after Keel.
    /// </summary>
    internal static class FixedBrickIdDiscovery
    {
        private const int MaxManifestBytes = 256 * 1024;
        private const int MaxManifestFiles = 512;

        [DataContract]
        private sealed class FixedIdManifest
        {
            [DataMember(Name = "id", IsRequired = false)] public string? Id { get; set; }
            [DataMember(Name = "fixedBrickIds", IsRequired = false)] public int[]? FixedBrickIds { get; set; }
        }

        internal static int[] Discover(string? pluginRoot, int brickCapacity, Action<string>? logWarning = null)
        {
            if (string.IsNullOrWhiteSpace(pluginRoot) || brickCapacity <= 0 || !Directory.Exists(pluginRoot))
                return Array.Empty<int>();

            var discovered = new HashSet<int>();
            var visited = 0;
            try
            {
                foreach (var manifestPath in EnumerateManifests(pluginRoot!))
                {
                    if (++visited > MaxManifestFiles) break;
                    try
                    {
                        var info = new FileInfo(manifestPath);
                        if (!info.Exists || info.Length == 0 || info.Length > MaxManifestBytes) continue;
                        var ids = ParseFixedBrickIds(File.ReadAllBytes(manifestPath));
                        foreach (var id in ids)
                            if (id >= 0 && id < brickCapacity)
                                discovered.Add(id);
                    }
                    catch (Exception exception)
                    {
                        logWarning?.Invoke("Ignored fixedBrickIds manifest '" + manifestPath + "': " + exception.Message);
                    }
                }
            }
            catch (Exception exception)
            {
                logWarning?.Invoke("Fixed brick ID manifest scan skipped: " + exception.Message);
            }
            return discovered.OrderBy(id => id).ToArray();
        }

        internal static int[] ParseFixedBrickIds(byte[] jsonBytes)
        {
            if (jsonBytes == null || jsonBytes.Length == 0 || jsonBytes.Length > MaxManifestBytes)
                return Array.Empty<int>();
            using var reader = JsonReaderWriterFactory.CreateJsonReader(jsonBytes, XmlDictionaryReaderQuotas.Max);
            var manifest = (FixedIdManifest?)new DataContractJsonSerializer(typeof(FixedIdManifest)).ReadObject(reader);
            return manifest?.FixedBrickIds ?? Array.Empty<int>();
        }

        private static IEnumerable<string> EnumerateManifests(string root)
        {
            var stack = new Stack<(string Path, int Depth)>();
            stack.Push((root, 0));
            while (stack.Count > 0)
            {
                var (current, depth) = stack.Pop();
                if (IsReparsePoint(current)) continue;
                string[] files;
                try { files = Directory.GetFiles(current, "sevo.mod.json", SearchOption.TopDirectoryOnly); }
                catch { continue; }
                foreach (var file in files)
                    if (!IsReparsePoint(file))
                        yield return file;
                if (depth >= 4) continue;
                string[] children;
                try { children = Directory.GetDirectories(current); }
                catch { continue; }
                foreach (var child in children)
                    stack.Push((child, depth + 1));
            }
        }

        private static bool IsReparsePoint(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch { return true; }
        }
    }
}
