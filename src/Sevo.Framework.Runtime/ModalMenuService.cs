using System;
using System.Reflection;
using HarmonyLib;
using UI;
using UnityEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>Represents active modal menu focus ownership in Starship EVO's PlayerState.</summary>
    public sealed class ModalMenuLease : IDisposable
    {
        private readonly GameObject hostObject;
        private readonly UITemplateWindow ownerWindow;
        private readonly bool previousBlockActivate;
        private bool released;

        public string OwnerId { get; }
        public string MenuName { get; }
        public bool IsActive => !released && ModalMenuService.IsLeaseOwned(this, ownerWindow);

        internal ModalMenuLease(string ownerId, string menuName, GameObject hostObject, UITemplateWindow ownerWindow, bool previousBlockActivate)
        {
            OwnerId = ownerId;
            MenuName = menuName;
            this.hostObject = hostObject;
            this.ownerWindow = ownerWindow;
            this.previousBlockActivate = previousBlockActivate;
        }

        public void Release()
        {
            if (released) return;
            released = true;
            ModalMenuService.ReleaseLease(this, hostObject, ownerWindow, previousBlockActivate);
        }

        public void Dispose() => Release();
    }

    /// <summary>
    /// Reusable Starship Keel service for coordinating native modal menu ownership (cursor unlock, camera freeze,
    /// activate suppression, and Escape handoff) across custom mod overlays without conflicting with stock windows.
    /// </summary>
    public static class ModalMenuService
    {
        private static FieldInfo? activeMenuField;
        private static Transform? hostParent;
        private static Action<string>? report;
        private static ModalMenuLease? activeLease;
        private static bool enabled;

        public static bool IsAvailable => enabled;

        public static bool CanOpen(bool allowMultiplayer = true)
        {
            if (!enabled) return false;
            try
            {
                if (!Application.isFocused || PlayerState.InLoadingScreen || PlayerState.IsQuittingToDesktopOrTitle)
                    return false;
                if (PlayerState.sessionMode == PlayerState.SessionMode.mainMenu)
                    return false;
                if (!allowMultiplayer && PlayerState.sessionMode != PlayerState.SessionMode.solo)
                    return false;
                if (PlayerState.InMenu || PlayerState.EscapeLock || UITemplateWindow.HasInputInFocus)
                    return false;
                if (PlayerState.InMenuLastFrame == Time.frameCount)
                    return false;
                return activeLease == null || !activeLease.IsActive;
            }
            catch (Exception exception)
            {
                report?.Invoke("ModalMenuService.CanOpen failed: " + exception.Message);
                return false;
            }
        }

        /// <summary>
        /// Acquires native modal menu ownership so custom mod UI receives cursor control without moving the camera
        /// or triggering tools underneath. Always release or dispose the lease when closing the menu.
        /// </summary>
        public static bool TryAcquire(string ownerId, string menuName, out ModalMenuLease? lease,
            bool blockActivate = true, bool allowMultiplayer = true)
        {
            lease = null;
            if (!CanOpen(allowMultiplayer) || hostParent == null) return false;
            if (string.IsNullOrWhiteSpace(ownerId)) throw new ArgumentException("Owner ID is required.", nameof(ownerId));
            if (string.IsNullOrWhiteSpace(menuName)) throw new ArgumentException("Menu name is required.", nameof(menuName));

            // Dispose a displaced lease before installing another owner.
            activeLease?.Release();
            GameObject? ownerObject = null;
            UITemplateWindow? window = null;
            bool previousBlock = PlayerState.BlockActivate;
            try
            {
                // Keep the visual GameObject inactive because UITemplateWindow expects a prefab hierarchy when active;
                // PlayerState.SetInMenu only tracks the UITemplateWindow owner reference and name.
                ownerObject = new GameObject(menuName, typeof(RectTransform));
                ownerObject.SetActive(false);
                ownerObject.transform.SetParent(hostParent, false);
                window = ownerObject.AddComponent<UITemplateWindow>();

                PlayerState.SetInMenu(window, true);
                if (blockActivate) PlayerState.BlockActivate = true;

                lease = new ModalMenuLease(ownerId, menuName, ownerObject, window, previousBlock);
                activeLease = lease;
                return true;
            }
            catch (Exception exception)
            {
                if (window != null && activeMenuField != null && ReferenceEquals(activeMenuField.GetValue(null), window))
                {
                    PlayerState.SetInMenu(window, false);
                    PlayerState.BlockActivate = previousBlock;
                }
                if (ownerObject != null) UnityEngine.Object.Destroy(ownerObject);
                report?.Invoke("ModalMenuService.TryAcquire failed for " + ownerId + ": " + exception.Message);
                return false;
            }
        }

        internal static bool IsLeaseOwned(ModalMenuLease lease, UITemplateWindow ownerWindow)
        {
            if (!enabled || !ReferenceEquals(activeLease, lease) || activeMenuField == null) return false;
            try
            {
                return PlayerState.InMenu && ReferenceEquals(activeMenuField.GetValue(null), ownerWindow);
            }
            catch
            {
                return false;
            }
        }

        internal static void ReleaseLease(ModalMenuLease lease, GameObject hostObject, UITemplateWindow ownerWindow, bool previousBlockActivate)
        {
            try
            {
                if (activeMenuField != null && PlayerState.InMenu && ReferenceEquals(activeMenuField.GetValue(null), ownerWindow))
                {
                    PlayerState.SetInMenu(ownerWindow, false);
                    PlayerState.BlockActivate = previousBlockActivate;
                    PlayerActions.WasInWindows = true;
                }
            }
            catch (Exception exception)
            {
                report?.Invoke("ModalMenuService.ReleaseLease failed: " + exception.Message);
            }
            finally
            {
                if (ReferenceEquals(activeLease, lease)) activeLease = null;
                if (hostObject != null) UnityEngine.Object.Destroy(hostObject);
            }
        }

        internal static void Enable(Transform parent, Action<string> log)
        {
            activeMenuField = AccessTools.DeclaredField(typeof(PlayerState), "menuActive");
            hostParent = parent;
            report = log;
            enabled = activeMenuField != null && activeMenuField.IsStatic && activeMenuField.FieldType == typeof(UITemplateWindow);
        }

        internal static void Disable()
        {
            activeLease?.Release();
            activeLease = null;
            enabled = false;
            hostParent = null;
            report = null;
        }
    }
}
