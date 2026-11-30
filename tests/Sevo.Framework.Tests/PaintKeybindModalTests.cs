using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;

static class PaintKeybindModalTests
{
    public static int Run()
    {
        int checks = 0;

        // 1. SDK PaintColor32 round-trip and hex parsing
        var color = new PaintColor32(0x3A, 0x7B, 0xD5, 0xFF);
        if (PaintColor32.Unpack(color.Pack()) != color)
            throw new Exception("PaintColor32 Pack/Unpack round-trip failed.");
        if (color.ToHex() != "#3A7BD5" || color.ToHex(includeAlpha: true) != "#3A7BD5FF")
            throw new Exception("PaintColor32 hex formatting mismatch.");
        if (!PaintColor32.TryParseHex("#3a7bd5", out var parsed) || parsed != color)
            throw new Exception("PaintColor32.TryParseHex failed for 6-digit hex.");
        if (!PaintColor32.TryParseHex("3A7BD580", out var parsedAlpha) || parsedAlpha.A != 0x80)
            throw new Exception("PaintColor32.TryParseHex failed for 8-digit hex.");
        if (PaintColor32.TryParseHex("#ZZZ", out _) || PaintColor32.TryParseHex("", out _))
            throw new Exception("PaintColor32.TryParseHex must reject malformed strings.");
        checks += 5;

        // 2. SDK PaintPaletteDefinition validation and alpha normalization
        var palette = new PaintPaletteDefinition("  Industrial  ", new[] { new PaintColor32(10, 20, 30, 12) });
        if (palette.Name != "Industrial" || palette.Colors.Count != 1 || palette.Colors[0].A != 255)
            throw new Exception("PaintPaletteDefinition must trim name and force opaque paint alpha.");
        bool threw = false;
        try { _ = new PaintPaletteDefinition("   ", Array.Empty<PaintColor32>()); }
        catch (ArgumentException) { threw = true; }
        if (!threw) throw new Exception("PaintPaletteDefinition must reject blank palette names.");
        checks += 2;

        // 3. Forward-compatible ContractAudit positive checks against live Assembly-CSharp.dll
        using (var module = ModuleDefinition.ReadModule(".refs/game/Assembly-CSharp.dll"))
        {
            var paint = ContractAudit.EvaluatePaintTools(module);
            if (!paint.Available) throw new Exception("paintTools audit must admit stock assembly: " + paint.Reason);

            var keybinds = ContractAudit.EvaluateKeybinds(module);
            if (!keybinds.Available) throw new Exception("keybinds audit must admit stock assembly: " + keybinds.Reason);

            var modals = ContractAudit.EvaluateModalMenus(module);
            if (!modals.Available) throw new Exception("modalMenus audit must admit stock assembly: " + modals.Reason);

            var ship = ContractAudit.EvaluateShipInteraction(module);
            if (!ship.Available) throw new Exception("shipInteraction audit must admit stock assembly: " + ship.Reason);

            // Synthetic MVID change must NOT reject any of the four capabilities
            module.Mvid = Guid.NewGuid();
            if (!ContractAudit.EvaluatePaintTools(module).Available
                || !ContractAudit.EvaluateKeybinds(module).Available
                || !ContractAudit.EvaluateModalMenus(module).Available
                || !ContractAudit.EvaluateShipInteraction(module).Available)
                throw new Exception("Unrelated MVID change must not reject paintTools, keybinds, modalMenus, or shipInteraction.");
            checks += 5;
        }

        // 3b. Label cleaning for native F-menu action strings
        if (ShipInteractionService.CleanActionLabel("[2] Request Landing Pad") != "Request Landing Pad"
            || ShipInteractionService.CleanActionLabel("[4] <color=#E63333FF><sprite=42 tint=0.9>Force Auto-Fire</color>") != "Force Auto-Fire")
            throw new Exception("ShipInteractionService.CleanActionLabel must strip numeric prefix and TMP rich tags.");
        checks += 2;

        int invocations = 0;
        Action original = () => invocations++;
        Action replacement = () => invocations += 10;
        string[] landing = { "Request Landing Pad" };
        if (ShipInteractionService.InvokeMatchingAction(0, landing[0], original.Method, landing, new[] { replacement })
            || ShipInteractionService.InvokeMatchingAction(0, "Undock", original.Method, landing, new[] { original })
            || ShipInteractionService.InvokeMatchingAction(0, landing[0], original.Method, landing, Array.Empty<Action>())
            || !ShipInteractionService.InvokeMatchingAction(0, landing[0], original.Method, landing, new[] { original })
            || invocations != 1)
            throw new Exception("Changed or removed contextual actions must expire. Only a matching live action may run.");
        checks++;

        // 4. Synthetic dependency-break isolation checks (breaking one must reject only that capability)
        using (var module = ModuleDefinition.ReadModule(".refs/game/Assembly-CSharp.dll"))
        {
            var itemPaint = module.GetType("VoxelEngine.ItemPaint");
            itemPaint.Methods.Single(m => m.Name == "LoadPlayerPaintPalette").Name = "ChangedLoadPalette";
            if (ContractAudit.EvaluatePaintTools(module).Available)
                throw new Exception("paintTools audit must reject renamed ItemPaint.LoadPlayerPaintPalette.");
            if (!ContractAudit.EvaluateKeybinds(module).Available || !ContractAudit.EvaluateModalMenus(module).Available)
                throw new Exception("Breaking paintTools must not reject unrelated keybinds or modalMenus.");
            checks += 2;
        }

        using (var module = ModuleDefinition.ReadModule(".refs/game/Assembly-CSharp.dll"))
        {
            var controlKey = module.GetType("Common.Settings.ControlKey");
            controlKey.Methods.Single(m => m.Name == "LoadAll").Name = "ChangedLoadAll";
            if (ContractAudit.EvaluateKeybinds(module).Available)
                throw new Exception("keybinds audit must reject renamed ControlKey.LoadAll.");
            if (!ContractAudit.EvaluatePaintTools(module).Available || !ContractAudit.EvaluateModalMenus(module).Available)
                throw new Exception("Breaking keybinds must not reject unrelated paintTools or modalMenus.");
            checks += 2;
        }

        using (var module = ModuleDefinition.ReadModule(".refs/game/Assembly-CSharp.dll"))
        {
            var playerState = module.GetType("PlayerState");
            playerState.Fields.Single(f => f.Name == "menuActive").Name = "changedActiveWindow";
            if (ContractAudit.EvaluateModalMenus(module).Available)
                throw new Exception("modalMenus audit must reject renamed PlayerState.menuActive.");
            if (!ContractAudit.EvaluatePaintTools(module).Available || !ContractAudit.EvaluateKeybinds(module).Available || !ContractAudit.EvaluateShipInteraction(module).Available)
                throw new Exception("Breaking modalMenus must not reject unrelated paintTools, keybinds, or shipInteraction.");
            checks += 2;
        }

        using (var module = ModuleDefinition.ReadModule(".refs/game/Assembly-CSharp.dll"))
        {
            var trackingData = module.GetType("UI.TrackingData");
            trackingData.Methods.Single(m => m.Name == "BuildContextualMenu").Name = "ChangedContextualMenu";
            if (ContractAudit.EvaluateShipInteraction(module).Available)
                throw new Exception("shipInteraction audit must reject renamed TrackingData.BuildContextualMenu.");
            if (!ContractAudit.EvaluatePaintTools(module).Available || !ContractAudit.EvaluateKeybinds(module).Available || !ContractAudit.EvaluateModalMenus(module).Available)
                throw new Exception("Breaking shipInteraction must not reject unrelated paintTools, keybinds, or modalMenus.");
            checks += 2;
        }

        return checks;
    }
}
