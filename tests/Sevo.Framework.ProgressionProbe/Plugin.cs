using System;
using System.Linq;
using BepInEx;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;
using UnityEngine;
using VoxelEngine.Crafting;

namespace Sevo.Framework.ProgressionProbe
{
    [BepInPlugin("local.keel.progression-probe", "Keel progression fixture", "0.1.0")]
    [BepInDependency(Sevo.Framework.Runtime.Plugin.Id)]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        private const string Owner = "test.keel.progression";
        private const string Key = Owner + ":analysis";
        private const string Class = Owner + ":processor";
        private const string Input = Owner + ":sample";
        private bool reported;
        private bool fed;

        private void Awake()
        {
            DeclareMachineFixture();
            DeclarePlacementFixture();
            ResearchRegistration.Register(new ResearchNodeDefinition(Owner, "analysis", "Fixture analysis", "",
                new[] { new ResearchRequirement(Input, 2) }, gatedStockSchematicIds: new[] { 42 }, gatedBrickKeys: new[] { Owner + ":locked" }));
            MultiIoMachineRegistration.RegisterRecipe(new MultiIoMachineRecipe(Owner, "analysis-run", Class, 5f,
                itemInputs: new[] { new MachineItemStack(Owner + ":sample", 1) },
                itemOutputs: new[] { new MachineItemStack(Owner + ":result", 1) }));
            Logger.LogInfo("PROGRESSION_PROBE dependent Awake declared one research node and one recipe.");
        }

        private void Update()
        {
            RunMachineFixture();
            RunPlacementFixture();
            if (!reported && ResearchRegistration.IsAvailable && MultiIoMachineRegistration.IsAvailable)
            {
                reported = true;
                Logger.LogInfo("PROGRESSION_PROBE ready nodes=" + ResearchRegistration.GetNodes().Count(node => node.Key == Key)
                    + " recipes=" + MultiIoMachineRegistration.GetRecipesForClass(Class).Count);
            }
            if (!reported || fed || Time.frameCount % 20 != 0) return;
            var progress = ResearchRegistration.GetProgress(Key);
            if (progress == null) return;
            fed = true;
            progress.DeliveredCounts.TryGetValue(Input, out int delivered);
            bool before = ResearchCommon.IsSchematicAvailable(42);
            bool accepted = ResearchRegistration.TryFeedItem(Key, Input, 1, out var feed);
            Logger.LogInfo("PROGRESSION_PROBE loadedDelivered=" + delivered + " loadedLevel=" + progress.CompletedLevel
                + " accepted=" + accepted + " quantity=" + feed.AcceptedQuantity + " nowUnlocked=" + ResearchRegistration.IsUnlocked(Key)
                + " schematic42Before=" + before + " schematic42After=" + ResearchCommon.IsSchematicAvailable(42)
                + " placementAdmitted=" + ResearchRegistration.PlacementGateAvailable + " mode=" + PlayerState.gameMode);
        }
    }
}
