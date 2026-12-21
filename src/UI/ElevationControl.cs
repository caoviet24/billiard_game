using System;
using Godot;
using Billiards.Game;

namespace Billiards.UI
{
    /// <summary>
    /// Mobile-friendly vertical slider Control for adjusting cue elevation angle (0°–80°)
    /// for Jump Shots (25°–65°, peak at 45°) and Massé shots (45°–80°). Supports touch and mouse input
    /// with two-way sync to <see cref="CueController"/> without leaking gestures to <see cref="CueController._UnhandledInput"/>.
    /// </summary>
    public partial class ElevationControl : Control
    {
        private const float HardMaxElevationDegrees = 80f;
        private static readonly float[] ReferenceTicks = { 0f, 25f, 45f, 65f, 80f };

        [Export]
        public CueController? CueController { get; set; }

        [Export]
        public float MinDegrees { get; set; } = 0f;

        [Export]
        public float MaxDegrees { get; set; } = 80f;

        [Export]
        public float DoubleTapResetWindow { get; set; } = 0.3f;

        [Export]
        public Color TrackColor { get; set; } = new Color(0.12f, 0.14f, 0.17f, 0.88f);

        [Export]
        public Color FillColor { get; set; } = new Color(0.24f, 0.68f, 0.94f, 1.0f);

        [Export]
        public Color HandleColor { get; set; } = new Color(0.96f, 0.96f, 0.98f, 1.0f);

        [Export]
        public Color TickColor { get; set; } = new Color(0.76f, 0.80f, 0.85f, 0.55f);

        [Export]
        public Color TextColor { get; set; } = new Color(0.95f, 0.96f, 0.98f, 1.0f);

        [Export]
        public Color BorderColor { get; set; } = new Color(0.76f, 0.80f, 0.85f, 0.85f);

        [Export]
        public float TrackPadding { get; set; } = 6f;

        [Export]
        public int CornerRadius { get; set; } = 8;

        [Export]
        public float HandleHeight { get; set; } = 12f;

        [Export]
        public float HeaderHeight { get; set; } = 24f;

        [Export]
        public float FooterHeight { get; set; } = 26f;

        [Export]
        public string LabelText { get; set; } = "GÓC CƠ";

        [Export]
        public Color CardColor { get; set; } = new Color(0.08f, 0.10f, 0.14f, 0.82f);

        [Export]
        public Color NormalZoneColor { get; set; } = new Color(0.16f, 0.78f, 0.84f, 1.0f);

        [Export]
        public Color JumpZoneColor { get; set; } = new Color(0.96f, 0.68f, 0.16f, 1.0f);

        [Export]
        public Color MasseZoneColor { get; set; } = new Color(0.94f, 0.24f, 0.48f, 1.0f);

        /// <summary>
        /// Current cue elevation angle in degrees, clamped to [MinDegrees, MaxDegrees].
        /// </summary>
        public float ElevationDegrees { get; private set; }

        [Signal]
        public delegate void ElevationChangedEventHandler(float degrees);

        private readonly StyleBoxFlat _cardStyle = new StyleBoxFlat();
        private readonly StyleBoxFlat _trackStyle = new StyleBoxFlat();
        private readonly StyleBoxFlat _fillStyle = new StyleBoxFlat();
        private readonly StyleBoxFlat _handleStyle = new StyleBoxFlat();

        private bool _isMouseDragging;
        private int _activeTouchIndex = -1;
        private ulong _lastTapTimeMs;
        private bool _isSyncingToCue;

        public override void _Ready()
        {
            MouseFilter = MouseFilterEnum.Stop;
            ConfigureStyles();

            if (CueController != null)
            {
                CueController.AimChanged += OnCueAimChanged;
                ElevationDegrees = ClampDegrees(Mathf.RadToDeg(CueController.Elevation));
            }
            else
            {
                ElevationDegrees = ClampDegrees(ElevationDegrees);
            }

            QueueRedraw();
        }

        public override void _ExitTree()
        {
            if (CueController != null)
            {
                CueController.AimChanged -= OnCueAimChanged;
            }
        }

        public void SetElevationDegrees(float degrees)
        {
            if (float.IsNaN(degrees) || float.IsInfinity(degrees))
            {
                return;
            }

            float clamped = ClampDegrees(degrees);
            if (Mathf.IsEqualApprox(ElevationDegrees, clamped))
            {
                return;
            }

            ElevationDegrees = clamped;
            SyncToCueController();
            EmitSignal(SignalName.ElevationChanged, ElevationDegrees);
            QueueRedraw();
        }

        public void ResetElevation()
        {
            GetBounds(out float minDeg, out _);
            SetElevationDegrees(minDeg);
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

            int cardRadius = Mathf.Max(4, CornerRadius + 4);

            // 1. Dark semi-transparent rounded card backdrop
            _cardStyle.BgColor = CardColor;
            _cardStyle.BorderColor = new Color(0.82f, 0.86f, 0.92f, 0.28f);
            _cardStyle.SetCornerRadiusAll(cardRadius);
            _cardStyle.SetBorderWidthAll(1);
            DrawStyleBox(_cardStyle, new Rect2(Vector2.Zero, size));

            if (!TryGetTrackRect(out Rect2 trackRect))
            {
                return;
            }

            GetBounds(out float minDeg, out float maxDeg);
            float range = Mathf.Max(0.0001f, maxDeg - minDeg);
            float normalized = Mathf.Clamp((ElevationDegrees - minDeg) / range, 0f, 1f);
            Color zoneColor = EvaluateElevationColor(ElevationDegrees);

            // 2. Inner recessed rounded track
            int trackRadius = Mathf.Max(2, CornerRadius);
            _trackStyle.BgColor = TrackColor;
            _trackStyle.BorderColor = new Color(BorderColor.R, BorderColor.G, BorderColor.B, 0.45f);
            _trackStyle.SetCornerRadiusAll(trackRadius);
            _trackStyle.SetBorderWidthAll(1);
            DrawStyleBox(_trackStyle, trackRect);

            float innerLeft = trackRect.Position.X + 2f;
            float innerTop = trackRect.Position.Y + 2f;
            float innerWidth = Mathf.Max(1f, trackRect.Size.X - 4f);
            float innerHeight = Mathf.Max(1f, trackRect.Size.Y - 4f);

            // 3. Technique-zone colored fill growing UP from the bottom (0° at bottom -> 85° at top)
            if (normalized > 0.001f)
            {
                float fillHeight = innerHeight * normalized;
                float fillTop = innerTop + (innerHeight - fillHeight);
                int fillRadius = Mathf.Max(0, trackRadius - 2);
                _fillStyle.BgColor = zoneColor;
                _fillStyle.SetCornerRadiusAll(fillRadius);
                DrawStyleBox(_fillStyle, new Rect2(innerLeft, fillTop, innerWidth, fillHeight));
            }

            // 4. Reference tick marks at 0°, 25°, 45° (Jump peak), 65°, 80°
            for (int i = 0; i < ReferenceTicks.Length; i++)
            {
                float tickDeg = ReferenceTicks[i];
                if (tickDeg < minDeg - 0.001f || tickDeg > maxDeg + 0.001f)
                {
                    continue;
                }

                float frac = Mathf.Clamp((tickDeg - minDeg) / range, 0f, 1f);
                float tickY = innerTop + (innerHeight * (1f - frac));
                bool isJumpPeak = Mathf.IsEqualApprox(tickDeg, 45f);
                float inset = (i == 0 || i == ReferenceTicks.Length - 1 || isJumpPeak)
                    ? innerWidth * 0.12f
                    : innerWidth * 0.22f;
                Color tickLineColor = isJumpPeak
                    ? new Color(JumpZoneColor.R, JumpZoneColor.G, JumpZoneColor.B, 0.85f)
                    : TickColor;
                DrawLine(
                    new Vector2(innerLeft + inset, tickY),
                    new Vector2(innerLeft + innerWidth - inset, tickY),
                    tickLineColor,
                    isJumpPeak ? 2.0f : 1.4f,
                    true);
            }

            // 5. High-contrast white pill handle with dark outline
            float handleH = Mathf.Clamp(HandleHeight, 6f, innerHeight * 0.5f);
            float handleCenterY = innerTop + (innerHeight * (1f - normalized));
            float handleTopY = Mathf.Clamp(handleCenterY - (handleH * 0.5f), innerTop, innerTop + innerHeight - handleH);
            int handleRadius = Mathf.Max(3, (int)(handleH * 0.5f));

            _handleStyle.BgColor = HandleColor;
            _handleStyle.BorderColor = new Color(0.06f, 0.08f, 0.11f, 0.90f);
            _handleStyle.SetBorderWidthAll(2);
            _handleStyle.SetCornerRadiusAll(handleRadius);
            DrawStyleBox(_handleStyle, new Rect2(innerLeft - 1f, handleTopY, innerWidth + 2f, handleH));

            // 6. Header label ("GÓC CƠ") & bold footer degree readout ("0°".."85°")
            Font? font = ThemeDB.FallbackFont;
            if (font != null)
            {
                const int headerFontSize = 11;
                const int valueFontSize = 13;

                string header = string.IsNullOrEmpty(LabelText) ? "GÓC CƠ" : LabelText;
                float headerBaselineY = Mathf.Max(headerFontSize + 3f, HeaderHeight - 5f);
                DrawString(
                    font,
                    new Vector2(0f, headerBaselineY),
                    header,
                    HorizontalAlignment.Center,
                    size.X,
                    headerFontSize,
                    TextColor);

                string readout = $"{Mathf.RoundToInt(ElevationDegrees)}°";
                Color readoutColor = ElevationDegrees > 25f ? zoneColor : TextColor;
                float footerBaselineY = size.Y - 7f;
                DrawString(
                    font,
                    new Vector2(0f, footerBaselineY),
                    readout,
                    HorizontalAlignment.Center,
                    size.X,
                    valueFontSize,
                    readoutColor);
            }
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
                    ResetElevation();
                    return;
                }

                UpdateElevationFromLocalPosition(screenTouch.Position);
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
            UpdateElevationFromLocalPosition(screenDrag.Position);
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
                    ResetElevation();
                    return;
                }

                UpdateElevationFromLocalPosition(mouseButton.Position);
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
            UpdateElevationFromLocalPosition(mouseMotion.Position);
        }

        private void UpdateElevationFromLocalPosition(Vector2 localPos)
        {
            if (!TryGetTrackRect(out Rect2 trackRect))
            {
                return;
            }

            // Dragging UP (smaller Y) increases elevation toward MaxDegrees; dragging DOWN lowers toward MinDegrees.
            float normalized = 1f - Mathf.Clamp((localPos.Y - trackRect.Position.Y) / trackRect.Size.Y, 0f, 1f);
            GetBounds(out float minDeg, out float maxDeg);
            SetElevationDegrees(Mathf.Lerp(minDeg, maxDeg, normalized));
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

        private bool TryGetTrackRect(out Rect2 trackRect)
        {
            Vector2 size = Size;
            float horizPad = Mathf.Clamp(TrackPadding + 4f, 4f, size.X * 0.35f);
            float top = Mathf.Max(TrackPadding, HeaderHeight);
            float bottom = size.Y - Mathf.Max(TrackPadding, FooterHeight);
            float width = size.X - (horizPad * 2f);
            float height = bottom - top;

            if (width <= 2f || height <= 2f)
            {
                trackRect = default;
                return false;
            }

            trackRect = new Rect2(horizPad, top, width, height);
            return true;
        }

        private Color EvaluateElevationColor(float degrees)
        {
            // 0°–25°: Normal zone (cyan)
            if (degrees <= 25f)
            {
                return NormalZoneColor;
            }

            // 25°–45°: Rising into optimal Jump peak (amber)
            if (degrees <= 45f)
            {
                float t = (degrees - 25f) / 20f;
                return NormalZoneColor.Lerp(JumpZoneColor, t);
            }

            // 45°–65°: Upper Jump zone transitioning toward Massé
            if (degrees <= 65f)
            {
                float t = (degrees - 45f) / 20f;
                return JumpZoneColor.Lerp(MasseZoneColor, t * 0.55f);
            }

            // 65°–80°: Pure Massé zone (coral/magenta)
            float masseT = Mathf.Clamp((degrees - 65f) / 15f, 0f, 1f);
            return JumpZoneColor.Lerp(MasseZoneColor, 0.55f + (masseT * 0.45f));
        }

        private void GetBounds(out float minDeg, out float maxDeg)
        {
            float rawMin = float.IsNaN(MinDegrees) || float.IsInfinity(MinDegrees) ? 0f : MinDegrees;
            float rawMax = float.IsNaN(MaxDegrees) || float.IsInfinity(MaxDegrees) ? HardMaxElevationDegrees : MaxDegrees;

            minDeg = Mathf.Clamp(rawMin, 0f, HardMaxElevationDegrees);
            maxDeg = Mathf.Clamp(rawMax, minDeg, HardMaxElevationDegrees);
        }

        private float ClampDegrees(float degrees)
        {
            GetBounds(out float minDeg, out float maxDeg);
            return Mathf.Clamp(degrees, minDeg, maxDeg);
        }

        private void SyncToCueController()
        {
            if (CueController == null)
            {
                return;
            }

            _isSyncingToCue = true;
            try
            {
                CueController.SetElevationDegrees(ElevationDegrees);
            }
            finally
            {
                _isSyncingToCue = false;
            }
        }

        private void OnCueAimChanged(float yaw, float elevation, Vector2 tipOffset)
        {
            if (_isSyncingToCue)
            {
                return;
            }

            float deg = ClampDegrees(Mathf.RadToDeg(elevation));
            if (Mathf.IsEqualApprox(ElevationDegrees, deg))
            {
                return;
            }

            ElevationDegrees = deg;
            EmitSignal(SignalName.ElevationChanged, ElevationDegrees);
            QueueRedraw();
        }

        private void ConfigureStyles()
        {
            _cardStyle.AntiAliasing = true;
            _trackStyle.AntiAliasing = true;
            _fillStyle.AntiAliasing = true;
            _handleStyle.AntiAliasing = true;
        }
    }
}
