using Godot;
using System;
using System.Collections.Generic;

/// <summary>
/// Drives the game turn flow: current player index, turn phase, camera toggle state,
/// win condition (4 souls), camera-toggle / player-rotation input, and multiplayer-ready pause consensus.
/// </summary>
public partial class GameManager : Node
{
	public static GameManager Instance { get; private set; }

	/// <summary>How many players are in the game.</summary>
	[Export] public int PlayerCount { get; private set; } = 1;

	/// <summary>Number of souls required to win (from Rules).</summary>
	public int SoulsToWin { get; private set; } = 4;

	/// <summary>Local player ID (0 in single-player, assigned by network ID later).</summary>
	public int LocalPlayerId { get; set; } = 0;

	/// <summary>Index of the player whose turn / camera focus is active.</summary>
	public int CurrentPlayerIndex { get; private set; } = 0;

	/// <summary>Current turn phase.</summary>
	public TurnPhase Phase { get; private set; } = TurnPhase.Idle;

	/// <summary>Whether the camera is in "deck view" (focused on current player's deck) or "full view" (all players visible).</summary>
	public bool IsDeckView { get; private set; } = true;

	/// <summary>Key used to toggle camera view (default C).</summary>
	[Export] public Key CameraToggleKey { get; set; } = Key.C;

	// --- Multiplayer Pause Consensus State ---
	private readonly HashSet<int> _pausedPlayerIds = new();
	public bool IsLocalMenuOpen { get; private set; } = false;
	public int PausedPlayerCount => _pausedPlayerIds.Count;
	public bool IsAllPlayersPaused => PlayerCount > 0 && _pausedPlayerIds.Count >= PlayerCount;

	/// <summary>Fired when current player changes.</summary>
	public event Action<int> OnCurrentPlayerChanged;
	/// <summary>Fired when camera view toggles.</summary>
	public event Action<bool> OnCameraViewToggled;
	/// <summary>Fired when a player reaches 4 souls and wins.</summary>
	public event Action<int> OnPlayerWon;
	/// <summary>Fired when turn phase changes.</summary>
	public event Action<TurnPhase> OnPhaseChanged;
	/// <summary>Fired when pause menu votes change: (pausedCount, totalPlayers).</summary>
	public event Action<int, int> OnPauseConsensusChanged;

	/// <summary>Per-player state models owned by this session.</summary>
	private readonly Dictionary<int, PlayerState> _playerStates = new();

	/// <summary>
	/// Tracked per-player delegate references so handlers can be cleanly unsubscribed
	/// (no inline lambdas that can't be removed).
	/// </summary>
	private readonly Dictionary<int, (Action<int> OnSouls, Action OnDied)> _playerStateHandlers = new();

	/// <summary>Get a registered PlayerState by player ID, or null if not registered.</summary>
	public PlayerState GetPlayerState(int playerId)
	{
		return _playerStates.TryGetValue(playerId, out var state) ? state : null;
	}

	public override void _Ready()
	{
		Instance = this;

		GD.Print($"[GameManager] _Ready() - PlayerCount={PlayerCount}");

		if (DeckManager.Instance == null)
			GD.PushWarning("[GameManager] DeckManager autoload not found.");
		else
			GD.Print("[GameManager] DeckManager autoload found.");
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		// Lock camera & turn hotkeys while the local player's Escape menu is open
		if (IsLocalMenuOpen) return;

		var input = KeyListener.Instance;
		if (input == null) return;

		// Camera toggle keybind (press, not hold)
		if (input.KeyPress(CameraToggleKey))
		{
			GD.Print("[GameManager] InputMap action 'camera_toggle' -> ToggleCameraView()");
			ToggleCameraView();
			return;
		}

		// Rotate current player left/right (only makes sense in deck view)
		if (!IsDeckView) return;

		if (@event.IsActionPressed("player_prev"))
		{
			GD.Print("[GameManager] InputMap action 'player_prev' -> cycle current player -1");
			SetCurrentPlayer(CurrentPlayerIndex - 1);
			return;
		}

		if (@event.IsActionPressed("player_next"))
		{
			GD.Print("[GameManager] InputMap action 'player_next' -> cycle current player +1");
			SetCurrentPlayer(CurrentPlayerIndex + 1);
		}
	}

	/// <summary>
	/// Records whether a player has their Escape menu open.
	/// Only pauses the Godot SceneTree when ALL players have Escape open.
	/// </summary>
	public void SetPlayerMenuOpen(int playerId, bool isOpen)
	{
		if (isOpen)
			_pausedPlayerIds.Add(playerId);
		else
			_pausedPlayerIds.Remove(playerId);

		if (playerId == LocalPlayerId)
			IsLocalMenuOpen = isOpen;

		bool shouldPause = IsAllPlayersPaused;
		if (GetTree().Paused != shouldPause)
		{
			GetTree().Paused = shouldPause;
			GD.Print($"[GameManager] Tree Paused = {shouldPause} ({_pausedPlayerIds.Count}/{PlayerCount} players)");
		}

		OnPauseConsensusChanged?.Invoke(_pausedPlayerIds.Count, PlayerCount);
	}

	/// <summary>
	/// Clears all pause votes and ensures the game tree is unpaused (used when leaving to Main Menu).
	/// </summary>
	public void ClearPauseVotes()
	{
		_pausedPlayerIds.Clear();
		IsLocalMenuOpen = false;
		GetTree().Paused = false;
		OnPauseConsensusChanged?.Invoke(0, PlayerCount);
	}

	public void ToggleCameraView()
	{
		IsDeckView = !IsDeckView;
		GD.Print($"[GameManager] Camera view toggled -> {(IsDeckView ? "DECK" : "FULL")} (CurrentPlayer={CurrentPlayerIndex})");
		OnCameraViewToggled?.Invoke(IsDeckView);
	}

	public void SetCurrentPlayer(int index)
	{
		if (PlayerCount <= 0)
		{
			GD.PushWarning("[GameManager] SetCurrentPlayer called but PlayerCount <= 0.");
			return;
		}
		int wrapped = ((index % PlayerCount) + PlayerCount) % PlayerCount;
		if (wrapped == CurrentPlayerIndex) return;

		int previous = CurrentPlayerIndex;
		CurrentPlayerIndex = wrapped;
		GD.Print($"[GameManager] Current player changed: {previous} -> {CurrentPlayerIndex} (IsDeckView={IsDeckView})");
		OnCurrentPlayerChanged?.Invoke(CurrentPlayerIndex);

		if (IsDeckView)
			OnCameraViewToggled?.Invoke(true);
	}

	public void NextTurn()
	{
		GD.Print($"[GameManager] NextTurn() - advancing from player {CurrentPlayerIndex}");
		SetCurrentPlayer(CurrentPlayerIndex + 1);
		Phase = TurnPhase.DrawMonster;
		GD.Print($"[GameManager] Phase changed -> {Phase}");
		OnPhaseChanged?.Invoke(Phase);
	}

	public bool CheckWinCondition(int playerIndex, int souls)
	{
		if (souls >= SoulsToWin)
		{
			GD.Print($"[GameManager] WIN CONDITION MET - Player {playerIndex} has {souls} souls (need {SoulsToWin})!");
			Phase = TurnPhase.GameOver;
			GD.Print($"[GameManager] Phase changed -> {Phase}");
			OnPhaseChanged?.Invoke(Phase);
			OnPlayerWon?.Invoke(playerIndex);
			GD.Print($"[GameManager] PLAYER {playerIndex} WINS with {souls} souls!");
			return true;
		}
		GD.Print($"[GameManager] Win condition check: Player {playerIndex} souls={souls} (need {SoulsToWin})");
		return false;
	}

	public void SetupPlayers(int playerCount, Vector2[] handPositions, int soulsToWin = 4)
	{
		PlayerCount = playerCount;
		SoulsToWin = soulsToWin;
		CurrentPlayerIndex = 0;
		IsDeckView = true;
		Phase = TurnPhase.Idle;
		ClearPauseVotes();

		var deckManager = DeckManager.Instance;
		if (deckManager == null) return;

		deckManager.ClearAllDecks();

		for (int i = 0; i < playerCount; i++)
		{
			Vector2 pos = i < handPositions.Length ? handPositions[i] : new Vector2(960 + (i - 1) * 300, 920);
			deckManager.SpawnDeckForPlayer(i, pos);
		}

		GD.Print($"[GameManager] Setup {playerCount} players (SoulsToWin={SoulsToWin}).");
		OnCurrentPlayerChanged?.Invoke(CurrentPlayerIndex);
	}

	/// <summary>
	/// Register a PlayerState for a player so the GameManager can observe souls / HP.
	/// Unsubscribes any prior handlers for this playerId before binding fresh ones.
	/// </summary>

	public void RegisterPlayerState(int playerId, PlayerState state)
	{
		if (state == null) return;

		// Unsubscribe any prior handlers for this playerId before rebinding
		if (_playerStateHandlers.TryGetValue(playerId, out var prior))
		{
			state.OnSoulsChanged -= prior.OnSouls;
			state.OnDied -= prior.OnDied;
		}

		Action<int> onSouls = souls => CheckWinCondition(playerId, souls);
		Action onDied = () => GD.Print($"[GameManager] Player {playerId} died.");

		state.OnSoulsChanged += onSouls;
		state.OnDied += onDied;

		_playerStateHandlers[playerId] = (onSouls, onDied);
		_playerStates[playerId] = state;

		GD.Print($"[GameManager] Registered PlayerState for player {playerId}.");
	}

	/// <summary>
	/// Reset the full game session: unsubscribe all per-player handlers, clear player
	/// states and decks, and reset turn/phase/camera state.
	/// </summary>
	public void ResetSession()
	{
		// Unsubscribe all tracked per-player handlers
		foreach (var kvp in _playerStateHandlers)
		{
			int playerId = kvp.Key;
			var handlers = kvp.Value;

			PlayerState state = GetPlayerState(playerId);
			if (state != null)
			{
				state.OnSoulsChanged -= handlers.OnSouls;
				state.OnDied -= handlers.OnDied;
			}
		}

		_playerStateHandlers.Clear();
		_playerStates.Clear();

		// Clear all decks
		var deckManager = DeckManager.Instance;
		deckManager?.Decks.Clear();

		// Reset turn / phase / camera state
		Phase = TurnPhase.Idle;
		CurrentPlayerIndex = 0;
		IsDeckView = true;

		GD.Print("[GameManager] ResetSession() complete - all session state cleared.");
	}
}

public enum TurnPhase
{
	Idle,
	DrawMonster,
	CombatResolution,
	Rewards,
	BuyPhase,
	InteractionPhase,
	GameOver
}
