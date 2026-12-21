using System.Numerics;

namespace Billiards.Physics
{
    /// <summary>
    /// Motion state of a billiard ball during physics simulation.
    /// </summary>
    public enum BallMotionState : byte
    {
        Standing = 0,
        Spinning = 1,
        Sliding = 2,
        Rolling = 3,
        Airborne = 4
    }

    /// <summary>
    /// Pure C# physics state for a single billiard ball.
    /// Coordinate convention (Y-up):
    /// - X along table length
    /// - Z along table width
    /// - Y = 0 is the cloth surface; resting ball center is at Y = TableSpec.BallRadius
    /// </summary>
    public struct BallState
    {
        public int Id;
        public Vector3 Position;
        public Vector3 Velocity;
        public Vector3 AngularVelocity;
        public BallMotionState MotionState;
        public bool IsPocketed;

        public static BallState Create(int id, Vector3 position)
        {
            return new BallState
            {
                Id = id,
                Position = position,
                Velocity = Vector3.Zero,
                AngularVelocity = Vector3.Zero,
                MotionState = BallMotionState.Standing,
                IsPocketed = false
            };
        }
    }
}
