using System;
using System.Collections.Generic;
using Common.Settings;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    /// <summary>Live handle to a rebindable key registered in native Settings &gt; Controls.</summary>
    public sealed class KeybindHandle
    {
        private readonly ControlKey controlKey;

        public string Key { get; }
        public string SectionTitle { get; }
        public string ActionLabel { get; }
        public string DefaultKey { get; }

        internal KeybindHandle(string key, string sectionTitle, string actionLabel, string defaultKey, ControlKey controlKey)
        {
            Key = key;
            SectionTitle = sectionTitle;
            ActionLabel = actionLabel;
            DefaultKey = defaultKey;
            this.controlKey = controlKey;
        }

        public bool IsDown => KeybindService.IsAvailable && SafeRead(() => controlKey.GetKeyDown);
        public bool IsHeld => KeybindService.IsAvailable && SafeRead(() => controlKey.GetKey);
        public bool IsUp => KeybindService.IsAvailable && SafeRead(() => controlKey.GetKeyUp);
        public string Code => KeybindService.IsAvailable ? (controlKey.Code ?? string.Empty) : string.Empty;
        public string SecondaryCode => KeybindService.IsAvailable ? (controlKey.SecondaryKey?.Code ?? string.Empty) : string.Empty;

        public string DisplayBinding
        {
            get
            {
                var primary = Code;
                var secondary = SecondaryCode;
                if (string.IsNullOrWhiteSpace(primary)) return string.IsNullOrWhiteSpace(secondary) ? "Unbound" : secondary.ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(secondary)) return primary.ToUpperInvariant();
                return primary.ToUpperInvariant() + " / " + secondary.ToUpperInvariant();
            }
        }

        private static bool SafeRead(Func<bool> reader)
        {
            try { return reader(); }
            catch { return false; }
        }
    }

    /// <summary>
    /// Reusable Starship Keel service for registering mod keybinds under native Settings &gt; Controls
    /// with automatic keys.cfg persistence and section deduplication.
    /// </summary>
    public static class KeybindService
    {
        private static readonly Dictionary<string, ControlKeySeparator> Sections = new Dictionary<string, ControlKeySeparator>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, KeybindHandle> Registered = new Dictionary<string, KeybindHandle>(StringComparer.Ordinal);
        private static Action<string>? report;
        private static bool enabled;

        public static bool IsAvailable => enabled;

        /// <summary>
        /// Register a custom keybind under Settings &gt; Controls. Call during plugin Awake so the key is included
        /// when UI_Keymapping initializes and loads keys.cfg.
        /// </summary>
        public static bool TryRegister(string ownerId, string localName, string sectionTitle, string actionLabel,
            string defaultKey, out KeybindHandle? handle)
        {
            handle = null;
            if (!enabled) return false;
            var key = ownerId + ":" + localName;
            ContentAllocator.ValidateKey(key);
            if (string.IsNullOrWhiteSpace(sectionTitle)) throw new ArgumentException("Section title is required.", nameof(sectionTitle));
            if (string.IsNullOrWhiteSpace(actionLabel)) throw new ArgumentException("Action label is required.", nameof(actionLabel));

            if (Registered.TryGetValue(key, out var existing))
            {
                handle = existing;
                return true;
            }

            try
            {
                var registry = ControlKey.INDEX;
                if (registry == null) return false;
                if (registry.Exists(entry => string.Equals(entry.commandLabel, actionLabel, StringComparison.OrdinalIgnoreCase)))
                {
                    report?.Invoke("Keybind registration skipped because native control label already exists: " + actionLabel);
                    return false;
                }

                bool createdSection = false;
                if (!Sections.TryGetValue(sectionTitle, out var separator))
                {
                    separator = new ControlKeySeparator(sectionTitle);
                    separator.Prefix(sectionTitle);
                    Sections[sectionTitle] = separator;
                    createdSection = true;
                }

                ControlKey? controlKey = null;
                try
                {
                    controlKey = new ControlKey(actionLabel, defaultKey ?? string.Empty);
                    controlKey.Separator(separator);
                }
                catch
                {
                    if (controlKey != null) registry.Remove(controlKey);
                    if (createdSection)
                    {
                        registry.Remove(separator);
                        Sections.Remove(sectionTitle);
                    }
                    throw;
                }

                handle = new KeybindHandle(key, sectionTitle, actionLabel, defaultKey ?? string.Empty, controlKey);
                Registered[key] = handle;
                return true;
            }
            catch (Exception exception)
            {
                report?.Invoke("KeybindService.TryRegister failed for " + key + ": " + exception.Message);
                return false;
            }
        }

        internal static void Enable(Action<string> log)
        {
            report = log;
            enabled = true;
        }

        internal static void Disable()
        {
            enabled = false;
            report = null;
        }
    }
}
