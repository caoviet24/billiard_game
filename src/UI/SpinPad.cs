using System;
using Godot;
using Billiards.Game;
using Billiards.Physics;

namespace Billiards.UI
{
    /// <summary>
    /// Interactive cue-ball tip contact offset pad (SpinPad) for English, Follow, Draw, and Masse.
    /// Coordinate convention matching <see cref="CueController"/> and <see cref="PhysicsSolver"/>:
    /// - X &gt; 0: Right English
    /// - Y &gt; 0: Follow / Topspin (upward on screen)
    /// - Y &lt; 0: Draw / Backspin (downward on screen)
    /// </summary>
    public partial class SpinPad : Control
    {
        private const float DefaultTipOffsetFraction = 0.85f;
        private const float MinValidRadius = 0.001f;

        [Export]
        public CueController? CueController { get; set; }

        [Export]
        public float MaxNormalizedRadius { get; set; } = 1.0f;

        [Export]
        public float DoubleTapResetWindow { get; set; } = 0.3f;

        [Export]
        public float Padding { get; set; } = 8.0f;

        [Export]
        public Color BallColor { get; set; } = new Color(0.95f, 0.94f, 0.90f, 1.0f);

        [Export]
        public Color OutlineColor { get; set; } = new Color(0.20f, 0.22f, 0.25f, 1.0f);

        [Export]
        public Color CrosshairColor { get; set; } = new Color(0.45f, 0.47f, 0.52f, 0.45f);

        [Export]
        public Color SafeZoneColor { get; set; } = new Color(0.25f, 0.62f, 0.88f, 0.60f);

        [Export]
        public Color TipIndicatorColor { get; set; } = new Color(0.90f, 0.18f, 0.18f, 1.0f);

        [Export]
        public float TipIndicatorRadius { get; set; } = 7.0f;

        /// <summary>
        /// Normalized tip offset in the cue-ball disk (Length &lt;= MaxNormalizedRadius).
        /// X: +right English, Y: +Follow/topspin.
        /// </summary>
        public Vector2 NormalizedOffset { get; private set; }

        /// <summary>
        /// Equivalent physical tip offset in meters based on CueController.MaxTipOffsetFraction (or default 0.85).
        /// </summary>
        public Vector2 TipOffsetMeters => NormalizedOffset * (GetSafeZoneFraction() * TableSpec.BallRadius);

        [Signal]
        public delegate void SpinChangedEventHandler(Vector2 normalizedOffset);

        private bool _isMouseDragging;
        private int _activeTouchIndex = -1;
        private ulong _lastTapTimeMs;

        public override void _Ready()
        {
            MouseFilter = MouseFilterEnum.Stop;
            SyncToCueController();
            QueueRedraw();
        }

        public void SetSpinNormalized(Vector2 offset)
        {
            if (float.IsNaN(offset.X) || float.IsInfinity(offset.X) ||
                float.IsNaN(offset.Y) || float.IsInfinity(offset.Y))
            {
                return;
            }

            float maxRadius = GetClampedMaxNormalizedRadius();
            float lengthSq = offset.LengthSquared();
            Vector2 clamped = lengthSq > maxRadius * maxRadius
                ? offset * (maxRadius / MathF.Sqrt(lengthSq))
                : offset;

            if (NormalizedOffset.IsEqualApprox(clamped))
            {
                return;
            }

            NormalizedOffset = clamped;
            SyncToCueController();
            EmitSignal(SignalName.SpinChanged, NormalizedOffset);
            QueueRedraw();
        }

        public void ResetSpin()
        {
            SetSpinNormalized(Vector2.Zero);
        }

        public override void _GuiInput(InputEvent @event)
        {
            switch (@event)
            {
                case InputEventScreenTouch screenTouch:
                    HandleScreenTouch(screenTouch);
                    break;

                case InputEventScreenDrag screenDrag:
                    HandleScreenDrag(screenDrag);
                    break;

                case InputEventMouseButton mouseButton:
                    HandleMouseButton(mouseButton);
                    break;

                case InputEventMouseMotion mouseMotion:
                    HandleMouseMotion(mouseMotion);
                    break;
            }
        }

        public override void _Draw()
        {
            if (!TryGetGeometry(out Vector2 center, out float ballRadius, out float safeRadius))
            {
                return;
            }

            // Cue ball body
            DrawCircle(center, ballRadius, BallColor);

            // Crosshair axes (horizontal & vertical)
            DrawLine(
                new Vector2(center.X - ballRadius, center.Y),
                new Vector2(center.X + ballRadius, center.Y),
                CrosshairColor,
                1.0f,
                true);
            DrawLine(
                new Vector2(center.X, center.Y - ballRadius),
                new Vector2(center.X, center.Y + ballRadius),
                CrosshairColor,
                1.0f,
                true);

            // Inner safe-zone circle (miscue boundary)
            float effectiveSafeRadius = safeRadius * GetClampedMaxNormalizedRadius();
            DrawArc(center, effectiveSafeRadius, 0f, Mathf.Tau, 48, SafeZoneColor, 1.5f, true);

            // Outer ball rim
            DrawArc(center, ballRadius, 0f, Mathf.Tau, 64, OutlineColor, 2.0f, true);

            // Tip contact indicator (invert Y back to screen space where +Y is down)
            Vector2 tipPos = center + new Vector2(NormalizedOffset.X * safeRadius, -NormalizedOffset.Y * safeRadius);
            float indicatorRadius = MathF.Max(2.0f, TipIndicatorRadius);
            DrawCircle(tipPos, indicatorRadius, TipIndicatorColor);
            DrawArc(tipPos, indicatorRadius, 0f, Mathf.Tau, 24, OutlineColor, 1.25f, true);
        }

        private void HandleScreenTouch(InputEventScreenTouch screenTouch)
        {
            if (screenTouch.Pressed)
            {
                if (_activeTouchIndex != -1 && _activeTouchIndex != screenTouch.Index)
                {
                    return;
                }

                _activeTouchIndex = screenTouch.Index;
                AcceptEvent();

                if (CheckAndUpdateDoubleTap())
                {
                    ResetSpin();
                    return;
                }

                UpdateSpinFromLocalPosition(screenTouch.Position);
            }
            else if (screenTouch.Index == _activeTouchIndex)
            {
                _activeTouchIndex = -1;
                AcceptEvent();
            }
        }

        private void HandleScreenDrag(InputEventScreenDrag screenDrag)
        {
            if (screenDrag.Index != _activeTouchIndex)
            {
                return;
            }

            AcceptEvent();
            UpdateSpinFromLocalPosition(screenDrag.Position);
        }

        private void HandleMouseButton(InputEventMouseButton mouseButton)
        {
            if (mouseButton.ButtonIndex != MouseButton.Left)
            {
                return;
            }

            if (mouseButton.Pressed)
            {
                _isMouseDragging = true;
                AcceptEvent();

                if (mouseButton.DoubleClick || CheckAndUpdateDoubleTap())
                {
                    _lastTapTimeMs = 0;
                    ResetSpin();
                    return;
                }

                UpdateSpinFromLocalPosition(mouseButton.Position);
            }
            else if (_isMouseDragging)
            {
                _isMouseDragging = false;
                AcceptEvent();
            }
        }

        private void HandleMouseMotion(InputEventMouseMotion mouseMotion)
        {
            if (!_isMouseDragging)
            {
                return;
            }

            AcceptEvent();
            UpdateSpinFromLocalPosition(mouseMotion.Position);
        }

        private void UpdateSpinFromLocalPosition(Vector2 localPosition)
        {
            if (!TryGetGeometry(out Vector2 center, out _, out float safeRadius))
            {
                return;
            }

            Vector2 delta = localPosition - center;
            // Invert screen Y: dragging UP (delta.Y < 0) produces +Y (Follow/topspin).
            Vector2 normalized = new Vector2(delta.X / safeRadius, -delta.Y / safeRadius);
            SetSpinNormalized(normalized);
        }

        private bool CheckAndUpdateDoubleTap()
        {
            ulong nowMs = Time.GetTicksMsec();
            double windowMs = Math.Max(0.0, DoubleTapResetWindow) * 1000.0;

            if (_lastTapTimeMs > 0 && windowMs > 0.0 && (nowMs - _lastTapTimeMs) <= windowMs)
            {
                _lastTapTimeMs = 0;
                return true;
            }

            _lastTapTimeMs = nowMs;
            return false;
        }

        private bool TryGetGeometry(out Vector2 center, out float ballRadius, out float safeRadius)
        {
            center = Size * 0.5f;
            float pad = MathF.Max(0f, Padding);
            ballRadius = (MathF.Min(Size.X, Size.Y) * 0.5f) - pad;
            if (ballRadius <= MinValidRadius)
            {
                safeRadius = 0f;
                return false;
            }

            safeRadius = ballRadius * GetSafeZoneFraction();
            return safeRadius > MinValidRadius;
        }

        private float GetClampedMaxNormalizedRadius()
        {
            if (float.IsNaN(MaxNormalizedRadius) || float.IsInfinity(MaxNormalizedRadius))
            {
                return 1.0f;
            }

            return Math.Clamp(MaxNormalizedRadius, MinValidRadius, 1.0f);
        }

        private float GetSafeZoneFraction()
        {
            float fraction = CueController != null
                ? CueController.MaxTipOffsetFraction
                : DefaultTipOffsetFraction;

            if (float.IsNaN(fraction) || float.IsInfinity(fraction))
            {
                return DefaultTipOffsetFraction;
            }

            return Math.Clamp(fraction, MinValidRadius, 1.0f);
        }

        private void SyncToCueController()
        {
            CueController?.SetTipOffsetNormalized(NormalizedOffset);
        }
    }
}
