using System;
using System.Collections.Generic;
using System.Numerics;
using Billiards.Physics;
using Xunit;

namespace Billiards.Tests
{
    public sealed class CueSpecTests
    {
        [Fact]
        public void CueCatalog_ContainsTenDistinctCuesAcrossAllThreeCategories()
        {
            Assert.Equal(10, CueCatalog.All.Length);
            Assert.Equal(0, CueCatalog.Default.Id);
            Assert.Equal(CueCategory.Play, CueCatalog.Default.Category);

            int playCount = 0;
            int breakCount = 0;
            int jumpCount = 0;
            var ids = new HashSet<int>();
            var names = new HashSet<string>();

            for (int i = 0; i < CueCatalog.All.Length; i++)
            {
                CueSpec cue = CueCatalog.All[i];
                Assert.True(ids.Add(cue.Id), $"Duplicate cue Id: {cue.Id}");
                Assert.False(string.IsNullOrWhiteSpace(cue.Name));
                Assert.False(string.IsNullOrWhiteSpace(cue.Description));
                Assert.True(names.Add(cue.Name), $"Duplicate cue Name: {cue.Name}");

                Assert.InRange(cue.MaxPower, 5.0f, 15.0f);
                Assert.InRange(cue.MaxTipOffsetFraction, 0.55f, 0.95f);
                Assert.InRange(cue.CueMass, 0.20f, 0.80f);
                Assert.InRange(cue.TipRestitution, 0.72f, 0.92f);
                Assert.InRange(cue.AimPreviewSeconds, 0.8f, 2.2f);

                switch (cue.Category)
                {
                    case CueCategory.Play: playCount++; break;
                    case CueCategory.Break: breakCount++; break;
                    case CueCategory.Jump: jumpCount++; break;
                }
            }

            Assert.True(playCount >= 3, $"Expected >= 3 Play cues, got {playCount}");
            Assert.True(breakCount >= 3, $"Expected >= 3 Break cues, got {breakCount}");
            Assert.True(jumpCount >= 3, $"Expected >= 3 Jump cues, got {jumpCount}");
        }

        [Fact]
        public void BreakCue_ProducesHigherSpeedThanPlayCueAtFullPower()
        {
            CueSpec playCue = CueCatalog.Default;
            CueSpec breakCue = CueCatalog.GetById(6); // Cơ Phá Sấm Sét
            Assert.Equal(CueCategory.Play, playCue.Category);
            Assert.Equal(CueCategory.Break, breakCue.Category);

            var solver = new PhysicsSolver();
            BallState playBall = BallState.Create(0, new Vector3(0f, TableSpec.BallRadius, 0f));
            BallState breakBall = BallState.Create(0, new Vector3(0f, TableSpec.BallRadius, 0f));

            solver.ApplyCueStrike(
                ref playBall,
                yaw: 0f,
                elevation: 0f,
                tipX: 0f,
                tipY: 0f,
                power: playCue.MaxPower,
                cueMass: playCue.CueMass,
                tipRestitution: playCue.TipRestitution);

            solver.ApplyCueStrike(
                ref breakBall,
                yaw: 0f,
                elevation: 0f,
                tipX: 0f,
                tipY: 0f,
                power: breakCue.MaxPower,
                cueMass: breakCue.CueMass,
                tipRestitution: breakCue.TipRestitution);

            Assert.True(
                breakBall.Velocity.Length() > playBall.Velocity.Length() * 1.5f,
                $"Expected Break cue speed ({breakBall.Velocity.Length():F2} m/s) to significantly exceed Play cue speed ({playBall.Velocity.Length():F2} m/s).");
        }

        [Fact]
        public void ApplyCueStrike_SixParamOverload_MatchesDefaultEightParamOverload()
        {
            var solver = new PhysicsSolver();
            BallState ball6 = BallState.Create(0, new Vector3(-0.3f, TableSpec.BallRadius, 0f));
            BallState ball8 = BallState.Create(0, new Vector3(-0.3f, TableSpec.BallRadius, 0f));

            float yaw = 0.25f;
            float elev = 0.2f;
            float tipX = 0.3f * TableSpec.BallRadius;
            float tipY = -0.2f * TableSpec.BallRadius;
            float power = 3.2f;

            solver.ApplyCueStrike(ref ball6, yaw, elev, tipX, tipY, power);
            solver.ApplyCueStrike(ref ball8, yaw, elev, tipX, tipY, power, TableSpec.CueMass, TableSpec.CueTipRestitution);

            Assert.Equal(ball6.Velocity, ball8.Velocity);
            Assert.Equal(ball6.AngularVelocity, ball8.AngularVelocity);
            Assert.Equal(ball6.MotionState, ball8.MotionState);
        }

        [Fact]
        public void ApplyCueStrike_ClampsInvalidCueMassAndRestitutionSafely()
        {
            var solver = new PhysicsSolver();
            BallState ball = BallState.Create(0, new Vector3(0f, TableSpec.BallRadius, 0f));

            solver.ApplyCueStrike(ref ball, yaw: 0f, elevation: 0f, tipX: 0f, tipY: 0f, power: 2.0f, cueMass: -1f, tipRestitution: 5f);

            Assert.False(float.IsNaN(ball.Velocity.X));
            Assert.False(float.IsInfinity(ball.Velocity.X));
            Assert.True(ball.Velocity.X > 0f);
        }
    }
}
