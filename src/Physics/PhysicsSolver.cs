using System;
using System.Numerics;

namespace Billiards.Physics
{
    /// <summary>
    /// Pure C# custom rigid-body physics solver for 3D billiards.
    /// Runs fixed-timestep sub-stepping (2000 Hz) with zero heap allocations inside <see cref="Step"/>.
    ///
    /// Coordinate &amp; Unit Conventions (Right-Handed, Y-Up, SI units):
    /// - Positions in meters (m): X along table length [-HalfLength, +HalfLength],
    ///   Z along table width [-HalfWidth, +HalfWidth], Y = 0 is the cloth surface (resting center Y = BallRadius).
    /// - Velocities in m/s, angular velocities in rad/s, time in seconds.
    /// - Cue aim <c>yaw</c> in radians: horizontal forward direction is <c>(cos(yaw), 0, sin(yaw))</c>;
    ///   horizontal right direction is <c>(-sin(yaw), 0, cos(yaw))</c>.
    /// - Cue <c>elevation</c> in radians: downward pitch angle from horizontal, clamped to [0, 85 deg].
    /// - Cue tip offset <c>(tipX, tipY)</c> in meters in the cue's (Right, Up) cross-section,
    ///   clamped radially to <c>0.85 * BallRadius</c>:
    ///   <c>tipX &gt; 0</c> = right English (+Y spin), <c>tipX &lt; 0</c> = left English (-Y spin),
    ///   <c>tipY &gt; 0</c> = Follow / topspin, <c>tipY &lt; 0</c> = Draw / backspin.
    /// - Cue <c>power</c> in m/s (cue stroke speed before impact, clamped &gt;= 0).
    /// </summary>
    public sealed class PhysicsSolver
    {
        public const float FixedDt = TableSpec.FixedTimeStep;

        private const float MaxFrameDt = 0.1f;
        private const float MaxElevationRadians = TableSpec.MaxElevationRadians;
        private const float MinCueMass = 0.05f;
        private const float MinTipRestitution = 0.1f;
        private const float MaxTipRestitution = 0.99f;
        private const float JumpVelocityThreshold = 0.01f;
        private const float BounceStopThreshold = TableSpec.VerticalBounceStopThreshold;
        private const float AirborneHeightEpsilon = 1e-4f;
        private const float PocketCaptureMaxY = TableSpec.BallRadius + TableSpec.CushionHeight;
        private const float MiscueMaxYawErrorRadians = 12f * (MathF.PI / 180f);

        private const float InvBallMass = 1f / TableSpec.BallMass;
        private const float InvBallInertia = 1f / TableSpec.BallInertia;
        private const float DefaultCueVelocityRatio = (1f + TableSpec.CueTipRestitution) / ((1f / TableSpec.CueMass) + InvBallMass);
        private const float SpinDecelRate = 2.5f * TableSpec.SpinFriction * TableSpec.Gravity / TableSpec.BallRadius;

        private float _accumulator;
        private uint _rngState = 0x6D2B79F5u;

        /// <summary>
        /// True while at least one non-pocketed ball has active linear or angular motion.
        /// </summary>
        public bool IsSimulationActive { get; private set; }

        /// <summary>
        /// True if the most recent <see cref="ApplyCueStrike"/> call exceeded the cue's miscue tip radius limit.
        /// </summary>
        public bool LastStrikeWasMiscue { get; private set; }

        /// <summary>
        /// Resets the internal fixed-timestep accumulator.
        /// </summary>
        public void ResetAccumulator()
        {
            _accumulator = 0f;
        }

        /// <summary>
        /// Applies a cue strike to the cue ball using <see cref="CueCatalog.Default"/>.
        /// </summary>
        public void ApplyCueStrike(ref BallState cueBall, float yaw, float elevation, float tipX, float tipY, float power)
        {
            ApplyCueStrike(ref cueBall, yaw, elevation, tipX, tipY, power, CueCatalog.Default, allowRandomMiscue: true);
        }

        /// <summary>
        /// Applies a cue strike using explicit cue mass and tip restitution (mapped into an equivalent <see cref="CueSpec"/>).
        /// Preserved for backward compatibility; zero heap allocations.
        /// </summary>
        public void ApplyCueStrike(
            ref BallState cueBall,
            float yaw,
            float elevation,
            float tipX,
            float tipY,
            float power,
            float cueMass,
            float tipRestitution)
        {
            if (float.IsNaN(cueMass) || float.IsInfinity(cueMass))
            {
                cueMass = TableSpec.CueMass;
            }
            else if (cueMass < MinCueMass)
            {
                cueMass = MinCueMass;
            }

            if (float.IsNaN(tipRestitution) || float.IsInfinity(tipRestitution))
            {
                tipRestitution = TableSpec.CueTipRestitution;
            }
            else if (tipRestitution < MinTipRestitution)
            {
                tipRestitution = MinTipRestitution;
            }
            else if (tipRestitution > MaxTipRestitution)
            {
                tipRestitution = MaxTipRestitution;
            }

            float velocityRatio = (1f + tipRestitution) / ((1f / cueMass) + InvBallMass);
            float powerFactor = velocityRatio / DefaultCueVelocityRatio;
            CueSpec def = CueCatalog.Default;
            CueSpec mapped = new CueSpec(
                def.Id,
                def.Name,
                def.Category,
                def.MaxPower,
                cueMass,
                tipRestitution,
                def.AimPreviewSeconds,
                powerFactor,
                def.SpinFactor,
                def.DeflectionFactor,
                def.Description);

            ApplyCueStrike(ref cueBall, yaw, elevation, tipX, tipY, power, mapped, allowRandomMiscue: true);
        }

        /// <summary>
        /// Applies a standardized cue strike using <see cref="CueSpec"/> stats (PowerFactor, SpinFactor, DeflectionFactor).
        /// Handles miscue limit, squirt deflection, balanced follow/draw spin, Massé curve, and sin(2θ) Jump Shot.
        /// Zero heap allocations.
        /// </summary>
        public void ApplyCueStrike(
            ref BallState cueBall,
            float yaw,
            float elevation,
            float tipX,
            float tipY,
            float power,
            CueSpec cue,
            bool allowRandomMiscue = true)
        {
            LastStrikeWasMiscue = false;

            if (cueBall.IsPocketed || float.IsNaN(power) || float.IsInfinity(power) || power <= 0f)
            {
                return;
            }

            if (float.IsNaN(yaw) || float.IsInfinity(yaw)) yaw = 0f;
            if (float.IsNaN(elevation) || float.IsInfinity(elevation)) elevation = 0f;
            if (float.IsNaN(tipX) || float.IsInfinity(tipX)) tipX = 0f;
            if (float.IsNaN(tipY) || float.IsInfinity(tipY)) tipY = 0f;

            // Clamp elevation strictly to [0, 80 deg] (avoids unphysical 90 deg vertical jump)
            if (elevation < 0f) elevation = 0f;
            else if (elevation > MaxElevationRadians) elevation = MaxElevationRadians;

            float kp = cue.PowerFactor > 0.1f ? cue.PowerFactor : 1.0f;
            float ks = cue.SpinFactor > 0.1f ? cue.SpinFactor : 1.0f;
            float kd = cue.DeflectionFactor >= 0f ? cue.DeflectionFactor : 0.05f;

            const float r = TableSpec.BallRadius;
            const float invR = 1f / r;
            const float invR2 = 1f / (r * r);

            // 1. Miscue check: tipRadius > 0.55 * R * k_s -> 70% power loss + yaw error + clamp tip offset
            float miscueLimit = TableSpec.MiscueLimitFraction * r * ks;
            float maxPhysicalLimit = 0.95f * r;
            if (miscueLimit > maxPhysicalLimit)
            {
                miscueLimit = maxPhysicalLimit;
            }

            float tipRadius = MathF.Sqrt((tipX * tipX) + (tipY * tipY));
            float effectivePower = power;
            float miscueYawError = 0f;

            if (tipRadius > miscueLimit)
            {
                LastStrikeWasMiscue = true;
                effectivePower *= TableSpec.MiscuePowerRetention;

                if (allowRandomMiscue)
                {
                    miscueYawError = NextSignedUnitFloat() * MiscueMaxYawErrorRadians;
                }

                float scale = miscueLimit / tipRadius;
                tipX *= scale;
                tipY *= scale;
            }

            // 2. Squirt / Deflection: deltaYaw = -k_d * (a / R)
            float deltaYaw = -kd * (tipX * invR);
            float effYaw = yaw + deltaYaw + miscueYawError;

            float cosYaw = MathF.Cos(effYaw);
            float sinYaw = MathF.Sin(effYaw);
            Vector3 forward = new Vector3(cosYaw, 0f, sinYaw);
            Vector3 right = new Vector3(-sinYaw, 0f, cosYaw);

            // 3. Initial horizontal speed: v0 = power * k_p * cos(elevation)
            float v0 = effectivePower * kp * MathF.Cos(elevation);
            Vector3 linearVel = new Vector3(forward.X * v0, 0f, forward.Z * v0);

            // 4. Initial spin:
            //    omega_roll = 2.5 * (b / R^2) * v0 * k_s  along (-right) so omega x (0, -R, 0) = -omega_roll * R * forward
            //    omega_side = -2.5 * (a / R^2) * v0 * k_s along UnitY
            float omegaRoll = 2.5f * (tipY * invR2) * v0 * ks;
            float omegaSide = -2.5f * (tipX * invR2) * v0 * ks;

            Vector3 angularVel = new Vector3(
                -right.X * omegaRoll,
                omegaSide,
                -right.Z * omegaRoll);

            // 5. Massé spin component when elevation >= 45 deg and |a| >= 0.20 * R
            if (elevation >= TableSpec.MasseMinElevationRadians &&
                MathF.Abs(tipX) >= TableSpec.MasseMinTipXFraction * r)
            {
                float omegaMasse = omegaSide * MathF.Sin(elevation);
                angularVel.X += forward.X * omegaMasse;
                angularVel.Z += forward.Z * omegaMasse;
            }

            // 6. Jump Shot: sin(2*theta) profile, strictly gated to [25 deg, 65 deg], power >= JumpMinPower, b >= -0.10 * R
            float vy = 0f;
            if (elevation >= TableSpec.JumpMinElevationRadians &&
                elevation <= TableSpec.JumpMaxElevationRadians &&
                effectivePower >= TableSpec.JumpMinPower &&
                tipY >= TableSpec.JumpMinTipYFraction * r)
            {
                float offCenterFactor = 1f - (0.5f * MathF.Abs(tipX) * invR);
                if (offCenterFactor < 0f) offCenterFactor = 0f;
                vy = effectivePower * kp * TableSpec.TableRestitution * MathF.Sin(2f * elevation) * offCenterFactor;
            }

            if (cueBall.Position.Y < r)
            {
                cueBall.Position.Y = r;
            }

            linearVel.Y = vy;
            cueBall.Velocity = linearVel;
            cueBall.AngularVelocity = angularVel;

            if (vy > JumpVelocityThreshold || cueBall.Position.Y > r + AirborneHeightEpsilon)
            {
                cueBall.MotionState = BallMotionState.Airborne;
            }
            else
            {
                cueBall.Velocity.Y = 0f;
                ClassifyGroundedState(ref cueBall);
            }

            if (cueBall.MotionState != BallMotionState.Standing)
            {
                IsSimulationActive = true;
            }
        }

        private float NextSignedUnitFloat()
        {
            uint x = _rngState;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _rngState = x;
            // Map to [-1, 1] without allocation
            return ((x & 0x00FFFFFFu) * (2f / 16777215f)) - 1f;
        }

        /// <summary>
        /// Advances the simulation by <paramref name="dt"/> seconds using fixed sub-steps of <see cref="FixedDt"/>.
        /// Strictly zero heap allocations.
        /// </summary>
        public void Step(BallState[] balls, float dt)
        {
            if (balls == null || balls.Length == 0 || float.IsNaN(dt) || float.IsInfinity(dt) || dt <= 0f)
            {
                return;
            }

            if (!HasActiveBalls(balls))
            {
                IsSimulationActive = false;
                _accumulator = 0f;
                return;
            }

            IsSimulationActive = true;

            if (dt > MaxFrameDt)
            {
                dt = MaxFrameDt;
            }

            _accumulator += dt;

            while (_accumulator >= FixedDt)
            {
                _accumulator -= FixedDt;
                StepFixed(balls, FixedDt);

                if (!HasActiveBalls(balls))
                {
                    IsSimulationActive = false;
                    _accumulator = 0f;
                    return;
                }
            }
        }

        private static bool HasActiveBalls(BallState[] balls)
        {
            float linSqThreshold = TableSpec.LinearStopThreshold * TableSpec.LinearStopThreshold;
            float angSqThreshold = TableSpec.AngularStopThreshold * TableSpec.AngularStopThreshold;
            int count = balls.Length;

            for (int i = 0; i < count; i++)
            {
                ref BallState b = ref balls[i];
                if (b.IsPocketed)
                {
                    continue;
                }

                if (b.MotionState != BallMotionState.Standing)
                {
                    return true;
                }

                if (b.Velocity.LengthSquared() > linSqThreshold ||
                    b.AngularVelocity.LengthSquared() > angSqThreshold ||
                    b.Position.Y > TableSpec.BallRadius + AirborneHeightEpsilon)
                {
                    return true;
                }
            }

            return false;
        }

        private static void StepFixed(BallState[] balls, float dt)
        {
            int count = balls.Length;

            // 1. Integrate individual ball motion
            for (int i = 0; i < count; i++)
            {
                ref BallState ball = ref balls[i];
                if (ball.IsPocketed)
                {
                    continue;
                }

                StepBallMotion(ref ball, dt);
            }

            // 2. Pocket detection before rail collisions
            for (int i = 0; i < count; i++)
            {
                ref BallState ball = ref balls[i];
                if (ball.IsPocketed)
                {
                    continue;
                }

                CheckPocketDrop(ref ball);
            }

            // 3. Ball-Rail collisions (skipping pocket mouth openings)
            for (int i = 0; i < count; i++)
            {
                ref BallState ball = ref balls[i];
                if (ball.IsPocketed || ball.MotionState == BallMotionState.Standing)
                {
                    continue;
                }

                ResolveRailCollisions(ref ball);
            }

            // 4. Ball-Ball collisions (3D distance check + Throw effect)
            for (int i = 0; i < count; i++)
            {
                if (balls[i].IsPocketed)
                {
                    continue;
                }

                for (int j = i + 1; j < count; j++)
                {
                    if (balls[j].IsPocketed)
                    {
                        continue;
                    }

                    if (balls[i].MotionState == BallMotionState.Standing &&
                        balls[j].MotionState == BallMotionState.Standing)
                    {
                        continue;
                    }

                    ResolveBallBallCollision(ref balls[i], ref balls[j]);
                }
            }

            // 5. Re-check pocket drops after ball-ball collisions
            for (int i = 0; i < count; i++)
            {
                ref BallState ball = ref balls[i];
                if (ball.IsPocketed)
                {
                    continue;
                }

                CheckPocketDrop(ref ball);
            }
        }

        private static void StepBallMotion(ref BallState ball, float dt)
        {
            switch (ball.MotionState)
            {
                case BallMotionState.Standing:
                    // Reclassify if velocity/spin/height was modified externally
                    if (ball.Position.Y > TableSpec.BallRadius + AirborneHeightEpsilon ||
                        ball.Velocity.Y > BounceStopThreshold)
                    {
                        ball.MotionState = BallMotionState.Airborne;
                        StepAirborne(ref ball, dt);
                    }
                    else if (ball.Velocity.LengthSquared() > 0f || ball.AngularVelocity.LengthSquared() > 0f)
                    {
                        ClassifyGroundedState(ref ball);
                        if (ball.MotionState != BallMotionState.Standing)
                        {
                            StepBallMotion(ref ball, dt);
                        }
                    }
                    break;

                case BallMotionState.Spinning:
                    StepSpinning(ref ball, dt);
                    break;

                case BallMotionState.Sliding:
                    StepSliding(ref ball, dt);
                    break;

                case BallMotionState.Rolling:
                    StepRolling(ref ball, dt);
                    break;

                case BallMotionState.Airborne:
                    StepAirborne(ref ball, dt);
                    break;
            }
        }

        private static void StepSliding(ref BallState ball, float dt)
        {
            const float r = TableSpec.BallRadius;
            ball.Position.Y = r;
            ball.Velocity.Y = 0f;

            // Contact point slip velocity: u = v_xz + omega x (0, -R, 0) = (v_x + R*omega_z, 0, v_z - R*omega_x)
            float ux = ball.Velocity.X + (r * ball.AngularVelocity.Z);
            float uz = ball.Velocity.Z - (r * ball.AngularVelocity.X);
            float uMag = MathF.Sqrt((ux * ux) + (uz * uz));

            if (uMag <= TableSpec.SlipThreshold)
            {
                // Snap cleanly to pure roll and run rolling for this substep
                ball.AngularVelocity.X = ball.Velocity.Z / r;
                ball.AngularVelocity.Z = -ball.Velocity.X / r;
                ball.MotionState = BallMotionState.Rolling;
                StepRolling(ref ball, dt);
                return;
            }

            float invU = 1f / uMag;
            float uHatX = ux * invU;
            float uHatZ = uz * invU;

            float ak = TableSpec.SlidingFriction * TableSpec.Gravity;

            // Slip magnitude decays at rate du/dt = -(7/2) * mu_k * g
            float tSlide = uMag / (3.5f * ak);

            if (tSlide <= dt)
            {
                // Exact transition from Sliding to Rolling within this substep (prevents overshoot/oscillation)
                float halfAkT2 = 0.5f * ak * tSlide * tSlide;
                ball.Position.X += (ball.Velocity.X * tSlide) - (halfAkT2 * uHatX);
                ball.Position.Z += (ball.Velocity.Z * tSlide) - (halfAkT2 * uHatZ);

                ball.Velocity.X -= ak * uHatX * tSlide;
                ball.Velocity.Z -= ak * uHatZ * tSlide;

                ball.AngularVelocity.X = ball.Velocity.Z / r;
                ball.AngularVelocity.Z = -ball.Velocity.X / r;

                DecayVerticalSpin(ref ball, tSlide);
                ball.MotionState = BallMotionState.Rolling;

                float dtRoll = dt - tSlide;
                if (dtRoll > 1e-7f)
                {
                    StepRolling(ref ball, dtRoll);
                }
            }
            else
            {
                // Full substep in Sliding
                float halfAkDt2 = 0.5f * ak * dt * dt;
                ball.Position.X += (ball.Velocity.X * dt) - (halfAkDt2 * uHatX);
                ball.Position.Z += (ball.Velocity.Z * dt) - (halfAkDt2 * uHatZ);

                ball.Velocity.X -= ak * uHatX * dt;
                ball.Velocity.Z -= ak * uHatZ * dt;

                // Torque tau = (0, -R, 0) x F_k -> alpha = (5/2) * (a_k / R) * (uHatZ, 0, -uHatX)
                float alphaDt = (2.5f * ak / r) * dt;
                ball.AngularVelocity.X += alphaDt * uHatZ;
                ball.AngularVelocity.Z -= alphaDt * uHatX;

                DecayVerticalSpin(ref ball, dt);
            }
        }

        private static void StepRolling(ref BallState ball, float dt)
        {
            const float r = TableSpec.BallRadius;
            ball.Position.Y = r;
            ball.Velocity.Y = 0f;

            float vx = ball.Velocity.X;
            float vz = ball.Velocity.Z;
            float vMag = MathF.Sqrt((vx * vx) + (vz * vz));

            float ar = TableSpec.RollingFriction * TableSpec.Gravity;
            float dv = ar * dt;

            if (vMag <= dv || vMag <= TableSpec.LinearStopThreshold)
            {
                if (vMag > 1e-6f)
                {
                    float tStop = MathF.Min(dt, vMag / ar);
                    float invV = 1f / vMag;
                    float halfArT2 = 0.5f * ar * tStop * tStop;
                    ball.Position.X += (vx * tStop) - (halfArT2 * vx * invV);
                    ball.Position.Z += (vz * tStop) - (halfArT2 * vz * invV);
                }

                ball.Velocity = Vector3.Zero;
                ball.AngularVelocity.X = 0f;
                ball.AngularVelocity.Z = 0f;

                DecayVerticalSpin(ref ball, dt);

                if (MathF.Abs(ball.AngularVelocity.Y) > TableSpec.AngularStopThreshold)
                {
                    ball.MotionState = BallMotionState.Spinning;
                }
                else
                {
                    ball.AngularVelocity.Y = 0f;
                    ball.MotionState = BallMotionState.Standing;
                }
                return;
            }

            float invSpeed = 1f / vMag;
            float vHatX = vx * invSpeed;
            float vHatZ = vz * invSpeed;

            float halfArDt2 = 0.5f * ar * dt * dt;
            ball.Position.X += (vx * dt) - (halfArDt2 * vHatX);
            ball.Position.Z += (vz * dt) - (halfArDt2 * vHatZ);

            ball.Velocity.X = vx - (dv * vHatX);
            ball.Velocity.Z = vz - (dv * vHatZ);

            // Maintain pure-roll coupling: omega_x = v_z / R, omega_z = -v_x / R
            ball.AngularVelocity.X = ball.Velocity.Z / r;
            ball.AngularVelocity.Z = -ball.Velocity.X / r;

            DecayVerticalSpin(ref ball, dt);
        }

        private static void StepSpinning(ref BallState ball, float dt)
        {
            ball.Position.Y = TableSpec.BallRadius;
            ball.Velocity = Vector3.Zero;
            ball.AngularVelocity.X = 0f;
            ball.AngularVelocity.Z = 0f;

            DecayVerticalSpin(ref ball, dt);

            if (MathF.Abs(ball.AngularVelocity.Y) <= TableSpec.AngularStopThreshold)
            {
                ball.AngularVelocity.Y = 0f;
                ball.MotionState = BallMotionState.Standing;
            }
        }

        private static void StepAirborne(ref BallState ball, float dt)
        {
            // Gravity on Y, no cloth friction while airborne
            float vyPrev = ball.Velocity.Y;
            ball.Velocity.Y -= TableSpec.Gravity * dt;

            ball.Position.X += ball.Velocity.X * dt;
            ball.Position.Y += 0.5f * (vyPrev + ball.Velocity.Y) * dt;
            ball.Position.Z += ball.Velocity.Z * dt;

            if (ball.Position.Y <= TableSpec.BallRadius && ball.Velocity.Y < 0f)
            {
                ball.Position.Y = TableSpec.BallRadius;

                float impactSpeedY = -ball.Velocity.Y;
                float bounceVy = TableSpec.TableRestitution * impactSpeedY;

                // Normal impulse against slate
                float jn = TableSpec.BallMass * (1f + TableSpec.TableRestitution) * impactSpeedY;

                // Tangential friction impulse at bottom contact point r_c = (0, -R, 0)
                const float r = TableSpec.BallRadius;
                float ux = ball.Velocity.X + (r * ball.AngularVelocity.Z);
                float uz = ball.Velocity.Z - (r * ball.AngularVelocity.X);
                float uMag = MathF.Sqrt((ux * ux) + (uz * uz));

                if (uMag > 1e-6f)
                {
                    float jtStop = (2f / 7f) * TableSpec.BallMass * uMag;
                    float jtMax = TableSpec.SlidingFriction * jn;
                    float jt = MathF.Min(jtStop, jtMax);

                    float invU = 1f / uMag;
                    float jtx = -jt * ux * invU;
                    float jtz = -jt * uz * invU;

                    ball.Velocity.X += jtx * InvBallMass;
                    ball.Velocity.Z += jtz * InvBallMass;

                    // r_c x J_t = (0, -R, 0) x (jtx, 0, jtz) = (-R * jtz, 0, R * jtx)
                    ball.AngularVelocity.X += (-r * jtz) * InvBallInertia;
                    ball.AngularVelocity.Z += (r * jtx) * InvBallInertia;
                }

                if (bounceVy < BounceStopThreshold)
                {
                    ball.Velocity.Y = 0f;
                    ClassifyGroundedState(ref ball);
                }
                else
                {
                    ball.Velocity.Y = bounceVy;
                    ball.MotionState = BallMotionState.Airborne;
                }
            }
        }

        private static void DecayVerticalSpin(ref BallState ball, float dt)
        {
            float wy = ball.AngularVelocity.Y;
            if (wy == 0f)
            {
                return;
            }

            float dwy = SpinDecelRate * dt;
            if (MathF.Abs(wy) <= dwy)
            {
                ball.AngularVelocity.Y = 0f;
            }
            else
            {
                ball.AngularVelocity.Y = wy > 0f ? wy - dwy : wy + dwy;
            }
        }

        private static void ClassifyGroundedState(ref BallState ball)
        {
            const float r = TableSpec.BallRadius;
            ball.Position.Y = r;
            ball.Velocity.Y = 0f;

            float ux = ball.Velocity.X + (r * ball.AngularVelocity.Z);
            float uz = ball.Velocity.Z - (r * ball.AngularVelocity.X);
            float uSq = (ux * ux) + (uz * uz);

            if (uSq > TableSpec.SlipThreshold * TableSpec.SlipThreshold)
            {
                ball.MotionState = BallMotionState.Sliding;
                return;
            }

            float vSq = (ball.Velocity.X * ball.Velocity.X) + (ball.Velocity.Z * ball.Velocity.Z);
            if (vSq > TableSpec.LinearStopThreshold * TableSpec.LinearStopThreshold)
            {
                ball.AngularVelocity.X = ball.Velocity.Z / r;
                ball.AngularVelocity.Z = -ball.Velocity.X / r;
                ball.MotionState = BallMotionState.Rolling;
                return;
            }

            ball.Velocity = Vector3.Zero;
            ball.AngularVelocity.X = 0f;
            ball.AngularVelocity.Z = 0f;

            if (MathF.Abs(ball.AngularVelocity.Y) > TableSpec.AngularStopThreshold)
            {
                ball.MotionState = BallMotionState.Spinning;
            }
            else
            {
                ball.AngularVelocity.Y = 0f;
                ball.MotionState = BallMotionState.Standing;
            }
        }

        private static void CheckPocketDrop(ref BallState ball)
        {
            // Balls jumping high over the table do not drop into pockets mid-air
            if (ball.Position.Y > PocketCaptureMaxY)
            {
                return;
            }

            TableSpec.Pocket[] pockets = TableSpec.Pockets;
            float bx = ball.Position.X;
            float bz = ball.Position.Z;

            for (int p = 0; p < TableSpec.PocketCount; p++)
            {
                Vector3 pPos = pockets[p].Position;
                float dx = bx - pPos.X;
                float dz = bz - pPos.Z;
                float rad = pockets[p].Radius;

                if ((dx * dx) + (dz * dz) <= rad * rad)
                {
                    PocketBall(ref ball, pPos);
                    return;
                }
            }
        }

        private static void PocketBall(ref BallState ball, Vector3 pocketPos)
        {
            ball.IsPocketed = true;
            ball.Position = new Vector3(pocketPos.X, -TableSpec.BallRadius, pocketPos.Z);
            ball.Velocity = Vector3.Zero;
            ball.AngularVelocity = Vector3.Zero;
            ball.MotionState = BallMotionState.Standing;
        }

        private static void ResolveRailCollisions(ref BallState ball)
        {
            const float r = TableSpec.BallRadius;
            bool canEnterPocket = ball.Position.Y <= PocketCaptureMaxY;

            // Check -X rail (RailMinX)
            if (ball.Position.X - r < TableSpec.RailMinX)
            {
                if (canEnterPocket && IsInCornerPocketOpeningZ(ball.Position.Z))
                {
                    if (ball.Position.X < TableSpec.RailMinX)
                    {
                        PocketBallNearest(ref ball);
                    }
                }
                else
                {
                    ball.Position.X = TableSpec.RailMinX + r;
                    ApplyRailImpulse(ref ball, Vector3.UnitX);
                }
            }
            // Check +X rail (RailMaxX)
            else if (ball.Position.X + r > TableSpec.RailMaxX)
            {
                if (canEnterPocket && IsInCornerPocketOpeningZ(ball.Position.Z))
                {
                    if (ball.Position.X > TableSpec.RailMaxX)
                    {
                        PocketBallNearest(ref ball);
                    }
                }
                else
                {
                    ball.Position.X = TableSpec.RailMaxX - r;
                    ApplyRailImpulse(ref ball, -Vector3.UnitX);
                }
            }

            if (ball.IsPocketed)
            {
                return;
            }

            // Check -Z rail (RailMinZ)
            if (ball.Position.Z - r < TableSpec.RailMinZ)
            {
                if (canEnterPocket && IsInSideOrCornerPocketOpeningX(ball.Position.X))
                {
                    if (ball.Position.Z < TableSpec.RailMinZ)
                    {
                        PocketBallNearest(ref ball);
                    }
                }
                else
                {
                    ball.Position.Z = TableSpec.RailMinZ + r;
                    ApplyRailImpulse(ref ball, Vector3.UnitZ);
                }
            }
            // Check +Z rail (RailMaxZ)
            else if (ball.Position.Z + r > TableSpec.RailMaxZ)
            {
                if (canEnterPocket && IsInSideOrCornerPocketOpeningX(ball.Position.X))
                {
                    if (ball.Position.Z > TableSpec.RailMaxZ)
                    {
                        PocketBallNearest(ref ball);
                    }
                }
                else
                {
                    ball.Position.Z = TableSpec.RailMaxZ - r;
                    ApplyRailImpulse(ref ball, -Vector3.UnitZ);
                }
            }
        }

        private static bool IsInCornerPocketOpeningZ(float z)
        {
            return (TableSpec.HalfWidth - MathF.Abs(z)) < TableSpec.CornerPocketRadius;
        }

        private static bool IsInSideOrCornerPocketOpeningX(float x)
        {
            float absX = MathF.Abs(x);
            return absX < TableSpec.SidePocketRadius ||
                   (TableSpec.HalfLength - absX) < TableSpec.CornerPocketRadius;
        }

        private static void PocketBallNearest(ref BallState ball)
        {
            TableSpec.Pocket[] pockets = TableSpec.Pockets;
            int bestIdx = 0;
            float bestDistSq = float.MaxValue;

            for (int p = 0; p < TableSpec.PocketCount; p++)
            {
                Vector3 pPos = pockets[p].Position;
                float dx = ball.Position.X - pPos.X;
                float dz = ball.Position.Z - pPos.Z;
                float dSq = (dx * dx) + (dz * dz);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = p;
                }
            }

            PocketBall(ref ball, pockets[bestIdx].Position);
        }

        private static void ApplyRailImpulse(ref BallState ball, Vector3 inwardNormal)
        {
            float vn = Vector3.Dot(ball.Velocity, inwardNormal);
            if (vn >= 0f)
            {
                return;
            }

            const float r = TableSpec.BallRadius;

            // Reflect normal velocity by -RailRestitution
            float vnNew = -TableSpec.RailRestitution * vn;

            // Horizontal tangent along the rail: t_h = UnitY x inwardNormal
            Vector3 tangentHoriz = Vector3.Cross(Vector3.UnitY, inwardNormal);
            float vt = Vector3.Dot(ball.Velocity, tangentHoriz);

            // Section 4D rail spin formula: v_t' = v_t + c_spin * omega_side * R
            float omegaSide = ball.AngularVelocity.Y;
            float vtNew = vt + (TableSpec.RailSpinFactor * omegaSide * r);

            // Reconstruct velocity (preserve Y for airborne balls, never launch grounded balls upward)
            float vy = ball.Velocity.Y;
            ball.Velocity = (inwardNormal * vnNew) + (tangentHoriz * vtNew) + new Vector3(0f, vy, 0f);

            // Retain 60% of vertical sidespin on rail contact
            ball.AngularVelocity.Y = omegaSide * TableSpec.RailSpinRetention;

            // Transition grounded ball to Sliding/Rolling
            if (ball.MotionState != BallMotionState.Airborne)
            {
                ClassifyGroundedState(ref ball);
            }
        }

        private static void ResolveBallBallCollision(ref BallState a, ref BallState b)
        {
            Vector3 delta = b.Position - a.Position;
            float distSq = delta.LengthSquared();
            const float minDist = TableSpec.BallDiameter;

            if (distSq >= minDist * minDist)
            {
                return;
            }

            float dist = MathF.Sqrt(distSq);
            Vector3 normal;
            if (dist > 1e-6f)
            {
                normal = delta / dist;
            }
            else
            {
                normal = Vector3.UnitX;
            }

            // Positional penetration separation
            float penetration = minDist - dist;
            Vector3 separation = normal * (0.5f * penetration);
            a.Position -= separation;
            b.Position += separation;

            if (a.Position.Y < TableSpec.BallRadius) a.Position.Y = TableSpec.BallRadius;
            if (b.Position.Y < TableSpec.BallRadius) b.Position.Y = TableSpec.BallRadius;

            // Contact radii from each ball center to the shared contact point
            Vector3 rA = normal * TableSpec.BallRadius;
            Vector3 rB = -rA;

            // Relative surface velocity at contact point (B relative to A)
            Vector3 vContactA = a.Velocity + Vector3.Cross(a.AngularVelocity, rA);
            Vector3 vContactB = b.Velocity + Vector3.Cross(b.AngularVelocity, rB);
            Vector3 vRel = vContactB - vContactA;

            float vn = Vector3.Dot(vRel, normal);
            if (vn >= 0f)
            {
                return;
            }

            // Normal impulse (equal mass spheres: effective inverse mass = 2 / m)
            float jn = -0.5f * TableSpec.BallMass * (1f + TableSpec.BallRestitution) * vn;
            Vector3 impulseOnB = normal * jn;

            // Tangential impulse (Throw effect: cut-induced & spin-induced friction + spin transfer)
            Vector3 vtVec = vRel - (normal * vn);
            float vtMag = vtVec.Length();
            if (vtMag > 1e-6f)
            {
                // Effective inverse mass along tangent for two equal spheres = 2 * (1/m + R^2/I) = 7 / m
                float jtStop = (TableSpec.BallMass / 7f) * vtMag;
                float jtMax = TableSpec.BallBallFriction * jn;
                float jt = MathF.Min(jtStop, jtMax);

                Vector3 tangent = vtVec / vtMag;
                impulseOnB -= tangent * jt;
            }

            Vector3 impulseOnA = -impulseOnB;

            // Apply linear & angular impulses
            a.Velocity += impulseOnA * InvBallMass;
            b.Velocity += impulseOnB * InvBallMass;

            a.AngularVelocity += Vector3.Cross(rA, impulseOnA) * InvBallInertia;
            b.AngularVelocity += Vector3.Cross(rB, impulseOnB) * InvBallInertia;

            // Reclassify both balls
            ReclassifyAfterCollision(ref a);
            ReclassifyAfterCollision(ref b);
        }

        private static void ReclassifyAfterCollision(ref BallState ball)
        {
            if (ball.Position.Y > TableSpec.BallRadius + AirborneHeightEpsilon ||
                ball.Velocity.Y > BounceStopThreshold)
            {
                ball.MotionState = BallMotionState.Airborne;
                return;
            }

            if (ball.Velocity.Y < -BounceStopThreshold)
            {
                float reboundVy = -TableSpec.TableRestitution * ball.Velocity.Y;
                if (reboundVy >= BounceStopThreshold)
                {
                    ball.Velocity.Y = reboundVy;
                    ball.MotionState = BallMotionState.Airborne;
                    return;
                }
            }

            ClassifyGroundedState(ref ball);
        }
    }
}
