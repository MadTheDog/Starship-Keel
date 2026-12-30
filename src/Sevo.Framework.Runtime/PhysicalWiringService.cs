using System;
using System.Reflection;
using Game;
using HarmonyLib;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>
    /// Extends Keel functional blocks to receive momentary pulses (CommandButton),
    /// normalized analog inputs (CommandManualController 3D sliders/levers), and
    /// multi-input logical OR links without altering vanilla save schemas.
    /// </summary>
    public static class PhysicalWiringService
    {
        private static Func<CommandManualController, float>? readSliderValue;
        private static bool enabled;

        public static bool IsAvailable => enabled;

        internal static void Install(Harmony harmony)
        {
            var btnActivate = typeof(CommandButton).GetMethod(
                "Activate",
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null,
                new[] { typeof(bool), typeof(PlayerCommandManager), typeof(float) },
                null) ?? throw new InvalidOperationException("Missing CommandButton.Activate.");
            harmony.Patch(btnActivate, postfix: new HarmonyMethod(typeof(PhysicalWiringService), nameof(AfterButtonActivate)));

            var sliderType = typeof(CommandManualController);
            var canLink = sliderType.GetMethod(
                "CanLinkToCommand",
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null,
                new[] { typeof(ICommand) },
                null) ?? throw new InvalidOperationException("Missing CommandManualController.CanLinkToCommand.");
            harmony.Patch(canLink, postfix: new HarmonyMethod(typeof(PhysicalWiringService), nameof(AfterSliderCanLink)));

            var onDataUpdated = sliderType.GetMethod(
                "OnDataUpdated",
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null,
                Type.EmptyTypes,
                null) ?? throw new InvalidOperationException("Missing CommandManualController.OnDataUpdated.");
            harmony.Patch(onDataUpdated, postfix: new HarmonyMethod(typeof(PhysicalWiringService), nameof(AfterSliderDataUpdated)));

            var valueGetter = sliderType.GetMethod("get_value", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                ?? throw new InvalidOperationException("Missing CommandManualController.get_value.");
            readSliderValue = (Func<CommandManualController, float>)valueGetter.CreateDelegate(typeof(Func<CommandManualController, float>));

            enabled = true;
        }

        internal static void Disable()
        {
            enabled = false;
            readSliderValue = null;
        }

        private static void AfterButtonActivate(CommandButton __instance, float __2)
        {
            if (!enabled || !KeelFunctionalCommand.Enabled || !FunctionalCommandState.IsSolo) return;
            if (__instance == null || __instance.GetType() != typeof(CommandButton)) return;
            if (__2 > 0f)
                KeelFunctionalCommand.DeliverPulse(__instance);
        }

        private static void AfterSliderCanLink(ICommand __0, ref bool __result)
        {
            if (!enabled || __result) return;
            if (__0 is IFunctionalCommand fc && fc.FunctionalState.Command.CanBeLinkTarget)
                __result = true;
        }

        private static void AfterSliderDataUpdated(CommandManualController __instance)
        {
            if (!enabled || !KeelFunctionalCommand.Enabled || !FunctionalCommandState.IsSolo || readSliderValue == null) return;
            if (__instance == null || __instance.GetType() != typeof(CommandManualController)) return;
            float val = readSliderValue(__instance);
            KeelFunctionalCommand.DeliverAnalog(__instance, val);
        }
    }
}
