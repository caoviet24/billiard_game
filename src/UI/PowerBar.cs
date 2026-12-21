using Godot;
using Billiards.Game;

namespace Billiards.UI
{
    /// <summary>
    /// Mobile-friendly vertical pull-down power bar Control for charging and releasing shots.
    /// Binds to <see cref="CueController"/> (CanShoot, BeginCharge, SetChargePower, ReleaseShot, CancelCharge)
    /// and supports both touch and mouse input without leaking gestures to <see cref="CueController._UnhandledInput"/>.
    /// </summary>
    public partial class PowerBar : Control
    {
        [Export]
        public CueController? CueController { get; set; }

        [Export]
        public float MinReleasePower { get; set; } = 0.03f;

        [Export]
        public float CancelDragThreshold { get; set; } = 24f;

        [Export]
        public float VisualSmoothingSpeed { get; set; } = 22f;

        [Export]
        public Color TrackColor { get; set; } = new Color(0.12f, 0.14f, 0.17f, 0.88f);

        [Export]
        public Color LowPowerColor { get; set; } = new Color(0.20f, 0.82f, 0.35f, 1.0f);

        [Export]
        public Color MidPowerColor { get; set; } = new Color(0.96f, 0.82f, 0.18f, 1.0f);

        [Export]
        public Color HighPowerColor { get; set; } = new Color(0.92f, 0.22f, 0.18f, 1.0f);

        [Export]
        public Color HandleColor { get; set; } = new Color(0.96f, 0.96f, 0.98f, 1.0f);

        [Export]
        public Color DisabledColor { get; set; } = new Color(0.32f, 0.34f, 0.38f, 0.55f);

        [Export]
        public Color BorderColor { get; set; } = new Color(0.76f, 0.80f, 0.85f, 0.85f);

        [Export]
        public float TrackPadding { get; set; } = 6f;

        [Export]
        public int CornerRadius { get; set; } = 8;

        [Export]
        public float HandleHeight { get; set; } = 12f;

        /// <summary>
        /// Target normalized power in [0, 1] driven by user drag input.
        /// </summary>
        public float TargetPower { get; private set; }

        /// <summary>
        /// Visually smoothed normalized power in [0, 1] updated in <see cref="_Process"/>.
        /// </summary>
        public float DisplayedPower { get; private set; }

        /// <summary>
        /// True while the user is actively pulling the power bar.
        /// </summary>
        public bool IsDragging { get; private set; }

        [Signal]
        public delegate void PowerChangedEventHandler(float normalizedPower);

        [Signal]
        public delegate void ShotReleasedEventHandler(float normalizedPower);

        [Signal]
        public delegate void ChargeCancelledEventHandler();

        private readonly StyleBoxFlat _trackStyle = new StyleBoxFlat();
        private readonly StyleBoxFlat _fillStyle = new StyleBoxFlat();
        private readonly StyleBoxFlat _handleStyle = new StyleBoxFlat();

        private int _activeTouchIndex = -1;
        private bool _isMouseDragging;
        private bool _isCancelledByGesture;
        private float _dragStartY;
        private bool _lastCanShoot = true;

        private bool CanShootNow => CueController == null || (CueController.TableManager?.CanShoot ?? false);

        public override void _Ready()
        {
            MouseFilter = MouseFilterEnum.Stop;
            ConfigureStyles();
            _lastCanShoot = CanShootNow;
            QueueRedraw();
        }

        public override void _Process(double delta)
        {
            bool canShoot = CanShootNow;
            if (!canShoot && IsDragging)
            {
                CancelActiveCharge();
            }

            bool needsRedraw = canShoot != _lastCanShoot;
            _lastCanShoot = canShoot;

            if (!Mathf.IsEqualApprox(DisplayedPower, TargetPower))
            {
                float speed = Mathf.Max(0.01f, VisualSmoothingSpeed);
                float weight = 1f - Mathf.Exp(-speed * (float)delta);
                float next = Mathf.Lerp(DisplayedPower, TargetPower, weight);
                if (Mathf.Abs(next - TargetPower) < 0.0005f)
                {
                    next = TargetPower;
                }

                DisplayedPower = next;
                needsRedraw = true;
            }

            if (needsRedraw)
            {
                QueueRedraw();
            }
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

            bool canShoot = CanShootNow;
            int radius = Mathf.Max(0, CornerRadius);
            float padding = Mathf.Clamp(TrackPadding, 0f, Mathf.Min(size.X, size.Y) * 0.4f);

            // 1. Track background & border
            _trackStyle.BgColor = canShoot ? TrackColor : DisabledColor;
            _trackStyle.BorderColor = canShoot ? BorderColor : DisabledColor;
            _trackStyle.SetCornerRadiusAll(radius);
            _trackStyle.SetBorderWidthAll(2);
            DrawStyleBox(_trackStyle, new Rect2(Vector2.Zero, size));

            float innerX = padding;
            float innerY = padding;
            float innerWidth = Mathf.Max(1f, size.X - (padding * 2f));
            float innerHeight = Mathf.Max(1f, size.Y - (padding * 2f));

            // 2. Power fill (top-down pull indicator)
            float power = Mathf.Clamp(DisplayedPower, 0f, 1f);
            if (power > 0.001f)
            {
                float fillHeight = innerHeight * power;
                int fillRadius = Mathf.Max(0, radius - 2);
                _fillStyle.BgColor = canShoot ? EvaluatePowerColor(power) : DisabledColor;
                _fillStyle.SetCornerRadiusAll(fillRadius);
                DrawStyleBox(_fillStyle, new Rect2(innerX, innerY, innerWidth, fillHeight));
            }

            // 3. Tick marks at 25%, 50%, 75%
            Color tickColor = new Color(BorderColor.R, BorderColor.G, BorderColor.B, canShoot ? 0.45f : 0.2f);
            for (int i = 1; i <= 3; i++)
            {
                float frac = i * 0.25f;
                float tickY = innerY + (innerHeight * frac);
                float tickInset = i == 2 ? innerWidth * 0.12f : innerWidth * 0.24f;
                DrawLine(
                    new Vector2(innerX + tickInset, tickY),
                    new Vector2(innerX + innerWidth - tickInset, tickY),
                    tickColor,
                    i == 2 ? 2f : 1.5f,
                    true);
            }

            // 4. Touch handle
            float handleH = Mathf.Clamp(HandleHeight, 4f, innerHeight * 0.5f);
            float handleCenterY = innerY + (innerHeight * power);
            float handleTopY = Mathf.Clamp(handleCenterY - (handleH * 0.5f), innerY, innerY + innerHeight - handleH);
            int handleRadius = Mathf.Max(2, (int)(handleH * 0.4f));

            _handleStyle.BgColor = canShoot ? HandleColor : DisabledColor;
            _handleStyle.BorderColor = canShoot ? BorderColor : DisabledColor;
            _handleStyle.SetBorderWidthAll(1);
            _handleStyle.SetCornerRadiusAll(handleRadius);
            DrawStyleBox(_handleStyle, new Rect2(innerX, handleTopY, innerWidth, handleH));
        }

        /// <summary>
        /// Cancels any active drag/charge interaction and resets target power to 0.
        /// </summary>
        public void Cancel()
        {
            if (IsDragging || TargetPower > 0f)
            {
                CancelActiveCharge();
            }
        }

        private void HandleScreenTouch(InputEventScreenTouch screenTouch)
        {
            if (screenTouch.Pressed)
            {
                AcceptEvent();
                if (!CanShootNow || IsDragging)
                {
                    return;
                }

                _activeTouchIndex = screenTouch.Index;
                BeginDrag(screenTouch.Position);
            }
            else if (IsDragging && screenTouch.Index == _activeTouchIndex)
            {
                AcceptEvent();
                _activeTouchIndex = -1;
                EndDrag();
            }
        }

        private void HandleScreenDrag(InputEventScreenDrag screenDrag)
        {
            if (!IsDragging || screenDrag.Index != _activeTouchIndex)
            {
                return;
            }

            AcceptEvent();
            UpdateDrag(screenDrag.Position);
        }

        private void HandleMouseButton(InputEventMouseButton mouseButton)
        {
            if (mouseButton.ButtonIndex != MouseButton.Left)
            {
                return;
            }

            if (mouseButton.Pressed)
            {
                AcceptEvent();
                if (!CanShootNow || IsDragging)
                {
                    return;
                }

                _isMouseDragging = true;
                BeginDrag(mouseButton.Position);
            }
            else if (IsDragging && _isMouseDragging)
            {
                AcceptEvent();
                _isMouseDragging = false;
                EndDrag();
            }
        }

        private void HandleMouseMotion(InputEventMouseMotion mouseMotion)
        {
            if (!IsDragging || !_isMouseDragging)
            {
                return;
            }

            AcceptEvent();
            UpdateDrag(mouseMotion.Position);
        }

        private void BeginDrag(Vector2 localPos)
        {
            IsDragging = true;
            _isCancelledByGesture = false;
            _dragStartY = localPos.Y;

            CueController?.BeginCharge();
            SetTargetPower(0f, notifyCue: true);
            QueueRedraw();
        }

        private void UpdateDrag(Vector2 localPos)
        {
            if (!CanShootNow)
            {
                CancelActiveCharge();
                return;
            }

            float cancelThreshold = Mathf.Max(0f, CancelDragThreshold);
            float pullDeltaY = localPos.Y - _dragStartY;

            bool pulledAboveStart = pullDeltaY < -cancelThreshold;
            bool draggedFarOutsideX = localPos.X < -cancelThreshold || localPos.X > (Size.X + cancelThreshold);

            if (pulledAboveStart || draggedFarOutsideX)
            {
                _isCancelledByGesture = true;
                SetTargetPower(0f, notifyCue: true);
                return;
            }

            _isCancelledByGesture = false;

            float padding = Mathf.Clamp(TrackPadding, 0f, Mathf.Min(Size.X, Size.Y) * 0.4f);
            float innerTop = padding;
            float innerBottom = Mathf.Max(innerTop + 1f, Size.Y - padding);
            float innerHeight = innerBottom - innerTop;

            // Relative pull-down from touch start reaches 1.0 by the bottom of the bar,
            // while remaining bounded by at least half the track height so touches near the bottom stay controllable.
            float effectivePullRange = Mathf.Max(innerHeight * 0.5f, innerBottom - _dragStartY);
            float relativePower = Mathf.Clamp(pullDeltaY / effectivePullRange, 0f, 1f);
            float directPower = Mathf.Clamp((localPos.Y - innerTop) / innerHeight, 0f, 1f);

            // Use relative pull when dragging near/above start; smoothly match track position when pulling past start.
            float nextPower = pullDeltaY <= 0f ? 0f : Mathf.Max(relativePower, directPower * Mathf.Clamp(pullDeltaY / Mathf.Max(1f, innerHeight * 0.15f), 0f, 1f));
            SetTargetPower(Mathf.Clamp(nextPower, 0f, 1f), notifyCue: true);
        }

        private void EndDrag()
        {
            float releasePower = TargetPower;
            bool shouldFire = !_isCancelledByGesture
                && CanShootNow
                && releasePower >= Mathf.Clamp(MinReleasePower, 0f, 1f);

            IsDragging = false;
            _activeTouchIndex = -1;
            _isMouseDragging = false;
            _isCancelledByGesture = false;

            if (shouldFire)
            {
                CueController?.SetChargePower(releasePower);
                bool released = CueController == null || CueController.ReleaseShot();
                SetTargetPower(0f, notifyCue: false);

                if (released)
                {
                    EmitSignal(SignalName.ShotReleased, releasePower);
                }
                else
                {
                    EmitSignal(SignalName.ChargeCancelled);
                }
            }
            else
            {
                CueController?.CancelCharge();
                SetTargetPower(0f, notifyCue: false);
                EmitSignal(SignalName.ChargeCancelled);
            }

            QueueRedraw();
        }

        private void CancelActiveCharge()
        {
            IsDragging = false;
            _activeTouchIndex = -1;
            _isMouseDragging = false;
            _isCancelledByGesture = false;

            CueController?.CancelCharge();
            SetTargetPower(0f, notifyCue: false);
            EmitSignal(SignalName.ChargeCancelled);
            QueueRedraw();
        }

        private void SetTargetPower(float normalizedPower, bool notifyCue)
        {
            float clamped = Mathf.Clamp(normalizedPower, 0f, 1f);
            if (!Mathf.IsEqualApprox(TargetPower, clamped))
            {
                TargetPower = clamped;
                EmitSignal(SignalName.PowerChanged, TargetPower);
            }

            if (notifyCue)
            {
                CueController?.SetChargePower(TargetPower);
            }
        }

        private Color EvaluatePowerColor(float normalizedPower)
        {
            float p = Mathf.Clamp(normalizedPower, 0f, 1f);
            if (p <= 0.5f)
            {
                return LowPowerColor.Lerp(MidPowerColor, p * 2f);
            }

            return MidPowerColor.Lerp(HighPowerColor, (p - 0.5f) * 2f);
        }

        private void ConfigureStyles()
        {
            _trackStyle.AntiAliasing = true;
            _fillStyle.AntiAliasing = true;
            _handleStyle.AntiAliasing = true;
        }
    }
}
