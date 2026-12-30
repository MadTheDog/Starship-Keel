using System;
using System.Collections.Generic;
using System.Reflection;
using Common.Settings;
using HarmonyLib;
using Manager;
using Sevo.Framework.Sdk;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>
    /// Reusable linked interactive 3D display service for native CommandDisplay blocks.
    /// Placed holo-quad geometry, wedge/stepped resize projection, and crosshair raycast touch
    /// concepts adapted from JustNeutral0/StarshipEVO-EvoCore (MIT License).
    /// Renders via a software-rasterized Texture2D uploaded at most ~6 Hz when dirty.
    /// </summary>
    public static class InteractiveDisplayService
    {
        public const float DefaultTouchReachMeters = 4.0f;
        private const float MinUploadIntervalSeconds = 1f / 6f;

        private sealed class DisplayBinding
        {
            internal readonly CommandDisplay Block;
            internal readonly IInteractiveDisplayProvider Provider;
            internal readonly string DisplayKey;
            internal readonly InteractiveDisplayCanvas Canvas;
            internal readonly bool AutoResolved;
            internal GameObject? QuadObject;
            internal Mesh? QuadMesh;
            internal Texture2D? Texture;
            internal Material? Material;
            internal Vector3 C00;
            internal Vector3 C10;
            internal Vector3 C01;
            internal Vector3 Normal;
            internal long ShapeKey;
            internal float LastUploadTime;
            internal bool Dirty = true;
            internal string? HoveredButton;

            internal DisplayBinding(CommandDisplay block, IInteractiveDisplayProvider provider, string displayKey, int width, int height, bool autoResolved = false)
            {
                Block = block;
                Provider = provider;
                DisplayKey = displayKey;
                Canvas = new InteractiveDisplayCanvas(width, height);
                AutoResolved = autoResolved;
            }

            internal void Dispose()
            {
                if (QuadObject != null) UnityEngine.Object.Destroy(QuadObject);
                if (QuadMesh != null) UnityEngine.Object.Destroy(QuadMesh);
                if (Texture != null) UnityEngine.Object.Destroy(Texture);
                if (Material != null) UnityEngine.Object.Destroy(Material);
                QuadObject = null;
                QuadMesh = null;
                Texture = null;
                Material = null;
            }
        }

        private sealed class DisposableLease : IDisposable
        {
            private readonly Action onDispose;
            private bool disposed;
            internal DisposableLease(Action onDispose) => this.onDispose = onDispose;
            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                onDispose();
            }
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<CommandDisplay, DisplayBinding> LiveDisplays = new Dictionary<CommandDisplay, DisplayBinding>();
        private static readonly List<Func<CommandDisplay, (IInteractiveDisplayProvider? Provider, string Key)>> LinkedResolvers =
            new List<Func<CommandDisplay, (IInteractiveDisplayProvider?, string)>>();
        private static readonly List<DisplayBinding> TickBuffer = new List<DisplayBinding>(16);

        private static bool enabled;
        private static Action<string>? warnLog;
        private static DisplayBinding? hoveredBinding;
        private static Vector2 hoveredCanvasPos;
        private static DisplayBinding? pressedBinding;
        private static Vector2 pressedCanvasPos;
        private static float nextLinkScanTime;

        public static bool IsAvailable => enabled;

        /// <summary>Registers a resolver invoked for CommandDisplay blocks linked to managed blocks.</summary>
        public static IDisposable RegisterLinkedDisplayResolver(
            Func<CommandDisplay, (IInteractiveDisplayProvider? Provider, string Key)> resolver)
        {
            if (resolver == null) throw new ArgumentNullException(nameof(resolver));
            lock (Gate) LinkedResolvers.Add(resolver);
            return new DisposableLease(() => { lock (Gate) LinkedResolvers.Remove(resolver); });
        }

        /// <summary>Explicitly binds a live CommandDisplay block to a rendering/touch provider.</summary>
        public static IDisposable BindDisplay(CommandDisplay display, IInteractiveDisplayProvider provider, string displayKey = "main", int width = 320, int height = 180)
        {
            if (display == null) throw new ArgumentNullException(nameof(display));
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            width = Mathf.Clamp(width, 96, 640);
            height = Mathf.Clamp(height, 64, 480);

            lock (Gate)
            {
                if (LiveDisplays.TryGetValue(display, out var old))
                    old.Dispose();
                var binding = new DisplayBinding(display, provider, displayKey, width, height);
                LiveDisplays[display] = binding;
                return new DisposableLease(() =>
                {
                    lock (Gate)
                    {
                        if (LiveDisplays.TryGetValue(display, out var cur) && ReferenceEquals(cur, binding))
                        {
                            LiveDisplays.Remove(display);
                            cur.Dispose();
                        }
                    }
                });
            }
        }

        public static void MarkDirty(CommandDisplay display)
        {
            if (display == null) return;
            lock (Gate)
            {
                if (LiveDisplays.TryGetValue(display, out var binding))
                    binding.Dirty = true;
            }
        }

        public static void MarkAllDirty()
        {
            lock (Gate)
            {
                foreach (var b in LiveDisplays.Values)
                    b.Dirty = true;
            }
        }

        internal static void Install(Harmony harmony, Action<string> warn)
        {
            warnLog = warn;
            var canBeTarget = typeof(CommandDisplay).GetMethod(
                "CanBeLinkTargetFromCommand",
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null,
                new[] { typeof(ICommand) },
                null) ?? throw new InvalidOperationException("Missing CommandDisplay.CanBeLinkTargetFromCommand.");
            harmony.Patch(canBeTarget, postfix: new HarmonyMethod(typeof(InteractiveDisplayService), nameof(AfterCanBeTarget)));

            var tryActivate = typeof(ActionActivate).GetMethod(
                "TryActivate",
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null,
                new[] { typeof(VoxelRaycastHit) },
                null) ?? throw new InvalidOperationException("Missing ActionActivate.TryActivate.");
            harmony.Patch(tryActivate, prefix: new HarmonyMethod(typeof(InteractiveDisplayService), nameof(BeforeTryActivate)));

            enabled = true;
        }

        internal static void Disable()
        {
            enabled = false;
            ResetSession();
            lock (Gate) LinkedResolvers.Clear();
        }

        internal static void ResetSession()
        {
            hoveredBinding = null;
            pressedBinding = null;
            lock (Gate)
            {
                foreach (var b in LiveDisplays.Values)
                    b.Dispose();
                LiveDisplays.Clear();
            }
        }

        private static void AfterCanBeTarget(CommandDisplay __instance, ICommand __0, ref bool __result)
        {
            if (!enabled || __result || __instance == null || __0 == null) return;
            if (__0 is IFunctionalCommand)
                __result = true;
        }

        private static bool BeforeTryActivate(ref bool __result)
        {
            if (!enabled || hoveredBinding == null) return true;
            if (!ControlKey.Activate.GetKeyDown || PlayerState.InMenu) return true;
            // Swallow stock display toggle while pressing a touch-enabled display button.
            __result = true;
            return false;
        }

        internal static void Tick()
        {
            if (!enabled || !FunctionalCommandState.IsSolo || PlayerState.InLoadingScreen)
                return;

            float now = UnityEngine.Time.unscaledTime;
            if (now >= nextLinkScanTime)
            {
                nextLinkScanTime = now + 1.0f;
                RefreshLinkedDisplays();
            }

            TickBuffer.Clear();
            lock (Gate)
            {
                if (LiveDisplays.Count == 0) return;
                foreach (var b in LiveDisplays.Values)
                    TickBuffer.Add(b);
            }

            // Prune removed displays and update quad geometry + textures
            for (int i = 0; i < TickBuffer.Count; i++)
            {
                var b = TickBuffer[i];
                if (b.Block == null || b.Block.IsRemoved || !b.Block.brickCoord.IsValid || b.Block.parentEntity == null)
                {
                    lock (Gate) LiveDisplays.Remove(b.Block!);
                    b.Dispose();
                    continue;
                }

                try
                {
                    EnsureGeometry(b);
                    if (b.Dirty && now - b.LastUploadTime >= MinUploadIntervalSeconds)
                    {
                        b.Dirty = false;
                        b.LastUploadTime = now;
                        b.Canvas.BeginFrame(b.HoveredButton);
                        b.Provider.RenderDisplay(b.Canvas, b.DisplayKey);
                        UploadTexture(b);
                    }
                }
                catch (Exception ex)
                {
                    warnLog?.Invoke($"InteractiveDisplayService render error: {ex.GetBaseException().Message}");
                }
            }

            ScanTouch();
        }

        private static void RefreshLinkedDisplays()
        {
            Func<CommandDisplay, (IInteractiveDisplayProvider?, string)>[] resolvers;
            lock (Gate)
            {
                if (LinkedResolvers.Count == 0) return;
                resolvers = LinkedResolvers.ToArray();
            }
            // Refresh geometry/bindings only for displays already registered or linked from live functional commands.
            try
            {
                var displays = CommandManager.commands.Datas;
                if (displays == null) return;
                for (int i = 0; i < displays.Count; i++)
                {
                    if (displays[i] is not CommandDisplay cd || cd.IsRemoved || !cd.brickCoord.IsValid) continue;
                    IInteractiveDisplayProvider? found = null;
                    string key = "main";
                    for (int r = 0; r < resolvers.Length; r++)
                    {
                        var (prov, k) = resolvers[r](cd);
                        if (prov != null) { found = prov; key = string.IsNullOrEmpty(k) ? "main" : k; break; }
                    }

                    lock (Gate)
                    {
                        if (found != null)
                        {
                            if (!LiveDisplays.TryGetValue(cd, out var existing) || !ReferenceEquals(existing.Provider, found))
                            {
                                existing?.Dispose();
                                int w = 320, h = 180;
                                try
                                {
                                    if (TryFindDisplayQuad(cd.brickCoord.brickData, out var c00, out var c10, out var c01, out _))
                                    {
                                        float quadW = (c10 - c00).magnitude;
                                        float quadH = (c01 - c00).magnitude;
                                        if (quadW > 1.2f || quadH > 1.0f) { w = 480; h = 270; }
                                    }
                                }
                                catch { }
                                LiveDisplays[cd] = new DisplayBinding(cd, found, key, w, h, autoResolved: true);
                            }
                        }
                        else if (LiveDisplays.TryGetValue(cd, out var existing) && existing.AutoResolved)
                        {
                            LiveDisplays.Remove(cd);
                            existing.Dispose();
                        }
                    }
                }
            }
            catch { }
        }

        private static void ScanTouch()
        {
            DisplayBinding? nowHover = null;
            Vector2 nowAt = default;
            var cam = Camera.main;
            if (cam != null && !PlayerState.InMenu)
            {
                var ray = new Ray(cam.transform.position, cam.transform.forward);
                var over = ActionActivate.CommandOver.Value as CommandDisplay;
                if (over != null)
                {
                    DisplayBinding? candidate;
                    lock (Gate) LiveDisplays.TryGetValue(over, out candidate);
                    if (candidate != null && TryHitDisplay(ray, candidate, DefaultTouchReachMeters, out nowAt))
                        nowHover = candidate;
                }
            }

            if (hoveredBinding != nowHover)
            {
                if (hoveredBinding != null) { hoveredBinding.HoveredButton = null; hoveredBinding.Dirty = true; }
                hoveredBinding = nowHover;
            }
            hoveredCanvasPos = nowAt;
            if (hoveredBinding != null)
            {
                string? btn = hoveredBinding.Canvas.FindButtonAt(nowAt.x, nowAt.y);
                if (!string.Equals(hoveredBinding.HoveredButton, btn, StringComparison.Ordinal))
                {
                    hoveredBinding.HoveredButton = btn;
                    hoveredBinding.Dirty = true;
                }
            }

            if (hoveredBinding != null && ControlKey.Activate.GetKeyDown && !PlayerState.InMenu)
            {
                pressedBinding = hoveredBinding;
                pressedCanvasPos = hoveredCanvasPos;
                DispatchTouch(hoveredBinding, hoveredCanvasPos, true);
            }
            else if (pressedBinding != null && !ControlKey.Activate.GetKey)
            {
                var b = pressedBinding;
                var pos = b == hoveredBinding ? hoveredCanvasPos : pressedCanvasPos;
                pressedBinding = null;
                DispatchTouch(b, pos, false);
            }
        }

        private static void DispatchTouch(DisplayBinding b, Vector2 pos, bool down)
        {
            try
            {
                string? btn = b.Canvas.FindButtonAt(pos.x, pos.y);
                b.Provider.OnDisplayTouch(b.DisplayKey, pos.x, pos.y, down, btn);
                b.Dirty = true;
            }
            catch (Exception ex)
            {
                warnLog?.Invoke($"InteractiveDisplayService touch error: {ex.GetBaseException().Message}");
            }
        }

        private static bool TryHitDisplay(Ray ray, DisplayBinding b, float maxDist, out Vector2 canvasPos)
        {
            canvasPos = default;
            var m = b.Block.brickCoord.TransformData.localToWorldMatrix;
            Vector3 p00 = m.MultiplyPoint3x4(b.C00);
            Vector3 vx = m.MultiplyVector(b.C10 - b.C00);
            Vector3 vy = m.MultiplyVector(b.C01 - b.C00);
            Vector3 n = m.MultiplyVector(b.Normal).normalized;
            float denom = Vector3.Dot(ray.direction, n);
            if (denom > -1e-4f) return false;
            float t = Vector3.Dot(p00 - ray.origin, n) / denom;
            if (t < 0f || t > maxDist) return false;
            Vector3 hit = ray.origin + ray.direction * t - p00;
            float wSq = vx.sqrMagnitude;
            float hSq = vy.sqrMagnitude;
            if (wSq < 1e-6f || hSq < 1e-6f) return false;
            float u = Vector3.Dot(hit, vx) / wSq;
            float v = Vector3.Dot(hit, vy) / hSq;
            if (u < 0f || u > 1f || v < 0f || v > 1f) return false;
            // Canvas Y increases downward while mesh V increases upward.
            canvasPos = new Vector2(u * b.Canvas.Width, (1f - v) * b.Canvas.Height);
            return true;
        }

        // Adapted from EvoCore Monitors.cs Placed() and quad discovery (MIT License).
        private static void EnsureGeometry(DisplayBinding b)
        {
            var data = b.Block.brickCoord.brickData;
            long shapeKey = ((long)data.brickId << 32) ^ ((long)data.scale << 16) ^ (long)data.rotation ^ ((long)data.gridLevel << 8);
            if (b.QuadObject != null && b.ShapeKey == shapeKey)
            {
                var mat = b.Block.brickCoord.TransformData.localToWorldMatrix;
                b.QuadObject.transform.position = mat.MultiplyPoint3x4(b.C00);
                // Local -Z faces outward along +worldNormal so viewer sees unmirrored front-face UI.
                b.QuadObject.transform.rotation = Quaternion.LookRotation(
                    -mat.MultiplyVector(b.Normal),
                    mat.MultiplyVector(b.C01 - b.C00));
                return;
            }

            if (!TryFindDisplayQuad(data, out b.C00, out b.C10, out b.C01, out b.Normal))
                return;
            b.ShapeKey = shapeKey;

            if (b.QuadObject == null)
            {
                b.QuadObject = new GameObject("Keel_InteractiveDisplay") { hideFlags = HideFlags.HideAndDontSave };
                var mf = b.QuadObject.AddComponent<MeshFilter>();
                var mr = b.QuadObject.AddComponent<MeshRenderer>();
                b.QuadMesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                mf.sharedMesh = b.QuadMesh;
                b.Texture = new Texture2D(b.Canvas.Width, b.Canvas.Height, TextureFormat.RGBA32, mipChain: false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                Shader? sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Texture") ?? Shader.Find("Standard");
                b.Material = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, mainTexture = b.Texture, color = Color.white };
                mr.sharedMaterial = b.Material;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }

            float w = (b.C10 - b.C00).magnitude;
            float h = (b.C01 - b.C00).magnitude;
            // Offset 8 mm outward along -Z_local (= +worldNormal) to eliminate Z-fighting with the stock holo face.
            Vector3 offset = Vector3.back * 0.008f;
            b.QuadMesh!.Clear();
            b.QuadMesh.vertices = new[]
            {
                offset,
                offset + new Vector3(w, 0f, 0f),
                offset + new Vector3(w, h, 0f),
                offset + new Vector3(0f, h, 0f)
            };
            b.QuadMesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f)
            };
            b.QuadMesh.triangles = BuildFrontFacingQuadTriangles();
            b.QuadMesh.RecalculateNormals();
            b.QuadMesh.RecalculateBounds();
            b.Dirty = true;

            var m = b.Block.brickCoord.TransformData.localToWorldMatrix;
            b.QuadObject.transform.position = m.MultiplyPoint3x4(b.C00);
            b.QuadObject.transform.rotation = Quaternion.LookRotation(
                -m.MultiplyVector(b.Normal),
                m.MultiplyVector(b.C01 - b.C00));
        }

        internal static int[] BuildFrontFacingQuadTriangles() => new[] { 0, 3, 2, 0, 2, 1 };

        private static void UploadTexture(DisplayBinding b)
        {
            if (b.Texture == null) return;
            b.Texture.SetPixels32(b.Canvas.Pixels);
            b.Texture.Apply(updateMipmaps: false, makeNoLongerReadable: false);
        }

        internal static bool TryFindDisplayQuad(BrickInstanceData b, out Vector3 c00, out Vector3 c10, out Vector3 c01, out Vector3 normal)
        {
            c00 = c10 = c01 = Vector3.zero;
            normal = Vector3.forward;
            var brick = b.Brick;
            var vm = brick?.VoxelMesh;
            if (vm == null || vm.meshBuffer == null || vm.meshBuffer.vertices.Count == 0 || vm.meshBuffer.triangles.Count < 3)
                return false;

            // Compute resized mesh bounds in brick-local space BEFORE applying b.Quaternion so we detect the thinnest axis accurately.
            Vector3 localMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 localMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            var verts = vm.meshBuffer.vertices;
            for (int i = 0; i < verts.Count; i++)
            {
                Vector3 lv = ResizedLocal(b, verts[i]);
                localMin = Vector3.Min(localMin, lv);
                localMax = Vector3.Max(localMax, lv);
            }
            Vector3 localCenter = (localMin + localMax) * 0.5f;
            Vector3 localSize = localMax - localMin;
            Vector3 localHalf = localSize * 0.5f;

            Vector3 localNormal;
            Vector3 localUp;
            if (localSize.y <= localSize.x && localSize.y <= localSize.z)
            {
                // Horizontal/rotated flat panel (e.g. SCREEN_FLAT).
                localNormal = Vector3.up;
                localUp = Vector3.forward;
            }
            else if (localSize.x <= localSize.y && localSize.x <= localSize.z)
            {
                localNormal = Vector3.right;
                localUp = Vector3.up;
            }
            else
            {
                // Upright wall monitor (e.g. SCREEN_LARGE / SCREEN_MEDIUM).
                localNormal = Vector3.forward;
                localUp = Vector3.up;
            }

            normal = (b.Quaternion * localNormal).normalized;
            Vector3 up = (b.Quaternion * localUp).normalized;
            Vector3 screenRight = Vector3.Cross(normal, up).normalized;
            Vector3 localScreenRight = Vector3.Cross(localNormal, localUp).normalized;

            float halfW = Mathf.Abs(Vector3.Dot(localScreenRight, localHalf));
            float halfH = Mathf.Abs(Vector3.Dot(localUp, localHalf));
            Vector3 faceCenter = b.Position + b.Quaternion * (localCenter + Vector3.Scale(localNormal, localHalf));

            // c00 = viewer bottom-left, c10 = viewer bottom-right, c01 = viewer top-left.
            c00 = faceCenter - screenRight * (halfW * 0.94f) - up * (halfH * 0.94f);
            c10 = faceCenter + screenRight * (halfW * 0.94f) - up * (halfH * 0.94f);
            c01 = faceCenter - screenRight * (halfW * 0.94f) + up * (halfH * 0.94f);
            return true;
        }

        // Adapted from EvoCore Monitors.cs Placed() (MIT License).
        private static Vector3 ResizedLocal(BrickInstanceData b, Vector3 v)
        {
            var mesh = b.Brick.VoxelMesh;
            var mode = mesh.ResizeMode.linkMode;
            if (mode == ResizeMode.LinkMode.wedgeHeight || mode == ResizeMode.LinkMode.wedgeDiagonal)
            {
                var from = mesh.GetBounds(Vector3i.zero);
                var to = mesh.GetBounds(b.Scale);
                var e = from.extents;
                var t = to.extents;
                var p = v - from.center;
                v = to.center + new Vector3(
                    e.x > 1e-5f ? p.x * t.x / e.x : p.x,
                    e.y > 1e-5f ? p.y * t.y / e.y : p.y,
                    e.z > 1e-5f ? p.z * t.z / e.z : p.z);
            }
            else
            {
                v = mesh.ResizePoint(b.Scale, v);
            }
            return b.GridSize * v;
        }
    }

    /// <summary>
    /// Zero-dependency, Unity-free software-rasterized 2D canvas with a crisp 5x7 bitmap font
    /// and button hit-testing. Testable in headless .NET unit tests.
    /// </summary>
    public sealed class InteractiveDisplayCanvas : IInteractiveDisplayCanvas
    {
        private readonly List<DisplayButtonRect> buttons = new List<DisplayButtonRect>(16);
        public int Width { get; }
        public int Height { get; }
        public Color32[] Pixels { get; }
        public string? HoveredButton { get; private set; }
        public IReadOnlyList<DisplayButtonRect> Buttons => buttons;

        public InteractiveDisplayCanvas(int width, int height)
        {
            Width = Math.Max(16, width);
            Height = Math.Max(16, height);
            Pixels = new Color32[Width * Height];
        }

        public void BeginFrame(string? hoveredButton)
        {
            buttons.Clear();
            HoveredButton = hoveredButton;
        }

        public string? FindButtonAt(float x, float y)
        {
            for (int i = buttons.Count - 1; i >= 0; i--)
                if (buttons[i].Contains(x, y))
                    return buttons[i].Name;
            return null;
        }

        public void Clear(DisplayColor32 color)
        {
            var c = new Color32(color.R, color.G, color.B, color.A);
            for (int i = 0; i < Pixels.Length; i++) Pixels[i] = c;
        }

        public void FillRect(float x, float y, float width, float height, DisplayColor32 color)
        {
            int x0 = Math.Max(0, (int)Math.Floor(x));
            int y0 = Math.Max(0, (int)Math.Floor(y));
            int x1 = Math.Min(Width, (int)Math.Ceiling(x + width));
            int y1 = Math.Min(Height, (int)Math.Ceiling(y + height));
            var c = new Color32(color.R, color.G, color.B, color.A);
            for (int py = y0; py < y1; py++)
            {
                // Flip Y so canvas Y=0 is top row in Texture2D (v=1).
                int rowOffset = (Height - 1 - py) * Width;
                for (int px = x0; px < x1; px++)
                    Pixels[rowOffset + px] = c;
            }
        }

        public void DrawRectOutline(float x, float y, float width, float height, float thickness, DisplayColor32 color)
        {
            float t = Math.Max(1f, thickness);
            FillRect(x, y, width, t, color);
            FillRect(x, y + height - t, width, t, color);
            FillRect(x, y, t, height, color);
            FillRect(x + width - t, y, t, height, color);
        }

        public void DrawBar(float x, float y, float width, float height, float fraction, DisplayColor32 bg, DisplayColor32 fill)
        {
            FillRect(x, y, width, height, bg);
            float f = fraction < 0f ? 0f : (fraction > 1f ? 1f : fraction);
            if (f > 0f)
                FillRect(x + 1f, y + 1f, (width - 2f) * f, Math.Max(1f, height - 2f), fill);
        }

        public void AddButton(string name, float x, float y, float width, float height, string label,
            DisplayColor32 fill, DisplayColor32 border, DisplayColor32 textColor, int textScale = 2)
        {
            bool hov = !string.IsNullOrEmpty(name) && string.Equals(HoveredButton, name, StringComparison.Ordinal);
            var bg = hov
                ? new DisplayColor32((byte)Math.Min(255, fill.R + 36), (byte)Math.Min(255, fill.G + 36), (byte)Math.Min(255, fill.B + 36), fill.A)
                : fill;
            FillRect(x, y, width, height, bg);
            DrawRectOutline(x, y, width, height, hov ? 2f : 1f, border);
            int s = Math.Max(1, textScale);
            float textY = y + (height - 7f * s) * 0.5f;
            DrawText(x + width * 0.5f, textY, label ?? "", s, textColor, align: 0);
            buttons.Add(new DisplayButtonRect(name, x, y, width, height));
        }

        public void DrawText(float x, float y, string text, int scale, DisplayColor32 color, int align = -1)
        {
            if (string.IsNullOrEmpty(text)) return;
            int s = Math.Max(1, scale);
            int advance = 6 * s;
            float totalW = text.Length * advance - s;
            float startX = align == 0 ? x - totalW * 0.5f : (align > 0 ? x - totalW : x);
            for (int i = 0; i < text.Length; i++)
            {
                DrawGlyph(startX + i * advance, y, char.ToUpperInvariant(text[i]), s, color);
            }
        }

        private void DrawGlyph(float ox, float oy, char ch, int s, DisplayColor32 color)
        {
            if (!BitmapFont.TryGetValue(ch, out var rows))
                return;
            for (int r = 0; r < 7; r++)
            {
                byte bits = rows[r];
                for (int c = 0; c < 5; c++)
                {
                    if ((bits & (1 << (4 - c))) != 0)
                        FillRect(ox + c * s, oy + r * s, s, s, color);
                }
            }
        }

        private static readonly Dictionary<char, byte[]> BitmapFont = new Dictionary<char, byte[]>
        {
            [' '] = new byte[] { 0, 0, 0, 0, 0, 0, 0 },
            ['0'] = new byte[] { 14, 17, 19, 21, 25, 17, 14 },
            ['1'] = new byte[] { 4, 12, 4, 4, 4, 4, 14 },
            ['2'] = new byte[] { 14, 17, 1, 6, 8, 16, 31 },
            ['3'] = new byte[] { 31, 2, 4, 2, 1, 17, 14 },
            ['4'] = new byte[] { 2, 6, 10, 18, 31, 2, 2 },
            ['5'] = new byte[] { 31, 16, 30, 1, 1, 17, 14 },
            ['6'] = new byte[] { 6, 8, 16, 30, 17, 17, 14 },
            ['7'] = new byte[] { 31, 1, 2, 4, 8, 8, 8 },
            ['8'] = new byte[] { 14, 17, 17, 14, 17, 17, 14 },
            ['9'] = new byte[] { 14, 17, 17, 15, 1, 2, 12 },
            ['A'] = new byte[] { 14, 17, 17, 31, 17, 17, 17 },
            ['B'] = new byte[] { 30, 17, 17, 30, 17, 17, 30 },
            ['C'] = new byte[] { 14, 17, 16, 16, 16, 17, 14 },
            ['D'] = new byte[] { 28, 18, 17, 17, 17, 18, 28 },
            ['E'] = new byte[] { 31, 16, 16, 30, 16, 16, 31 },
            ['F'] = new byte[] { 31, 16, 16, 30, 16, 16, 16 },
            ['G'] = new byte[] { 14, 17, 16, 23, 17, 17, 15 },
            ['H'] = new byte[] { 17, 17, 17, 31, 17, 17, 17 },
            ['I'] = new byte[] { 14, 4, 4, 4, 4, 4, 14 },
            ['J'] = new byte[] { 7, 2, 2, 2, 2, 18, 12 },
            ['K'] = new byte[] { 17, 18, 20, 24, 20, 18, 17 },
            ['L'] = new byte[] { 16, 16, 16, 16, 16, 16, 31 },
            ['M'] = new byte[] { 17, 27, 21, 21, 17, 17, 17 },
            ['N'] = new byte[] { 17, 17, 25, 21, 19, 17, 17 },
            ['O'] = new byte[] { 14, 17, 17, 17, 17, 17, 14 },
            ['P'] = new byte[] { 30, 17, 17, 30, 16, 16, 16 },
            ['Q'] = new byte[] { 14, 17, 17, 17, 21, 18, 13 },
            ['R'] = new byte[] { 30, 17, 17, 30, 20, 18, 17 },
            ['S'] = new byte[] { 15, 16, 16, 14, 1, 1, 30 },
            ['T'] = new byte[] { 31, 4, 4, 4, 4, 4, 4 },
            ['U'] = new byte[] { 17, 17, 17, 17, 17, 17, 14 },
            ['V'] = new byte[] { 17, 17, 17, 17, 17, 10, 4 },
            ['W'] = new byte[] { 17, 17, 17, 21, 21, 27, 17 },
            ['X'] = new byte[] { 17, 17, 10, 4, 10, 17, 17 },
            ['Y'] = new byte[] { 17, 17, 10, 4, 4, 4, 4 },
            ['Z'] = new byte[] { 31, 1, 2, 4, 8, 16, 31 },
            [':'] = new byte[] { 0, 4, 4, 0, 4, 4, 0 },
            ['.'] = new byte[] { 0, 0, 0, 0, 0, 12, 12 },
            [','] = new byte[] { 0, 0, 0, 0, 4, 4, 8 },
            ['-'] = new byte[] { 0, 0, 0, 31, 0, 0, 0 },
            ['+'] = new byte[] { 0, 4, 4, 31, 4, 4, 0 },
            ['/'] = new byte[] { 1, 1, 2, 4, 8, 16, 16 },
            ['%'] = new byte[] { 25, 25, 2, 4, 8, 19, 19 },
            ['('] = new byte[] { 2, 4, 8, 8, 8, 4, 2 },
            [')'] = new byte[] { 8, 4, 2, 2, 2, 4, 8 },
            ['['] = new byte[] { 14, 8, 8, 8, 8, 8, 14 },
            [']'] = new byte[] { 14, 2, 2, 2, 2, 2, 14 },
            ['!'] = new byte[] { 4, 4, 4, 4, 4, 0, 4 },
            ['?'] = new byte[] { 14, 17, 1, 6, 4, 0, 4 },
            ['>'] = new byte[] { 16, 8, 4, 2, 4, 8, 16 },
            ['<'] = new byte[] { 2, 4, 8, 16, 8, 4, 2 },
            ['='] = new byte[] { 0, 0, 31, 0, 31, 0, 0 },
            ['_'] = new byte[] { 0, 0, 0, 0, 0, 0, 31 },
            ['*'] = new byte[] { 0, 21, 14, 31, 14, 21, 0 },
            ['#'] = new byte[] { 10, 10, 31, 10, 31, 10, 10 },
            ['|'] = new byte[] { 4, 4, 4, 4, 4, 4, 4 },
            [';'] = new byte[] { 0, 4, 4, 0, 4, 4, 8 },
            ['\''] = new byte[] { 4, 4, 8, 0, 0, 0, 0 },
            ['~'] = new byte[] { 0, 0, 8, 21, 2, 0, 0 },
        };
    }
}
