using System;
using System.Numerics;

namespace Billiards.Physics
{
    /// <summary>
    /// Pure C# trajectory predictor that runs a fast, side-effect-free simulation on a reusable
    /// scratch copy of the table state using <see cref="PhysicsSolver"/>.
    ///
    /// Features dirty-check caching so repeated calls with unchanged aim/power/cue-ball state
    /// immediately return the cached trajectory span without re-running physics.
    /// </summary>
    public sealed class ShotPredictor
    {
        private const float DefaultSampleInterval = 0.01f;
        private const int DefaultMaxPoints = 160;
        private const float DefaultMaxSimulationTime = 1.8f;
        private const float DefaultCacheEpsilon = 1e-5f;
        private const int DefaultInitialBallCapacity = 16;

        private readonly PhysicsSolver _solver = new PhysicsSolver();
        private BallState[] _scratchBalls;
        private Vector3[] _points;
        private Vector3[] _objectBallPoints;

        private const float ObjectBallHitSpeedSqThreshold = 0.0004f; // (0.02 m/s)^2

        private float _sampleInterval;
        private int _maxPoints;
        private float _maxSimulationTime;
        private bool _stopOnObjectBallImpact;
        private float _cacheEpsilon;

        // Dirty-check cache state
        private bool _hasCache;
        private float _lastYaw;
        private float _lastElevation;
        private float _lastTipX;
        private float _lastTipY;
        private float _lastPower;
        private int _lastCueBallIndex;
        private int _lastBallCount;
        private Vector3 _lastCueBallPosition;
        private bool _lastCueBallPocketed;
        private int _lastCueId = -1;
        private float _lastCuePowerFactor;
        private float _lastCueSpinFactor;
        private float _lastCueDeflectionFactor;

        /// <summary>
        /// Number of valid trajectory points currently stored in <see cref="CachedPoints"/>.
        /// </summary>
        public int PointCount { get; private set; }

        /// <summary>
        /// Read-only view of the most recently computed (or cached) cue ball trajectory points.
        /// </summary>
        public ReadOnlySpan<Vector3> CachedPoints => _points.AsSpan(0, PointCount);

        /// <summary>
        /// True if the most recent <see cref="Predict"/> call returned cached results without re-simulating.
        /// </summary>
        public bool LastCallWasCacheHit { get; private set; }

        /// <summary>
        /// Index of the first non-cue ball struck during the predicted shot, or -1 if no object ball was hit.
        /// </summary>
        public int FirstHitBallIndex { get; private set; } = -1;

        /// <summary>
        /// Cue ball position at the sample where the first object ball impact was detected.
        /// </summary>
        public Vector3 ImpactPoint { get; private set; }

        /// <summary>
        /// Number of valid trajectory points recorded for the first struck object ball.
        /// </summary>
        public int ObjectBallPointCount { get; private set; }

        /// <summary>
        /// Read-only view of the first struck object ball's predicted trajectory points.
        /// </summary>
        public ReadOnlySpan<Vector3> ObjectBallPoints => _objectBallPoints.AsSpan(0, ObjectBallPointCount);

        /// <summary>
        /// Time interval (seconds) between sampled trajectory points. Changing this invalidates the cache.
        /// </summary>
        public float SampleInterval
        {
            get => _sampleInterval;
            set
            {
                float clamped = value < PhysicsSolver.FixedDt ? PhysicsSolver.FixedDt : value;
                if (clamped != _sampleInterval)
                {
                    _sampleInterval = clamped;
                    Invalidate();
                }
            }
        }

        /// <summary>
        /// Maximum number of trajectory points recorded per prediction. Changing this invalidates the cache.
        /// </summary>
        public int MaxPoints
        {
            get => _maxPoints;
            set
            {
                int clamped = value < 2 ? 2 : value;
                if (clamped != _maxPoints)
                {
                    _maxPoints = clamped;
                    if (_points.Length < clamped)
                    {
                        _points = new Vector3[clamped];
                    }
                    if (_objectBallPoints.Length < clamped)
                    {
                        _objectBallPoints = new Vector3[clamped];
                    }
                    Invalidate();
                }
            }
        }

        /// <summary>
        /// Maximum simulated duration (seconds) per prediction. Changing this invalidates the cache.
        /// </summary>
        public float MaxSimulationTime
        {
            get => _maxSimulationTime;
            set
            {
                float clamped = value < PhysicsSolver.FixedDt ? PhysicsSolver.FixedDt : value;
                if (clamped != _maxSimulationTime)
                {
                    _maxSimulationTime = clamped;
                    Invalidate();
                }
            }
        }

        /// <summary>
        /// If true, stops sampling immediately after the cue ball strikes any object ball.
        /// Defaults to false so Jump Shot arcs and Masse curves are captured in full.
        /// Changing this invalidates the cache.
        /// </summary>
        public bool StopOnObjectBallImpact
        {
            get => _stopOnObjectBallImpact;
            set
            {
                if (value != _stopOnObjectBallImpact)
                {
                    _stopOnObjectBallImpact = value;
                    Invalidate();
                }
            }
        }

        /// <summary>
        /// Tolerance used by dirty-check caching to detect unchanged inputs.
        /// </summary>
        public float CacheEpsilon
        {
            get => _cacheEpsilon;
            set => _cacheEpsilon = value < 0f ? 0f : value;
        }

        public ShotPredictor(
            float sampleInterval = DefaultSampleInterval,
            int maxPoints = DefaultMaxPoints,
            float maxSimulationTime = DefaultMaxSimulationTime,
            bool stopOnObjectBallImpact = false,
            int initialBallCapacity = DefaultInitialBallCapacity)
        {
            _sampleInterval = sampleInterval < PhysicsSolver.FixedDt ? PhysicsSolver.FixedDt : sampleInterval;
            _maxPoints = maxPoints < 2 ? 2 : maxPoints;
            _maxSimulationTime = maxSimulationTime < PhysicsSolver.FixedDt ? PhysicsSolver.FixedDt : maxSimulationTime;
            _stopOnObjectBallImpact = stopOnObjectBallImpact;
            _cacheEpsilon = DefaultCacheEpsilon;

            int capacity = initialBallCapacity < 1 ? 1 : initialBallCapacity;
            _scratchBalls = new BallState[capacity];
            _points = new Vector3[_maxPoints];
            _objectBallPoints = new Vector3[_maxPoints];
        }

        /// <summary>
        /// Marks the cached prediction dirty so the next <see cref="Predict"/> call recomputes.
        /// </summary>
        public void Invalidate()
        {
            _hasCache = false;
        }

        /// <summary>
        /// Predicts the cue ball's future 3D trajectory using <see cref="CueCatalog.Default"/> without mutating <paramref name="currentBalls"/>.
        /// </summary>
        public ReadOnlySpan<Vector3> Predict(
            ReadOnlySpan<BallState> currentBalls,
            float yaw,
            float elevation,
            float tipX,
            float tipY,
            float power,
            int cueBallIndex = 0,
            bool forceRecompute = false)
        {
            return Predict(currentBalls, yaw, elevation, tipX, tipY, power, CueCatalog.Default, cueBallIndex, forceRecompute);
        }

        /// <summary>
        /// Predicts the cue ball's future 3D trajectory for a specific <see cref="CueSpec"/> without mutating <paramref name="currentBalls"/>.
        /// Uses <c>allowRandomMiscue: false</c> so the preview line stays deterministic and steady.
        /// Returns cached points immediately if all shot inputs, cue stats, and cue ball state are unchanged within <see cref="CacheEpsilon"/>.
        /// </summary>
        public ReadOnlySpan<Vector3> Predict(
            ReadOnlySpan<BallState> currentBalls,
            float yaw,
            float elevation,
            float tipX,
            float tipY,
            float power,
            CueSpec cue,
            int cueBallIndex = 0,
            bool forceRecompute = false)
        {
            int ballCount = currentBalls.Length;
            if (ballCount == 0 || cueBallIndex < 0 || cueBallIndex >= ballCount)
            {
                PointCount = 0;
                FirstHitBallIndex = -1;
                ImpactPoint = Vector3.Zero;
                ObjectBallPointCount = 0;
                LastCallWasCacheHit = false;
                _hasCache = false;
                return ReadOnlySpan<Vector3>.Empty;
            }

            BallState cueStart = currentBalls[cueBallIndex];

            if (!forceRecompute && IsCacheHit(ballCount, cueStart, yaw, elevation, tipX, tipY, power, cue, cueBallIndex))
            {
                LastCallWasCacheHit = true;
                return _points.AsSpan(0, PointCount);
            }

            LastCallWasCacheHit = false;
            FirstHitBallIndex = -1;
            ImpactPoint = Vector3.Zero;
            ObjectBallPointCount = 0;

            // Ensure scratch buffer has enough capacity without reallocating for smaller counts
            if (_scratchBalls.Length < ballCount)
            {
                _scratchBalls = new BallState[ballCount];
            }

            currentBalls.CopyTo(_scratchBalls);

            // Mark unused trailing slots as pocketed so PhysicsSolver.Step skips them in O(1)
            for (int i = ballCount; i < _scratchBalls.Length; i++)
            {
                _scratchBalls[i].IsPocketed = true;
                _scratchBalls[i].MotionState = BallMotionState.Standing;
            }

            // Record cache keys
            _hasCache = true;
            _lastYaw = yaw;
            _lastElevation = elevation;
            _lastTipX = tipX;
            _lastTipY = tipY;
            _lastPower = power;
            _lastCueBallIndex = cueBallIndex;
            _lastBallCount = ballCount;
            _lastCueBallPosition = cueStart.Position;
            _lastCueBallPocketed = cueStart.IsPocketed;
            _lastCueId = cue.Id;
            _lastCuePowerFactor = cue.PowerFactor;
            _lastCueSpinFactor = cue.SpinFactor;
            _lastCueDeflectionFactor = cue.DeflectionFactor;

            // Always record starting cue ball position
            _points[0] = cueStart.Position;
            PointCount = 1;

            if (cueStart.IsPocketed || float.IsNaN(power) || float.IsInfinity(power) || power <= 0f)
            {
                return _points.AsSpan(0, PointCount);
            }

            _solver.ResetAccumulator();
            _solver.ApplyCueStrike(ref _scratchBalls[cueBallIndex], yaw, elevation, tipX, tipY, power, cue, allowRandomMiscue: false);

            if (!_solver.IsSimulationActive)
            {
                return _points.AsSpan(0, PointCount);
            }

            float elapsed = 0f;
            bool cueStopped = false;
            while (elapsed < _maxSimulationTime)
            {
                if (PointCount >= _maxPoints && (FirstHitBallIndex < 0 || ObjectBallPointCount >= _maxPoints))
                {
                    break;
                }

                float stepDt = _maxSimulationTime - elapsed;
                if (stepDt > _sampleInterval)
                {
                    stepDt = _sampleInterval;
                }

                _solver.Step(_scratchBalls, stepDt);
                elapsed += stepDt;

                ref readonly BallState cueCurrent = ref _scratchBalls[cueBallIndex];
                if (!cueStopped && PointCount < _maxPoints)
                {
                    _points[PointCount] = cueCurrent.Position;
                    PointCount++;
                }

                if (cueCurrent.IsPocketed || cueCurrent.MotionState == BallMotionState.Standing)
                {
                    cueStopped = true;
                }

                // Detect first object ball struck and record its trajectory
                if (FirstHitBallIndex == -1)
                {
                    int hitIdx = FindFirstHitObjectBall(ballCount, cueBallIndex);
                    if (hitIdx >= 0)
                    {
                        FirstHitBallIndex = hitIdx;
                        ImpactPoint = cueCurrent.Position;
                        if (ObjectBallPointCount < _maxPoints)
                        {
                            _objectBallPoints[ObjectBallPointCount] = _scratchBalls[hitIdx].Position;
                            ObjectBallPointCount++;
                        }
                    }
                }
                else
                {
                    ref readonly BallState objCurrent = ref _scratchBalls[FirstHitBallIndex];
                    if (!objCurrent.IsPocketed && ObjectBallPointCount < _maxPoints)
                    {
                        _objectBallPoints[ObjectBallPointCount] = objCurrent.Position;
                        ObjectBallPointCount++;
                    }
                }

                if (!_solver.IsSimulationActive)
                {
                    break;
                }

                if (_stopOnObjectBallImpact && (FirstHitBallIndex >= 0 || HasAnyObjectBallMoved(ballCount, cueBallIndex)))
                {
                    break;
                }

                if (cueStopped)
                {
                    if (FirstHitBallIndex < 0)
                    {
                        break;
                    }

                    ref readonly BallState objCurrent = ref _scratchBalls[FirstHitBallIndex];
                    if (objCurrent.IsPocketed || objCurrent.MotionState == BallMotionState.Standing)
                    {
                        break;
                    }
                }
            }

            return _points.AsSpan(0, PointCount);
        }

        private bool IsCacheHit(
            int ballCount,
            in BallState cueStart,
            float yaw,
            float elevation,
            float tipX,
            float tipY,
            float power,
            in CueSpec cue,
            int cueBallIndex)
        {
            if (!_hasCache)
            {
                return false;
            }

            if (ballCount != _lastBallCount ||
                cueBallIndex != _lastCueBallIndex ||
                cueStart.IsPocketed != _lastCueBallPocketed ||
                cue.Id != _lastCueId)
            {
                return false;
            }

            float eps = _cacheEpsilon;
            if (MathF.Abs(yaw - _lastYaw) > eps ||
                MathF.Abs(elevation - _lastElevation) > eps ||
                MathF.Abs(tipX - _lastTipX) > eps ||
                MathF.Abs(tipY - _lastTipY) > eps ||
                MathF.Abs(power - _lastPower) > eps ||
                MathF.Abs(cue.PowerFactor - _lastCuePowerFactor) > eps ||
                MathF.Abs(cue.SpinFactor - _lastCueSpinFactor) > eps ||
                MathF.Abs(cue.DeflectionFactor - _lastCueDeflectionFactor) > eps)
            {
                return false;
            }

            Vector3 posDelta = cueStart.Position - _lastCueBallPosition;
            return posDelta.LengthSquared() <= (eps * eps);
        }

        private int FindFirstHitObjectBall(int ballCount, int cueBallIndex)
        {
            for (int j = 0; j < ballCount; j++)
            {
                if (j == cueBallIndex)
                {
                    continue;
                }

                ref readonly BallState b = ref _scratchBalls[j];
                if (b.IsPocketed)
                {
                    continue;
                }

                float vxzSq = (b.Velocity.X * b.Velocity.X) + (b.Velocity.Z * b.Velocity.Z);
                if (vxzSq > ObjectBallHitSpeedSqThreshold)
                {
                    return j;
                }
            }

            return -1;
        }

        private bool HasAnyObjectBallMoved(int ballCount, int cueBallIndex)
        {
            for (int i = 0; i < ballCount; i++)
            {
                if (i == cueBallIndex)
                {
                    continue;
                }

                ref readonly BallState b = ref _scratchBalls[i];
                if (!b.IsPocketed && b.MotionState != BallMotionState.Standing)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
