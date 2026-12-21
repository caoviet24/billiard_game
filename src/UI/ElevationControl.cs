using System;
using Godot;
using Billiards.Game;

namespace Billiards.UI
{
    /// <summary>
    /// Mobile-friendly vertical slider Control for adjusting cue elevation angle (0°–85°)
    /// for Jump Shots and Masse shots. Supports touch and mouse input with two-way sync
    /// to <see cref="CueController"/> without leaking gestures to <see cref="CueController._UnhandledInput"/>.
    /// </summary>
    public partial class ElevationControl : Control
    {
        private const float HardMaxElevationDegrees = 85f;
        private static readonly float[] ReferenceTicks = { 0f, 30f, 60f, 85f };

        [Export]
        public CueController? CueController { get; set; }

        [Export]
        public float MinDegrees { get; set; } = 0f;

        [Export]
        public float MaxDegrees { get; set; } = 85f;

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
        public float HeaderHeight { get; set; } = 22f;

        [Export]
        public float FooterHeight { get; set; } = 24f;

        [Export]
        public string LabelText { get; set; } = "GÓC";

        /// <summary>
        /// Current cue elevation angle in degrees, clamped to [MinDegrees, MaxDegrees].
        /// </summary>
        public float ElevationDegrees { get; private set; }

        [Signal]
        public delegate void ElevationChangedEventHandler(float degrees);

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

            int radius = Mathf.Max(0, CornerRadius);

            // 1. Panel background & border
            _trackStyle.BgColor = TrackColor;
            _trackStyle.BorderColor = BorderColor;
            _trackStyle.SetCornerRadiusAll(radius);
            _trackStyle.SetBorderWidthAll(2);
            DrawStyleBox(_trackStyle, new Rect2(Vector2.Zero, size));

            if (!TryGetTrackRect(out Rect2 trackRect))
            {
                return;
            }

            GetBounds(out float minDeg, out float maxDeg);
            float range = Mathf.Max(0.0001f, maxDeg - minDeg);
            float normalized = Mathf.Clamp((ElevationDegrees - minDeg) / range, 0f, 1f);

            // 2. Inner track recess
            float innerTop = trackRect.Position.Y;
            float innerHeight = trackRect.Size.Y;
            float innerLeft = trackRect.Position.X;
            float innerWidth = trackRect.Size.X;

            // 3. Colored fill growing UP from the bottom (0° at bottom -> 85° at top)
            if (normalized > 0.001f)
            {
                float fillHeight = innerHeight * normalized;
                float fillTop = innerTop + (innerHeight - fillHeight);
                int fillRadius = Mathf.Max(0, radius - 2);
                _fillStyle.BgColor = FillColor;
                _fillStyle.SetCornerRadiusAll(fillRadius);
                DrawStyleBox(_fillStyle, new Rect2(innerLeft, fillTop, innerWidth, fillHeight));
            }

            // 4. Reference tick marks at 0°, 30°, 60°, 85°
            for (int i = 0; i < ReferenceTicks.Length; i++)
            {
                float tickDeg = ReferenceTicks[i];
                if (tickDeg < minDeg - 0.001f || tickDeg > maxDeg + 0.001f)
                {
                    continue;
                }

                float frac = Mathf.Clamp((tickDeg - minDeg) / range, 0f, 1f);
                float tickY = innerTop + (innerHeight * (1f - frac));
                float inset = (i == 0 || i == ReferenceTicks.Length - 1) ? innerWidth * 0.14f : innerWidth * 0.22f;
                DrawLine(
                    new Vector2(innerLeft + inset, tickY),
                    new Vector2(innerLeft + innerWidth - inset, tickY),
                    TickColor,
                    1.5f,
                    true);
            }

            // 5. Draggable handle
            float handleH = Mathf.Clamp(HandleHeight, 4f, innerHeight * 0.5f);
            float handleCenterY = innerTop + (innerHeight * (1f - normalized));
            float handleTopY = Mathf.Clamp(handleCenterY - (handleH * 0.5f), innerTop, innerTop + innerHeight - handleH);
            int handleRadius = Mathf.Max(2, (int)(handleH * 0.4f));

            _handleStyle.BgColor = HandleColor;
            _handleStyle.BorderColor = BorderColor;
            _handleStyle.SetBorderWidthAll(1);
            _handleStyle.SetCornerRadiusAll(handleRadius);
            DrawStyleBox(_handleStyle, new Rect2(innerLeft, handleTopY, innerWidth, handleH));

            // 6. Header label ("GÓC") & footer degree readout ("0°".."85°")
            Font? font = ThemeDB.FallbackFont;
            if (font != null)
            {
                const int headerFontSize = 11;
                const int valueFontSize = 13;

                string header = string.IsNullOrEmpty(LabelText) ? "GÓC" : LabelText;
                float headerBaselineY = Mathf.Max(headerFontSize + 2f, HeaderHeight - 4f);
                DrawString(
                    font,
                    new Vector2(0f, headerBaselineY),
                    header,
                    HorizontalAlignment.Center,
                    size.X,
                    headerFontSize,
                    TextColor);

                string readout = $"{Mathf.RoundToInt(ElevationDegrees)}°";
                float footerBaselineY = size.Y - 6f;
                DrawString(
                    font,
                    new Vector2(0f, footerBaselineY),
                    readout,
                    HorizontalAlignment.Center,
                    size.X,
                    valueFontSize,
                    TextColor);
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
            float padding = Mathf.Clamp(TrackPadding, 0f, Mathf.Min(size.X, size.Y) * 0.4f);
            float top = Mathf.Max(padding, HeaderHeight);
            float bottom = size.Y - Mathf.Max(padding, FooterHeight);
            float width = size.X - (padding * 2f);
            float height = bottom - top;

            if (width <= 1f || height <= 1f)
            {
                trackRect = default;
                return false;
            }

            trackRect = new Rect2(padding, top, width, height);
            return true;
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
            _trackStyle.AntiAliasing = true;
            _fillStyle.AntiAliasing = true;
            _handleStyle.AntiAliasing = true;
        }
    }
}
