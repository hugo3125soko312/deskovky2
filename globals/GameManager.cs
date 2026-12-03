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

	public override void _Ready()
	{
		Instance = this;

		GD.Print($"[GameManager] _Ready() - PlayerCount={PlayerCount}, CameraToggleKey={CameraToggleKey}");

		if (DeckManager.Instance == null)
			GD.PushWarning("[GameManager] DeckManager autoload not found.");
		else
			GD.Print("[GameManager] DeckManager autoload found.");
	}

	public override void _Process(double delta)
	{
		// Lock camera & turn hotkeys while the local player's Escape menu is open
		if (IsLocalMenuOpen) return;

		HandleInput();
	}

	private void HandleInput()
	{
		var input = KeyListener.Instance;
		if (input == null) return;

		if (input.KeyPress(CameraToggleKey))
		{
			GD.Print($"[GameManager] Keybind pressed: CameraToggleKey={CameraToggleKey} -> ToggleCameraView()");
			ToggleCameraView();
		}

		if (IsDeckView)
		{
			if (input.KeyPress(Key.Left))
			{
				GD.Print("[GameManager] Keybind pressed: Left arrow -> rotate current player -1");
				SetCurrentPlayer(CurrentPlayerIndex - 1);
			}
			else if (input.KeyPress(Key.Right))
			{
				GD.Print("[GameManager] Keybind pressed: Right arrow -> rotate current player +1");
				SetCurrentPlayer(CurrentPlayerIndex + 1);
			}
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
		if (souls >= 4)
		{
			GD.Print($"[GameManager] WIN CONDITION MET - Player {playerIndex} has {souls} souls!");
			Phase = TurnPhase.GameOver;
			GD.Print($"[GameManager] Phase changed -> {Phase}");
			OnPhaseChanged?.Invoke(Phase);
			OnPlayerWon?.Invoke(playerIndex);
			GD.Print($"[GameManager] PLAYER {playerIndex} WINS with {souls} souls!");
			return true;
		}
		GD.Print($"[GameManager] Win condition check: Player {playerIndex} souls={souls} (need 4)");
		return false;
	}

	public void SetupPlayers(int playerCount, Vector2[] handPositions)
	{
		PlayerCount = playerCount;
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

		GD.Print($"[GameManager] Setup {playerCount} players.");
		OnCurrentPlayerChanged?.Invoke(CurrentPlayerIndex);
	}

	public void RegisterPlayerState(int playerId, PlayerState state)
	{
		if (state == null) return;
		state.OnSoulsChanged += souls => CheckWinCondition(playerId, souls);
		state.OnDied += () => GD.Print($"[GameManager] Player {playerId} died.");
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
