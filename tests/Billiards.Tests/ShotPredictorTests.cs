using System;
using System.Numerics;
using Billiards.Physics;
using Xunit;

namespace Billiards.Tests
{
    public sealed class ShotPredictorTests
    {
        [Fact]
        public void Predict_CacheHitWhenInputsUnchanged_AndRecomputesOnAnyInputChange()
        {
            var predictor = new ShotPredictor();
            var balls = new[]
            {
                BallState.Create(0, new Vector3(-0.5f, TableSpec.BallRadius, 0f)),
                BallState.Create(1, new Vector3(0.3f, TableSpec.BallRadius, 0.1f))
            };

            float yaw = 0.05f;
            float elev = 0.1f;
            float tipX = 0.2f * TableSpec.BallRadius;
            float tipY = 0.1f * TableSpec.BallRadius;
            float power = 2.5f;

            Vector3[] firstPoints = predictor.Predict(balls, yaw, elev, tipX, tipY, power).ToArray();
            Assert.False(predictor.LastCallWasCacheHit);
            Assert.True(firstPoints.Length > 10);

            // Exact same inputs -> cache hit with identical points
            Vector3[] cachedPoints = predictor.Predict(balls, yaw, elev, tipX, tipY, power).ToArray();
            Assert.True(predictor.LastCallWasCacheHit);
            Assert.Equal(firstPoints, cachedPoints);

            // Change yaw -> recompute
            predictor.Predict(balls, yaw + 0.05f, elev, tipX, tipY, power);
            Assert.False(predictor.LastCallWasCacheHit);

            // Change elevation -> recompute
            predictor.Predict(balls, yaw + 0.05f, elev + 0.1f, tipX, tipY, power);
            Assert.False(predictor.LastCallWasCacheHit);

            // Change tipX -> recompute
            predictor.Predict(balls, yaw + 0.05f, elev + 0.1f, tipX + 0.005f, tipY, power);
            Assert.False(predictor.LastCallWasCacheHit);

            // Change tipY -> recompute
            predictor.Predict(balls, yaw + 0.05f, elev + 0.1f, tipX + 0.005f, tipY - 0.005f, power);
            Assert.False(predictor.LastCallWasCacheHit);

            // Change power -> recompute
            predictor.Predict(balls, yaw + 0.05f, elev + 0.1f, tipX + 0.005f, tipY - 0.005f, power + 0.5f);
            Assert.False(predictor.LastCallWasCacheHit);

            // Explicit Invalidate() forces recompute on identical inputs
            predictor.Invalidate();
            predictor.Predict(balls, yaw + 0.05f, elev + 0.1f, tipX + 0.005f, tipY - 0.005f, power + 0.5f);
            Assert.False(predictor.LastCallWasCacheHit);
        }

        [Fact]
        public void Predict_DoesNotMutateInputBallsArray()
        {
            var predictor = new ShotPredictor();
            var balls = new[]
            {
                BallState.Create(0, new Vector3(-0.4f, TableSpec.BallRadius, 0f)),
                BallState.Create(1, new Vector3(0.0f, TableSpec.BallRadius, 0f))
            };
            var snapshot = (BallState[])balls.Clone();

            ReadOnlySpan<Vector3> points = predictor.Predict(
                balls,
                yaw: 0f,
                elevation: 0f,
                tipX: 0.5f * TableSpec.BallRadius,
                tipY: -0.3f * TableSpec.BallRadius,
                power: 3.5f);

            Assert.True(points.Length > 5);
            for (int i = 0; i < balls.Length; i++)
            {
                Assert.Equal(snapshot[i].Id, balls[i].Id);
                Assert.Equal(snapshot[i].Position, balls[i].Position);
                Assert.Equal(snapshot[i].Velocity, balls[i].Velocity);
                Assert.Equal(snapshot[i].AngularVelocity, balls[i].AngularVelocity);
                Assert.Equal(snapshot[i].MotionState, balls[i].MotionState);
                Assert.Equal(snapshot[i].IsPocketed, balls[i].IsPocketed);
            }
        }

        [Fact]
        public void Predict_MasseShot_CapturesLateralCurve()
        {
            var predictor = new ShotPredictor();
            var balls = new[]
            {
                BallState.Create(0, new Vector3(-0.5f, TableSpec.BallRadius, 0f))
            };

            float elevation = 70f * (MathF.PI / 180f);
            ReadOnlySpan<Vector3> points = predictor.Predict(
                balls,
                yaw: 0f,
                elevation: elevation,
                tipX: 0.45f * TableSpec.BallRadius,
                tipY: 0f,
                power: 3.5f);

            float maxAbsZ = 0f;
            for (int i = 0; i < points.Length; i++)
            {
                float absZ = MathF.Abs(points[i].Z);
                if (absZ > maxAbsZ)
                {
                    maxAbsZ = absZ;
                }
            }

            Assert.True(points.Length > 20);
            Assert.True(maxAbsZ > 0.05f, $"Expected predicted Masse curve max|Z| > 0.05m, got {maxAbsZ:F4}m");
        }

        [Fact]
        public void Predict_JumpShot_CapturesVerticalArc()
        {
            var predictor = new ShotPredictor();
            var balls = new[]
            {
                BallState.Create(0, new Vector3(-0.35f, TableSpec.BallRadius, 0f)),
                BallState.Create(1, new Vector3(-0.12f, TableSpec.BallRadius, 0f))
            };

            float elevation = 45f * (MathF.PI / 180f);
            ReadOnlySpan<Vector3> points = predictor.Predict(
                balls,
                yaw: 0f,
                elevation: elevation,
                tipX: 0f,
                tipY: 0f,
                power: 4.2f);

            float maxY = 0f;
            for (int i = 0; i < points.Length; i++)
            {
                if (points[i].Y > maxY)
                {
                    maxY = points[i].Y;
                }
            }

            Assert.True(points.Length > 10);
            Assert.True(maxY > TableSpec.BallRadius * 2f, $"Expected predicted Jump Shot maxY > 2R ({TableSpec.BallRadius * 2f:F4}m), got {maxY:F4}m");
        }

        [Fact]
        public void Predict_RecordsFirstHitObjectBallTrajectory()
        {
            var predictor = new ShotPredictor(maxSimulationTime: 0.6f);
            var balls = new[]
            {
                BallState.Create(0, new Vector3(-0.4f, TableSpec.BallRadius, 0f)),
                BallState.Create(1, new Vector3(0.0f, TableSpec.BallRadius, 0f))
            };

            ReadOnlySpan<Vector3> cuePoints = predictor.Predict(
                balls,
                yaw: 0f,
                elevation: 0f,
                tipX: 0f,
                tipY: 0f,
                power: 1.5f);

            Assert.True(cuePoints.Length > 2);
            Assert.Equal(1, predictor.FirstHitBallIndex);
            Assert.True(predictor.ObjectBallPoints.Length > 2, $"Expected > 2 object ball points, got {predictor.ObjectBallPoints.Length}");
            Assert.Equal(predictor.ObjectBallPoints.Length, predictor.ObjectBallPointCount);

            Vector3 firstObj = predictor.ObjectBallPoints[0];
            Vector3 lastObj = predictor.ObjectBallPoints[predictor.ObjectBallPoints.Length - 1];
            Assert.True(lastObj.X > firstObj.X + 0.2f, $"Expected object ball to travel forward along +X, first={firstObj.X:F3}, last={lastObj.X:F3}");
            Assert.True(MathF.Abs(lastObj.Z) < 0.02f, $"Expected straight shot object ball Z near 0, got {lastObj.Z:F4}");

            // Cache hit preserves FirstHitBallIndex and ObjectBallPoints
            Vector3[] savedObjPoints = predictor.ObjectBallPoints.ToArray();
            predictor.Predict(balls, yaw: 0f, elevation: 0f, tipX: 0f, tipY: 0f, power: 1.5f);
            Assert.True(predictor.LastCallWasCacheHit);
            Assert.Equal(1, predictor.FirstHitBallIndex);
            Assert.Equal(savedObjPoints, predictor.ObjectBallPoints.ToArray());

            // Switching CueSpec invalidates cache
            predictor.Predict(balls, yaw: 0f, elevation: 0f, tipX: 0f, tipY: 0f, power: 1.5f, cue: CueCatalog.GetById(6));
            Assert.False(predictor.LastCallWasCacheHit);
        }
    }
}
