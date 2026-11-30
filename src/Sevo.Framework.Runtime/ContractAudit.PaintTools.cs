using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluatePaintTools(ModuleDefinition module)
        {
            const string capability = "paintTools";
            const string itemPaint = "VoxelEngine.ItemPaint";
            const string paintPalette = "VoxelEngine.PaintPalette";
            const string actionPaint = "VoxelEngine.ActionPaint";
            const string paintSelection = "PaintSelection";
            const string itemInstanceData = "Game.ItemInstanceData";
            const string itemBar = "UI.Inventory.UI_ItemBar";
            const string itemSlot = "ItemSlot";
            const string dependency = "Manager.Dependency";
            const string playerActions = "PlayerActions";
            const string raycastHit = "VoxelEngine.VoxelRaycastHit";
            const string brickData = "VoxelEngine.BrickInstanceData";
            const string color32 = "UnityEngine.Color32";
            const string color = "UnityEngine.Color";

            try
            {
                if (!Field(module, itemPaint, "PaintPalettes", "System.Collections.Generic.List`1<VoxelEngine.PaintPalette>", true)
                    || !Field(module, itemPaint, "CodexTabs", "System.Collections.Generic.List`1<UI.Codex.CodexTab>", true)
                    || !Field(module, itemPaint, "color", color32, false))
                    throw new InvalidOperationException("Native ItemPaint palette or color fields changed.");

                if (Method(module, itemPaint, "LoadPlayerPaintPalette", true, "System.Void") is not { IsPublic: true, HasBody: true }
                    || Method(module, itemPaint, "GetGlowColor", true, color32, color) is not { IsPublic: true, HasBody: true }
                    || Method(module, itemPaint, ".ctor", false, "System.Void", color32) is not { IsPublic: true })
                    throw new InvalidOperationException("Native ItemPaint loader, glow helper, or constructor changed.");

                if (!Field(module, paintPalette, "name", "System.String", false)
                    || !Field(module, paintPalette, "colors", "System.Collections.Generic.List`1<UnityEngine.Color32>", false))
                    throw new InvalidOperationException("Native PaintPalette struct fields changed.");

                if (!Field(module, actionPaint, "isPaintMode", "System.Boolean", false)
                    || !Field(module, actionPaint, "color", color32, false)
                    || !Field(module, actionPaint, "TweakGlowColor", "Common.BoolEventVariable", true)
                    || Method(module, actionPaint, "PrimaryActionKeyDown", false, "System.Void") is not { IsPublic: true, HasBody: true }
                    || Method(module, actionPaint, "SecondaryActionKeyDown", false, "System.Void") is not { IsPublic: true, HasBody: true })
                    throw new InvalidOperationException("Native ActionPaint fields or action key handlers changed.");

                if (!Field(module, paintSelection, "IsActive", "Common.BoolEventVariable", true)
                    || !Field(module, paintSelection, "IsMaterial", "System.Boolean", true))
                    throw new InvalidOperationException("Native PaintSelection static state changed.");

                if (Method(module, "UI.Codex.CodexTab", ".ctor", false, "System.Void", "System.String") is not { IsPublic: true }
                    || !Field(module, "UI.Codex.CodexTab", "items", "System.Collections.Generic.List`1<Item>", false))
                    throw new InvalidOperationException("Native CodexTab paint container changed.");

                if (Method(module, itemInstanceData, "FromItem", true, itemInstanceData, "Item") is not { IsPublic: true }
                    || !Field(module, itemInstanceData, "id", "System.Int32", false)
                    || !Field(module, itemInstanceData, "itemType", "Game.WorldItemType", false)
                    || !Field(module, itemInstanceData, "color", color32, false))
                    throw new InvalidOperationException("Native ItemInstanceData paint factory or fields changed.");

                var itemResourcesType = module.GetType("Game.ItemInstanceResources");
                var hasReleaseItemId = itemResourcesType?.Methods.Any(m => m.Name == "ReleaseItemId" && m.IsStatic && m.IsPublic
                    && m.ReturnType.FullName == "System.Void"
                    && m.Parameters.Count >= 1 && m.Parameters[0].ParameterType.FullName == "System.Int32"
                    && m.Parameters.Skip(1).All(p => p.IsOptional)) == true;
                if (Method(module, "Game.ItemInstanceResources", "GetItemData", true, itemInstanceData, "System.Int32") is not { IsPublic: true }
                    || !hasReleaseItemId)
                    throw new InvalidOperationException("Native ItemInstanceResources lookup or release changed.");

                if (Method(module, itemBar, "get_SelectedItem", true, "Item") is not { IsPublic: true }
                    || Method(module, itemBar, "get_ItemSlotSelected", false, "ItemBarSlot") is not { IsPublic: true }
                    || Method(module, itemBar, "ReplaceSelected", false, "System.Void", "System.Int32") is not { IsPublic: true }
                    || Method(module, itemBar, "SelectedEquivalentItem", false, "System.Boolean", "System.Int32") is not { IsPublic: true }
                    || Method(module, itemBar, "ReplaceFirstSameOrEmpty", false, "System.Boolean", "System.Int32", "System.Boolean", "System.Boolean") is not { IsPublic: true })
                    throw new InvalidOperationException("Native UI_ItemBar paint slot replacement methods changed.");

                if (Method(module, itemSlot, "ReleaseItemStorageId", false, "System.Void") is not { IsPublic: true }
                    || Method(module, itemSlot, "get_ItemData", false, itemInstanceData) is not { IsPublic: true })
                    throw new InvalidOperationException("Native ItemSlot storage release or ItemData getter changed.");

                if (Method(module, dependency, "get_ItemBar", true, itemBar) is not { IsPublic: true }
                    || Method(module, dependency, "get_PlayerManager", true, "Game.PlayerCommandManager") is not { IsPublic: true }
                    || Method(module, dependency, "get_PlayerAction", true, playerActions) is not { IsPublic: true })
                    throw new InvalidOperationException("Native Dependency accessors for paint tools changed.");

                if (Method(module, "Game.PlayerCommandManager", "get_MultiTool", false, "MultiTool") is not { IsPublic: true }
                    || Method(module, "MultiTool", "get_ActionPaint", false, actionPaint) is not { IsPublic: true })
                    throw new InvalidOperationException("Native PlayerCommandManager.MultiTool.ActionPaint path changed.");

                if (Method(module, playerActions, "get_hitDecal", false, raycastHit) is not { IsPublic: true }
                    || !Field(module, raycastHit, "type", "VoxelEngine.VoxelRaycastHit/Type", false)
                    || !Field(module, raycastHit, "elementId", "System.Int32", false)
                    || !Field(module, raycastHit, "brickData", brickData, false)
                    || Method(module, raycastHit, "get_isHitBrick", false, "System.Boolean") is not { IsPublic: true })
                    throw new InvalidOperationException("Native raycast hit decal contract for eyedropper sampling changed.");

                if (!Field(module, brickData, "color", color32, false)
                    || Method(module, brickData, "get_GetMaterialColor", false, color32) is not { IsPublic: true })
                    throw new InvalidOperationException("Native BrickInstanceData color contract changed.");

                return new CapabilityResult(capability, true,
                    "Validated paint palettes, Codex paint tabs, paint selection hooks, hotbar paint equip, and aimed-color sampling.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }
    }
}
