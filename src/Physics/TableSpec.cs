using System.Numerics;

namespace Billiards.Physics
{
    /// <summary>
    /// Standard 9-foot Pool table geometry and core physics constants.
    /// Coordinate convention (Y-up):
    /// - X along table length: [-HalfLength, +HalfLength]
    /// - Z along table width: [-HalfWidth, +HalfWidth]
    /// - Y = 0 is the cloth surface
    /// </summary>
    public static class TableSpec
    {
        // Standard 9-foot Pool table playing surface dimensions (meters)
        public const float PlayingLength = 2.54f;
        public const float HalfLength = 1.27f;
        public const float PlayingWidth = 1.27f;
        public const float HalfWidth = 0.635f;

        public const float RailMinX = -HalfLength;
        public const float RailMaxX = HalfLength;
        public const float RailMinZ = -HalfWidth;
        public const float RailMaxZ = HalfWidth;

        public const float CushionHeight = 0.0363f;

        public const float CornerPocketRadius = 0.057f;
        public const float SidePocketRadius = 0.0635f;
        public const int PocketCount = 6;

        // Ball properties (standard 2.25 inch Pool ball)
        public const float BallRadius = 0.028575f;
        public const float BallDiameter = BallRadius * 2f;
        public const float BallMass = 0.17f;
        public const float BallInertia = 0.4f * BallMass * BallRadius * BallRadius;

        // Environment & cloth friction constants
        public const float Gravity = 9.81f;
        public const float SlidingFriction = 0.20f;
        public const float RollingFriction = 0.012f;
        public const float SpinFriction = 0.044f;

        // Collision restitution & contact friction constants
        public const float BallRestitution = 0.93f;
        public const float RailRestitution = 0.78f;
        public const float TableRestitution = 0.50f;
        public const float BallBallFriction = 0.05f;
        public const float RailFriction = 0.20f;
        public const float RailSpinFactor = 0.30f;
        public const float RailSpinRetention = 0.60f;

        // Cue properties, miscue / elevation / jump / masse limits & solver thresholds
        public const float CueMass = 0.54f;
        public const float CueTipRestitution = 0.75f;
        public const float MiscueLimitFraction = 0.55f;
        public const float MiscuePowerRetention = 0.30f;
        public const float MaxElevationDegrees = 80f;
        public const float MaxElevationRadians = MaxElevationDegrees * (System.MathF.PI / 180f);
        public const float JumpMinElevationDegrees = 25f;
        public const float JumpMaxElevationDegrees = 65f;
        public const float JumpMinElevationRadians = JumpMinElevationDegrees * (System.MathF.PI / 180f);
        public const float JumpMaxElevationRadians = JumpMaxElevationDegrees * (System.MathF.PI / 180f);
        public const float JumpMinPower = 2.0f;
        public const float JumpMinTipYFraction = -0.10f;
        public const float MasseMinElevationDegrees = 45f;
        public const float MasseMinElevationRadians = MasseMinElevationDegrees * (System.MathF.PI / 180f);
        public const float MasseMinTipXFraction = 0.20f;
        public const float VerticalBounceStopThreshold = 0.20f;

        public const float FixedTimeStep = 0.0005f;
        public const float LinearStopThreshold = 0.005f;
        public const float AngularStopThreshold = 0.05f;
        public const float SlipThreshold = 0.01f;

        public readonly struct Pocket
        {
            public readonly Vector3 Position;
            public readonly float Radius;
            public readonly bool IsCorner;

            public Pocket(Vector3 position, float radius, bool isCorner)
            {
                Position = position;
                Radius = radius;
                IsCorner = isCorner;
            }
        }

        public static readonly Pocket[] Pockets = new Pocket[PocketCount]
        {
            // 4 corner pockets
            new Pocket(new Vector3(-HalfLength, 0f, -HalfWidth), CornerPocketRadius, true),
            new Pocket(new Vector3(HalfLength, 0f, -HalfWidth), CornerPocketRadius, true),
            new Pocket(new Vector3(-HalfLength, 0f, HalfWidth), CornerPocketRadius, true),
            new Pocket(new Vector3(HalfLength, 0f, HalfWidth), CornerPocketRadius, true),
            // 2 side pockets
            new Pocket(new Vector3(0f, 0f, -HalfWidth), SidePocketRadius, false),
            new Pocket(new Vector3(0f, 0f, HalfWidth), SidePocketRadius, false)
        };
    }
}
