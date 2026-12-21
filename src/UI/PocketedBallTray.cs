using System;
using System.Collections.Generic;
using Godot;
using Billiards.Game;

namespace Billiards.UI
{
    /// <summary>
    /// Horizontal HUD ball-return rail that animates pocketed object balls (1–15)
    /// rolling into lined-up slots from right to left with glossy WPA styling.
    /// </summary>
    public partial class PocketedBallTray : Control
    {
        private const int MaxObjectBalls = 15;
        private const float BadgeWidth = 76f;

        private static readonly Color IvoryColor = new Color(0.97f, 0.96f, 0.93f, 1.0f);
        private static readonly Color InkColor = new Color(0.08f, 0.08f, 0.10f, 1.0f);
        private static readonly Color HighlightColor = new Color(1.0f, 1.0f, 1.0f, 0.42f);
        private static readonly Color ShadowColor = new Color(0.0f, 0.0f, 0.0f, 0.40f);

        private static readonly Color[] WpaColors =
        {
            IvoryColor,                                  // 0: Cue (unused in tray)
            new Color(0.95f, 0.76f, 0.10f, 1.0f),        // 1: Yellow
            new Color(0.09f, 0.35f, 0.72f, 1.0f),        // 2: Blue
            new Color(0.84f, 0.16f, 0.16f, 1.0f),        // 3: Red
            new Color(0.36f, 0.18f, 0.57f, 1.0f),        // 4: Purple
            new Color(0.94f, 0.42f, 0.10f, 1.0f),        // 5: Orange
            new Color(0.07f, 0.44f, 0.23f, 1.0f),        // 6: Green
            new Color(0.49f, 0.12f, 0.15f, 1.0f),        // 7: Burgundy
            new Color(0.09f, 0.09f, 0.11f, 1.0f)         // 8: Black
        };

        [Export]
        public TableManager? TableManager { get; set; }

        [Export]
        public float EntryDelaySeconds { get; set; } = 0.28f;

        [Export]
        public float RollSpeed { get; set; } = 520f;

        [Export]
        public Color FrameColor { get; set; } = new Color(0.11f, 0.09f, 0.08f, 0.88f);

        [Export]
        public Color ChannelColor { get; set; } = new Color(0.04f, 0.05f, 0.07f, 0.92f);

        [Export]
        public Color BorderColor { get; set; } = new Color(0.62f, 0.54f, 0.42f, 0.70f);

        [Export]
        public Color TextColor { get; set; } = new Color(0.92f, 0.94f, 0.96f, 0.92f);

        private struct TrayBall
        {
            public int BallId;
            public float DelayRemaining;
            public float CurrentX;
            public float TargetX;
            public float VelocityX;
            public float RollAngle;
            public bool HasEntered;
            public bool Settled;
        }

        private readonly List<TrayBall> _balls = new List<TrayBall>(MaxObjectBalls);
        private readonly StyleBoxFlat _frameStyle = new StyleBoxFlat();
        private readonly StyleBoxFlat _channelStyle = new StyleBoxFlat();
        private Vector2 _lastSize;

        public int PocketedCount => _balls.Count;

        public override void _Ready()
        {
            MouseFilter = MouseFilterEnum.Ignore;
            ConfigureStyles();

            if (TableManager != null)
            {
                TableManager.BallPocketed += OnBallPocketed;
                TableManager.RackReset += OnRackReset;
            }

            _lastSize = Size;
            QueueRedraw();
        }

        public override void _ExitTree()
        {
            if (TableManager != null)
            {
                TableManager.BallPocketed -= OnBallPocketed;
                TableManager.RackReset -= OnRackReset;
            }
        }

        public void ClearTray()
        {
            if (_balls.Count == 0)
            {
                return;
            }

            _balls.Clear();
            QueueRedraw();
        }

        public override void _Process(double delta)
        {
            if (!Size.IsEqualApprox(_lastSize))
            {
                _lastSize = Size;
                RecalculateSlotTargets();
                QueueRedraw();
            }

            if (_balls.Count == 0)
            {
                return;
            }

            if (!TryGetChannelGeometry(out Rect2 channelRect, out float ballRadius, out float slotPitch))
            {
                return;
            }

            float dt = Mathf.Clamp((float)delta, 0f, 0.05f);
            float entryX = channelRect.End.X - ballRadius - 2f;
            float maxSpeed = Mathf.Max(120f, RollSpeed);
            bool anyMoved = false;

            for (int i = 0; i < _balls.Count; i++)
            {
                TrayBall ball = _balls[i];
                if (ball.Settled)
                {
                    continue;
                }

                anyMoved = true;
                ball.TargetX = ComputeSlotX(channelRect, ballRadius, slotPitch, i);

                if (!ball.HasEntered)
                {
                    ball.DelayRemaining -= dt;
                    if (ball.DelayRemaining <= 0f)
                    {
                        ball.HasEntered = true;
                        ball.DelayRemaining = 0f;
                        ball.CurrentX = Mathf.Max(entryX, ball.TargetX);
                        ball.VelocityX = -maxSpeed * 0.65f;
                    }

                    _balls[i] = ball;
                    continue;
                }

                float oldX = ball.CurrentX;
                float distToTarget = ball.CurrentX - ball.TargetX;

                // Smoothly roll leftward with deceleration into slot, plus a gentle settle bounce on impact.
                if (distToTarget > 0.5f && ball.VelocityX <= 0f)
                {
                    float desiredSpeed = -Mathf.Clamp(distToTarget * 7.5f + 75f, 45f, maxSpeed);
                    ball.VelocityX = Mathf.Lerp(ball.VelocityX, desiredSpeed, Mathf.Clamp(dt * 10f, 0f, 1f));
                }
                else
                {
                    // Gentle spring pull back to exact slot after bounce
                    float springAccel = -distToTarget * 95f - ball.VelocityX * 14f;
                    ball.VelocityX += springAccel * dt;
                }

                ball.CurrentX += ball.VelocityX * dt;

                if (ball.CurrentX < ball.TargetX)
                {
                    ball.CurrentX = ball.TargetX;
                    if (Mathf.Abs(ball.VelocityX) > 35f)
                    {
                        // Gentle settle rebound off the previous ball / left bumper
                        ball.VelocityX = -ball.VelocityX * 0.24f;
                    }
                    else
                    {
                        ball.VelocityX = 0f;
                        ball.Settled = true;
                    }
                }
                else if (Mathf.Abs(ball.CurrentX - ball.TargetX) < 0.35f && Mathf.Abs(ball.VelocityX) < 12f)
                {
                    ball.CurrentX = ball.TargetX;
                    ball.VelocityX = 0f;
                    ball.Settled = true;
                }

                ball.RollAngle += (ball.CurrentX - oldX) / MathF.Max(1f, ballRadius);
                _balls[i] = ball;
            }

            if (anyMoved)
            {
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            Vector2 size = Size;
            if (size.X <= 4f || size.Y <= 4f)
            {
                return;
            }

            // 1. Outer wooden/frosted ball-return rail frame
            _frameStyle.BgColor = FrameColor;
            _frameStyle.BorderColor = BorderColor;
            _frameStyle.SetCornerRadiusAll(10);
            _frameStyle.SetBorderWidthAll(2);
            DrawStyleBox(_frameStyle, new Rect2(Vector2.Zero, size));

            // 2. Left label badge ("BI ĐÃ RƠI" + "X/15")
            Font? font = ThemeDB.FallbackFont;
            if (font != null)
            {
                float badgeCenterW = Mathf.Min(BadgeWidth, size.X * 0.35f);
                DrawString(
                    font,
                    new Vector2(4f, size.Y * 0.42f),
                    "BI ĐÃ RƠI",
                    HorizontalAlignment.Center,
                    badgeCenterW - 4f,
                    10,
                    new Color(TextColor.R, TextColor.G, TextColor.B, 0.72f));

                DrawString(
                    font,
                    new Vector2(4f, size.Y * 0.78f),
                    $"{_balls.Count}/{MaxObjectBalls}",
                    HorizontalAlignment.Center,
                    badgeCenterW - 4f,
                    12,
                    TextColor);
            }

            if (!TryGetChannelGeometry(out Rect2 channelRect, out float ballRadius, out _))
            {
                return;
            }

            // 3. Recessed inner rail channel
            _channelStyle.BgColor = ChannelColor;
            _channelStyle.BorderColor = new Color(BorderColor.R, BorderColor.G, BorderColor.B, 0.30f);
            _channelStyle.SetCornerRadiusAll(8);
            _channelStyle.SetBorderWidthAll(1);
            DrawStyleBox(_channelStyle, channelRect);

            // Subtle guide line along the channel floor
            float floorY = channelRect.Position.Y + channelRect.Size.Y * 0.5f + ballRadius * 0.72f;
            DrawLine(
                new Vector2(channelRect.Position.X + 6f, floorY),
                new Vector2(channelRect.End.X - 6f, floorY),
                new Color(1f, 1f, 1f, 0.08f),
                1f,
                true);

            // 4. Glossy 2D WPA pool balls
            float centerY = channelRect.Position.Y + (channelRect.Size.Y * 0.5f);
            for (int i = 0; i < _balls.Count; i++)
            {
                TrayBall ball = _balls[i];
                if (!ball.HasEntered)
                {
                    continue;
                }

                DrawPoolBall(new Vector2(ball.CurrentX, centerY), ballRadius, ball.BallId, ball.RollAngle, ball.Settled, font);
            }
        }

        private void OnBallPocketed(int ballId)
        {
            // Ignore cue ball (0) and out-of-range IDs
            if (ballId <= 0 || ballId > MaxObjectBalls)
            {
                return;
            }

            // Ignore duplicates
            for (int i = 0; i < _balls.Count; i++)
            {
                if (_balls[i].BallId == ballId)
                {
                    return;
                }
            }

            float targetX = 0f;
            float entryX = 0f;
            if (TryGetChannelGeometry(out Rect2 channelRect, out float ballRadius, out float slotPitch))
            {
                targetX = ComputeSlotX(channelRect, ballRadius, slotPitch, _balls.Count);
                entryX = channelRect.End.X - ballRadius - 2f;
            }

            _balls.Add(new TrayBall
            {
                BallId = ballId,
                DelayRemaining = Mathf.Max(0f, EntryDelaySeconds),
                CurrentX = Mathf.Max(entryX, targetX),
                TargetX = targetX,
                VelocityX = 0f,
                RollAngle = 0f,
                HasEntered = EntryDelaySeconds <= 0f,
                Settled = false
            });

            QueueRedraw();
        }

        private void OnRackReset()
        {
            ClearTray();
        }

        private void RecalculateSlotTargets()
        {
            if (_balls.Count == 0 || !TryGetChannelGeometry(out Rect2 channelRect, out float ballRadius, out float slotPitch))
            {
                return;
            }

            for (int i = 0; i < _balls.Count; i++)
            {
                TrayBall ball = _balls[i];
                ball.TargetX = ComputeSlotX(channelRect, ballRadius, slotPitch, i);
                if (ball.Settled)
                {
                    ball.CurrentX = ball.TargetX;
                }

                _balls[i] = ball;
            }
        }

        private bool TryGetChannelGeometry(out Rect2 channelRect, out float ballRadius, out float slotPitch)
        {
            Vector2 size = Size;
            float padY = 6f;
            float left = Mathf.Min(BadgeWidth, size.X * 0.35f) + 4f;
            float right = size.X - 8f;
            float width = right - left;
            float height = size.Y - (padY * 2f);

            if (width <= 16f || height <= 12f)
            {
                channelRect = default;
                ballRadius = 0f;
                slotPitch = 0f;
                return false;
            }

            channelRect = new Rect2(left, padY, width, height);
            float usableWidth = Mathf.Max(16f, width - 10f);
            float maxRadiusByHeight = (height * 0.5f) - 2.5f;
            float maxRadiusByCount = (usableWidth / MaxObjectBalls) * 0.46f;
            ballRadius = Mathf.Clamp(Mathf.Min(maxRadiusByHeight, maxRadiusByCount), 6f, 14f);
            slotPitch = usableWidth / MaxObjectBalls;
            return true;
        }

        private static float ComputeSlotX(Rect2 channelRect, float ballRadius, float slotPitch, int slotIndex)
        {
            float firstCenterX = channelRect.Position.X + 5f + ballRadius;
            float step = Mathf.Max(ballRadius * 2.05f, slotPitch);
            float maxCenterX = channelRect.End.X - 5f - ballRadius;
            return Mathf.Min(firstCenterX + (slotIndex * step), maxCenterX);
        }

        private void DrawPoolBall(Vector2 center, float radius, int ballId, float rollAngle, bool settled, Font? font)
        {
            bool isStripe = ballId >= 9;
            int colorIndex = isStripe ? ballId - 8 : ballId;
            Color baseColor = (colorIndex >= 1 && colorIndex < WpaColors.Length) ? WpaColors[colorIndex] : IvoryColor;

            // Ground shadow
            DrawCircle(new Vector2(center.X + 1f, center.Y + 2f), radius, ShadowColor);

            if (isStripe)
            {
                // Ivory sphere base
                DrawCircle(center, radius, IvoryColor);

                // Colored equatorial stripe band clipped neatly inside the circle
                float halfBandH = radius * 0.54f;
                float halfChordW = MathF.Sqrt(MathF.Max(0f, (radius * radius) - (halfBandH * halfBandH)));
                DrawRect(
                    new Rect2(center.X - halfChordW, center.Y - halfBandH, halfChordW * 2f, halfBandH * 2f),
                    baseColor);
            }
            else
            {
                // Solid WPA color
                DrawCircle(center, radius, baseColor);
            }

            // Subtle outer rim definition
            DrawArc(center, radius, 0f, Mathf.Tau, 24, new Color(0f, 0f, 0f, 0.45f), 1.0f, true);

            // White number medallion (subtle horizontal shift while rolling, centered once settled)
            float rollShiftX = settled ? 0f : MathF.Sin(rollAngle) * (radius * 0.16f);
            Vector2 badgeCenter = new Vector2(center.X + rollShiftX, center.Y);
            float badgeRadius = radius * 0.50f;
            DrawCircle(badgeCenter, badgeRadius, IvoryColor);

            // Crisp centered ball number
            if (font != null)
            {
                string label = ballId.ToString();
                int fontSize = ballId >= 10 ? 8 : 9;
                float textWidth = radius * 1.4f;
                DrawString(
                    font,
                    new Vector2(badgeCenter.X - (textWidth * 0.5f), badgeCenter.Y + (fontSize * 0.36f)),
                    label,
                    HorizontalAlignment.Center,
                    textWidth,
                    fontSize,
                    InkColor);
            }

            // Glossy phenolic-resin specular highlight
            Vector2 highlightPos = new Vector2(center.X - radius * 0.34f, center.Y - radius * 0.34f);
            DrawCircle(highlightPos, radius * 0.24f, HighlightColor);
        }

        private void ConfigureStyles()
        {
            _frameStyle.AntiAliasing = true;
            _channelStyle.AntiAliasing = true;
        }
    }
}
