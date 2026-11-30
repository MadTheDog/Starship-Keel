using System;
using System.Collections.Generic;
using System.Linq;
using Game;
using HarmonyLib;
using Manager;
using Sevo.Framework.Sdk;
using UI.Codex;
using UI.Inventory;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>Event raised when the player triggers the paint tool's quick-selection action in paint mode.</summary>
    public sealed class PaintSelectionOpeningEvent
    {
        public Color32 CurrentColor { get; }
        public bool IsSecondaryAction { get; }
        public bool Cancel { get; set; }

        internal PaintSelectionOpeningEvent(Color32 currentColor, bool isSecondaryAction)
        {
            CurrentColor = currentColor;
            IsSecondaryAction = isSecondaryAction;
        }
    }

    /// <summary>
    /// Reusable Starship Keel service for contributing paint palettes to Codex &gt; Paints and PaintSelection,
    /// intercepting paint quick-selection, applying arbitrary 24-bit RGB paint colors, and sampling aimed colors.
    /// </summary>
    public static class PaintToolService
    {
        private static readonly SortedDictionary<string, Func<IReadOnlyList<PaintPaletteDefinition>>> PaletteProviders
            = new SortedDictionary<string, Func<IReadOnlyList<PaintPaletteDefinition>>>(StringComparer.Ordinal);
        private static readonly SortedDictionary<string, Action<PaintSelectionOpeningEvent>> SelectionHandlers
            = new SortedDictionary<string, Action<PaintSelectionOpeningEvent>>(StringComparer.Ordinal);
        private static Action<string>? report;
        private static bool installed;
        private static bool appendingPalettes;
        private static bool dispatchingSelection;

        public static bool IsAvailable => installed;

        /// <summary>Register a named palette provider. Palettes appear in Codex &gt; Paints and PaintSelection.</summary>
        public static void RegisterPaletteProvider(string ownerId, string localName,
            Func<IReadOnlyList<PaintPaletteDefinition>> provider)
        {
            var key = ValidateRegistrationKey(ownerId, localName);
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            PaletteProviders[key] = provider;
        }

        public static bool UnregisterPaletteProvider(string ownerId, string localName)
        {
            var key = ValidateRegistrationKey(ownerId, localName);
            return PaletteProviders.Remove(key);
        }

        /// <summary>Register a handler invoked when the player triggers paint quick-selection while holding a paint item.</summary>
        public static void RegisterSelectionOpeningHandler(string ownerId, string localName,
            Action<PaintSelectionOpeningEvent> handler)
        {
            var key = ValidateRegistrationKey(ownerId, localName);
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            SelectionHandlers[key] = handler;
        }

        public static bool UnregisterSelectionOpeningHandler(string ownerId, string localName)
        {
            var key = ValidateRegistrationKey(ownerId, localName);
            return SelectionHandlers.Remove(key);
        }

        public static bool TryGetActivePaint(out Color32 color, out bool isPaintMode)
        {
            color = default;
            isPaintMode = false;
            if (!installed) return false;
            try
            {
                var actionPaint = Dependency.PlayerManager?.MultiTool?.ActionPaint;
                if (actionPaint != null && actionPaint.isPaintMode)
                {
                    color = actionPaint.color;
                    color.a = byte.MaxValue;
                    isPaintMode = true;
                    return true;
                }
                if (UI_ItemBar.SelectedItem is ItemPaint selectedPaint)
                {
                    color = selectedPaint.color;
                    color.a = byte.MaxValue;
                    isPaintMode = true;
                    return true;
                }
                return false;
            }
            catch (Exception exception)
            {
                report?.Invoke("PaintToolService.TryGetActivePaint failed: " + exception.Message);
                return false;
            }
        }

        /// <summary>
        /// Equips or updates a paint item on the player's hotbar with any 24-bit RGB Color32.
        /// Never overwrites non-paint occupied slots.
        /// </summary>
        public static bool TryApplyPaintColor(Color32 color, bool equipIfNotSelected = true)
        {
            if (!installed) return false;
            try
            {
                var itemBar = Dependency.ItemBar;
                if (itemBar == null) return false;
                color.a = byte.MaxValue;
                var paintItem = new ItemPaint(color);
                var instance = ItemInstanceData.FromItem(paintItem);
                if (instance.id == 0) return false;

                bool applied = false;
                var selectedSlot = itemBar.ItemSlotSelected;
                if (selectedSlot != null && selectedSlot.ItemData.itemType == WorldItemType.paint)
                {
                    selectedSlot.ReleaseItemStorageId();
                    itemBar.ReplaceSelected(instance.id);
                    applied = true;
                }
                else if (equipIfNotSelected)
                {
                    if (itemBar.SelectedEquivalentItem(instance.id))
                    {
                        applied = true;
                    }
                    else if (itemBar.ReplaceFirstSameOrEmpty(instance.id, equip: true, replaceNonVoid: false))
                    {
                        applied = true;
                    }
                }

                if (!applied)
                {
                    ItemInstanceResources.ReleaseItemId(instance.id);
                    return false;
                }

                var actionPaint = Dependency.PlayerManager?.MultiTool?.ActionPaint;
                if (actionPaint != null && actionPaint.isPaintMode)
                    actionPaint.color = color;
                return true;
            }
            catch (Exception exception)
            {
                report?.Invoke("PaintToolService.TryApplyPaintColor failed: " + exception.Message);
                return false;
            }
        }

        /// <summary>Samples the paint or bare material color of the brick or world item currently under the player's crosshair.</summary>
        public static bool TrySampleAimedColor(out Color32 color, out bool isBareMaterial)
        {
            color = default;
            isBareMaterial = false;
            if (!installed) return false;
            try
            {
                var actions = Dependency.PlayerAction;
                if (actions == null) return false;
                var hit = actions.hitDecal;
                if (hit.type == VoxelRaycastHit.Type.worldItem)
                {
                    var itemData = ItemInstanceResources.GetItemData(hit.elementId);
                    if (itemData.id == 0) return false;
                    color = itemData.color;
                    color.a = byte.MaxValue;
                    return true;
                }
                if (hit.isHitBrick)
                {
                    var brickData = hit.brickData;
                    if (brickData.color.r == 0 && brickData.color.g == 0 && brickData.color.b == 0)
                    {
                        color = brickData.GetMaterialColor;
                        color.a = byte.MaxValue;
                        isBareMaterial = true;
                        return true;
                    }
                    color = brickData.color;
                    color.a = byte.MaxValue;
                    return true;
                }
                return false;
            }
            catch (Exception exception)
            {
                report?.Invoke("PaintToolService.TrySampleAimedColor failed: " + exception.Message);
                return false;
            }
        }

        public static bool TryOpenVanillaPaintSelection(bool materialMode = false)
        {
            if (!installed) return false;
            try
            {
                if (PaintSelection.IsActive == null) return false;
                PaintSelection.IsMaterial = materialMode;
                PaintSelection.IsActive.Value = true;
                return true;
            }
            catch (Exception exception)
            {
                report?.Invoke("PaintToolService.TryOpenVanillaPaintSelection failed: " + exception.Message);
                return false;
            }
        }

        public static Color32 GetGlowColor(Color32 color)
        {
            if (!installed) return color;
            try { return ItemPaint.GetGlowColor(color); }
            catch { return color; }
        }

        public static bool IsGlowColorTweakEnabled()
        {
            if (!installed) return false;
            try { return ActionPaint.TweakGlowColor != null && ActionPaint.TweakGlowColor.Value; }
            catch { return false; }
        }

        public static bool TryRefreshPalettes()
        {
            if (!installed) return false;
            try
            {
                if (string.IsNullOrWhiteSpace(Common.SkyApplication.Paths.APPLICATION))
                    return false;
                ItemPaint.LoadPlayerPaintPalette();
                return true;
            }
            catch (Exception exception)
            {
                report?.Invoke("PaintToolService.TryRefreshPalettes failed: " + exception.Message);
                return false;
            }
        }

        internal static void Install(Harmony harmony, Action<string> log)
        {
            report = log;
            var loadTarget = AccessTools.Method(typeof(ItemPaint), nameof(ItemPaint.LoadPlayerPaintPalette), Type.EmptyTypes);
            harmony.Patch(loadTarget, postfix: new HarmonyMethod(typeof(PaintToolService), nameof(AfterLoadPlayerPaintPalette)));

            var primaryTarget = AccessTools.Method(typeof(ActionPaint), nameof(ActionPaint.PrimaryActionKeyDown), Type.EmptyTypes);
            harmony.Patch(primaryTarget, prefix: new HarmonyMethod(typeof(PaintToolService), nameof(BeforePrimaryActionKeyDown)));

            var secondaryTarget = AccessTools.Method(typeof(ActionPaint), nameof(ActionPaint.SecondaryActionKeyDown), Type.EmptyTypes);
            harmony.Patch(secondaryTarget, prefix: new HarmonyMethod(typeof(PaintToolService), nameof(BeforeSecondaryActionKeyDown)));

            installed = true;
        }

        internal static void Disable()
        {
            installed = false;
            appendingPalettes = false;
            dispatchingSelection = false;
            report = null;
        }

        private static string ValidateRegistrationKey(string ownerId, string localName)
        {
            var key = ownerId + ":" + localName;
            ContentAllocator.ValidateKey(key);
            return key;
        }

        private static void AfterLoadPlayerPaintPalette()
        {
            if (!installed || appendingPalettes || PaletteProviders.Count == 0) return;
            appendingPalettes = true;
            try
            {
                ItemPaint.PaintPalettes ??= new List<PaintPalette>();
                ItemPaint.CodexTabs ??= new List<CodexTab>();
                foreach (var entry in PaletteProviders.ToArray())
                {
                    IReadOnlyList<PaintPaletteDefinition>? contributed;
                    try { contributed = entry.Value(); }
                    catch (Exception exception)
                    {
                        report?.Invoke("Paint palette provider " + entry.Key + " failed: " + exception.Message);
                        continue;
                    }
                    if (contributed == null) continue;
                    foreach (var definition in contributed)
                    {
                        if (definition == null || definition.Colors.Count == 0) continue;
                        var colors = new List<Color32>(definition.Colors.Count);
                        var tab = new CodexTab(definition.Name);
                        foreach (var swatch in definition.Colors)
                        {
                            var unityColor = new Color32(swatch.R, swatch.G, swatch.B, byte.MaxValue);
                            colors.Add(unityColor);
                            tab.items.Add(new ItemPaint(unityColor));
                        }
                        ItemPaint.PaintPalettes.Add(new PaintPalette
                        {
                            name = definition.Name,
                            colors = colors
                        });
                        ItemPaint.CodexTabs.Add(tab);
                    }
                }
            }
            finally
            {
                appendingPalettes = false;
            }
        }

        private static bool BeforePrimaryActionKeyDown(ActionPaint __instance)
            => DispatchSelectionOpening(__instance, isSecondaryAction: false);

        private static bool BeforeSecondaryActionKeyDown(ActionPaint __instance)
            => DispatchSelectionOpening(__instance, isSecondaryAction: true);

        private static bool DispatchSelectionOpening(ActionPaint? actionPaint, bool isSecondaryAction)
        {
            if (!installed || dispatchingSelection || SelectionHandlers.Count == 0 || actionPaint == null || !actionPaint.isPaintMode)
                return true;
            if (PaintSelection.IsActive != null && PaintSelection.IsActive.Value)
                return true;

            dispatchingSelection = true;
            try
            {
                var currentColor = actionPaint.color;
                currentColor.a = byte.MaxValue;
                var args = new PaintSelectionOpeningEvent(currentColor, isSecondaryAction);
                foreach (var entry in SelectionHandlers.ToArray())
                {
                    try { entry.Value(args); }
                    catch (Exception exception)
                    {
                        report?.Invoke("Paint selection handler " + entry.Key + " failed: " + exception.Message);
                    }
                }
                return !args.Cancel;
            }
            finally
            {
                dispatchingSelection = false;
            }
        }
    }
}
