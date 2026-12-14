using Godot;
using System;

// Make sure this matches the filename: MainMenu.cs
public partial class MainMenu : Control
{
	[Export] private Button _playButton;
	[Export] private Button _optionsButton;
	[Export] private Button _quitButton;

	[Export(PropertyHint.File, "*.tscn")] 
	private string _optionsScenePath = "res://scenes/OptionsMenuScr/OptionsMenuScene.tscn";

	[Export(PropertyHint.File, "*.tscn")] 
	private string _gameScenePath = "res://scenes/GameScr/Game.tscn";

	private bool _isLoadingGame = false;
	private bool _gameSceneRequested = false;
	private bool _preloadCompletedLogged = false;

	public override void _Ready()
	{
		// --- PLAY BUTTON ---
		if (_playButton == null) 
			_playButton = GetNodeOrNull<Button>("VBoxContainer/PlayButton");
			
		if (_playButton != null)
			_playButton.Pressed += OnPlayButtonPressed;
		else
			GD.PrintErr("[MainMenu] PlayButton not found!");

		// --- OPTIONS BUTTON ---
		if (_optionsButton == null) 
			_optionsButton = GetNodeOrNull<Button>("VBoxContainer/OptionsButton");
			
		if (_optionsButton != null)
			_optionsButton.Pressed += OnOptionsButtonPressed;
		else
			GD.PrintErr("[MainMenu] OptionsButton not found!");

		// --- QUIT BUTTON ---
		if (_quitButton == null) 
			_quitButton = GetNodeOrNull<Button>("VBoxContainer/QuitButton");
			
		if (_quitButton != null)
			_quitButton.Pressed += OnQuitButtonPressed;
		else
			GD.PrintErr("[MainMenu] QuitButton not found!");

		// Start background loading of Game scene immediately
		StartGameScenePreload();
	}

	private void StartGameScenePreload()
	{
		Error err = ResourceLoader.LoadThreadedRequest(_gameScenePath);
		if (err == Error.Ok)
		{
			GD.Print($"[MainMenu] Background preload started for: {_gameScenePath}");
		}
		else
		{
			GD.PrintErr($"[MainMenu] Failed to start background preload: {err}");
		}
	}

	public override void _Process(double delta)
	{
		// Poll threaded load status while waiting for user to click Play
		if (!_gameSceneRequested && !_isLoadingGame)
		{
			var status = ResourceLoader.LoadThreadedGetStatus(_gameScenePath);
			if (status == ResourceLoader.ThreadLoadStatus.Loaded && !_preloadCompletedLogged)
			{
				GD.Print($"[MainMenu] Game scene preload completed in background");
				_preloadCompletedLogged = true;
			}
			else if (status == ResourceLoader.ThreadLoadStatus.Failed)
			{
				GD.PrintErr($"[MainMenu] Game scene preload failed");
			}
			else if (status == ResourceLoader.ThreadLoadStatus.InvalidResource)
			{
				GD.PrintErr($"[MainMenu] Game scene preload invalid resource");
			}
			// InProgress = still loading, do nothing
		}
	}

	private void OnPlayButtonPressed()
	{
		if (_isLoadingGame)
		{
			GD.Print("[MainMenu] Already loading game scene, ignoring double-click");
			return;
		}

		_gameSceneRequested = true;
		_isLoadingGame = true;

		var status = ResourceLoader.LoadThreadedGetStatus(_gameScenePath);
		
		if (status == ResourceLoader.ThreadLoadStatus.Loaded)
		{
			// Already loaded - use it immediately
			GD.Print($"[MainMenu] Game scene already preloaded, switching immediately");
			SwitchToGameScene();
		}
		else if (status == ResourceLoader.ThreadLoadStatus.InProgress)
		{
			// Still loading - give immediate UI feedback and poll in _Process
			GD.Print($"[MainMenu] Game scene still loading, showing Loading... state");
			UpdatePlayButtonLoadingState(true);
		}
		else if (status == ResourceLoader.ThreadLoadStatus.Failed || status == ResourceLoader.ThreadLoadStatus.InvalidResource)
		{
			// Preload failed - fall back to synchronous load
			GD.PrintErr($"[MainMenu] Preload failed ({status}), falling back to synchronous load");
			FallbackToSynchronousLoad();
		}
		else
		{
			// Unexpected status - fall back
			GD.PrintErr($"[MainMenu] Unexpected preload status ({status}), falling back to synchronous load");
			FallbackToSynchronousLoad();
		}
	}

	private void UpdatePlayButtonLoadingState(bool isLoading)
	{
		if (_playButton != null)
		{
			_playButton.Disabled = isLoading;
			_playButton.Text = isLoading ? "Loading..." : "Play";
		}
	}

	private void SwitchToGameScene()
	{
		var packedScene = ResourceLoader.LoadThreadedGet(_gameScenePath) as PackedScene;
		if (packedScene != null)
		{
			Error error = GetTree().ChangeSceneToPacked(packedScene);
			if (error != Error.Ok)
			{
				GD.PrintErr($"[MainMenu -> ERROR] Failed to change to packed scene: {error}");
				FallbackToSynchronousLoad();
			}
			else
			{
				GD.Print($"[MainMenu] ChangeSceneToPacked succeeded!");
			}
		}
		else
		{
			GD.PrintErr($"[MainMenu] LoadThreadedGet returned null, falling back");
			FallbackToSynchronousLoad();
		}
	}

	private void FallbackToSynchronousLoad()
	{
		GD.Print($"[MainMenu] Fallback: synchronous ChangeSceneToFile");
		Error error = GetTree().ChangeSceneToFile(_gameScenePath);
		if (error != Error.Ok)
		{
			GD.PrintErr($"[MainMenu -> ERROR] Fallback also failed: {error}");
		}
		else
		{
			GD.Print($"[MainMenu] Fallback ChangeSceneToFile succeeded!");
		}
		_isLoadingGame = false;
		UpdatePlayButtonLoadingState(false);
	}

	private void OnOptionsButtonPressed()
	{
		GD.Print($"[MainMenu] Loading Options Scene: {_optionsScenePath}");
		Error error = GetTree().ChangeSceneToFile(_optionsScenePath);
		
		if (error != Error.Ok)
			GD.PrintErr($"[MainMenu -> ERROR] Failed to load options scene. Error Code: {error}");
	}

	private void OnQuitButtonPressed()
	{
		GD.Print("[MainMenu] Quitting game...");
		GetTree().Quit(); 
	}
}
