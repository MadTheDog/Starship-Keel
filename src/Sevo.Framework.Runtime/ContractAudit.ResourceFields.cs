using System;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        internal static bool HasManagedSaveIdentity(ModuleDefinition module)
            => Field(module, "SaveManager", "playerSave", "Manager.Save.PlayerSave_mp", true)
                && Method(module, "SaveManager", "get_CharacterName", true, "System.String")?.IsPublic == true
                && Method(module, "Manager.Save.PlayerSave_mp", "get_seed", false, "System.UInt64")?.IsPublic == true
                && Field(module, "Manager.Save.PlayerSave_mp", "Load_Legacy", "System.Boolean", true)
                && Field(module, "World.PlanetarySystem", "InSystemTransition", "System.Boolean", true)
                && Method(module, "Manager.GameloopManager", "get_IsMainThread", true, "System.Boolean")?.IsPublic == true
                && Method(module, "PlayerState", "get_InLoadingScreen", true, "System.Boolean")?.IsPublic == true
                && Method(module, "PlayerState", "get_IsQuittingToDesktopOrTitle", true, "System.Boolean")?.IsPublic == true
                && Method(module, "PlayerState", "get_sessionMode", true, "PlayerState/SessionMode")?.IsPublic == true
                && HasLayoutEnum(module, "PlayerState/SessionMode", "solo", 1);

        /// <summary>
        /// Validates the native star-system and celestial-body metadata contracts used by
        /// deterministic body/system resource field providers and multi-range survey queries.
        /// </summary>
        public static CapabilityResult EvaluateResourceFieldSurvey(ModuleDefinition module)
        {
            const string capability = "resourceFieldSurvey";
            const string system = "World.PlanetarySystem";
            const string body = "World.SolarBody";
            const string star = "World.StarData";
            try
            {
                if (!HasManagedSaveIdentity(module) || !Field(module, system, "CurrentStarData", star, true)
                    || !Field(module, system, "SolarBodies", "System.Collections.Generic.List`1<" + body + ">", true)
                    || !Field(module, "BlockEntityManager", "instance", "BlockEntityManager", true)
                    || Method(module, "Manager.GameloopManager", "get_IsNativeContainerAccessUnsafe", true, "System.Boolean")?.IsPublic != true
                    || Method(module, star, "get_IsValid", false, "System.Boolean")?.IsPublic != true
                    || !Field(module, star, "seed", "System.UInt64", false)
                    || !Field(module, body, "parentStar", star, false)
                    || !Field(module, body, "name", "System.String", false)
                    || !Field(module, body, "parentWaterNodeIds", "System.Int32[]", false)
                    || Method(module, body, "get_Seed", false, "System.UInt64") == null
                    || Method(module, body, "get_AstronType", false, "World.AstronType") == null
                    || Method(module, body, "get_radius", false, "System.Single") == null)
                    throw new InvalidOperationException("Native PlanetarySystem or SolarBody metadata fields changed.");

                return new CapabilityResult(capability, true,
                    "Native star-system seed, celestial body metadata, and ocean presence contracts validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }
    }
}
