using Godot;
using Billiards.Physics;

namespace Billiards.Game
{
    /// <summary>
    /// Controls cue aiming (yaw, elevation, tip offset), power charging, and shot execution
    /// via mouse, keyboard, touch, or external UI controls (e.g. SpinPad, PowerBar).
    /// Matches <see cref="PhysicsSolver"/> coordinate conventions:
    /// - Yaw in radians: forward = (cos(yaw), 0, sin(yaw)), right = (-sin(yaw), 0, cos(yaw)).
    /// - Elevation in radians: downward pitch from horizontal, clamped to [MinElevationDegrees, MaxElevationDegrees] within [0, 85] deg.
    /// - TipOffset in meters (tipX, tipY), radially clamped to MaxTipOffsetFraction * TableSpec.BallRadius.
    /// - StrokePower in m/s = NormalizedPower * MaxStrokePower.
    /// </summary>
    public partial class CueController : Node3D
    {
        public enum RotationSpeedPreset
        {
            Slow = 0,
            Medium = 1,
            Fast = 2
        }

        private const float HardMaxElevationDegrees = TableSpec.MaxElevationDegrees;

        [Export]
        public TableManager? TableManager { get; set; }

        [Export]
        public Node3D? CueStickVisual { get; set; }

        [Export]
        public float YawSensitivity { get; set; } = 0.008f;

        [Export]
        public float ElevationSensitivity { get; set; } = 0.005f;

        [Export]
        public float KeyboardYawSpeed { get; set; } = 1.8f;

        [Export]
        public float KeyboardElevationSpeed { get; set; } = 45f;

        [Export]
        public float MinElevationDegrees { get; set; } = 0f;

        [Export]
        public float MaxElevationDegrees { get; set; } = TableSpec.MaxElevationDegrees;

        [Export]
        public float MaxStrokePower { get; set; } = 6.5f;

        [Export]
        public float MaxPullbackDistance { get; set; } = 0.35f;

        [Export]
        public float MaxTipOffsetFraction { get; set; } = TableSpec.MiscueLimitFraction;

        [Export]
        public float KeyboardChargeRate { get; set; } = 0.8f;

        [Export]
        public float PullPowerSensitivity { get; set; } = 0.004f;

        /// <summary>
        /// Horizontal aim angle in radians wrapped to [0, 2*PI). Forward = (cos(Yaw), 0, sin(Yaw)).
        /// </summary>
        public float Yaw { get; private set; }

        /// <summary>
        /// Cue elevation angle in radians above horizontal, clamped to [MinElevationDegrees, MaxElevationDegrees].
        /// </summary>
        public float Elevation { get; private set; }

        /// <summary>
        /// Cue elevation angle in degrees above horizontal.
        /// </summary>
        public float ElevationDegrees => Mathf.RadToDeg(Elevation);

        /// <summary>
        /// Tip contact offset in meters (tipX = +right English, tipY = +Follow/topspin),
        /// radially clamped to MaxTipOffsetFraction * TableSpec.BallRadius.
        /// </summary>
        public Vector2 TipOffset { get; private set; }

        /// <summary>
        /// Normalized stroke power in [0, 1].
        /// </summary>
        public float NormalizedPower { get; private set; }

        /// <summary>
        /// Current cue stroke velocity in m/s.
        /// </summary>
        public float StrokePower => NormalizedPower * Mathf.Max(0f, MaxStrokePower);

        /// <summary>
        /// True while the player is actively charging a shot.
        /// </summary>
        public bool IsCharging { get; private set; }

        /// <summary>
        /// Active yaw rotation speed preset.
        /// </summary>
        public RotationSpeedPreset RotationSpeed { get; private set; } = RotationSpeedPreset.Medium;

        /// <summary>
        /// Currently equipped billiard cue specification.
        /// </summary>
        public CueSpec CurrentCue { get; private set; } = CueCatalog.Default;

        [Signal]
        public delegate void AimChangedEventHandler(float yaw, float elevation, Vector2 tipOffset);

        [Signal]
        public delegate void PowerChangedEventHandler(float normalizedPower);

        [Signal]
        public delegate void ShotFiredEventHandler(float yaw, float elevation, Vector2 tipOffset, float power);

        [Signal]
        public delegate void RotationSpeedChangedEventHandler(int presetIndex);

        [Signal]
        public delegate void CueSpecChangedEventHandler(int cueId);

        private bool _isLeftDragging;
        private bool _isRightDragging;
        private bool _isKeyboardCharging;
        private bool _isDragCharging;
        private int _activeTouchIndex = -1;

        public override void _Ready()
        {
            SetElevationDegrees(Mathf.RadToDeg(Elevation));
            SetTipOffsetMeters(TipOffset.X, TipOffset.Y);
            UpdateCueVisual();
        }

        public void SetYaw(float yawRadians)
        {
            if (float.IsNaN(yawRadians) || float.IsInfinity(yawRadians))
            {
                return;
            }

            float wrapped = Mathf.PosMod(yawRadians, Mathf.Tau);
            if (wrapped >= Mathf.Tau)
            {
                wrapped = 0f;
            }

            if (Mathf.IsEqualApprox(Yaw, wrapped))
            {
                return;
            }

            Yaw = wrapped;
            EmitSignal(SignalName.AimChanged, Yaw, Elevation, TipOffset);
        }

        public void AddYaw(float deltaRadians)
        {
            if (float.IsNaN(deltaRadians) || float.IsInfinity(deltaRadians))
            {
                return;
            }

            SetYaw(Yaw + deltaRadians);
        }

        public void SetElevationDegrees(float degrees)
        {
            if (float.IsNaN(degrees) || float.IsInfinity(degrees))
            {
                return;
            }

            float minDeg = Mathf.Clamp(MinElevationDegrees, 0f, HardMaxElevationDegrees);
            float maxDeg = Mathf.Clamp(MaxElevationDegrees, minDeg, HardMaxElevationDegrees);
            float clampedRadians = Mathf.DegToRad(Mathf.Clamp(degrees, minDeg, maxDeg));

            if (Mathf.IsEqualApprox(Elevation, clampedRadians))
            {
                return;
            }

            Elevation = clampedRadians;
            EmitSignal(SignalName.AimChanged, Yaw, Elevation, TipOffset);
        }

        public void AddElevationDegrees(float deltaDegrees)
        {
            if (float.IsNaN(deltaDegrees) || float.IsInfinity(deltaDegrees))
            {
                return;
            }

            SetElevationDegrees(Mathf.RadToDeg(Elevation) + deltaDegrees);
        }

        public void SetTipOffsetNormalized(Vector2 normalizedOffset)
        {
            if (float.IsNaN(normalizedOffset.X) || float.IsInfinity(normalizedOffset.X) ||
                float.IsNaN(normalizedOffset.Y) || float.IsInfinity(normalizedOffset.Y))
            {
                return;
            }

            Vector2 clampedDisk = normalizedOffset.LengthSquared() > 1f
                ? normalizedOffset.Normalized()
                : normalizedOffset;

            float maxRadius = GetMaxTipOffsetMeters();
            SetTipOffsetMeters(clampedDisk.X * maxRadius, clampedDisk.Y * maxRadius);
        }

        public void SetTipOffsetMeters(float tipX, float tipY)
        {
            if (float.IsNaN(tipX) || float.IsInfinity(tipX) ||
                float.IsNaN(tipY) || float.IsInfinity(tipY))
            {
                return;
            }

            Vector2 offset = new Vector2(tipX, tipY);
            float maxRadius = GetMaxTipOffsetMeters();
            float distSq = offset.LengthSquared();

            if (maxRadius <= 0f)
            {
                offset = Vector2.Zero;
            }
            else if (distSq > maxRadius * maxRadius)
            {
                offset = offset * (maxRadius / Mathf.Sqrt(distSq));
            }

            if (TipOffset.IsEqualApprox(offset))
            {
                return;
            }

            TipOffset = offset;
            EmitSignal(SignalName.AimChanged, Yaw, Elevation, TipOffset);
        }

        public void BeginCharge()
        {
            if (TableManager == null || !TableManager.CanShoot)
            {
                return;
            }

            IsCharging = true;
        }

        public void SetChargePower(float normalizedPower)
        {
            if (float.IsNaN(normalizedPower) || float.IsInfinity(normalizedPower))
            {
                return;
            }

            float clamped = Mathf.Clamp(normalizedPower, 0f, 1f);
            if (Mathf.IsEqualApprox(NormalizedPower, clamped))
            {
                return;
            }

            NormalizedPower = clamped;
            EmitSignal(SignalName.PowerChanged, NormalizedPower);
        }

        public bool ReleaseShot()
        {
            if (TableManager == null || !TableManager.CanShoot)
            {
                CancelCharge();
                return false;
            }

            float power = StrokePower;
            float yaw = Yaw;
            float elevation = Elevation;
            Vector2 tipOffset = TipOffset;

            ResetChargeState();

            if (power <= 0f)
            {
                return false;
            }

            bool struck = TableManager.StrikeCueBall(
                yaw,
                elevation,
                tipOffset.X,
                tipOffset.Y,
                power,
                CurrentCue);
            if (struck)
            {
                EmitSignal(SignalName.ShotFired, yaw, elevation, tipOffset, power);
            }

            return struck;
        }

        public void CancelCharge()
        {
            ResetChargeState();
        }

        public void SetRotationSpeedPreset(RotationSpeedPreset preset)
        {
            RotationSpeed = preset;

            switch (preset)
            {
                case RotationSpeedPreset.Slow:
                    YawSensitivity = 0.003f;
                    KeyboardYawSpeed = 0.7f;
                    break;

                case RotationSpeedPreset.Fast:
                    YawSensitivity = 0.015f;
                    KeyboardYawSpeed = 3.2f;
                    break;

                default:
                    YawSensitivity = 0.008f;
                    KeyboardYawSpeed = 1.8f;
                    break;
            }

            EmitSignal(SignalName.RotationSpeedChanged, (int)preset);
        }

        public void ApplyCueSpec(CueSpec spec)
        {
            CurrentCue = spec;
            MaxStrokePower = spec.MaxPower;
            MaxTipOffsetFraction = spec.MaxTipOffsetFraction;

            // Re-clamp existing tip offset to the new cue's safe tip radius without skipping AimChanged.
            float maxRadius = GetMaxTipOffsetMeters();
            float distSq = TipOffset.LengthSquared();
            if (maxRadius <= 0f)
            {
                TipOffset = Vector2.Zero;
            }
            else if (distSq > maxRadius * maxRadius)
            {
                TipOffset = TipOffset * (maxRadius / Mathf.Sqrt(distSq));
            }

            EmitSignal(SignalName.CueSpecChanged, spec.Id);
            EmitSignal(SignalName.AimChanged, Yaw, Elevation, TipOffset);
        }

        public void SelectCueById(int cueId)
        {
            ApplyCueSpec(CueCatalog.GetById(cueId));
        }

        public override void _UnhandledInput(InputEvent @event)
        {
            if (TableManager == null || !TableManager.CanShoot)
            {
                ResetInputTracking();
                if (IsCharging)
                {
                    CancelCharge();
                }
                return;
            }

            switch (@event)
            {
                case InputEventMouseButton mouseButton:
                    HandleMouseButton(mouseButton);
                    break;

                case InputEventMouseMotion mouseMotion:
                    HandleMouseMotion(mouseMotion);
                    break;

                case InputEventScreenTouch screenTouch:
                    HandleScreenTouch(screenTouch);
                    break;

                case InputEventScreenDrag screenDrag:
                    HandleScreenDrag(screenDrag);
                    break;

                case InputEventKey keyEvent:
                    HandleKeyEvent(keyEvent);
                    break;
            }
        }

        public override void _Process(double delta)
        {
            if (TableManager == null || !TableManager.CanShoot)
            {
                if (IsCharging)
                {
                    CancelCharge();
                }

                SetCueVisibility(false);
                return;
            }

            float dt = (float)delta;

            if (_isKeyboardCharging && IsCharging)
            {
                float rate = Mathf.Max(0f, KeyboardChargeRate);
                SetChargePower(NormalizedPower + (dt * rate));
            }
            else if (!IsCharging)
            {
                ProcessKeyboardAim(dt);
            }

            UpdateCueVisual();
        }

        private void ProcessKeyboardAim(float dt)
        {
            if (dt <= 0f)
            {
                return;
            }

            float yawInput = 0f;
            if (Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left))
            {
                yawInput -= 1f;
            }
            if (Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right))
            {
                yawInput += 1f;
            }

            if (yawInput != 0f)
            {
                AddYaw(yawInput * Mathf.Max(0f, KeyboardYawSpeed) * dt);
            }

            float elevInput = 0f;
            if (Input.IsKeyPressed(Key.W) || Input.IsKeyPressed(Key.Up))
            {
                elevInput += 1f;
            }
            if (Input.IsKeyPressed(Key.S) || Input.IsKeyPressed(Key.Down))
            {
                elevInput -= 1f;
            }

            if (elevInput != 0f)
            {
                AddElevationDegrees(elevInput * Mathf.Max(0f, KeyboardElevationSpeed) * dt);
            }
        }

        private void HandleMouseButton(InputEventMouseButton mouseButton)
        {
            if (mouseButton.ButtonIndex == MouseButton.Left)
            {
                if (mouseButton.Pressed)
                {
                    _isLeftDragging = true;
                }
                else
                {
                    _isLeftDragging = false;
                    if (_isDragCharging)
                    {
                        _isDragCharging = false;
                        ReleaseShot();
                    }
                }
            }
            else if (mouseButton.ButtonIndex == MouseButton.Right)
            {
                _isRightDragging = mouseButton.Pressed;
            }
        }

        private void HandleMouseMotion(InputEventMouseMotion mouseMotion)
        {
            if (IsCharging && _isLeftDragging)
            {
                _isDragCharging = true;
                SetChargePower(NormalizedPower + (mouseMotion.Relative.Y * PullPowerSensitivity));
                return;
            }

            if (_isRightDragging || (_isLeftDragging && Input.IsKeyPressed(Key.Shift)))
            {
                float deltaElevationRad = -mouseMotion.Relative.Y * ElevationSensitivity;
                AddElevationDegrees(Mathf.RadToDeg(deltaElevationRad));
                return;
            }

            if (_isLeftDragging)
            {
                AddYaw(mouseMotion.Relative.X * YawSensitivity);
            }
        }

        private void HandleScreenTouch(InputEventScreenTouch screenTouch)
        {
            if (screenTouch.Pressed)
            {
                if (_activeTouchIndex == -1)
                {
                    _activeTouchIndex = screenTouch.Index;
                }
            }
            else if (screenTouch.Index == _activeTouchIndex)
            {
                _activeTouchIndex = -1;
                if (_isDragCharging)
                {
                    _isDragCharging = false;
                    ReleaseShot();
                }
            }
        }

        private void HandleScreenDrag(InputEventScreenDrag screenDrag)
        {
            if (screenDrag.Index != _activeTouchIndex)
            {
                return;
            }

            if (IsCharging)
            {
                _isDragCharging = true;
                SetChargePower(NormalizedPower + (screenDrag.Relative.Y * PullPowerSensitivity));
                return;
            }

            AddYaw(screenDrag.Relative.X * YawSensitivity);
        }

        private void HandleKeyEvent(InputEventKey keyEvent)
        {
            if (keyEvent.Echo)
            {
                return;
            }

            if (keyEvent.Keycode == Key.Space)
            {
                if (keyEvent.Pressed)
                {
                    BeginCharge();
                    if (IsCharging)
                    {
                        _isKeyboardCharging = true;
                    }
                }
                else if (_isKeyboardCharging)
                {
                    _isKeyboardCharging = false;
                    ReleaseShot();
                }
            }
            else if (keyEvent.Keycode == Key.Escape && keyEvent.Pressed && IsCharging)
            {
                CancelCharge();
            }
        }

        private void UpdateCueVisual()
        {
            if (TableManager == null || !TableManager.CanShoot)
            {
                SetCueVisibility(false);
                return;
            }

            SetCueVisibility(true);

            // Match PhysicsSolver orthonormal cue frame:
            // F_h   = (cos(yaw), 0, sin(yaw))
            // Right = (-sin(yaw), 0, cos(yaw))
            // D     = cos(elev) * F_h - sin(elev) * UnitY  (stroke direction, pointing downward into cue ball)
            // Up    = sin(elev) * F_h + cos(elev) * UnitY
            float cosYaw = Mathf.Cos(Yaw);
            float sinYaw = Mathf.Sin(Yaw);
            float cosElev = Mathf.Cos(Elevation);
            float sinElev = Mathf.Sin(Elevation);

            Vector3 right = new Vector3(-sinYaw, 0f, cosYaw);
            Vector3 cueDir = new Vector3(cosElev * cosYaw, -sinElev, cosElev * sinYaw);
            Vector3 cueUp = new Vector3(sinElev * cosYaw, cosElev, sinElev * sinYaw);

            // In Godot, local -Z is forward (stroke direction D), so local +Z is -D (behind and above cue ball).
            Basis orientation = new Basis(right, cueUp, -cueDir).Orthonormalized();

            Vector3 cueBallPos = TableManager.GetCueBallWorldPosition();
            float pullback = TableSpec.BallRadius + (NormalizedPower * Mathf.Max(0f, MaxPullbackDistance));
            Vector3 tipShift = (right * TipOffset.X) + (cueUp * TipOffset.Y);
            Vector3 visualPos = cueBallPos + tipShift - (cueDir * pullback);

            Node3D target = CueStickVisual ?? this;
            target.GlobalTransform = new Transform3D(orientation, visualPos);
        }

        private void SetCueVisibility(bool visible)
        {
            Node3D target = CueStickVisual ?? this;
            if (target.Visible != visible)
            {
                target.Visible = visible;
            }
        }

        private float GetMaxTipOffsetMeters()
        {
            return Mathf.Max(0f, MaxTipOffsetFraction) * TableSpec.BallRadius;
        }

        private void ResetChargeState()
        {
            IsCharging = false;
            _isKeyboardCharging = false;
            _isDragCharging = false;

            if (!Mathf.IsZeroApprox(NormalizedPower))
            {
                NormalizedPower = 0f;
                EmitSignal(SignalName.PowerChanged, NormalizedPower);
            }
        }

        private void ResetInputTracking()
        {
            _isLeftDragging = false;
            _isRightDragging = false;
            _isKeyboardCharging = false;
            _isDragCharging = false;
            _activeTouchIndex = -1;
        }
    }
}
