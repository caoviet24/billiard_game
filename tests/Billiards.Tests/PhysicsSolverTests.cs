using System;
using System.Numerics;
using Billiards.Physics;
using Xunit;

namespace Billiards.Tests
{
    public sealed class PhysicsSolverTests
    {
        [Fact]
        public void CenterHit_TransitionsFromSlidingToRollingAndStops()
        {
            var solver = new PhysicsSolver();
            var balls = new[]
            {
                BallState.Create(0, new Vector3(-0.9f, TableSpec.BallRadius, 0f))
            };

            // Gentle shot that transitions Sliding -> Rolling -> Standing before reaching the +X rail
            solver.ApplyCueStrike(ref balls[0], yaw: 0f, elevation: 0f, tipX: 0f, tipY: 0f, power: 0.5f);
            Assert.Equal(BallMotionState.Sliding, balls[0].MotionState);
            Assert.True(solver.IsSimulationActive);

            bool sawRolling = false;
            for (int step = 0; step < 1200 && solver.IsSimulationActive; step++)
            {
                solver.Step(balls, 0.01f);
                if (balls[0].MotionState == BallMotionState.Rolling)
                {
                    sawRolling = true;
                }
            }

            Assert.True(sawRolling, "Expected ball to transition from Sliding to Rolling.");
            Assert.False(solver.IsSimulationActive);
            Assert.Equal(BallMotionState.Standing, balls[0].MotionState);
            Assert.True(balls[0].Position.X > -0.5f, $"Expected ball to travel forward along +X, got X={balls[0].Position.X:F3}");
        }

        [Fact]
        public void FollowVsDraw_CueBallBehaviorAfterImpact()
        {
            // Follow (topspin): cue ball continues forward past impact point
            var followSolver = new PhysicsSolver();
            var followBalls = new[]
            {
                BallState.Create(0, new Vector3(-0.6f, TableSpec.BallRadius, 0f)),
                BallState.Create(1, new Vector3(-0.2f, TableSpec.BallRadius, 0f))
            };
            followSolver.ApplyCueStrike(
                ref followBalls[0],
                yaw: 0f,
                elevation: 0f,
                tipX: 0f,
                tipY: 0.65f * TableSpec.BallRadius,
                power: 2.0f);

            // Step 1.0s (enough for follow-through without waiting for object ball rail return)
            for (int i = 0; i < 100 && followSolver.IsSimulationActive; i++)
            {
                followSolver.Step(followBalls, 0.01f);
            }

            // Draw (backspin): cue ball reverses velocity (minVx < 0) and travels backward
            var drawSolver = new PhysicsSolver();
            var drawBalls = new[]
            {
                BallState.Create(0, new Vector3(-0.6f, TableSpec.BallRadius, 0f)),
                BallState.Create(1, new Vector3(-0.2f, TableSpec.BallRadius, 0f))
            };
            drawSolver.ApplyCueStrike(
                ref drawBalls[0],
                yaw: 0f,
                elevation: 0f,
                tipX: 0f,
                tipY: -0.65f * TableSpec.BallRadius,
                power: 2.0f);

            float minVx = float.MaxValue;
            for (int i = 0; i < 100 && drawSolver.IsSimulationActive; i++)
            {
                drawSolver.Step(drawBalls, 0.01f);
                if (drawBalls[0].Velocity.X < minVx)
                {
                    minVx = drawBalls[0].Velocity.X;
                }
            }

            Assert.True(followBalls[0].Position.X > -0.05f, $"Expected Follow cue ball to roll forward past impact (-0.2m), got X={followBalls[0].Position.X:F3}");
            Assert.True(minVx < -0.1f, $"Expected Draw cue ball to reverse velocity (minVx < -0.1), got {minVx:F3}");
            Assert.True(drawBalls[0].Position.X < followBalls[0].Position.X - 0.3f, "Expected Draw to finish significantly behind Follow.");
        }

        [Fact]
        public void MasseShot_ProducesStrongLateralCurve()
        {
            var solver = new PhysicsSolver();
            var balls = new[]
            {
                BallState.Create(0, new Vector3(-0.5f, TableSpec.BallRadius, 0f))
            };

            float elevation = 70f * (MathF.PI / 180f);
            solver.ApplyCueStrike(
                ref balls[0],
                yaw: 0f,
                elevation: elevation,
                tipX: 0.75f * TableSpec.BallRadius,
                tipY: 0f,
                power: 3.0f);

            float maxAbsZ = 0f;
            for (int i = 0; i < 300 && solver.IsSimulationActive; i++)
            {
                solver.Step(balls, 0.01f);
                float absZ = MathF.Abs(balls[0].Position.Z);
                if (absZ > maxAbsZ)
                {
                    maxAbsZ = absZ;
                }
            }

            Assert.True(maxAbsZ > 0.05f, $"Expected Masse shot to curve laterally (> 0.05m), got max|Z|={maxAbsZ:F4}m");
        }

        [Fact]
        public void JumpShot_ClearsObstacleBallWithoutTouchingIt()
        {
            var solver = new PhysicsSolver();
            Vector3 obstacleStart = new Vector3(-0.12f, TableSpec.BallRadius, 0f);
            var balls = new[]
            {
                BallState.Create(0, new Vector3(-0.35f, TableSpec.BallRadius, 0f)),
                BallState.Create(1, obstacleStart)
            };

            float elevation = 45f * (MathF.PI / 180f);
            solver.ApplyCueStrike(ref balls[0], yaw: 0f, elevation: elevation, tipX: 0f, tipY: 0f, power: 4.2f);
            Assert.Equal(BallMotionState.Airborne, balls[0].MotionState);

            float maxY = balls[0].Position.Y;
            for (int i = 0; i < 120 && solver.IsSimulationActive; i++)
            {
                solver.Step(balls, 0.005f);
                if (balls[0].Position.Y > maxY)
                {
                    maxY = balls[0].Position.Y;
                }
            }

            Assert.True(maxY > TableSpec.BallRadius * 2f, $"Expected Jump Shot maxY > 2R ({TableSpec.BallRadius * 2f:F4}m), got {maxY:F4}m");
            Assert.True(balls[0].Position.X > obstacleStart.X + TableSpec.BallDiameter, "Expected cue ball to clear past obstacle ball.");
            Assert.Equal(BallMotionState.Standing, balls[1].MotionState);
            Assert.Equal(obstacleStart, balls[1].Position);
        }

        [Fact]
        public void BallBallCollision_SpinInducedThrow_DeflectsObjectBall()
        {
            var solver = new PhysicsSolver();
            var balls = new[]
            {
                BallState.Create(0, new Vector3(-0.20f, TableSpec.BallRadius, 0f)),
                BallState.Create(1, new Vector3(0.0f, TableSpec.BallRadius, 0f))
            };

            // Straight-on shot along +X with strong right English (+tipX -> +omega_y -> throws object ball toward -Z)
            solver.ApplyCueStrike(
                ref balls[0],
                yaw: 0f,
                elevation: 0f,
                tipX: 0.8f * TableSpec.BallRadius,
                tipY: 0f,
                power: 3.5f);

            for (int i = 0; i < 120 && solver.IsSimulationActive; i++)
            {
                solver.Step(balls, 0.005f);
            }

            Assert.True(balls[1].Position.X > 0.1f, "Expected object ball to be driven forward.");
            Assert.True(MathF.Abs(balls[1].Position.Z) > 0.005f, $"Expected Throw lateral deflection, got Z={balls[1].Position.Z:F5}m");
            Assert.True(balls[1].Position.Z < 0f, $"Expected right English to throw object ball toward -Z, got Z={balls[1].Position.Z:F5}m");
        }

        [Fact]
        public void BallRailCollision_LeftVsRightEnglish_ShiftsReboundAngleOppositely()
        {
            float leftVz = MeasureRailReboundVz(-0.7f * TableSpec.BallRadius);
            float rightVz = MeasureRailReboundVz(0.7f * TableSpec.BallRadius);

            Assert.True(leftVz < -0.1f, $"Expected left English to kick toward -Z after +X rail bounce, got Vz={leftVz:F4}");
            Assert.True(rightVz > 0.1f, $"Expected right English to kick toward +Z after +X rail bounce, got Vz={rightVz:F4}");
            Assert.InRange(MathF.Abs(leftVz + rightVz), 0f, 0.05f);
        }

        [Fact]
        public void PocketDrop_CornerAndSidePockets_MarksBallPocketedAndStanding()
        {
            // Corner pocket at (+HalfLength, +HalfWidth)
            var cornerSolver = new PhysicsSolver();
            Vector3 cornerStart = new Vector3(TableSpec.HalfLength - 0.25f, TableSpec.BallRadius, TableSpec.HalfWidth - 0.25f);
            var cornerBalls = new[] { BallState.Create(0, cornerStart) };
            float cornerYaw = MathF.Atan2(TableSpec.HalfWidth - cornerStart.Z, TableSpec.HalfLength - cornerStart.X);
            cornerSolver.ApplyCueStrike(ref cornerBalls[0], yaw: cornerYaw, elevation: 0f, tipX: 0f, tipY: 0f, power: 2.0f);

            for (int i = 0; i < 200 && cornerSolver.IsSimulationActive; i++)
            {
                cornerSolver.Step(cornerBalls, 0.005f);
            }

            Assert.True(cornerBalls[0].IsPocketed, "Expected ball aimed at corner pocket to drop.");
            Assert.Equal(BallMotionState.Standing, cornerBalls[0].MotionState);
            Assert.Equal(Vector3.Zero, cornerBalls[0].Velocity);
            Assert.Equal(Vector3.Zero, cornerBalls[0].AngularVelocity);

            // Side pocket at (0, +HalfWidth)
            var sideSolver = new PhysicsSolver();
            var sideBalls = new[] { BallState.Create(1, new Vector3(0f, TableSpec.BallRadius, TableSpec.HalfWidth - 0.25f)) };
            sideSolver.ApplyCueStrike(ref sideBalls[0], yaw: MathF.PI * 0.5f, elevation: 0f, tipX: 0f, tipY: 0f, power: 2.0f);

            for (int i = 0; i < 200 && sideSolver.IsSimulationActive; i++)
            {
                sideSolver.Step(sideBalls, 0.005f);
            }

            Assert.True(sideBalls[0].IsPocketed, "Expected ball aimed at side pocket to drop.");
            Assert.Equal(BallMotionState.Standing, sideBalls[0].MotionState);
            Assert.Equal(Vector3.Zero, sideBalls[0].Velocity);
            Assert.Equal(Vector3.Zero, sideBalls[0].AngularVelocity);
        }

        [Fact]
        public void Step_ZeroHeapAllocations_Across1000Calls()
        {
            var solver = new PhysicsSolver();
            var balls = CreateSixteenBallRack();

            solver.ApplyCueStrike(ref balls[0], yaw: 0f, elevation: 0f, tipX: 0.2f * TableSpec.BallRadius, tipY: 0.2f * TableSpec.BallRadius, power: 5.0f);

            // Warmup JIT & caches
            for (int i = 0; i < 50; i++)
            {
                solver.Step(balls, PhysicsSolver.FixedDt);
            }

            long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                solver.Step(balls, PhysicsSolver.FixedDt);
            }
            long afterBytes = GC.GetAllocatedBytesForCurrentThread();

            Assert.Equal(0L, afterBytes - beforeBytes);
        }

        private static float MeasureRailReboundVz(float tipX)
        {
            var solver = new PhysicsSolver();
            var balls = new[]
            {
                BallState.Create(0, new Vector3(TableSpec.RailMaxX - 0.25f, TableSpec.BallRadius, 0f))
            };

            solver.ApplyCueStrike(ref balls[0], yaw: 0f, elevation: 0f, tipX: tipX, tipY: 0f, power: 3.0f);

            for (int i = 0; i < 200 && solver.IsSimulationActive; i++)
            {
                solver.Step(balls, 0.002f);
                if (balls[0].Velocity.X < 0f)
                {
                    return balls[0].Velocity.Z;
                }
            }

            return balls[0].Velocity.Z;
        }

        private static BallState[] CreateSixteenBallRack()
        {
            var balls = new BallState[16];
            balls[0] = BallState.Create(0, new Vector3(-TableSpec.HalfLength * 0.5f, TableSpec.BallRadius, 0f));

            float spacing = TableSpec.BallDiameter + 0.0005f;
            float rowStepX = spacing * MathF.Sqrt(3f) * 0.5f;
            float apexX = TableSpec.HalfLength * 0.5f;
            int id = 1;

            for (int row = 0; row < 5; row++)
            {
                float x = apexX + (row * rowStepX);
                float zStart = -0.5f * row * spacing;
                for (int col = 0; col <= row; col++)
                {
                    balls[id] = BallState.Create(id, new Vector3(x, TableSpec.BallRadius, zStart + (col * spacing)));
                    id++;
                }
            }

            return balls;
        }
    }
}
