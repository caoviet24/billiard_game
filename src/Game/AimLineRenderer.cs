using System;
using Godot;
using Billiards.Physics;
using SysVec3 = System.Numerics.Vector3;

namespace Billiards.Game
{
    public enum AimAssistLevel
    {
        Level1Full = 1,
        Level2CueFull = 2,
        Level3CueTwoThirds = 3,
        Level4CueOneThird = 4,
        Level5Minimal = 5
    }

    /// <summary>
    /// Renders a real-time 3D aiming trajectory preview (including Masse curves, Jump Shot arcs,
    /// and Level 1 struck object-ball trajectory + ghost-ball impact ring) using <see cref="ShotPredictor"/>
    /// and a single <see cref="ImmediateMesh"/> rebuilt only when dirty.
    /// </summary>
    public partial class AimLineRenderer : Node3D
    {
        private const int ImpactRingSegments = 24;

        [Export]
        public TableManager? TableManager { get; set; }

        [Export]
        public CueController? CueController { get; set; }

        [Export]
        public bool IsAimAssistEnabled { get; set; } = true;

        [Export]
        public AimAssistLevel AssistLevel { get; set; } = AimAssistLevel.Level1Full;

        [Export]
        public float DefaultPreviewPowerFraction { get; set; } = 0.55f;

        [Export]
        public Color LineColor { get; set; } = new Color(0.35f, 0.92f, 1.0f, 0.9f);

        [Export]
        public Color ObjectBallLineColor { get; set; } = new Color(1.0f, 0.82f, 0.25f, 0.95f);

        [Signal]
        public delegate void AimAssistLevelChangedEventHandler(int level);

        private readonly ShotPredictor _predictor = new ShotPredictor();
        private ImmediateMesh? _immediateMesh;
        private MeshInstance3D? _lineMeshInstance;
        private StandardMaterial3D? _cueLineMaterial;
        private StandardMaterial3D? _objectLineMaterial;
        private bool _wasHidden = true;
        private bool _forceRedraw = true;

        public override void _Ready()
        {
            _immediateMesh = new ImmediateMesh();
            _cueLineMaterial = CreateLineMaterial(LineColor);
            _objectLineMaterial = CreateLineMaterial(ObjectBallLineColor);

            _lineMeshInstance = new MeshInstance3D
            {
                Name = "AimLineMesh",
                Mesh = _immediateMesh,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Visible = false
            };

            AddChild(_lineMeshInstance);
            _wasHidden = true;
            _forceRedraw = true;
        }

        public void SetAimAssistEnabled(bool enabled)
        {
            IsAimAssistEnabled = enabled;
            if (!enabled)
            {
                HideLine();
            }
            else
            {
                _forceRedraw = true;
                _predictor.Invalidate();
            }
        }

        public void SetAimAssistLevel(AimAssistLevel level)
        {
            SetAimAssistLevelInt((int)level);
        }

        public void SetAimAssistLevelInt(int level)
        {
            int clamped = Mathf.Clamp(level, (int)AimAssistLevel.Level1Full, (int)AimAssistLevel.Level5Minimal);
            AimAssistLevel nextLevel = (AimAssistLevel)clamped;

            if (AssistLevel == nextLevel)
            {
                return;
            }

            AssistLevel = nextLevel;
            _forceRedraw = true;
            EmitSignal(SignalName.AimAssistLevelChanged, clamped);
        }

        public override void _Process(double delta)
        {
            if (_lineMeshInstance == null || _immediateMesh == null || _cueLineMaterial == null || _objectLineMaterial == null)
            {
                return;
            }

            if (!IsAimAssistEnabled || TableManager == null || CueController == null || !TableManager.CanShoot)
            {
                HideLine();
                return;
            }

            float previewSeconds = Mathf.Max(0.1f, CueController.CurrentCue.AimPreviewSeconds);
            _predictor.MaxSimulationTime = previewSeconds;

            float previewPower = CueController.IsCharging && CueController.StrokePower > 0.01f
                ? CueController.StrokePower
                : Mathf.Max(0f, CueController.MaxStrokePower) * Mathf.Clamp(DefaultPreviewPowerFraction, 0.05f, 1f);

            ReadOnlySpan<SysVec3> cuePoints = _predictor.Predict(
                TableManager.Balls,
                CueController.Yaw,
                CueController.Elevation,
                CueController.TipOffset.X,
                CueController.TipOffset.Y,
                previewPower,
                CueController.CurrentCue);

            if (_predictor.LastCallWasCacheHit && !_wasHidden && !_forceRedraw)
            {
                return;
            }

            _forceRedraw = false;
            RebuildMesh(cuePoints);
        }

        private void RebuildMesh(ReadOnlySpan<SysVec3> cuePoints)
        {
            if (_immediateMesh == null || _lineMeshInstance == null || _cueLineMaterial == null || _objectLineMaterial == null)
            {
                return;
            }

            _immediateMesh.ClearSurfaces();

            if (cuePoints.Length < 2)
            {
                HideLine();
                return;
            }

            _cueLineMaterial.AlbedoColor = LineColor;
            _objectLineMaterial.AlbedoColor = ObjectBallLineColor;

            if (TableManager != null && TableManager.IsInsideTree())
            {
                _lineMeshInstance.GlobalTransform = TableManager.GlobalTransform;
            }

            float cueFraction = GetCueLengthFraction(AssistLevel);
            DrawTruncatedLineStrip(_immediateMesh, _cueLineMaterial, cuePoints, cueFraction);

            if (AssistLevel == AimAssistLevel.Level1Full && _predictor.FirstHitBallIndex >= 0)
            {
                ReadOnlySpan<SysVec3> objPoints = _predictor.ObjectBallPoints;
                if (objPoints.Length >= 2)
                {
                    DrawFullLineStrip(_immediateMesh, _objectLineMaterial, objPoints);
                }

                DrawImpactRing(_immediateMesh, _objectLineMaterial, _predictor.ImpactPoint, TableSpec.BallRadius);
            }

            _lineMeshInstance.Visible = true;
            _wasHidden = false;
        }

        private static float GetCueLengthFraction(AimAssistLevel level)
        {
            return level switch
            {
                AimAssistLevel.Level1Full => 1.0f,
                AimAssistLevel.Level2CueFull => 1.0f,
                AimAssistLevel.Level3CueTwoThirds => 0.667f,
                AimAssistLevel.Level4CueOneThird => 0.333f,
                AimAssistLevel.Level5Minimal => 0.15f,
                _ => 1.0f
            };
        }

        private static void DrawFullLineStrip(ImmediateMesh mesh, Material material, ReadOnlySpan<SysVec3> points)
        {
            mesh.SurfaceBegin(Mesh.PrimitiveType.LineStrip, material);
            for (int i = 0; i < points.Length; i++)
            {
                SysVec3 p = points[i];
                mesh.SurfaceAddVertex(new Vector3(p.X, p.Y, p.Z));
            }
            mesh.SurfaceEnd();
        }

        private static void DrawTruncatedLineStrip(ImmediateMesh mesh, Material material, ReadOnlySpan<SysVec3> points, float fraction)
        {
            if (fraction >= 0.999f)
            {
                DrawFullLineStrip(mesh, material, points);
                return;
            }

            float totalLength = 0f;
            for (int i = 1; i < points.Length; i++)
            {
                totalLength += SysVec3.Distance(points[i - 1], points[i]);
            }

            if (totalLength <= 1e-5f)
            {
                return;
            }

            float targetLength = totalLength * Mathf.Clamp(fraction, 0.01f, 1f);
            float accumulated = 0f;

            mesh.SurfaceBegin(Mesh.PrimitiveType.LineStrip, material);
            SysVec3 first = points[0];
            mesh.SurfaceAddVertex(new Vector3(first.X, first.Y, first.Z));

            for (int i = 1; i < points.Length; i++)
            {
                SysVec3 prev = points[i - 1];
                SysVec3 curr = points[i];
                float segLen = SysVec3.Distance(prev, curr);

                if (accumulated + segLen >= targetLength)
                {
                    float t = segLen > 1e-6f ? (targetLength - accumulated) / segLen : 0f;
                    SysVec3 endPt = SysVec3.Lerp(prev, curr, Mathf.Clamp(t, 0f, 1f));
                    mesh.SurfaceAddVertex(new Vector3(endPt.X, endPt.Y, endPt.Z));
                    break;
                }

                mesh.SurfaceAddVertex(new Vector3(curr.X, curr.Y, curr.Z));
                accumulated += segLen;
            }

            mesh.SurfaceEnd();
        }

        private static void DrawImpactRing(ImmediateMesh mesh, Material material, SysVec3 center, float radius)
        {
            mesh.SurfaceBegin(Mesh.PrimitiveType.LineStrip, material);
            for (int i = 0; i <= ImpactRingSegments; i++)
            {
                float angle = (i / (float)ImpactRingSegments) * Mathf.Tau;
                float x = center.X + (Mathf.Cos(angle) * radius);
                float z = center.Z + (Mathf.Sin(angle) * radius);
                mesh.SurfaceAddVertex(new Vector3(x, center.Y, z));
            }
            mesh.SurfaceEnd();
        }

        private static StandardMaterial3D CreateLineMaterial(Color color)
        {
            return new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                NoDepthTest = false,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = color
            };
        }

        private void HideLine()
        {
            if (_lineMeshInstance != null && _lineMeshInstance.Visible)
            {
                _lineMeshInstance.Visible = false;
            }

            _wasHidden = true;
        }
    }
}
