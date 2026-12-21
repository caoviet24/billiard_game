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
        private const float MaxElevationRadians = 85f * (MathF.PI / 180f);
        private const float MaxTipOffset = 0.95f * TableSpec.BallRadius;
        private const float MinCueMass = 0.05f;
        private const float MinTipRestitution = 0.1f;
        private const float MaxTipRestitution = 0.99f;
        private const float JumpVelocityThreshold = 0.05f;
        private const float BounceStopThreshold = 0.05f;
        private const float AirborneHeightEpsilon = 1e-4f;
        private const float PocketCaptureMaxY = TableSpec.BallRadius + TableSpec.CushionHeight;

        private const float InvBallMass = 1f / TableSpec.BallMass;
        private const float InvBallInertia = 1f / TableSpec.BallInertia;
        private const float SpinDecelRate = 2.5f * TableSpec.SpinFriction * TableSpec.Gravity / TableSpec.BallRadius;

        private float _accumulator;

        /// <summary>
        /// True while at least one non-pocketed ball has active linear or angular motion.
        /// </summary>
        public bool IsSimulationActive { get; private set; }

        /// <summary>
        /// Resets the internal fixed-timestep accumulator.
        /// </summary>
        public void ResetAccumulator()
        {
            _accumulator = 0f;
        }

        /// <summary>
        /// Applies a rigid-body cue strike impulse to the cue ball using default <see cref="TableSpec.CueMass"/>
        /// and <see cref="TableSpec.CueTipRestitution"/>.
        /// Handles center hit, Follow (topspin), Draw (backspin), English (sidespin),
        /// Masse (elevated off-center spin curve), and Jump Shots (slate rebound into Airborne).
        /// </summary>
        /// <param name="cueBall">Cue ball state to modify in-place.</param>
        /// <param name="yaw">Aim direction in radians in the XZ plane: forward = (cos(yaw), 0, sin(yaw)).</param>
        /// <param name="elevation">Cue elevation angle in radians above horizontal, clamped to [0, 85 deg].</param>
        /// <param name="tipX">Horizontal tip offset in meters (+right English, -left English).</param>
        /// <param name="tipY">Vertical tip offset in meters (+topspin/Follow, -backspin/Draw).</param>
        /// <param name="power">Cue stick velocity (stroke speed) in m/s, clamped &gt;= 0.</param>
        public void ApplyCueStrike(ref BallState cueBall, float yaw, float elevation, float tipX, float tipY, float power)
        {
            ApplyCueStrike(ref cueBall, yaw, elevation, tipX, tipY, power, TableSpec.CueMass, TableSpec.CueTipRestitution);
        }

        /// <summary>
        /// Applies a rigid-body cue strike impulse to the cue ball with explicit cue mass and tip restitution.
        /// Zero heap allocations.
        /// </summary>
        /// <param name="cueBall">Cue ball state to modify in-place.</param>
        /// <param name="yaw">Aim direction in radians in the XZ plane: forward = (cos(yaw), 0, sin(yaw)).</param>
        /// <param name="elevation">Cue elevation angle in radians above horizontal, clamped to [0, 85 deg].</param>
        /// <param name="tipX">Horizontal tip offset in meters (+right English, -left English).</param>
        /// <param name="tipY">Vertical tip offset in meters (+topspin/Follow, -backspin/Draw).</param>
        /// <param name="power">Cue stick velocity (stroke speed) in m/s, clamped &gt;= 0.</param>
        /// <param name="cueMass">Cue stick mass in kg, clamped &gt;= 0.05 kg.</param>
        /// <param name="tipRestitution">Cue tip coefficient of restitution, clamped to [0.1, 0.99].</param>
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
            if (cueBall.IsPocketed || float.IsNaN(power) || float.IsInfinity(power) || power <= 0f)
            {
                return;
            }

            if (float.IsNaN(yaw) || float.IsInfinity(yaw)) yaw = 0f;
            if (float.IsNaN(elevation) || float.IsInfinity(elevation)) elevation = 0f;
            if (float.IsNaN(tipX) || float.IsInfinity(tipX)) tipX = 0f;
            if (float.IsNaN(tipY) || float.IsInfinity(tipY)) tipY = 0f;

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

            // Clamp elevation to [0, 85 deg]
            if (elevation < 0f) elevation = 0f;
            else if (elevation > MaxElevationRadians) elevation = MaxElevationRadians;

            // Clamp tip offset radially to < 0.95 * R to stay safely within the ball contact sphere
            float tipDistSq = tipX * tipX + tipY * tipY;
            float maxOffsetSq = MaxTipOffset * MaxTipOffset;
            if (tipDistSq > maxOffsetSq)
            {
                float scale = MaxTipOffset / MathF.Sqrt(tipDistSq);
                tipX *= scale;
                tipY *= scale;
                tipDistSq = maxOffsetSq;
            }

            // Build orthonormal cue frame (Right-Handed, Y-Up):
            // F_h   = (cos(yaw), 0, sin(yaw))
            // Right = F_h x UnitY = (-sin(yaw), 0, cos(yaw))
            // D     = cos(elev) * F_h - sin(elev) * UnitY   (cue stroke direction, pointing downward when elevated)
            // Up    = Right x D = sin(elev) * F_h + cos(elev) * UnitY
            float cosYaw = MathF.Cos(yaw);
            float sinYaw = MathF.Sin(yaw);
            float cosElev = MathF.Cos(elevation);
            float sinElev = MathF.Sin(elevation);

            Vector3 right = new Vector3(-sinYaw, 0f, cosYaw);
            Vector3 cueDir = new Vector3(cosElev * cosYaw, -sinElev, cosElev * sinYaw);
            Vector3 cueUp = new Vector3(sinElev * cosYaw, cosElev, sinElev * sinYaw);

            // Rigid-body cue-ball impulse magnitude along cueDir:
            // J = (1 + e_tip) * v_cue / (1/M + 1/m + (a^2 + b^2) / I)
            float invCueMass = 1f / cueMass;
            float denom = invCueMass + InvBallMass + (tipDistSq * InvBallInertia);
            float impulseMag = ((1f + tipRestitution) * power) / denom;

            // Linear velocity: v = (J / m) * D
            Vector3 linearVel = cueDir * (impulseMag * InvBallMass);

            // Angular velocity: omega = I^-1 * (r_contact x (J * D))
            // Since r_contact = tipX * Right + tipY * Up - c * D,
            // r_contact x D = tipX * (Right x D) + tipY * (Up x D) = tipX * Up - tipY * Right.
            Vector3 rCrossD = (cueUp * tipX) - (right * tipY);
            Vector3 angularVel = rCrossD * (impulseMag * InvBallInertia);

            // Ensure ball rests at least at slate surface
            if (cueBall.Position.Y < TableSpec.BallRadius)
            {
                cueBall.Position.Y = TableSpec.BallRadius;
            }

            // Downward velocity component rebounds off the rigid slate (Jump Shot mechanism)
            if (linearVel.Y < 0f && cueBall.Position.Y <= TableSpec.BallRadius + AirborneHeightEpsilon)
            {
                float reboundVy = -TableSpec.TableRestitution * linearVel.Y;
                if (reboundVy >= JumpVelocityThreshold)
                {
                    linearVel.Y = reboundVy;
                    cueBall.Velocity = linearVel;
                    cueBall.AngularVelocity = angularVel;
                    cueBall.MotionState = BallMotionState.Airborne;
                    IsSimulationActive = true;
                    return;
                }

                linearVel.Y = 0f;
            }

            cueBall.Velocity = linearVel;
            cueBall.AngularVelocity = angularVel;

            if (cueBall.Position.Y > TableSpec.BallRadius + AirborneHeightEpsilon || cueBall.Velocity.Y > JumpVelocityThreshold)
            {
                cueBall.MotionState = BallMotionState.Airborne;
            }
            else
            {
                ClassifyGroundedState(ref cueBall);
            }

            if (cueBall.MotionState != BallMotionState.Standing)
            {
                IsSimulationActive = true;
            }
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

            // Normal impulse (rail is infinitely massive)
            float jn = -TableSpec.BallMass * (1f + TableSpec.RailRestitution) * vn;
            Vector3 normalImpulse = inwardNormal * jn;

            // Horizontal tangent along the rail: t_h = UnitY x inwardNormal
            Vector3 tangentHoriz = Vector3.Cross(Vector3.UnitY, inwardNormal);

            // Contact point on ball equator facing the rail: r_c = -R * inwardNormal
            Vector3 rContact = -inwardNormal * r;

            // Surface velocity at rail contact point along the horizontal tangent (includes English omega_y)
            Vector3 contactVel = ball.Velocity + Vector3.Cross(ball.AngularVelocity, rContact);
            float vt = Vector3.Dot(contactVel, tangentHoriz);

            Vector3 tangentialImpulse = Vector3.Zero;
            if (MathF.Abs(vt) > 1e-6f)
            {
                // Effective inverse mass along horizontal tangent for single sphere against fixed rail is 7 / (2m)
                float jtStop = (2f / 7f) * TableSpec.BallMass * MathF.Abs(vt);
                float jtMax = TableSpec.RailFriction * jn;
                float jt = MathF.Min(jtStop, jtMax);
                tangentialImpulse = tangentHoriz * (vt > 0f ? -jt : jt);
            }

            // Apply linear impulse (strictly horizontal; never launches ball upward on normal rail hits)
            ball.Velocity += (normalImpulse + tangentialImpulse) * InvBallMass;

            // Apply angular impulse:
            // 1. Horizontal tangential friction couples English (omega_y) with rebound angle
            // 2. Cushion nose height offset above ball center couples normal impulse into roll spin (omega_x/z)
            Vector3 torqueImpulse = Vector3.Cross(rContact, tangentialImpulse);

            float cushionHeightOffset = TableSpec.CushionHeight - ball.Position.Y;
            if (cushionHeightOffset > -r && cushionHeightOffset < r)
            {
                Vector3 verticalOffset = new Vector3(0f, cushionHeightOffset, 0f);
                torqueImpulse += Vector3.Cross(verticalOffset, normalImpulse);
            }

            ball.AngularVelocity += torqueImpulse * InvBallInertia;

            // Transition grounded ball to Sliding (rail impact breaks pure roll)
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
