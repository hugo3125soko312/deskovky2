using Godot;
using System;

public partial class EcapeMenu : CanvasLayer
{
	[Signal]
	public delegate void MenuOpenedEventHandler();

	[Signal]
	public delegate void MenuClosedEventHandler();

	[ExportGroup("Scene Navigation")]
	[Export(PropertyHint.File, "*.tscn")]
	public string OptionsScenePath { get; set; } = "res://scenes/OptionsMenuScr/OptionsMenuScene.tscn";

	[Export(PropertyHint.File, "*.tscn")]
	public string MainMenuScenePath { get; set; } = "res://scenes/MainMenuScr/MainMenuScene.tscn";

	[ExportGroup("Animation & Style")]
	[Export] public float AnimDuration { get; set; } = 0.25f;
	[Export] public float DarkAlpha { get; set; } = 0.70f;
	[Export] public float DrawerWidth { get; set; } = 360f;
	[Export] public bool CloseOnBackdropClick { get; set; } = true;

	private ColorRect _dimRect;
	private PanelContainer _sidebar;
	private Label _statusLabel;
	private Button _resumeBtn;
	private Button _optionsBtn;
	private Button _mainMenuBtn;
	private Button _quitBtn;
	private Control _optionsOverlayContainer;

	private bool _isMenuOpen = false;
	private Tween _activeTween;
	private Control _activeOptionsOverlay;

	public override void _Ready()
	{
		// Keep menu & animations running even when all players pause the tree
		ProcessMode = ProcessModeEnum.Always;

		_dimRect = GetNode<ColorRect>("DimBackground");
		_sidebar = GetNode<PanelContainer>("SidebarPanel");
		_statusLabel = GetNode<Label>("SidebarPanel/MarginContainer/VBoxContainer/StatusLabel");
		_resumeBtn = GetNode<Button>("SidebarPanel/MarginContainer/VBoxContainer/ResumeButton");
		_optionsBtn = GetNode<Button>("SidebarPanel/MarginContainer/VBoxContainer/OptionsButton");
		_mainMenuBtn = GetNode<Button>("SidebarPanel/MarginContainer/VBoxContainer/MainMenuButton");
		_quitBtn = GetNode<Button>("SidebarPanel/MarginContainer/VBoxContainer/QuitButton");
		_optionsOverlayContainer = GetNode<Control>("OptionsOverlayContainer");

		Visible = false;
		_optionsOverlayContainer.Visible = false;

		Color dimColor = _dimRect.Modulate;
		dimColor.A = 0f;
		_dimRect.Modulate = dimColor;

		_sidebar.CustomMinimumSize = new Vector2(DrawerWidth, 0);
		_sidebar.Size = new Vector2(DrawerWidth, _sidebar.Size.Y);
		_sidebar.Position = new Vector2(-DrawerWidth, _sidebar.Position.Y);

		_resumeBtn.Pressed += OnResumePressed;
		_optionsBtn.Pressed += OnOptionsPressed;
		_mainMenuBtn.Pressed += OnMainMenuPressed;
		_quitBtn.Pressed += OnQuitPressed;
		_dimRect.GuiInput += OnDimBackgroundGuiInput;

		if (GameManager.Instance != null)
			GameManager.Instance.OnPauseConsensusChanged += OnPauseConsensusChanged;
	}

	public override void _ExitTree()
	{
		_resumeBtn.Pressed -= OnResumePressed;
		_optionsBtn.Pressed -= OnOptionsPressed;
		_mainMenuBtn.Pressed -= OnMainMenuPressed;
		_quitBtn.Pressed -= OnQuitPressed;
		_dimRect.GuiInput -= OnDimBackgroundGuiInput;

		if (GameManager.Instance != null)
		{
			GameManager.Instance.OnPauseConsensusChanged -= OnPauseConsensusChanged;
			if (_isMenuOpen)
				GameManager.Instance.SetPlayerMenuOpen(GameManager.Instance.LocalPlayerId, false);
		}
	}

	public override void _Input(InputEvent @event)
	{
		if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.Echo)
		{
			Key key = keyEvent.Keycode != Key.None ? keyEvent.Keycode : keyEvent.PhysicalKeycode;
			if (key == Key.Escape)
			{
				if (_activeOptionsOverlay != null)
					CloseOptionsOverlay();
				else
					ToggleMenu();

				GetViewport().SetInputAsHandled();
			}
		}
	}

	public void ToggleMenu()
	{
		if (_isMenuOpen)
			CloseMenu();
		else
			OpenMenu();
	}

	public void OpenMenu()
	{
		if (_isMenuOpen) return;
		_isMenuOpen = true;
		Visible = true;
		_sidebar.Visible = true;

		if (GameManager.Instance != null)
		{
			GameManager.Instance.SetPlayerMenuOpen(GameManager.Instance.LocalPlayerId, true);
			UpdateStatusLabel(GameManager.Instance.PausedPlayerCount, GameManager.Instance.PlayerCount);
		}
		else
		{
			GetTree().Paused = true;
			_statusLabel.Text = "Game Paused";
		}

		EmitSignal(SignalName.MenuOpened);

		if (_activeTween != null && _activeTween.IsValid())
			_activeTween.Kill();

		_activeTween = CreateTween().SetParallel(true).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
		_activeTween.SetPauseMode(Tween.TweenPauseMode.Process);
		_activeTween.TweenProperty(_dimRect, "modulate:a", DarkAlpha, AnimDuration);
		_activeTween.TweenProperty(_sidebar, "position:x", 0.0f, AnimDuration);

		_resumeBtn.GrabFocus();
	}

	public void CloseMenu()
	{
		if (!_isMenuOpen) return;
		_isMenuOpen = false;
		CloseOptionsOverlay();

		if (GameManager.Instance != null)
			GameManager.Instance.SetPlayerMenuOpen(GameManager.Instance.LocalPlayerId, false);
		else
			GetTree().Paused = false;

		EmitSignal(SignalName.MenuClosed);

		if (_activeTween != null && _activeTween.IsValid())
			_activeTween.Kill();

		_activeTween = CreateTween().SetParallel(true).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
		_activeTween.SetPauseMode(Tween.TweenPauseMode.Process);
		_activeTween.TweenProperty(_dimRect, "modulate:a", 0.0f, AnimDuration * 0.8f);
		_activeTween.TweenProperty(_sidebar, "position:x", -_sidebar.Size.X, AnimDuration * 0.8f);

		_activeTween.Chain().TweenCallback(Callable.From(() =>
		{
			if (!_isMenuOpen)
				Visible = false;
		}));
	}

	private void OnDimBackgroundGuiInput(InputEvent @event)
	{
		if (!CloseOnBackdropClick || _activeOptionsOverlay != null) return;
		if (@event is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left)
		{
			CloseMenu();
			GetViewport().SetInputAsHandled();
		}
	}

	private void OnPauseConsensusChanged(int pausedCount, int totalPlayers)
	{
		UpdateStatusLabel(pausedCount, totalPlayers);
	}

	private void UpdateStatusLabel(int pausedCount, int totalPlayers)
	{
		if (_statusLabel == null) return;

		if (totalPlayers <= 1 || pausedCount >= totalPlayers)
			_statusLabel.Text = "Game Paused";
		else
			_statusLabel.Text = $"Waiting for players ({pausedCount}/{totalPlayers})";
	}

	private void OnResumePressed() => CloseMenu();

	private void OnOptionsPressed()
	{
		if (_activeOptionsOverlay != null) return;

		if (!ResourceLoader.Exists(OptionsScenePath))
		{
			GD.PrintErr($"[EcapeMenu] OptionsScenePath not found: {OptionsScenePath}");
			return;
		}

		var packed = GD.Load<PackedScene>(OptionsScenePath);
		var instance = packed.Instantiate<Control>();

		if (instance is OptionsManager optionsMgr)
		{
			optionsMgr.IsOverlayMode = true;
			optionsMgr.OnBackRequested += CloseOptionsOverlay;
		}

		_activeOptionsOverlay = instance;
		_optionsOverlayContainer.AddChild(instance);
		_optionsOverlayContainer.Visible = true;
		_sidebar.Visible = false;
	}

	private void CloseOptionsOverlay()
	{
		if (_activeOptionsOverlay == null) return;

		if (_activeOptionsOverlay is OptionsManager optionsMgr)
			optionsMgr.OnBackRequested -= CloseOptionsOverlay;

		_activeOptionsOverlay.QueueFree();
		_activeOptionsOverlay = null;
		_optionsOverlayContainer.Visible = false;

		if (_isMenuOpen)
		{
			_sidebar.Visible = true;
			_optionsBtn.GrabFocus();
		}
	}

	private void OnMainMenuPressed()
	{
		if (GameManager.Instance != null)
			GameManager.Instance.ClearPauseVotes();
		else
			GetTree().Paused = false;

		Error err = GetTree().ChangeSceneToFile(MainMenuScenePath);
		if (err != Error.Ok)
			GD.PrintErr($"[EcapeMenu] Failed to load Main Menu ({MainMenuScenePath}): {err}");
	}

	private void OnQuitPressed()
	{
		GetTree().Quit();
	}
}
