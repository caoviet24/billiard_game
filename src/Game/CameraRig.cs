using Godot;

namespace Billiards.Game
{
    public enum CameraViewMode
    {
        Aim = 0,
        Overview = 1,
        TopDown = 2
    }

    /// <summary>
    /// Smooth 3-mode billiards camera rig (Aim behind cue ball, 3D Overview, and Top-Down).
    /// Supports keyboard shortcuts (C to cycle, 1/2/3 direct) and HUD button cycling via <see cref="CycleViewMode"/>.
    /// </summary>
    public partial class CameraRig : Node3D
    {
        private static readonly Vector3 OverviewPosition = new Vector3(0f, 2.2f, 1.9f);
        private static readonly Vector3 TopDownPosition = new Vector3(0f, 2.85f, 0.001f);

        [Export]
        public TableManager? TableManager { get; set; }

        [Export]
        public CueController? CueController { get; set; }

        [Export]
        public Camera3D? Camera { get; set; }

        [Export]
        public CameraViewMode InitialMode { get; set; } = CameraViewMode.Overview;

        [Export]
        public float TransitionSpeed { get; set; } = 8.0f;

        [Export]
        public float AimBackDistance { get; set; } = 0.82f;

        [Export]
        public float AimHeight { get; set; } = 0.30f;

        [Export]
        public float AimLookAhead { get; set; } = 0.90f;

        public CameraViewMode CurrentMode { get; private set; } = CameraViewMode.Overview;

        [Signal]
        public delegate void ViewModeChangedEventHandler(string modeLabel);

        public override void _Ready()
        {
            CurrentMode = InitialMode;
            SnapToTargetPose();
            EmitSignal(SignalName.ViewModeChanged, GetModeLabel());
        }

        public override void _UnhandledInput(InputEvent @event)
        {
            if (@event is not InputEventKey keyEvent || !keyEvent.Pressed || keyEvent.Echo)
            {
                return;
            }

            switch (keyEvent.Keycode)
            {
                case Key.C:
                    CycleViewMode();
                    break;

                case Key.Key1:
                    SetViewMode(CameraViewMode.Aim);
                    break;

                case Key.Key2:
                    SetViewMode(CameraViewMode.Overview);
                    break;

                case Key.Key3:
                    SetViewMode(CameraViewMode.TopDown);
                    break;
            }
        }

        public override void _Process(double delta)
        {
            if (Camera == null)
            {
                return;
            }

            ComputeTargetPose(out Vector3 targetPos, out Basis targetBasis);

            float speed = Mathf.Max(0.01f, TransitionSpeed);
            float weight = 1f - Mathf.Exp(-speed * (float)delta);

            Camera.GlobalPosition = Camera.GlobalPosition.Lerp(targetPos, weight);

            Quaternion currentQ = Camera.GlobalBasis.Orthonormalized().GetRotationQuaternion();
            Quaternion targetQ = targetBasis.GetRotationQuaternion();
            Quaternion blendedQ = currentQ.Slerp(targetQ, weight).Normalized();
            Camera.GlobalBasis = new Basis(blendedQ);
        }

        /// <summary>
        /// Cycles camera views in order: Overview -> Aim -> TopDown -> Overview.
        /// </summary>
        public void CycleViewMode()
        {
            CameraViewMode next = CurrentMode switch
            {
                CameraViewMode.Overview => CameraViewMode.Aim,
                CameraViewMode.Aim => CameraViewMode.TopDown,
                _ => CameraViewMode.Overview
            };

            SetViewMode(next);
        }

        public void SetViewMode(CameraViewMode mode)
        {
            if (CurrentMode == mode)
            {
                return;
            }

            CurrentMode = mode;
            EmitSignal(SignalName.ViewModeChanged, GetModeLabel());
        }

        public string GetModeLabel()
        {
            return CurrentMode switch
            {
                CameraViewMode.Aim => "Góc nhìn: Ngắm cơ",
                CameraViewMode.Overview => "Góc nhìn: Toàn cảnh",
                CameraViewMode.TopDown => "Góc nhìn: Trên xuống",
                _ => "Góc nhìn: Toàn cảnh"
            };
        }

        private void SnapToTargetPose()
        {
            if (Camera == null)
            {
                return;
            }

            ComputeTargetPose(out Vector3 targetPos, out Basis targetBasis);
            Camera.GlobalPosition = targetPos;
            Camera.GlobalBasis = targetBasis;
        }

        private void ComputeTargetPose(out Vector3 targetPos, out Basis targetBasis)
        {
            Vector3 targetLookAt;
            Vector3 upVec;

            switch (CurrentMode)
            {
                case CameraViewMode.Aim:
                {
                    Vector3 cuePos = TableManager != null
                        ? TableManager.GetCueBallWorldPosition()
                        : Vector3.Zero;

                    float yaw = CueController != null ? CueController.Yaw : 0f;
                    float elevation = CueController != null ? CueController.Elevation : 0f;
                    Vector3 forward = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw));

                    bool pullBackForAction = TableManager != null
                        && (TableManager.IsSimulationActive || TableManager.IsPlacingCueBall);

                    float backDist = pullBackForAction
                        ? AimBackDistance * 1.45f
                        : AimBackDistance;

                    float height = pullBackForAction
                        ? AimHeight * 2.4f
                        : AimHeight + (0.35f * Mathf.Sin(elevation));

                    targetPos = cuePos - (forward * backDist) + new Vector3(0f, height, 0f);
                    targetLookAt = cuePos + (forward * AimLookAhead);
                    upVec = Vector3.Up;
                    break;
                }

                case CameraViewMode.TopDown:
                {
                    targetPos = TopDownPosition;
                    targetLookAt = Vector3.Zero;
                    // Use Vector3.Forward (0, 0, -1) so table length (X) runs horizontally with zero gimbal singularity.
                    upVec = Vector3.Forward;
                    break;
                }

                default: // CameraViewMode.Overview
                {
                    targetPos = OverviewPosition;
                    targetLookAt = Vector3.Zero;
                    upVec = Vector3.Up;
                    break;
                }
            }

            Vector3 lookDir = targetLookAt - targetPos;
            if (lookDir.LengthSquared() < 1e-6f)
            {
                lookDir = Vector3.Forward;
            }
            else
            {
                lookDir = lookDir.Normalized();
            }

            if (Mathf.Abs(lookDir.Dot(upVec)) > 0.999f)
            {
                upVec = Vector3.Forward;
            }

            targetBasis = Basis.LookingAt(lookDir, upVec).Orthonormalized();
        }
    }
}
