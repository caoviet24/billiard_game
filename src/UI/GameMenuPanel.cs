using System.Collections.Generic;
using Godot;
using Billiards.Game;
using Billiards.Physics;

namespace Billiards.UI
{
    /// <summary>
    /// Unified collapsible HUD menu and quick camera view bar.
    /// Programmatically constructs a dark frosted, mobile-friendly UI inside <see cref="_Ready"/>
    /// with <see cref="Control.FocusModeEnum.None"/> on all interactive controls so Spacebar
    /// power charging is never stolen.
    /// </summary>
    public partial class GameMenuPanel : Control
    {
        [Export]
        public TableManager? TableManager { get; set; }

        [Export]
        public CueController? CueController { get; set; }

        [Export]
        public CameraRig? CameraRig { get; set; }

        [Export]
        public AimLineRenderer? AimLineRenderer { get; set; }

        [Export]
        public ElevationControl? ElevationControl { get; set; }

        [Export]
        public SpinPad? SpinPad { get; set; }

        private static readonly Color PanelBgColor = new Color(0.08f, 0.10f, 0.14f, 0.90f);
        private static readonly Color PanelBorderColor = new Color(0.55f, 0.62f, 0.72f, 0.55f);
        private static readonly Color ButtonBgNormal = new Color(0.16f, 0.20f, 0.27f, 0.92f);
        private static readonly Color ButtonBgHover = new Color(0.22f, 0.28f, 0.37f, 0.96f);
        private static readonly Color ButtonBgPressed = new Color(0.12f, 0.16f, 0.22f, 0.96f);
        private static readonly Color ActiveBgNormal = new Color(0.15f, 0.52f, 0.82f, 0.96f);
        private static readonly Color ActiveBgHover = new Color(0.20f, 0.58f, 0.88f, 0.98f);
        private static readonly Color ActiveBorderColor = new Color(0.55f, 0.85f, 1.0f, 0.95f);
        private static readonly Color SectionTitleColor = new Color(0.65f, 0.78f, 0.92f, 1.0f);
        private static readonly Color TextNormalColor = new Color(0.94f, 0.96f, 0.98f, 1.0f);

        private StyleBoxFlat _panelStyle = null!;
        private StyleBoxFlat _btnNormalStyle = null!;
        private StyleBoxFlat _btnHoverStyle = null!;
        private StyleBoxFlat _btnPressedStyle = null!;
        private StyleBoxFlat _btnActiveNormalStyle = null!;
        private StyleBoxFlat _btnActiveHoverStyle = null!;

        private Button _menuToggleButton = null!;
        private HBoxContainer _quickCameraBar = null!;
        private PanelContainer _menuDrawer = null!;
        private VBoxContainer _cueListContainer = null!;

        private Button _camAimButton = null!;
        private Button _camOverviewButton = null!;
        private Button _camTopDownButton = null!;

        private Button _speedSlowButton = null!;
        private Button _speedMediumButton = null!;
        private Button _speedFastButton = null!;

        private Button _tabPlayButton = null!;
        private Button _tabBreakButton = null!;
        private Button _tabJumpButton = null!;

        private CheckButton _aimAssistCheck = null!;
        private CheckButton _showCameraBarCheck = null!;
        private readonly Button[] _aimLevelButtons = new Button[5];
        private Label _aimLevelSubtitle = null!;

        private static readonly string[] AimLevelLabels =
        {
            "Mức 1: Bi cái + Bi mục tiêu",
            "Mức 2: Đường bi cái (100%)",
            "Mức 3: Đường bi cái (2/3)",
            "Mức 4: Đường bi cái (1/3)",
            "Mức 5: Tối thiểu (15%)"
        };

        private readonly List<(int CueId, Button Button)> _cueButtons = new List<(int, Button)>();
        private CueCategory _selectedCategory = CueCategory.Play;

        public bool IsMenuOpen => _menuDrawer != null && _menuDrawer.Visible;

        public override void _Ready()
        {
            MouseFilter = MouseFilterEnum.Ignore;
            CreateStyles();
            BuildUi();
            SubscribeSignals();
            RefreshAllHighlights();
        }

        public override void _ExitTree()
        {
            if (CameraRig != null)
            {
                CameraRig.ViewModeChanged -= OnCameraViewModeChanged;
            }

            if (CueController != null)
            {
                CueController.RotationSpeedChanged -= OnRotationSpeedChanged;
                CueController.CueSpecChanged -= OnCueSpecChanged;
            }

            if (AimLineRenderer != null)
            {
                AimLineRenderer.AimAssistLevelChanged -= OnAimAssistLevelChanged;
            }
        }

        public void SetMenuOpen(bool open)
        {
            if (_menuDrawer == null)
            {
                return;
            }

            _menuDrawer.Visible = open;
            ApplyButtonActiveState(_menuToggleButton, open);
        }

        private void CreateStyles()
        {
            _panelStyle = MakeBox(PanelBgColor, PanelBorderColor, 2, 10, 12, 10);
            _btnNormalStyle = MakeBox(ButtonBgNormal, PanelBorderColor, 1, 7, 10, 6);
            _btnHoverStyle = MakeBox(ButtonBgHover, PanelBorderColor, 1, 7, 10, 6);
            _btnPressedStyle = MakeBox(ButtonBgPressed, PanelBorderColor, 1, 7, 10, 6);
            _btnActiveNormalStyle = MakeBox(ActiveBgNormal, ActiveBorderColor, 2, 7, 10, 6);
            _btnActiveHoverStyle = MakeBox(ActiveBgHover, ActiveBorderColor, 2, 7, 10, 6);
        }

        private static StyleBoxFlat MakeBox(
            Color bg,
            Color border,
            int borderWidth,
            int radius,
            int padH,
            int padV)
        {
            StyleBoxFlat box = new StyleBoxFlat
            {
                BgColor = bg,
                BorderColor = border,
                ContentMarginLeft = padH,
                ContentMarginRight = padH,
                ContentMarginTop = padV,
                ContentMarginBottom = padV,
                AntiAliasing = true
            };
            box.SetBorderWidthAll(borderWidth);
            box.SetCornerRadiusAll(radius);
            return box;
        }

        private void BuildUi()
        {
            // 1. Top-left compact bar: [☰ Menu] + toggleable Quick Camera Bar
            HBoxContainer topBar = new HBoxContainer
            {
                Name = "TopBar",
                Position = Vector2.Zero,
                MouseFilter = MouseFilterEnum.Ignore
            };
            topBar.AddThemeConstantOverride("separation", 8);
            AddChild(topBar);

            _menuToggleButton = CreateStyledButton("☰ Menu", 92f, 38f);
            _menuToggleButton.Pressed += () => SetMenuOpen(!_menuDrawer.Visible);
            topBar.AddChild(_menuToggleButton);

            _quickCameraBar = new HBoxContainer
            {
                Name = "QuickCameraBar",
                Visible = true,
                MouseFilter = MouseFilterEnum.Ignore
            };
            _quickCameraBar.AddThemeConstantOverride("separation", 6);
            topBar.AddChild(_quickCameraBar);

            _camAimButton = CreateStyledButton("Ngắm cơ", 84f, 38f);
            _camAimButton.Pressed += () => CameraRig?.SetViewMode(CameraViewMode.Aim);
            _quickCameraBar.AddChild(_camAimButton);

            _camOverviewButton = CreateStyledButton("Toàn cảnh", 92f, 38f);
            _camOverviewButton.Pressed += () => CameraRig?.SetViewMode(CameraViewMode.Overview);
            _quickCameraBar.AddChild(_camOverviewButton);

            _camTopDownButton = CreateStyledButton("Trên xuống", 96f, 38f);
            _camTopDownButton.Pressed += () => CameraRig?.SetViewMode(CameraViewMode.TopDown);
            _quickCameraBar.AddChild(_camTopDownButton);

            // 2. Collapsible Menu Panel below ☰ Menu
            _menuDrawer = new PanelContainer
            {
                Name = "MenuDrawer",
                Visible = false,
                Position = new Vector2(0f, 46f),
                CustomMinimumSize = new Vector2(344f, 0f),
                MouseFilter = MouseFilterEnum.Stop
            };
            _menuDrawer.AddThemeStyleboxOverride("panel", _panelStyle);
            AddChild(_menuDrawer);

            ScrollContainer scroll = new ScrollContainer
            {
                Name = "MenuScroll",
                CustomMinimumSize = new Vector2(320f, 496f),
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
                MouseFilter = MouseFilterEnum.Pass
            };
            _menuDrawer.AddChild(scroll);

            VBoxContainer content = new VBoxContainer
            {
                Name = "MenuContent",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                MouseFilter = MouseFilterEnum.Pass
            };
            content.AddThemeConstantOverride("separation", 10);
            scroll.AddChild(content);

            // Section 1 — Thao tác nhanh
            content.AddChild(CreateSectionHeader("Thao tác nhanh"));
            HBoxContainer quickActions = new HBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            quickActions.AddThemeConstantOverride("separation", 6);
            content.AddChild(quickActions);

            Button resetRackBtn = CreateStyledButton("Xếp lại bi", 0f, 34f, expand: true);
            resetRackBtn.Pressed += () => TableManager?.ResetRack();
            quickActions.AddChild(resetRackBtn);

            Button resetAngleBtn = CreateStyledButton("Góc 0°", 0f, 34f, expand: true);
            resetAngleBtn.Pressed += () => ElevationControl?.ResetElevation();
            quickActions.AddChild(resetAngleBtn);

            Button resetSpinBtn = CreateStyledButton("Tâm bi", 0f, 34f, expand: true);
            resetSpinBtn.Pressed += () => SpinPad?.ResetSpin();
            quickActions.AddChild(resetSpinBtn);

            content.AddChild(new HSeparator());

            // Section 2 — Hỗ trợ & Hiển thị
            content.AddChild(CreateSectionHeader("Hỗ trợ & Hiển thị"));

            _aimAssistCheck = CreateStyledCheckButton(
                "Hỗ trợ đường ngắm",
                AimLineRenderer == null || AimLineRenderer.IsAimAssistEnabled);
            _aimAssistCheck.Toggled += (on) => AimLineRenderer?.SetAimAssistEnabled(on);
            content.AddChild(_aimAssistCheck);

            HBoxContainer aimLevelRow = new HBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            aimLevelRow.AddThemeConstantOverride("separation", 5);
            content.AddChild(aimLevelRow);

            for (int level = 1; level <= 5; level++)
            {
                Button levelBtn = CreateStyledButton(level.ToString(), 0f, 30f, expand: true);
                int capturedLevel = level;
                levelBtn.Pressed += () =>
                {
                    AimLineRenderer?.SetAimAssistLevelInt(capturedLevel);
                    UpdateAimLevelHighlights(capturedLevel);
                };
                aimLevelRow.AddChild(levelBtn);
                _aimLevelButtons[level - 1] = levelBtn;
            }

            _aimLevelSubtitle = new Label
            {
                Text = AimLevelLabels[0],
                MouseFilter = MouseFilterEnum.Ignore
            };
            _aimLevelSubtitle.AddThemeFontSizeOverride("font_size", 11);
            _aimLevelSubtitle.AddThemeColorOverride("font_color", new Color(0.76f, 0.84f, 0.92f, 0.90f));
            content.AddChild(_aimLevelSubtitle);

            _showCameraBarCheck = CreateStyledCheckButton("Hiện nút Góc nhìn", true);
            _showCameraBarCheck.Toggled += (on) =>
            {
                if (_quickCameraBar != null)
                {
                    _quickCameraBar.Visible = on;
                }
            };
            content.AddChild(_showCameraBarCheck);

            content.AddChild(new HSeparator());

            // Section 3 — Tốc độ xoay cơ
            content.AddChild(CreateSectionHeader("Tốc độ xoay cơ"));
            HBoxContainer speedRow = new HBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            speedRow.AddThemeConstantOverride("separation", 6);
            content.AddChild(speedRow);

            _speedSlowButton = CreateStyledButton("Chậm", 0f, 34f, expand: true);
            _speedSlowButton.Pressed += () => CueController?.SetRotationSpeedPreset(CueController.RotationSpeedPreset.Slow);
            speedRow.AddChild(_speedSlowButton);

            _speedMediumButton = CreateStyledButton("Trung bình", 0f, 34f, expand: true);
            _speedMediumButton.Pressed += () => CueController?.SetRotationSpeedPreset(CueController.RotationSpeedPreset.Medium);
            speedRow.AddChild(_speedMediumButton);

            _speedFastButton = CreateStyledButton("Nhanh", 0f, 34f, expand: true);
            _speedFastButton.Pressed += () => CueController?.SetRotationSpeedPreset(CueController.RotationSpeedPreset.Fast);
            speedRow.AddChild(_speedFastButton);

            content.AddChild(new HSeparator());

            // Section 4 — Chọn cơ (10 cây — 3 loại)
            content.AddChild(CreateSectionHeader("Chọn cơ (10 cây — 3 loại)"));
            HBoxContainer tabRow = new HBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            tabRow.AddThemeConstantOverride("separation", 6);
            content.AddChild(tabRow);

            _tabPlayButton = CreateStyledButton("Cơ đánh", 0f, 32f, expand: true);
            _tabPlayButton.Pressed += () => SelectCategory(CueCategory.Play);
            tabRow.AddChild(_tabPlayButton);

            _tabBreakButton = CreateStyledButton("Cơ phá", 0f, 32f, expand: true);
            _tabBreakButton.Pressed += () => SelectCategory(CueCategory.Break);
            tabRow.AddChild(_tabBreakButton);

            _tabJumpButton = CreateStyledButton("Cơ nhảy", 0f, 32f, expand: true);
            _tabJumpButton.Pressed += () => SelectCategory(CueCategory.Jump);
            tabRow.AddChild(_tabJumpButton);

            _cueListContainer = new VBoxContainer
            {
                Name = "CueList",
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            _cueListContainer.AddThemeConstantOverride("separation", 6);
            content.AddChild(_cueListContainer);

            RebuildCueList();
        }

        private void SubscribeSignals()
        {
            if (CameraRig != null)
            {
                CameraRig.ViewModeChanged += OnCameraViewModeChanged;
            }

            if (CueController != null)
            {
                CueController.RotationSpeedChanged += OnRotationSpeedChanged;
                CueController.CueSpecChanged += OnCueSpecChanged;
                _selectedCategory = CueController.CurrentCue.Category;
                RebuildCueList();
            }

            if (AimLineRenderer != null)
            {
                AimLineRenderer.AimAssistLevelChanged += OnAimAssistLevelChanged;
            }
        }

        private void SelectCategory(CueCategory category)
        {
            if (_selectedCategory == category)
            {
                return;
            }

            _selectedCategory = category;
            RebuildCueList();
            UpdateCategoryTabHighlights();
        }

        private void RebuildCueList()
        {
            foreach (Node child in _cueListContainer.GetChildren())
            {
                child.QueueFree();
            }

            _cueButtons.Clear();

            CueSpec[] allCues = CueCatalog.All;
            for (int i = 0; i < allCues.Length; i++)
            {
                CueSpec spec = allCues[i];
                if (spec.Category != _selectedCategory)
                {
                    continue;
                }

                int spinPercent = Mathf.RoundToInt(spec.MaxTipOffsetFraction * 100f);
                string label = $"{spec.Name}\nLực: {spec.MaxPower:0.0} | Xoáy: {spinPercent}% | Ngắm: {spec.AimPreviewSeconds:0.0}s | Nặng: {spec.CueMass:0.00}kg";

                Button cueBtn = CreateStyledButton(label, 0f, 52f, expand: true);
                cueBtn.Alignment = HorizontalAlignment.Left;
                cueBtn.AddThemeFontSizeOverride("font_size", 12);

                int capturedId = spec.Id;
                cueBtn.Pressed += () =>
                {
                    CueController?.SelectCueById(capturedId);
                    UpdateCueListHighlights();
                };

                _cueListContainer.AddChild(cueBtn);
                _cueButtons.Add((capturedId, cueBtn));
            }

            UpdateCueListHighlights();
        }

        private void RefreshAllHighlights()
        {
            UpdateCameraHighlights();
            UpdateRotationSpeedHighlights();
            UpdateAimLevelHighlights(AimLineRenderer != null ? (int)AimLineRenderer.AssistLevel : 1);
            UpdateCategoryTabHighlights();
            UpdateCueListHighlights();
        }

        private void UpdateAimLevelHighlights(int level)
        {
            int clamped = Mathf.Clamp(level, 1, 5);
            for (int i = 0; i < _aimLevelButtons.Length; i++)
            {
                ApplyButtonActiveState(_aimLevelButtons[i], (i + 1) == clamped);
            }

            if (_aimLevelSubtitle != null)
            {
                _aimLevelSubtitle.Text = AimLevelLabels[clamped - 1];
            }
        }

        private void OnAimAssistLevelChanged(int level)
        {
            UpdateAimLevelHighlights(level);
        }

        private void UpdateCameraHighlights()
        {
            CameraViewMode mode = CameraRig != null ? CameraRig.CurrentMode : CameraViewMode.Overview;
            ApplyButtonActiveState(_camAimButton, mode == CameraViewMode.Aim);
            ApplyButtonActiveState(_camOverviewButton, mode == CameraViewMode.Overview);
            ApplyButtonActiveState(_camTopDownButton, mode == CameraViewMode.TopDown);
        }

        private void UpdateRotationSpeedHighlights()
        {
            CueController.RotationSpeedPreset preset = CueController != null
                ? CueController.RotationSpeed
                : CueController.RotationSpeedPreset.Medium;

            ApplyButtonActiveState(_speedSlowButton, preset == CueController.RotationSpeedPreset.Slow);
            ApplyButtonActiveState(_speedMediumButton, preset == CueController.RotationSpeedPreset.Medium);
            ApplyButtonActiveState(_speedFastButton, preset == CueController.RotationSpeedPreset.Fast);
        }

        private void UpdateCategoryTabHighlights()
        {
            ApplyButtonActiveState(_tabPlayButton, _selectedCategory == CueCategory.Play);
            ApplyButtonActiveState(_tabBreakButton, _selectedCategory == CueCategory.Break);
            ApplyButtonActiveState(_tabJumpButton, _selectedCategory == CueCategory.Jump);
        }

        private void UpdateCueListHighlights()
        {
            int activeCueId = CueController != null ? CueController.CurrentCue.Id : CueCatalog.Default.Id;
            for (int i = 0; i < _cueButtons.Count; i++)
            {
                (int cueId, Button button) = _cueButtons[i];
                ApplyButtonActiveState(button, cueId == activeCueId);
            }
        }

        private void OnCameraViewModeChanged(string _)
        {
            UpdateCameraHighlights();
        }

        private void OnRotationSpeedChanged(int _)
        {
            UpdateRotationSpeedHighlights();
        }

        private void OnCueSpecChanged(int _)
        {
            UpdateCueListHighlights();
        }

        private Label CreateSectionHeader(string title)
        {
            Label label = new Label
            {
                Text = title,
                MouseFilter = MouseFilterEnum.Ignore
            };
            label.AddThemeFontSizeOverride("font_size", 13);
            label.AddThemeColorOverride("font_color", SectionTitleColor);
            return label;
        }

        private Button CreateStyledButton(string text, float minWidth, float minHeight, bool expand = false)
        {
            Button btn = new Button
            {
                Text = text,
                FocusMode = FocusModeEnum.None,
                CustomMinimumSize = new Vector2(minWidth, minHeight),
                SizeFlagsHorizontal = expand ? SizeFlags.ExpandFill : SizeFlags.ShrinkBegin
            };
            btn.AddThemeFontSizeOverride("font_size", 13);
            btn.AddThemeColorOverride("font_color", TextNormalColor);
            btn.AddThemeColorOverride("font_hover_color", TextNormalColor);
            btn.AddThemeColorOverride("font_pressed_color", TextNormalColor);
            ApplyButtonActiveState(btn, false);
            return btn;
        }

        private CheckButton CreateStyledCheckButton(string text, bool initialValue)
        {
            CheckButton check = new CheckButton
            {
                Text = text,
                ButtonPressed = initialValue,
                FocusMode = FocusModeEnum.None,
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            check.AddThemeFontSizeOverride("font_size", 13);
            check.AddThemeColorOverride("font_color", TextNormalColor);
            check.AddThemeColorOverride("font_hover_color", TextNormalColor);
            check.AddThemeColorOverride("font_pressed_color", TextNormalColor);
            return check;
        }

        private void ApplyButtonActiveState(Button button, bool active)
        {
            button.AddThemeStyleboxOverride("normal", active ? _btnActiveNormalStyle : _btnNormalStyle);
            button.AddThemeStyleboxOverride("hover", active ? _btnActiveHoverStyle : _btnHoverStyle);
            button.AddThemeStyleboxOverride("pressed", _btnPressedStyle);
        }
    }
}
