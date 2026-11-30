using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Common;
using Common.Settings;
using Game;
using HarmonyLib;
using Manager;
using Sevo.Framework.Sdk;
using UI;
using UnityEngine;
using VoxelEngine;
using World;

namespace Sevo.Framework.Runtime
{
    /// <summary>Snapshot of a tracked ship target (grid, ship, station, wreck, gas/fuel cloud, ring, or waypoint).</summary>
    public readonly struct ShipTargetSnapshot
    {
        public int TrackingDataId { get; }
        public string Name { get; }
        public string TargetTypeName { get; }
        public float DistanceMeters { get; }
        public bool IsEntity { get; }
        public bool IsGasCloud { get; }
        public bool IsStation { get; }
        public bool IsSpaceship { get; }
        public bool IsWarpTarget { get; }

        internal ShipTargetSnapshot(int trackingDataId, string name, string targetTypeName, float distanceMeters,
            bool isEntity, bool isGasCloud, bool isStation, bool isSpaceship, bool isWarpTarget)
        {
            TrackingDataId = trackingDataId;
            Name = name;
            TargetTypeName = targetTypeName;
            DistanceMeters = distanceMeters;
            IsEntity = isEntity;
            IsGasCloud = isGasCloud;
            IsStation = isStation;
            IsSpaceship = isSpaceship;
            IsWarpTarget = isWarpTarget;
        }
    }

    /// <summary>A live contextual action built by Starship EVO's native ship F-menu for the current ship and target.</summary>
    public sealed class ShipContextualAction
    {
        private readonly Action invoke;

        public string Label { get; }
        public string RawLabel { get; }

        internal ShipContextualAction(string label, string rawLabel, Action invoke)
        {
            Label = label;
            RawLabel = rawLabel;
            this.invoke = invoke;
        }

        public void Invoke() => invoke();
    }

    /// <summary>
    /// Reusable Starship Keel service for ship piloting HUD/cockpit mods:
    /// crosshair target selection (ships, grids, stations, gas/fuel clouds, rings, waypoints),
    /// live native F-menu contextual action discovery &amp; invocation, Holomap/subsystem/seat helpers,
    /// and opt-in Free Look Hold suppression.
    /// </summary>
    public static class ShipInteractionService
    {
        private static readonly SortedDictionary<string, Func<bool>> FreeLookSuppressors
            = new SortedDictionary<string, Func<bool>>(StringComparer.Ordinal);
        private static readonly SortedDictionary<string, Func<bool>> KeyboardFlightModals
            = new SortedDictionary<string, Func<bool>>(StringComparer.Ordinal);
        private static readonly Regex RichTagRegex = new Regex("<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex DigitPrefixRegex = new Regex("^\\[\\d+\\]\\s*", RegexOptions.Compiled);

        private static FieldInfo? baseVehicleViewLockedField;
        private static FieldInfo? driveSpaceshipField;
        private static MethodInfo? fmodPlayOneShotMethod;
        private static Action<string>? report;
        private static bool installed;

        public static bool IsAvailable => installed;

        public static bool IsPilotingSpaceship
        {
            get
            {
                if (!installed) return false;
                try
                {
                    return HUD_TargetManager.IsActive != null
                        && HUD_TargetManager.IsActive.Value
                        && HUD_TargetManager.Spaceship != null
                        && HUD_TargetManager.Spaceship.IsControlledByLocalPlayer
                        && HUD_TargetManager.PlayerEntity != null;
                }
                catch
                {
                    return false;
                }
            }
        }

        public static bool IsNativeTargetMenuOpen
        {
            get
            {
                if (!installed) return false;
                try { return HUD_TargetMenu.IsMenuOpened != null && HUD_TargetMenu.IsMenuOpened.Value; }
                catch { return false; }
            }
        }

        /// <summary>
        /// Register a predicate that suppresses native FreeLookHold while returning true, allowing piloting mods
        /// that reuse Middle Mouse (or another shared key) to handle tap/hold inputs cleanly without snapping into Free Look.
        /// </summary>
        public static void RegisterFreeLookSuppressor(string ownerId, string localName, Func<bool> shouldSuppress)
        {
            var key = ownerId + ":" + localName;
            ContentAllocator.ValidateKey(key);
            if (shouldSuppress == null) throw new ArgumentNullException(nameof(shouldSuppress));
            FreeLookSuppressors[key] = shouldSuppress;
        }

        public static bool UnregisterFreeLookSuppressor(string ownerId, string localName)
        {
            var key = ownerId + ":" + localName;
            ContentAllocator.ValidateKey(key);
            return FreeLookSuppressors.Remove(key);
        }

        /// <summary>
        /// Register a predicate that keeps keyboard ship flight controls (WASD/Space/Ctrl thrust, Q/E roll, Boost, Lightcruise)
        /// active while a modal overlay (such as a piloting radial wheel) owns the mouse cursor, while keeping mouse pitch/yaw zeroed.
        /// </summary>
        public static void RegisterKeyboardFlightDuringModal(string ownerId, string localName, Func<bool> allowKeyboardFlight)
        {
            var key = ownerId + ":" + localName;
            ContentAllocator.ValidateKey(key);
            if (allowKeyboardFlight == null) throw new ArgumentNullException(nameof(allowKeyboardFlight));
            KeyboardFlightModals[key] = allowKeyboardFlight;
        }

        public static bool UnregisterKeyboardFlightDuringModal(string ownerId, string localName)
        {
            var key = ownerId + ":" + localName;
            ContentAllocator.ValidateKey(key);
            return KeyboardFlightModals.Remove(key);
        }

        public static bool TryGetCurrentTarget(out ShipTargetSnapshot snapshot)
        {
            snapshot = default;
            if (!IsPilotingSpaceship) return false;
            try
            {
                int id = HUD_TargetManager.CurrentTargetId;
                var datas = HUD_TrackingWidgetResources.datas;
                if (!datas.IsCreated || id <= 0 || id >= datas.Length) return false;
                var data = datas[id];
                if (!data.IsValid || data.IsHidden) return false;
                snapshot = BuildSnapshot(id, data, HUD_TargetManager.PlayerEntity);
                return true;
            }
            catch (Exception exception)
            {
                report?.Invoke("ShipInteractionService.TryGetCurrentTarget failed: " + exception.Message);
                return false;
            }
        }

        /// <summary>
        /// Finds the visible tracked target (grid, ship, station, wreck, gas/fuel cloud, ring, waypoint, or warp target)
        /// closest to the screen center (crosshair) within <paramref name="maxNormalizedRadius"/> (1.0 = half screen height).
        /// </summary>
        public static bool TryFindCrosshairTarget(out ShipTargetSnapshot bestTarget, float maxNormalizedRadius = 1.0f)
        {
            bestTarget = default;
            if (!IsPilotingSpaceship) return false;
            try
            {
                var camera = Dependency.RenderPipeline?.playerCamera;
                var playerEntity = HUD_TargetManager.PlayerEntity;
                var datas = HUD_TrackingWidgetResources.datas;
                if (camera == null || playerEntity == null || !datas.IsCreated) return false;

                Vector3l playerOrigin = playerEntity.TransformData.LocalToSystem(playerEntity.ParentBounds.center);
                float maxHudPixels = maxNormalizedRadius > 0f
                    ? maxNormalizedRadius * (Mathf.Min(Screen.width, Screen.height) * 0.5f)
                    : float.PositiveInfinity;

                int bestId = 0;
                TrackingData bestData = default;
                float bestHudDist = maxHudPixels;

                for (int i = 1; i < datas.Length; i++)
                {
                    var td = datas[i];
                    if (!td.IsValid || td.IsHidden) continue;
                    if (td.transformId == playerEntity.transformId) continue;
                    if (td.targetType == TargetType.objective || td.targetType == TargetType.loot) continue;

                    ParentEntity? entity = td.GetEntity();
                    if (entity != null && (ReferenceEquals(entity, playerEntity) || ReferenceEquals(entity.Parent, playerEntity)))
                        continue;

                    if (td.targetType != TargetType.warpTarget && td.isWaypoint == 0 && td.isDistress == 0)
                    {
                        float dist = (playerOrigin - td.SystemPosition).ToVector3().magnitude;
                        if (dist > td.Range) continue;
                    }

                    Vector3 worldPos = PositionManager.ToWorldPosition(td.SystemPosition);
                    if (!UI_Common.TryGetWidgetPosition(camera, worldPos, Vector3.zero, out var hudPos) || hudPos.z <= 0f)
                        continue;

                    hudPos.z = 0f;
                    float screenDist = hudPos.magnitude;
                    if (screenDist < bestHudDist)
                    {
                        bestHudDist = screenDist;
                        bestId = i;
                        bestData = td;
                    }
                }

                if (bestId <= 0) return false;
                bestTarget = BuildSnapshot(bestId, bestData, playerEntity);
                return true;
            }
            catch (Exception exception)
            {
                report?.Invoke("ShipInteractionService.TryFindCrosshairTarget failed: " + exception.Message);
                return false;
            }
        }

        /// <summary>Selects the tracked target closest to the player's crosshair and plays the native target lock sound.</summary>
        public static bool TrySelectCrosshairTarget(out ShipTargetSnapshot selected, float maxNormalizedRadius = 1.0f, bool playSound = true)
        {
            selected = default;
            if (!TryFindCrosshairTarget(out var candidate, maxNormalizedRadius)) return false;
            try
            {
                var ship = HUD_TargetManager.Spaceship;
                if (ship == null) return false;
                HUD_TargetManager.OnNewHolomapTarget(candidate.TrackingDataId, ship);
                if (playSound) TryPlayUiEvent("Event_CycleShipTarget");
                selected = candidate;
                return HUD_TargetManager.CurrentTargetId == candidate.TrackingDataId;
            }
            catch (Exception exception)
            {
                report?.Invoke("ShipInteractionService.TrySelectCrosshairTarget failed: " + exception.Message);
                return false;
            }
        }

        /// <summary>
        /// Builds the live list of native ship F-menu contextual actions (Hailing, Request Landing Pad, Request Shipyard,
        /// Request Docking, Request Parking, Contact Station/Fuel Hub, Undock, Cancel Landing/Docking, Autopilot, Warp,
        /// Force Auto-Fire, and Mission actions) for the currently piloted ship and selected target.
        /// </summary>
        public static IReadOnlyList<ShipContextualAction> GetNativeContextualActions()
        {
            if (!IsPilotingSpaceship) return Array.Empty<ShipContextualAction>();
            try
            {
                var ship = HUD_TargetManager.Spaceship;
                var targetId = HUD_TargetManager.CurrentTargetId;
                var currentTarget = HUD_TargetManager.CurrentTarget;
                var targetEntity = currentTarget.IsEntity ? currentTarget.GetEntity() : null;
                var actions = new List<Action>();
                var sb = new StringBuilder();
                currentTarget.BuildContextualMenu(actions, sb, ship);

                if (actions.Count == 0) return Array.Empty<ShipContextualAction>();

                var lines = sb.ToString()
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

                var result = new List<ShipContextualAction>(actions.Count);
                for (int i = 0; i < actions.Count; i++)
                {
                    string raw = i < lines.Length ? lines[i].Trim() : $"Action {i + 1}";
                    string clean = CleanActionLabel(raw);
                    int menuIndex = i;
                    var actionMethod = actions[i].Method;
                    result.Add(new ShipContextualAction(clean, raw, () =>
                    {
                        try
                        {
                            if (!IsPilotingSpaceship || !ReferenceEquals(ship, HUD_TargetManager.Spaceship)
                                || targetId != HUD_TargetManager.CurrentTargetId || menuIndex >= lines.Length) return;
                            var live = HUD_TargetManager.CurrentTarget;
                            if (live.targetType != currentTarget.targetType || live.transformId != currentTarget.transformId
                                || live.elementId != currentTarget.elementId || !live.starDataSeed.Equals(currentTarget.starDataSeed)
                                || !live.starDataSector.Equals(currentTarget.starDataSector) || live.IsHidden
                                || (live.IsEntity && !ReferenceEquals(targetEntity, live.GetEntity()))) return;

                            var available = new List<Action>();
                            var menu = new StringBuilder();
                            live.BuildContextualMenu(available, menu, ship);
                            var labels = menu.ToString().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                            InvokeMatchingAction(menuIndex, raw, actionMethod, labels, available);
                        }
                        catch (Exception ex)
                        {
                            report?.Invoke("Ship contextual action '" + clean + "' failed: " + ex.Message);
                        }
                    }));
                }
                return result.AsReadOnly();
            }
            catch (Exception exception)
            {
                report?.Invoke("ShipInteractionService.GetNativeContextualActions failed: " + exception.Message);
                return Array.Empty<ShipContextualAction>();
            }
        }

        public static bool TryOpenHolomap()
        {
            if (!IsPilotingSpaceship) return false;
            try
            {
                var ship = HUD_TargetManager.Spaceship;
                if (ship?.computerBaseVehicle is not ComputerSpaceship computer) return false;
                UI_Holomap.Open(computer);
                HUD_Spaceship.IsActive.Value = false;
                return true;
            }
            catch (Exception exception)
            {
                report?.Invoke("ShipInteractionService.TryOpenHolomap failed: " + exception.Message);
                return false;
            }
        }

        public static bool TryClearTarget(bool playSound = true)
        {
            if (!IsPilotingSpaceship) return false;
            try
            {
                var ship = HUD_TargetManager.Spaceship;
                if (ship == null) return false;
                HUD_TargetManager.OnNewHolomapTarget(0, ship);
                if (playSound) TryPlayUiEvent("Event_CycleShipTarget");
                return HUD_TargetManager.CurrentTargetId == 0;
            }
            catch (Exception exception)
            {
                report?.Invoke("ShipInteractionService.TryClearTarget failed: " + exception.Message);
                return false;
            }
        }

        public static bool TryGetSubsystemTarget(out int subsystemIndex, out string subsystemName)
        {
            subsystemIndex = 0;
            subsystemName = string.Empty;
            if (!IsPilotingSpaceship) return false;
            try
            {
                var entity = HUD_TargetManager.PlayerEntity;
                if (entity?.SubSystems == null) return false;
                var current = entity.SubSystems.SubSystemTarget;
                subsystemIndex = (int)current;
                subsystemName = FormatSubsystemName(current);
                return true;
            }
            catch (Exception exception)
            {
                report?.Invoke("ShipInteractionService.TryGetSubsystemTarget failed: " + exception.Message);
                return false;
            }
        }

        /// <summary>Directly sets the weapon subsystem target (0=Hull, 1=Reactor, 2=Thruster, 3=Shield, 4=Weapon).</summary>
        public static bool TrySetSubsystemTarget(int subsystemIndex, out string subsystemName)
        {
            subsystemName = string.Empty;
            if (!IsPilotingSpaceship || subsystemIndex < 0 || subsystemIndex > 4) return false;
            try
            {
                var entity = HUD_TargetManager.PlayerEntity;
                if (entity?.SubSystems == null) return false;
                var nextEnum = (SubSystemTarget)subsystemIndex;
                entity.SubSystems.SetNewSubSystemTarget(nextEnum);
                TryPlayUiEvent("Event_CycleSubSystem");
                subsystemName = FormatSubsystemName(nextEnum);
                return true;
            }
            catch (Exception exception)
            {
                report?.Invoke("ShipInteractionService.TrySetSubsystemTarget failed: " + exception.Message);
                return false;
            }
        }

        public static bool TryCycleSubsystemTarget(out string nextSubsystemName)
        {
            nextSubsystemName = string.Empty;
            if (!IsPilotingSpaceship) return false;
            try
            {
                var entity = HUD_TargetManager.PlayerEntity;
                if (entity?.SubSystems == null) return false;
                int next = ((int)entity.SubSystems.SubSystemTarget + 1) % 5;
                return TrySetSubsystemTarget(next, out nextSubsystemName);
            }
            catch (Exception exception)
            {
                report?.Invoke("ShipInteractionService.TryCycleSubsystemTarget failed: " + exception.Message);
                return false;
            }
        }

        private static string FormatSubsystemName(SubSystemTarget target) => target switch
        {
            SubSystemTarget.hull => "Hull",
            SubSystemTarget.reactor => "Reactor",
            SubSystemTarget.thruster => "Thruster",
            SubSystemTarget.shield => "Shield",
            SubSystemTarget.weapon => "Weapon",
            _ => target.ToString()
        };

        public static bool TryToggleFreeLook(out bool freeLookEnabled)
        {
            freeLookEnabled = false;
            if (!IsPilotingSpaceship || baseVehicleViewLockedField == null) return false;
            try
            {
                bool currentLocked = (bool)baseVehicleViewLockedField.GetValue(null);
                bool nextLocked = !currentLocked;
                baseVehicleViewLockedField.SetValue(null, nextLocked);
                PlayerState.ViewLocked = nextLocked;
                freeLookEnabled = !nextLocked;
                return true;
            }
            catch (Exception exception)
            {
                report?.Invoke("ShipInteractionService.TryToggleFreeLook failed: " + exception.Message);
                return false;
            }
        }

        public static bool TryExitSpaceshipControl(out string? blockedReason)
        {
            blockedReason = null;
            if (!IsPilotingSpaceship)
            {
                blockedReason = "Not piloting a spaceship.";
                return false;
            }
            try
            {
                if (PlanetarySystem.WarpStatus.state != WarpCommon.WarpState.none)
                {
                    UI_HelpMessagesRepo.Spaceship_CannotExitDuringWarp.Submit();
                    blockedReason = "Cannot exit spaceship during warp.";
                    return false;
                }
                var ship = HUD_TargetManager.Spaceship;
                if (ship.Drive.Mode == SpaceshipDrive.DriveMode.lightcruise
                    && Dependency.PlayerManager?.PlayerRigidbody != null
                    && !Dependency.PlayerManager.PlayerRigidbody.IsInsideArtificialGravity)
                {
                    UI_HelpMessagesRepo.Spaceship_CannotExitDuringLightcruise.Submit();
                    blockedReason = "Cannot exit spaceship during Lightcruise outside artificial gravity.";
                    return false;
                }
                var controller = Dependency.PlayerManager?.MultiTool?.ActionActivate;
                if (controller == null)
                {
                    blockedReason = "The local pilot has no active yoke controller.";
                    return false;
                }
                controller.ExitYoke();
                return true;
            }
            catch (Exception exception)
            {
                blockedReason = exception.Message;
                report?.Invoke("ShipInteractionService.TryExitSpaceshipControl failed: " + exception.Message);
                return false;
            }
        }

        internal static void Install(Harmony harmony, Action<string> log)
        {
            report = log;
            baseVehicleViewLockedField = AccessTools.DeclaredField(typeof(BaseVehicle), "ViewLocked");
            driveSpaceshipField = AccessTools.DeclaredField(typeof(SpaceshipDrive), "spaceship");

            var viewTarget = AccessTools.DeclaredMethod(typeof(Spaceship), "CheckPlayerViewInput", Type.EmptyTypes);
            harmony.Patch(viewTarget, postfix: new HarmonyMethod(typeof(ShipInteractionService), nameof(AfterCheckPlayerViewInput)));

            var driveTarget = AccessTools.DeclaredMethod(typeof(SpaceshipDrive), nameof(SpaceshipDrive.UpdateShipTransform),
                new[] { typeof(VehicleControlInput) });
            harmony.Patch(driveTarget, prefix: new HarmonyMethod(typeof(ShipInteractionService), nameof(BeforeUpdateShipTransform)));

            installed = true;
        }

        internal static void Disable()
        {
            installed = false;
            baseVehicleViewLockedField = null;
            driveSpaceshipField = null;
            report = null;
        }

        private static void BeforeUpdateShipTransform(SpaceshipDrive __instance, ref VehicleControlInput input)
        {
            if (!installed || KeyboardFlightModals.Count == 0 || !PlayerState.InMenu || PlayerPhotoMode.IsInFreeCamera)
                return;
            if (driveSpaceshipField == null) return;

            var ship = driveSpaceshipField.GetValue(__instance) as Spaceship;
            if (ship == null || !ship.IsControlledByLocalPlayer) return;
            if (ship.autoPilot != null && ship.autoPilot.CheckForAutopilotActive()) return;

            bool allow = false;
            foreach (var entry in KeyboardFlightModals.ToArray())
            {
                try
                {
                    if (entry.Value()) { allow = true; break; }
                }
                catch (Exception ex)
                {
                    report?.Invoke("KeyboardFlightModal predicate " + entry.Key + " failed: " + ex.Message);
                }
            }
            if (!allow) return;

            // Keep keyboard thrust, vertical/lateral strafe, Q/E roll, Boost, and Lightcruise responsive
            // while leaving mouse pitch/yaw at 0 so the cursor can freely navigate radial menu slices.
            input.translation = new Vector3(
                ControlKey.MoveRightShip.GetAxis(),
                ControlKey.MoveUpShip.GetAxis(),
                ControlKey.MoveForwardShip.GetAxis());
            input.orient = new Vector3(0f, 0f, 0f - ControlKey.RollAxis.GetAxis());
            input.boostKeyDown = ControlKey.Boost.GetKeyDown;
            input.lightCruiseKey = ControlKey.Lightcruise.GetKey;
        }

        private static void AfterCheckPlayerViewInput()
        {
            if (!installed || FreeLookSuppressors.Count == 0 || baseVehicleViewLockedField == null) return;
            foreach (var entry in FreeLookSuppressors.ToArray())
            {
                bool suppress = false;
                try { suppress = entry.Value(); }
                catch (Exception ex)
                {
                    report?.Invoke("FreeLook suppressor " + entry.Key + " failed: " + ex.Message);
                }
                if (suppress)
                {
                    PlayerState.ViewLocked = (bool)baseVehicleViewLockedField.GetValue(null);
                    return;
                }
            }
        }

        private static ShipTargetSnapshot BuildSnapshot(int id, TrackingData td, ParentEntity playerEntity)
        {
            string name = string.Empty;
            try { name = td.GetName() ?? string.Empty; } catch { }
            if (string.IsNullOrWhiteSpace(name))
                name = FormatTargetType(td.targetType);

            float distance = 0f;
            try
            {
                Vector3l origin = playerEntity.TransformData.LocalToSystem(playerEntity.ParentBounds.center);
                distance = (origin - td.SystemPosition).ToVector3().magnitude;
            }
            catch { }

            return new ShipTargetSnapshot(
                id,
                name,
                FormatTargetType(td.targetType),
                distance,
                td.IsEntity,
                td.targetType == TargetType.gasCloud,
                td.targetType == TargetType.spaceStation,
                td.targetType == TargetType.spaceship,
                td.targetType == TargetType.warpTarget);
        }

        private static string FormatTargetType(TargetType type) => type switch
        {
            TargetType.spaceship => "Spaceship",
            TargetType.spaceStation => "Space Station",
            TargetType.gasCloud => "Fuel / Gas Cloud",
            TargetType.wreck => "Wreck",
            TargetType.hovercraft => "Hovercraft",
            TargetType.groundStructure => "Structure",
            TargetType.entity => "Grid",
            TargetType.ring => "Ring Habitat",
            TargetType.planet => "Planet",
            TargetType.warpTarget => "Warp Target",
            TargetType.landingPad => "Landing Pad",
            _ => type.ToString()
        };

        internal static bool InvokeMatchingAction(int index, string label, MethodInfo method,
            IReadOnlyList<string> labels, IReadOnlyList<Action> actions)
        {
            if ((uint)index >= labels.Count || (uint)index >= actions.Count || method != actions[index].Method
                || !string.Equals(labels[index].Trim(), label, StringComparison.Ordinal)) return false;
            actions[index]();
            return true;
        }

        internal static string CleanActionLabel(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = DigitPrefixRegex.Replace(raw.Trim(), string.Empty);
            s = RichTagRegex.Replace(s, string.Empty);
            return s.Trim();
        }

        /// <summary>Plays a named static FMOD EventReference field from AssetRepoUI if FMODUnity is loaded.</summary>
        public static void TryPlayUiEvent(string assetRepoUiFieldName)
        {
            try
            {
                var field = typeof(AssetRepoUI).GetField(assetRepoUiFieldName, BindingFlags.Public | BindingFlags.Static);
                if (field == null) return;
                object? eventRef = field.GetValue(null);
                if (eventRef == null) return;
                if (fmodPlayOneShotMethod == null)
                {
                    var runtimeManager = AccessTools.TypeByName("FMODUnity.RuntimeManager");
                    fmodPlayOneShotMethod = runtimeManager?.GetMethod("PlayOneShot", BindingFlags.Public | BindingFlags.Static,
                        null, new[] { eventRef.GetType(), typeof(Vector3) }, null);
                }
                fmodPlayOneShotMethod?.Invoke(null, new[] { eventRef, Vector3.zero });
            }
            catch
            {
                // Optional audio feedback; never fail ship interaction if audio bindings change.
            }
        }
    }
}
