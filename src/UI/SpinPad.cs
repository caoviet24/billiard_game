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
        private const float DefaultTipOffsetFraction = 0.55f;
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

        [Export]
        public float HeaderHeight { get; set; } = 24.0f;

        [Export]
        public int CardCornerRadius { get; set; } = 12;

        [Export]
        public Color CardColor { get; set; } = new Color(0.08f, 0.10f, 0.14f, 0.82f);

        [Export]
        public Color TextColor { get; set; } = new Color(0.95f, 0.96f, 0.98f, 1.0f);

        /// <summary>
        /// Normalized tip offset in the cue-ball disk (Length &lt;= MaxNormalizedRadius).
        /// X: +right English, Y: +Follow/topspin.
        /// </summary>
        public Vector2 NormalizedOffset { get; private set; }

        /// <summary>
        /// Equivalent physical tip offset in meters based on CueController.MaxTipOffsetFraction (default 0.55 miscue limit).
        /// </summary>
        public Vector2 TipOffsetMeters => NormalizedOffset * (GetSafeZoneFraction() * TableSpec.BallRadius);

        [Signal]
        public delegate void SpinChangedEventHandler(Vector2 normalizedOffset);

        private readonly StyleBoxFlat _cardStyle = new StyleBoxFlat();
        private bool _isMouseDragging;
        private int _activeTouchIndex = -1;
        private ulong _lastTapTimeMs;

        public override void _Ready()
        {
            MouseFilter = MouseFilterEnum.Stop;
            _cardStyle.AntiAliasing = true;
            if (CueController != null)
            {
                CueController.CueSpecChanged += OnCueSpecChanged;
            }

            SyncToCueController();
            QueueRedraw();
        }

        public override void _ExitTree()
        {
            if (CueController != null)
            {
                CueController.CueSpecChanged -= OnCueSpecChanged;
            }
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
            Vector2 size = Size;
            if (size.X <= 1f || size.Y <= 1f)
            {
                return;
            }

            // 1. Dark semi-transparent rounded card backdrop
            int cardRadius = Mathf.Max(4, CardCornerRadius);
            _cardStyle.BgColor = CardColor;
            _cardStyle.BorderColor = new Color(0.82f, 0.86f, 0.92f, 0.28f);
            _cardStyle.SetCornerRadiusAll(cardRadius);
            _cardStyle.SetBorderWidthAll(1);
            DrawStyleBox(_cardStyle, new Rect2(Vector2.Zero, size));

            // 2. Header label ("XOÁY BI")
            Font? font = ThemeDB.FallbackFont;
            if (font != null)
            {
                const int headerFontSize = 11;
                float headerBaselineY = Mathf.Max(headerFontSize + 3f, HeaderHeight - 5f);
                DrawString(
                    font,
                    new Vector2(0f, headerBaselineY),
                    "XOÁY BI",
                    HorizontalAlignment.Center,
                    size.X,
                    headerFontSize,
                    TextColor);
            }

            if (!TryGetGeometry(out Vector2 center, out float ballRadius, out float safeRadius))
            {
                return;
            }

            // 3. Soft drop shadow beneath cue ball
            DrawCircle(center + new Vector2(0f, 3f), ballRadius, new Color(0f, 0f, 0f, 0.35f));

            // 4. Glossy ivory cue ball body
            DrawCircle(center, ballRadius, BallColor);

            // Subtle lower-right shading crescent for 3D spherical feel
            DrawArc(
                center,
                ballRadius - 2.5f,
                Mathf.DegToRad(15f),
                Mathf.DegToRad(125f),
                32,
                new Color(0.70f, 0.68f, 0.62f, 0.35f),
                4.0f,
                true);

            // Subtle specular highlight crescent at upper-left
            Vector2 highlightCenter = center + new Vector2(-ballRadius * 0.30f, -ballRadius * 0.32f);
            DrawCircle(highlightCenter, ballRadius * 0.26f, new Color(1f, 1f, 1f, 0.38f));
            DrawCircle(
                center + new Vector2(-ballRadius * 0.36f, -ballRadius * 0.38f),
                ballRadius * 0.11f,
                new Color(1f, 1f, 1f, 0.65f));

            // 5. Crisp crosshair axes (horizontal & vertical)
            DrawLine(
                new Vector2(center.X - ballRadius + 4f, center.Y),
                new Vector2(center.X + ballRadius - 4f, center.Y),
                CrosshairColor,
                1.1f,
                true);
            DrawLine(
                new Vector2(center.X, center.Y - ballRadius + 4f),
                new Vector2(center.X, center.Y + ballRadius - 4f),
                CrosshairColor,
                1.1f,
                true);

            // 6. Inner safe-zone circle (0.55R * k_s miscue boundary)
            float effectiveSafeRadius = safeRadius * GetClampedMaxNormalizedRadius();
            DrawCircle(center, effectiveSafeRadius, new Color(SafeZoneColor.R, SafeZoneColor.G, SafeZoneColor.B, 0.10f));
            DrawArc(center, effectiveSafeRadius, 0f, Mathf.Tau, 48, SafeZoneColor, 2.0f, true);

            // 7. Subtle directional markers (+, -, L, R) inside the ball rim
            if (font != null && ballRadius >= 36f)
            {
                const int markerSize = 9;
                Color markerColor = new Color(0.28f, 0.32f, 0.38f, 0.72f);
                float labelOffset = ballRadius * 0.78f;

                DrawString(font, new Vector2(center.X - 6f, center.Y - labelOffset + 4f), "+", HorizontalAlignment.Center, 12f, markerSize, markerColor);
                DrawString(font, new Vector2(center.X - 6f, center.Y + labelOffset + 3f), "-", HorizontalAlignment.Center, 12f, markerSize, markerColor);
                DrawString(font, new Vector2(center.X - labelOffset - 5f, center.Y + 3f), "L", HorizontalAlignment.Center, 12f, markerSize, markerColor);
                DrawString(font, new Vector2(center.X + labelOffset - 7f, center.Y + 3f), "R", HorizontalAlignment.Center, 12f, markerSize, markerColor);
            }

            // 8. Outer ball rim
            DrawArc(center, ballRadius, 0f, Mathf.Tau, 64, OutlineColor, 2.0f, true);

            // 9. Bright red tip contact indicator with crisp white outline ring
            Vector2 tipPos = center + new Vector2(NormalizedOffset.X * safeRadius, -NormalizedOffset.Y * safeRadius);
            float indicatorRadius = MathF.Max(2.5f, TipIndicatorRadius);
            DrawCircle(tipPos, indicatorRadius, TipIndicatorColor);
            DrawArc(tipPos, indicatorRadius, 0f, Mathf.Tau, 24, Colors.White, 2.0f, true);
            DrawArc(tipPos, indicatorRadius + 1.2f, 0f, Mathf.Tau, 24, new Color(0.08f, 0.10f, 0.14f, 0.75f), 1.0f, true);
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
            float pad = MathF.Max(0f, Padding);
            float topOffset = MathF.Max(pad, HeaderHeight);
            float availWidth = Size.X - (pad * 2f);
            float availHeight = Size.Y - topOffset - pad;

            ballRadius = MathF.Min(availWidth, availHeight) * 0.5f;
            if (ballRadius <= MinValidRadius)
            {
                center = Size * 0.5f;
                safeRadius = 0f;
                return false;
            }

            center = new Vector2(Size.X * 0.5f, topOffset + (availHeight * 0.5f));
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

        private void OnCueSpecChanged(int _)
        {
            QueueRedraw();
        }
    }
}
