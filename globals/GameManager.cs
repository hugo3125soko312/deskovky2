using Godot;
using System;
using System.Collections.Generic;

/// <summary>
/// Drives the game turn flow: current player index, turn phase, camera toggle state,
/// win condition (4 souls), and camera-toggle keybind / player-rotation input.
/// </summary>
public partial class GameManager : Node
{
	public static GameManager Instance { get; private set; }

	/// <summary>How many players are in the game.</summary>
	[Export] public int PlayerCount { get; private set; } = 1;

	/// <summary>Index of the player whose turn / camera focus is active.</summary>
	public int CurrentPlayerIndex { get; private set; } = 0;

	/// <summary>Current turn phase.</summary>
	public TurnPhase Phase { get; private set; } = TurnPhase.Idle;

	/// <summary>Whether the camera is in "deck view" (focused on current player's deck) or "full view" (all players visible).</summary>
	public bool IsDeckView { get; private set; } = true;

	/// <summary>Key used to toggle camera view (default C).</summary>
	[Export] public Key CameraToggleKey { get; set; } = Key.C;

	/// <summary>Fired when current player changes.</summary>
	public event Action<int> OnCurrentPlayerChanged;
	/// <summary>Fired when camera view toggles.</summary>
	public event Action<bool> OnCameraViewToggled;
	/// <summary>Fired when a player reaches 4 souls and wins.</summary>
	public event Action<int> OnPlayerWon;
	/// <summary>Fired when turn phase changes.</summary>
	public event Action<TurnPhase> OnPhaseChanged;

	public override void _Ready()
	{
		Instance = this;

		GD.Print($"[GameManager] _Ready() - PlayerCount={PlayerCount}, CameraToggleKey={CameraToggleKey}");

		// Ensure every player has a deck via DeckManager
		if (DeckManager.Instance == null)
			GD.PushWarning("[GameManager] DeckManager autoload not found.");
		else
			GD.Print("[GameManager] DeckManager autoload found.");
	}

	public override void _Process(double delta)
	{
		HandleInput();
	}

	private void HandleInput()
	{
		var input = KeyListener.Instance;
		if (input == null) return;

		// Camera toggle keybind (press, not hold)
		if (input.KeyPress(CameraToggleKey))
		{
			GD.Print($"[GameManager] Keybind pressed: CameraToggleKey={CameraToggleKey} -> ToggleCameraView()");
			ToggleCameraView();
		}

		// Rotate current player left/right (only makes sense in deck view)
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
	/// Toggle between deck view (focused on current player) and full game space view.
	/// </summary>
	public void ToggleCameraView()
	{
		IsDeckView = !IsDeckView;
		GD.Print($"[GameManager] Camera view toggled -> {(IsDeckView ? "DECK" : "FULL")} (CurrentPlayer={CurrentPlayerIndex})");
		OnCameraViewToggled?.Invoke(IsDeckView);
	}

	/// <summary>
	/// Set the current player (wraps around player count).
	/// </summary>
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

		// When switching players in deck view, re-focus camera on the new player's deck
		if (IsDeckView)
			OnCameraViewToggled?.Invoke(true);
	}

	/// <summary>
	/// Advance to the next player's turn.
	/// </summary>
	public void NextTurn()
	{
		GD.Print($"[GameManager] NextTurn() - advancing from player {CurrentPlayerIndex}");
		SetCurrentPlayer(CurrentPlayerIndex + 1);
		Phase = TurnPhase.DrawMonster;
		GD.Print($"[GameManager] Phase changed -> {Phase}");
		OnPhaseChanged?.Invoke(Phase);
	}

	/// <summary>
	/// Check win condition: first player to 4 souls wins.
	/// </summary>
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

	/// <summary>
	/// Initialize players and their decks.
	/// </summary>
	public void SetupPlayers(int playerCount, Vector2[] handPositions)
	{
		PlayerCount = playerCount;
		CurrentPlayerIndex = 0;

		var deckManager = DeckManager.Instance;
		if (deckManager == null) return;

		for (int i = 0; i < playerCount; i++)
		{
			Vector2 pos = i < handPositions.Length ? handPositions[i] : new Vector2(960 + (i - 1) * 300, 920);
			deckManager.SpawnDeckForPlayer(i, pos);
		}

		GD.Print($"[GameManager] Setup {playerCount} players.");
		OnCurrentPlayerChanged?.Invoke(CurrentPlayerIndex);
	}

	/// <summary>
	/// Register a PlayerState for a player so the GameManager can observe souls / HP.
	/// </summary>
	public void RegisterPlayerState(int playerId, PlayerState state)
	{
		if (state == null) return;
		state.OnSoulsChanged += souls => CheckWinCondition(playerId, souls);
		state.OnDied += () => GD.Print($"[GameManager] Player {playerId} died.");
	}
}

/// <summary>Turn phases in the game loop.</summary>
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
