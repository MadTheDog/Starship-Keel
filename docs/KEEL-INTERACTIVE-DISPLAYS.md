# Interactive Displays (Keel 0.2.7)

- Enables linked `CommandDisplay` blocks to act as touch-enabled 3D screens driven by `IInteractiveDisplayProvider` (`RenderDisplay`, `OnDisplayTouch`) via `InteractiveDisplayService`.
- Software-rasterized `InteractiveDisplayCanvas` (5x7 bitmap font, rects, outlines, progress bars, hit-testable buttons with hover highlight) uploads to a per-display `Texture2D` throttled at <= 6 Hz when dirty.
- Supports `CommandDisplay.CanBeLinkTargetFromCommand` for `IFunctionalCommand` links and `[F]` crosshair touch within `4.0 m` (swallowing stock display toggle only when aiming at a bound display).
- Quad discovery, wedge/stepped mesh resize math, and raycast touch concepts adapted from `JustNeutral0/StarshipEVO-EvoCore` (MIT License; see `THIRD-PARTY-NOTICES.md`).
