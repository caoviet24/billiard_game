using System;
using Godot;
using Billiards.Physics;
using SysVec3 = System.Numerics.Vector3;
using GodotVec3 = Godot.Vector3;

namespace Billiards.Game
{
    /// <summary>
    /// Godot Node3D bridge between the pure C# <see cref="PhysicsSolver"/> and the 16 ball visuals.
    /// Does not use RigidBody3D; drives MeshInstance3D transforms directly from <see cref="BallState"/>.
    /// </summary>
    public partial class TableManager : Node3D
    {
        public const int BallCount = 16;

        private const float RackClearance = 0.0005f;
        private const float PlacementBallClearance = 0.002f;
        private const float PlacementRingY = 0.004f;
        private const float PlacementSpiralStep = 0.015f;
        private const int PlacementSpiralAngles = 16;
        private const float DropDuration = 0.30f;
        private const float DropEndY = -0.075f;
        private const float DropEndScale = 0.72f;
        private const float MaxVisualDt = 0.1f;
        private const float AngularEpsilonSq = 1e-10f;
        private const float Sqrt3Half = 0.8660254037844386f;

        private static readonly Color[] BallFallbackColors = new Color[BallCount]
        {
            new Color(0.97f, 0.96f, 0.93f, 1f), // 0: Cue ball (ivory)
            new Color(0.95f, 0.76f, 0.10f, 1f), // 1: Yellow
            new Color(0.09f, 0.35f, 0.72f, 1f), // 2: Blue
            new Color(0.84f, 0.16f, 0.16f, 1f), // 3: Red
            new Color(0.36f, 0.18f, 0.57f, 1f), // 4: Purple
            new Color(0.94f, 0.42f, 0.10f, 1f), // 5: Orange
            new Color(0.07f, 0.44f, 0.23f, 1f), // 6: Green
            new Color(0.49f, 0.12f, 0.15f, 1f), // 7: Maroon
            new Color(0.09f, 0.09f, 0.11f, 1f), // 8: Black
            new Color(0.95f, 0.76f, 0.10f, 1f), // 9: Yellow stripe
            new Color(0.09f, 0.35f, 0.72f, 1f), // 10: Blue stripe
            new Color(0.84f, 0.16f, 0.16f, 1f), // 11: Red stripe
            new Color(0.36f, 0.18f, 0.57f, 1f), // 12: Purple stripe
            new Color(0.94f, 0.42f, 0.10f, 1f), // 13: Orange stripe
            new Color(0.07f, 0.44f, 0.23f, 1f), // 14: Green stripe
            new Color(0.49f, 0.12f, 0.15f, 1f)  // 15: Maroon stripe
        };

        private readonly BallState[] _balls = new BallState[BallCount];
        private readonly MeshInstance3D[] _ballMeshes = new MeshInstance3D[BallCount];
        private readonly Quaternion[] _ballRotations = new Quaternion[BallCount];
        private readonly bool[] _wasPocketed = new bool[BallCount];
        private readonly bool[] _isDropping = new bool[BallCount];
        private readonly float[] _dropProgress = new float[BallCount];
        private readonly GodotVec3[] _dropStartPos = new GodotVec3[BallCount];
        private readonly GodotVec3[] _dropPocketPos = new GodotVec3[BallCount];
        private readonly PhysicsSolver _solver = new PhysicsSolver();

        private MeshInstance3D? _placementRing;
        private bool _wasSimulationActive;
        private bool _anyBallDropping;
        private bool _isMousePlacing;
        private int _placementTouchIndex = -1;

        /// <summary>
        /// Optional path to a container node holding 16 MeshInstance3D ball children.
        /// If omitted or incomplete, missing ball meshes are auto-created sharing a single SphereMesh.
        /// </summary>
        [Export]
        public NodePath? BallsContainerPath { get; set; }

        [Signal]
        public delegate void ShotStartedEventHandler();

        [Signal]
        public delegate void AllBallsStoppedEventHandler();

        [Signal]
        public delegate void BallPocketedEventHandler(int ballId);

        [Signal]
        public delegate void CueBallPlacementChangedEventHandler(bool isPlacing);

        [Signal]
        public delegate void RackResetEventHandler();

        public bool IsSimulationActive => _solver.IsSimulationActive;

        public bool LastStrikeWasMiscue => _solver.LastStrikeWasMiscue;

        public bool IsPlacingCueBall { get; private set; }

        public bool CanShoot => !_solver.IsSimulationActive && !_balls[0].IsPocketed && !IsPlacingCueBall;

        public ReadOnlySpan<BallState> Balls => _balls;

        public BallState CueBallState => _balls[0];

        public override void _Ready()
        {
            BindOrCreateBallMeshes();
            CreatePlacementIndicator();
            ResetRack();
        }

        public override void _UnhandledInput(InputEvent @event)
        {
            if (!IsPlacingCueBall)
            {
                return;
            }

            switch (@event)
            {
                case InputEventMouseButton mouseButton:
                    if (mouseButton.ButtonIndex == MouseButton.Left)
                    {
                        _isMousePlacing = mouseButton.Pressed;
                        if (mouseButton.Pressed)
                        {
                            TryPlaceFromScreenPosition(mouseButton.Position);
                        }
                    }
                    break;

                case InputEventMouseMotion mouseMotion:
                    if (_isMousePlacing)
                    {
                        TryPlaceFromScreenPosition(mouseMotion.Position);
                    }
                    break;

                case InputEventScreenTouch screenTouch:
                    if (screenTouch.Pressed)
                    {
                        if (_placementTouchIndex == -1)
                        {
                            _placementTouchIndex = screenTouch.Index;
                            TryPlaceFromScreenPosition(screenTouch.Position);
                        }
                    }
                    else if (screenTouch.Index == _placementTouchIndex)
                    {
                        _placementTouchIndex = -1;
                    }
                    break;

                case InputEventScreenDrag screenDrag:
                    if (screenDrag.Index == _placementTouchIndex)
                    {
                        TryPlaceFromScreenPosition(screenDrag.Position);
                    }
                    break;

                case InputEventKey keyEvent:
                    if (keyEvent.Pressed && !keyEvent.Echo &&
                        (keyEvent.Keycode == Key.Enter || keyEvent.Keycode == Key.KpEnter))
                    {
                        ConfirmCueBallPlacement();
                    }
                    break;
            }
        }

        public override void _PhysicsProcess(double delta)
        {
            bool solverActive = _solver.IsSimulationActive;
            if (!solverActive && !_anyBallDropping)
            {
                return;
            }

            float dt = (float)delta;
            if (dt > MaxVisualDt)
            {
                dt = MaxVisualDt;
            }

            if (solverActive)
            {
                _solver.Step(_balls, dt);

                SyncBallVisuals(dt);

                bool isActiveNow = _solver.IsSimulationActive;
                if (_wasSimulationActive && !isActiveNow)
                {
                    _wasSimulationActive = false;
                    EmitSignal(SignalName.AllBallsStopped);

                    if (_balls[0].IsPocketed)
                    {
                        BeginCueBallPlacement();
                    }
                }
                else
                {
                    _wasSimulationActive = isActiveNow;
                }
            }

            if (_anyBallDropping)
            {
                StepPocketDropAnimations(dt);
            }
        }

        /// <summary>
        /// Returns the cue ball's world-space position in Godot coordinates.
        /// </summary>
        public GodotVec3 GetCueBallWorldPosition()
        {
            MeshInstance3D? cueMesh = _ballMeshes[0];
            if (cueMesh != null && cueMesh.IsInsideTree())
            {
                return cueMesh.GlobalPosition;
            }

            GodotVec3 localPos = ToGodotVec3(_balls[0].Position);
            return IsInsideTree() ? ToGlobal(localPos) : localPos;
        }

        /// <summary>
        /// Applies a cue strike to the cue ball when the table is idle and the cue ball is not pocketed.
        /// </summary>
        public bool StrikeCueBall(float yaw, float elevation, float tipX, float tipY, float power)
        {
            return StrikeCueBall(yaw, elevation, tipX, tipY, power, TableSpec.CueMass, TableSpec.CueTipRestitution);
        }

        /// <summary>
        /// Applies a cue strike with explicit cue mass and tip restitution to the cue ball
        /// when the table is idle and the cue ball is not pocketed.
        /// </summary>
        public bool StrikeCueBall(float yaw, float elevation, float tipX, float tipY, float power, float cueMass, float tipRestitution)
        {
            if (!CanShoot || float.IsNaN(power) || float.IsInfinity(power) || power <= 0f)
            {
                return false;
            }

            _solver.ApplyCueStrike(ref _balls[0], yaw, elevation, tipX, tipY, power, cueMass, tipRestitution);
            _wasSimulationActive = _solver.IsSimulationActive;
            EmitSignal(SignalName.ShotStarted);
            return true;
        }

        /// <summary>
        /// Applies a cue strike using full <see cref="CueSpec"/> parameters (PowerFactor, SpinFactor, DeflectionFactor)
        /// when the table is idle and the cue ball is not pocketed.
        /// </summary>
        public bool StrikeCueBall(float yaw, float elevation, float tipX, float tipY, float power, CueSpec cue)
        {
            if (!CanShoot || float.IsNaN(power) || float.IsInfinity(power) || power <= 0f)
            {
                return false;
            }

            _solver.ApplyCueStrike(ref _balls[0], yaw, elevation, tipX, tipY, power, cue);
            _wasSimulationActive = _solver.IsSimulationActive;
            EmitSignal(SignalName.ShotStarted);
            return true;
        }

        /// <summary>
        /// Checks whether a table-local position is valid for placing the cue ball:
        /// inside the playable rail bounds, outside all 6 pockets, and non-overlapping with object balls.
        /// </summary>
        public bool IsValidCueBallPosition(GodotVec3 pos)
        {
            if (float.IsNaN(pos.X) || float.IsInfinity(pos.X) ||
                float.IsNaN(pos.Z) || float.IsInfinity(pos.Z))
            {
                return false;
            }

            const float minX = TableSpec.RailMinX + TableSpec.BallRadius;
            const float maxX = TableSpec.RailMaxX - TableSpec.BallRadius;
            const float minZ = TableSpec.RailMinZ + TableSpec.BallRadius;
            const float maxZ = TableSpec.RailMaxZ - TableSpec.BallRadius;

            if (pos.X < minX || pos.X > maxX || pos.Z < minZ || pos.Z > maxZ)
            {
                return false;
            }

            TableSpec.Pocket[] pockets = TableSpec.Pockets;
            for (int p = 0; p < TableSpec.PocketCount; p++)
            {
                SysVec3 pPos = pockets[p].Position;
                float dx = pos.X - pPos.X;
                float dz = pos.Z - pPos.Z;
                float rad = pockets[p].Radius;
                if ((dx * dx) + (dz * dz) <= rad * rad)
                {
                    return false;
                }
            }

            const float minBallDist = TableSpec.BallDiameter + PlacementBallClearance;
            const float minBallDistSq = minBallDist * minBallDist;

            for (int i = 1; i < BallCount; i++)
            {
                if (_balls[i].IsPocketed)
                {
                    continue;
                }

                float dx = pos.X - _balls[i].Position.X;
                float dz = pos.Z - _balls[i].Position.Z;
                if ((dx * dx) + (dz * dz) < minBallDistSq)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Attempts to move the cue ball to a world-space position during Ball-in-Hand placement.
        /// Clamps (X, Z) inside playable rail bounds and validates pocket/object-ball clearance.
        /// </summary>
        public bool TryMoveCueBall(GodotVec3 worldPos)
        {
            if (float.IsNaN(worldPos.X) || float.IsInfinity(worldPos.X) ||
                float.IsNaN(worldPos.Z) || float.IsInfinity(worldPos.Z))
            {
                return false;
            }

            GodotVec3 localPos = IsInsideTree() ? ToLocal(worldPos) : worldPos;

            const float minX = TableSpec.RailMinX + TableSpec.BallRadius;
            const float maxX = TableSpec.RailMaxX - TableSpec.BallRadius;
            const float minZ = TableSpec.RailMinZ + TableSpec.BallRadius;
            const float maxZ = TableSpec.RailMaxZ - TableSpec.BallRadius;

            float clampedX = Mathf.Clamp(localPos.X, minX, maxX);
            float clampedZ = Mathf.Clamp(localPos.Z, minZ, maxZ);
            GodotVec3 candidate = new GodotVec3(clampedX, TableSpec.BallRadius, clampedZ);

            if (!IsValidCueBallPosition(candidate))
            {
                return false;
            }

            _balls[0].Position = new SysVec3(candidate.X, candidate.Y, candidate.Z);
            _balls[0].Velocity = SysVec3.Zero;
            _balls[0].AngularVelocity = SysVec3.Zero;
            _balls[0].MotionState = BallMotionState.Standing;
            _balls[0].IsPocketed = false;

            MeshInstance3D? cueMesh = _ballMeshes[0];
            if (cueMesh != null)
            {
                cueMesh.Position = candidate;
            }

            if (_placementRing != null)
            {
                _placementRing.Position = new GodotVec3(candidate.X, PlacementRingY, candidate.Z);
            }

            return true;
        }

        /// <summary>
        /// Confirms the current cue ball position and exits Ball-in-Hand placement mode.
        /// </summary>
        public bool ConfirmCueBallPlacement()
        {
            if (!IsPlacingCueBall)
            {
                return false;
            }

            if (!IsValidCueBallPosition(ToGodotVec3(_balls[0].Position)))
            {
                return false;
            }

            IsPlacingCueBall = false;
            _isMousePlacing = false;
            _placementTouchIndex = -1;

            if (_placementRing != null)
            {
                _placementRing.Visible = false;
            }

            EmitSignal(SignalName.CueBallPlacementChanged, false);
            return true;
        }

        /// <summary>
        /// Places the cue ball on the head spot and racks the 15 object balls in a 5-row triangle
        /// starting at the foot spot with small inter-ball clearance.
        /// </summary>
        public void ResetRack()
        {
            bool wasPlacing = IsPlacingCueBall;
            IsPlacingCueBall = false;
            _isMousePlacing = false;
            _placementTouchIndex = -1;

            if (_placementRing != null)
            {
                _placementRing.Visible = false;
            }

            const float y = TableSpec.BallRadius;

            // Cue ball at head spot: (-HalfLength / 2, R, 0)
            _balls[0] = BallState.Create(0, new SysVec3(-TableSpec.HalfLength * 0.5f, y, 0f));

            // 15 object balls in standard 5-row equilateral triangle starting at (+HalfLength / 2, R, 0)
            float spacing = TableSpec.BallDiameter + RackClearance;
            float rowStepX = spacing * Sqrt3Half;
            float apexX = TableSpec.HalfLength * 0.5f;

            int ballIndex = 1;
            for (int row = 0; row < 5; row++)
            {
                float x = apexX + (row * rowStepX);
                float zStart = -row * spacing * 0.5f;

                for (int col = 0; col <= row; col++)
                {
                    float z = zStart + (col * spacing);
                    _balls[ballIndex] = BallState.Create(ballIndex, new SysVec3(x, y, z));
                    ballIndex++;
                }
            }

            _solver.ResetAccumulator();
            if (_solver.IsSimulationActive)
            {
                // All balls are now Standing; a minimal step clears IsSimulationActive immediately.
                _solver.Step(_balls, PhysicsSolver.FixedDt);
            }

            _wasSimulationActive = false;
            _anyBallDropping = false;

            for (int i = 0; i < BallCount; i++)
            {
                _ballRotations[i] = Quaternion.Identity;
                _wasPocketed[i] = false;
                _isDropping[i] = false;
                _dropProgress[i] = 0f;

                MeshInstance3D? mesh = _ballMeshes[i];
                if (mesh != null)
                {
                    mesh.Position = ToGodotVec3(_balls[i].Position);
                    mesh.Quaternion = Quaternion.Identity;
                    mesh.Scale = GodotVec3.One;
                    mesh.Visible = true;
                }
            }

            if (wasPlacing)
            {
                EmitSignal(SignalName.CueBallPlacementChanged, false);
            }

            EmitSignal(SignalName.RackReset);
        }

        private void BindOrCreateBallMeshes()
        {
            Node container = this;
            if (BallsContainerPath != null && !BallsContainerPath.IsEmpty)
            {
                Node? resolved = GetNodeOrNull<Node>(BallsContainerPath);
                if (resolved != null)
                {
                    container = resolved;
                }
            }

            int boundCount = 0;
            int childCount = container.GetChildCount();
            for (int i = 0; i < childCount && boundCount < BallCount; i++)
            {
                if (container.GetChild(i) is MeshInstance3D existingMesh)
                {
                    _ballMeshes[boundCount] = existingMesh;
                    boundCount++;
                }
            }

            if (boundCount < BallCount)
            {
                SphereMesh sharedSphere = new SphereMesh
                {
                    Radius = TableSpec.BallRadius,
                    Height = TableSpec.BallDiameter,
                    RadialSegments = 32,
                    Rings = 16
                };

                for (int i = boundCount; i < BallCount; i++)
                {
                    MeshInstance3D meshInstance = new MeshInstance3D
                    {
                        Name = i == 0 ? "CueBall" : $"Ball_{i}",
                        Mesh = sharedSphere
                    };

                    container.AddChild(meshInstance);
                    _ballMeshes[i] = meshInstance;
                }
            }

            ApplyBallMaterials();
        }

        private void ApplyBallMaterials()
        {
            for (int i = 0; i < BallCount; i++)
            {
                MeshInstance3D? mesh = _ballMeshes[i];
                if (mesh == null)
                {
                    continue;
                }

                StandardMaterial3D material = new StandardMaterial3D
                {
                    Roughness = 0.12f,
                    Metallic = 0.04f,
                    ClearcoatEnabled = true,
                    Clearcoat = 0.85f,
                    ClearcoatRoughness = 0.08f
                };

                string texturePath = $"res://assets/textures/balls/ball_{i}.png";
                if (ResourceLoader.Exists(texturePath))
                {
                    Texture2D? texture = GD.Load<Texture2D>(texturePath);
                    if (texture != null)
                    {
                        material.AlbedoTexture = texture;
                        material.AlbedoColor = Colors.White;
                    }
                    else
                    {
                        material.AlbedoColor = BallFallbackColors[i];
                    }
                }
                else
                {
                    material.AlbedoColor = BallFallbackColors[i];
                }

                mesh.MaterialOverride = material;
            }
        }

        private void SyncBallVisuals(float dt)
        {
            for (int i = 0; i < BallCount; i++)
            {
                ref readonly BallState ball = ref _balls[i];
                MeshInstance3D? mesh = _ballMeshes[i];

                if (ball.IsPocketed)
                {
                    if (!_wasPocketed[i])
                    {
                        _wasPocketed[i] = true;
                        GodotVec3 pocketPos = FindNearestPocketPosition(ball.Position);
                        _isDropping[i] = true;
                        _dropProgress[i] = 0f;
                        _dropStartPos[i] = mesh != null
                            ? mesh.Position
                            : new GodotVec3(pocketPos.X, TableSpec.BallRadius, pocketPos.Z);
                        _dropPocketPos[i] = pocketPos;
                        _anyBallDropping = true;

                        EmitSignal(SignalName.BallPocketed, ball.Id);
                    }

                    continue;
                }

                if (mesh == null)
                {
                    continue;
                }

                mesh.Position = new GodotVec3(ball.Position.X, ball.Position.Y, ball.Position.Z);

                SysVec3 omega = ball.AngularVelocity;
                float omegaLenSq = omega.LengthSquared();
                if (omegaLenSq > AngularEpsilonSq)
                {
                    float omegaMag = MathF.Sqrt(omegaLenSq);
                    float angle = omegaMag * dt;
                    float invMag = 1f / omegaMag;
                    GodotVec3 axis = new GodotVec3(omega.X * invMag, omega.Y * invMag, omega.Z * invMag);
                    Quaternion deltaQ = new Quaternion(axis, angle);
                    _ballRotations[i] = (deltaQ * _ballRotations[i]).Normalized();
                    mesh.Quaternion = _ballRotations[i];
                }
            }
        }

        private void CreatePlacementIndicator()
        {
            StandardMaterial3D ringMat = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.20f, 0.92f, 0.72f, 0.85f),
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha
            };

            TorusMesh ringMesh = new TorusMesh
            {
                InnerRadius = TableSpec.BallRadius * 1.15f,
                OuterRadius = TableSpec.BallRadius * 1.55f,
                Rings = 24,
                RingSegments = 12,
                Material = ringMat
            };

            _placementRing = new MeshInstance3D
            {
                Name = "CueBallPlacementRing",
                Mesh = ringMesh,
                Scale = new GodotVec3(1f, 0.25f, 1f),
                Visible = false
            };

            AddChild(_placementRing);
        }

        private void BeginCueBallPlacement()
        {
            GodotVec3 spot = FindValidPlacementSpot(new GodotVec3(0f, TableSpec.BallRadius, 0f));

            _balls[0] = BallState.Create(0, new SysVec3(spot.X, TableSpec.BallRadius, spot.Z));
            _wasPocketed[0] = false;
            _isDropping[0] = false;
            _dropProgress[0] = 0f;
            _ballRotations[0] = Quaternion.Identity;

            bool anyStillDropping = false;
            for (int i = 1; i < BallCount; i++)
            {
                if (_isDropping[i])
                {
                    anyStillDropping = true;
                    break;
                }
            }
            _anyBallDropping = anyStillDropping;

            MeshInstance3D? cueMesh = _ballMeshes[0];
            if (cueMesh != null)
            {
                cueMesh.Position = spot;
                cueMesh.Quaternion = Quaternion.Identity;
                cueMesh.Scale = GodotVec3.One;
                cueMesh.Visible = true;
            }

            IsPlacingCueBall = true;
            _isMousePlacing = false;
            _placementTouchIndex = -1;

            if (_placementRing != null)
            {
                _placementRing.Position = new GodotVec3(spot.X, PlacementRingY, spot.Z);
                _placementRing.Visible = true;
            }

            EmitSignal(SignalName.CueBallPlacementChanged, true);
        }

        private GodotVec3 FindValidPlacementSpot(GodotVec3 preferred)
        {
            if (IsValidCueBallPosition(preferred))
            {
                return preferred;
            }

            float maxRadius = TableSpec.HalfLength;
            float angleStep = Mathf.Tau / PlacementSpiralAngles;

            for (float r = PlacementSpiralStep; r <= maxRadius; r += PlacementSpiralStep)
            {
                for (int a = 0; a < PlacementSpiralAngles; a++)
                {
                    float angle = a * angleStep;
                    GodotVec3 candidate = new GodotVec3(
                        preferred.X + (MathF.Cos(angle) * r),
                        TableSpec.BallRadius,
                        preferred.Z + (MathF.Sin(angle) * r));

                    if (IsValidCueBallPosition(candidate))
                    {
                        return candidate;
                    }
                }
            }

            return preferred;
        }

        private void TryPlaceFromScreenPosition(Vector2 screenPos)
        {
            Camera3D? camera = GetViewport()?.GetCamera3D();
            if (camera == null)
            {
                return;
            }

            GodotVec3 rayOrigin = camera.ProjectRayOrigin(screenPos);
            GodotVec3 rayDir = camera.ProjectRayNormal(screenPos);
            Plane tablePlane = new Plane(GodotVec3.Up, TableSpec.BallRadius);
            GodotVec3? hit = tablePlane.IntersectsRay(rayOrigin, rayDir);

            if (hit.HasValue)
            {
                TryMoveCueBall(hit.Value);
            }
        }

        private void StepPocketDropAnimations(float dt)
        {
            bool stillDropping = false;
            float invDuration = 1f / DropDuration;

            for (int i = 0; i < BallCount; i++)
            {
                if (!_isDropping[i])
                {
                    continue;
                }

                float t = _dropProgress[i] + (dt * invDuration);
                _dropProgress[i] = t;
                MeshInstance3D? mesh = _ballMeshes[i];

                if (t >= 1f)
                {
                    _isDropping[i] = false;
                    _dropProgress[i] = 0f;

                    if (mesh != null)
                    {
                        mesh.Visible = false;
                        mesh.Scale = GodotVec3.One;
                    }
                }
                else
                {
                    stillDropping = true;
                    if (mesh != null)
                    {
                        float oneMinusT = 1f - t;
                        float xzT = 1f - (oneMinusT * oneMinusT);
                        float yT = t * t;

                        float x = Mathf.Lerp(_dropStartPos[i].X, _dropPocketPos[i].X, xzT);
                        float y = Mathf.Lerp(_dropStartPos[i].Y, DropEndY, yT);
                        float z = Mathf.Lerp(_dropStartPos[i].Z, _dropPocketPos[i].Z, xzT);
                        float s = Mathf.Lerp(1f, DropEndScale, t);

                        mesh.Position = new GodotVec3(x, y, z);
                        mesh.Scale = new GodotVec3(s, s, s);
                    }
                }
            }

            _anyBallDropping = stillDropping;
        }

        private static GodotVec3 FindNearestPocketPosition(SysVec3 ballPos)
        {
            TableSpec.Pocket[] pockets = TableSpec.Pockets;
            int bestIdx = 0;
            float bestDistSq = float.MaxValue;

            for (int p = 0; p < TableSpec.PocketCount; p++)
            {
                SysVec3 pPos = pockets[p].Position;
                float dx = ballPos.X - pPos.X;
                float dz = ballPos.Z - pPos.Z;
                float distSq = (dx * dx) + (dz * dz);
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestIdx = p;
                }
            }

            SysVec3 best = pockets[bestIdx].Position;
            return new GodotVec3(best.X, 0f, best.Z);
        }

        private static GodotVec3 ToGodotVec3(SysVec3 v)
        {
            return new GodotVec3(v.X, v.Y, v.Z);
        }
    }
}
