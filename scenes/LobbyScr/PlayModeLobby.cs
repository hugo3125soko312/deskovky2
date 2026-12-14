using Godot;
using System;

/// <summary>
/// Play Mode Lobby scene: Solo (local turns) and LAN Multiplayer panels.
/// Handles host/join/rejoin flow, seat roster display, and match start.
/// </summary>
public partial class PlayModeLobby : Control
{
	// --- Solo Panel ---
	[Export] private Button _playButton;
	[Export] private SpinBox _soloPlayerCountSpin;
	[Export] private Button _startSoloButton;

	// --- LAN Panel ---
	[Export] private LineEdit _lanPlayerNameInput;
	[Export] private LineEdit _lanAddressInput;
	[Export] private LineEdit _lanPortInput;
	[Export] private SpinBox _lanMaxPlayersSpin;
	[Export] private Button _hostButton;
	[Export] private Button _joinButton;
	[Export] private Button _startMatchButton;
	[Export] private VBoxContainer _seatRosterContainer;
	[Export] private RichTextLabel _seatRosterList;
	[Export] private Button _leaveButton;
	[Export] private Button _backButton;

	private bool _isHost = false;
	private int _lastKnownMaxPlayers = 4;

	public override void _Ready()
	{
		GD.Print("[PlayModeLobby] _Ready() started.");

		// Wire Solo Panel
		if (_startSoloButton != null) _startSoloButton.Pressed += OnStartSoloPressed;
		else GD.PrintErr("[PlayModeLobby] StartSoloButton not found!");

		if (_soloPlayerCountSpin != null)
		{
			_soloPlayerCountSpin.MinValue = 2;
			_soloPlayerCountSpin.MaxValue = 6;
			_soloPlayerCountSpin.Value = 4;
		}

		// Wire LAN Panel
		if (_hostButton != null) _hostButton.Pressed += OnHostPressed;
		else GD.PrintErr("[PlayModeLobby] HostButton not found!");

		if (_joinButton != null) _joinButton.Pressed += OnJoinPressed;
		else GD.PrintErr("[PlayModeLobby] JoinButton not found!");

		if (_startMatchButton != null) _startMatchButton.Pressed += OnStartMatchPressed;
		else GD.PrintErr("[PlayModeLobby] StartMatchButton not found!");

		if (_leaveButton != null) _leaveButton.Pressed += OnLeavePressed;
		else GD.PrintErr("[PlayModeLobby] LeaveButton not found!");

		if (_backButton != null) _backButton.Pressed += OnBackPressed;
		else GD.PrintErr("[PlayModeLobby] BackButton not found!");

		if (_lanAddressInput != null) _lanAddressInput.Text = "127.0.0.1";
		if (_lanPortInput != null) _lanPortInput.Text = "7777";
		if (_lanMaxPlayersSpin != null)
		{
			_lanMaxPlayersSpin.MinValue = 2;
			_lanMaxPlayersSpin.MaxValue = 6;
			_lanMaxPlayersSpin.Value = 4;
		}

		// Initialize player name from GlobalSettings
		if (GlobalSettings.Instance != null && _lanPlayerNameInput != null)
		{
			if (GlobalSettings.Instance.Settings.TryGetValue("Player Name", out Variant nameVal))
				_lanPlayerNameInput.Text = nameVal.AsString();
		}

		// Subscribe to NetworkManager events
		if (NetworkManager.Instance != null)
		{
			NetworkManager.Instance.OnLobbyUpdated += RefreshSeatRoster;
			NetworkManager.Instance.OnMatchStarted += OnMatchStarted;
		}

		// Initial seat roster state
		RefreshSeatRoster();

		GD.Print("[PlayModeLobby] _Ready() complete.");
	}

	public override void _ExitTree()
	{
		if (NetworkManager.Instance != null)
		{
			NetworkManager.Instance.OnLobbyUpdated -= RefreshSeatRoster;
			NetworkManager.Instance.OnMatchStarted -= OnMatchStarted;
		}
		base._ExitTree();
	}

	private void OnStartSoloPressed()
	{
		GD.Print("[PlayModeLobby] Start Solo pressed.");

		// Ensure any existing network session is cleaned up
		if (NetworkManager.Instance != null)
			NetworkManager.Instance.DisconnectSession();

		// Configure GameManager for local-only multiplayer
		if (GameManager.Instance != null)
		{
			GameManager.Instance.IsMultiplayer = false;
			GameManager.Instance.PendingPlayerCount = (int)_soloPlayerCountSpin.Value;
		}

		// Load Game scene
		GetTree().ChangeSceneToFile("res://scenes/GameScr/Game.tscn");
	}

	private void OnHostPressed()
	{
		if (!int.TryParse(_lanPortInput?.Text, out int port)) port = 7777;
		int maxPlayers = (int)(_lanMaxPlayersSpin?.Value ?? 4);
		string playerName = _lanPlayerNameInput?.Text?.Trim() ?? "Host";

		if (string.IsNullOrWhiteSpace(playerName))
		{
			ShowFeedback("Enter a player name!");
			return;
		}

		GD.Print($"[PlayModeLobby] Hosting on port {port}, maxPlayers={maxPlayers}, name={playerName}");

		var err = NetworkManager.Instance?.HostGame(port, maxPlayers, playerName);
		if (err == Error.Ok)
		{
			_isHost = true;
			_lastKnownMaxPlayers = maxPlayers;
			UpdateLanUIForHost();
		}
		else
		{
			ShowFeedback($"Host failed: {err}");
		}
	}

	private void OnJoinPressed()
	{
		string address = _lanAddressInput?.Text?.Trim() ?? "127.0.0.1";
		if (!int.TryParse(_lanPortInput?.Text, out int port)) port = 7777;
		string playerName = _lanPlayerNameInput?.Text?.Trim() ?? "Player";

		if (string.IsNullOrWhiteSpace(playerName))
		{
			ShowFeedback("Enter a player name!");
			return;
		}

		GD.Print($"[PlayModeLobby] Joining {address}:{port} as {playerName}");

		// Store for potential rejoin
		NetworkManager.Instance?.StoreLastSession(address, port, playerName);

		var err = NetworkManager.Instance?.JoinGame(address, port, playerName);
		if (err != Error.Ok)
		{
			ShowFeedback($"Join failed: {err}");
		}
		// OnLobbyUpdated will fire when sync arrives
	}

	private void OnStartMatchPressed()
	{
		if (!_isHost)
		{
			ShowFeedback("Only the host can start the match!");
			return;
		}

		GD.Print("[PlayModeLobby] Host requested match start.");
		NetworkManager.Instance?.RequestStartMatch();
	}

	private void OnLeavePressed()
	{
		GD.Print("[PlayModeLobby] Leave/Disconnect pressed.");
		NetworkManager.Instance?.DisconnectSession();
		_isHost = false;
		UpdateLanUIForHost();
		RefreshSeatRoster();
	}

	private void OnBackPressed()
	{
		GD.Print("[PlayModeLobby] Back to Main Menu pressed.");
		
		// Disconnect if in a session
		if (NetworkManager.Instance != null && NetworkManager.Instance.IsOnline)
			NetworkManager.Instance.DisconnectSession();

		GetTree().ChangeSceneToFile("res://scenes/MainMenuScr/MainMenuScene.tscn");
	}

	private void RefreshSeatRoster()
	{
		if (_seatRosterList == null || NetworkManager.Instance == null) return;

		var nm = NetworkManager.Instance;
		var sb = new System.Text.StringBuilder();
		sb.AppendLine("[center][b]Seat Roster[/b][/center]");

		int maxPlayers = _isHost ? _lastKnownMaxPlayers : nm.MaxPlayers;
		if (maxPlayers <= 0) maxPlayers = 6;

		for (int seat = 0; seat < maxPlayers; seat++)
		{
			string name = nm.GetSeatName(seat);
			bool isDisconnected = nm.DisconnectedSeats.Contains(seat);
			bool isLocalSeat = (nm.GetLocalSeat() == seat);

			string tag = "";
			if (seat == 0 && nm.IsHost) tag += " [color=yellow](HOST)[/color]";
			if (isDisconnected) tag += " [color=red](DISCONNECTED - REJOINABLE)[/color]";
			if (isLocalSeat) tag += " [color=lime](YOU)[/color]";

			if (!string.IsNullOrEmpty(name))
				sb.AppendLine($"Seat {seat}: {name}{tag}");
			else
				sb.AppendLine($"Seat {seat}: [color=gray][Empty]{tag}[/color]");
		}

		_seatRosterList.Text = sb.ToString();
	}

	private void UpdateLanUIForHost()
	{
		if (_hostButton != null) _hostButton.Disabled = _isHost;
		if (_joinButton != null) _joinButton.Disabled = _isHost;
		if (_lanAddressInput != null) _lanAddressInput.Editable = !_isHost;
		if (_lanPortInput != null) _lanPortInput.Editable = !_isHost;
		if (_lanMaxPlayersSpin != null) _lanMaxPlayersSpin.Editable = !_isHost;
		if (_startMatchButton != null) _startMatchButton.Disabled = !_isHost;
	}

	private void OnMatchStarted(int playerCount, int sharedSeed)
	{
		GD.Print($"[PlayModeLobby] OnMatchStarted: playerCount={playerCount}, seed={sharedSeed}");

		// Configure GameManager and DeckManager for multiplayer
		if (GameManager.Instance != null)
		{
			GameManager.Instance.IsMultiplayer = true;
			GameManager.Instance.PendingPlayerCount = playerCount;
		}

		if (DeckManager.Instance != null)
			DeckManager.Instance.SetRandomSeed(sharedSeed);

		// Unsubscribe before scene change
		if (NetworkManager.Instance != null)
		{
			NetworkManager.Instance.OnLobbyUpdated -= RefreshSeatRoster;
			NetworkManager.Instance.OnMatchStarted -= OnMatchStarted;
		}

		// Transition to Game scene
		GetTree().ChangeSceneToFile("res://scenes/GameScr/Game.tscn");
	}

	private void ShowFeedback(string message)
	{
		GD.Print($"[PlayModeLobby] Feedback: {message}");
		// Could add a feedback label to the lobby scene if desired
	}
}