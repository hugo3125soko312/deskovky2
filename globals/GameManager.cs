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

	/// <summary>Pending player count set by lobby before entering Game scene.</summary>
	public int PendingPlayerCount { get; set; } = 0;

	/// <summary>Local player ID (0 in single-player, assigned by network ID later).</summary>
	public int LocalPlayerId
	{
		get => _localPlayerId;
		set
		{
			if (PlayerCount <= 0) return;
			int clamped = Mathf.Clamp(value, 0, PlayerCount - 1);
			if (clamped == _localPlayerId) return;
			_localPlayerId = clamped;
			GD.Print($"[GameManager] LocalPlayerId changed -> {_localPlayerId}");
			OnLocalPlayerChanged?.Invoke(_localPlayerId);
		}
	}
	private int _localPlayerId = 0;

	/// <summary>Fired when the local player (hotseat seat) changes.</summary>
	public event Action<int> OnLocalPlayerChanged;

	/// <summary>
	/// When true, NextTurn() and SetCurrentPlayer() automatically update LocalPlayerId to the active player.
	/// Default true for hotseat; set false to let the player manually switch seats via HUD/input.
	/// In multiplayer mode, this is forced to false to lock each peer to their assigned seat.
	/// </summary>
	public bool FollowActiveTurn { get; set; } = true;

	/// <summary>
	/// True when running in multiplayer mode (NetworkManager session active).
	/// Locks FollowActiveTurn=false and LocalPlayerId to NetworkManager seat.
	/// </summary>
	public bool IsMultiplayer { get; set; } = false;

	/// <summary>
	/// Seats whose peer disconnected mid-match (synced from NetworkManager).
	/// Actions from these seats are blocked until they rejoin or host forces skip.
	/// </summary>
	public readonly HashSet<int> DisconnectedSeats = new();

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

	/// <summary>Fired when an action is successfully executed.</summary>
	public event Action<GameAction> OnActionExecuted;

	/// <summary>Per-turn counters for the current player.</summary>
	private int _cardsPlayedThisTurn = 0;
	private int _drawsThisTurn = 0;
	private GameRulesConfig _rules;

	/// <summary>Get or set the GameRulesConfig for rule validation.</summary>
	public GameRulesConfig Rules
	{
		get => _rules;
		set => _rules = value;
	}

	/// <summary>Cards played this turn by current player.</summary>
	public int CardsPlayedThisTurn => _cardsPlayedThisTurn;

	/// <summary>Draws performed this turn by current player.</summary>
	public int DrawsThisTurn => _drawsThisTurn;

	/// <summary>Reset per-turn counters.</summary>
	private void ResetTurnCounters()
	{
		_cardsPlayedThisTurn = 0;
		_drawsThisTurn = 0;
	}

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
		GD.Print($"[GameManager] Current player changed: {previous} -> {CurrentPlayerIndex} (IsDeckView={IsDeckView}, IsMultiplayer={IsMultiplayer})");
		OnCurrentPlayerChanged?.Invoke(CurrentPlayerIndex);

		// In multiplayer, lock LocalPlayerId to network seat (FollowActiveTurn is forced false)
		// In hotseat, FollowActiveTurn controls whether LocalPlayerId follows the turn
		if (FollowActiveTurn && !IsMultiplayer)
		{
			LocalPlayerId = CurrentPlayerIndex;
		}

		if (IsDeckView)
			OnCameraViewToggled?.Invoke(true);
	}

	/// <summary>
	/// Validate and execute a game action. Returns true if action was executed, false if rejected.
	/// </summary>
	/// <param name="action">The action to execute.</param>
	/// <param name="rejectReason">Out parameter with rejection reason if action was invalid.</param>
	/// <returns>True if action was accepted and executed.</returns>
	public bool TryExecuteAction(GameAction action, out string rejectReason)
	{
		rejectReason = "";

		if (action == null)
		{
			rejectReason = "Action is null";
			return false;
		}

		// Validate turn ownership
		if (action.PlayerId != CurrentPlayerIndex)
		{
			rejectReason = $"Not your turn (current player: {CurrentPlayerIndex}, action player: {action.PlayerId})";
			return false;
		}

		// Get player state
		var state = GetPlayerState(action.PlayerId);
		if (state == null)
		{
			rejectReason = $"Player {action.PlayerId} state not found";
			return false;
		}

		// Validate player is alive
		if (state.IsDead)
		{
			rejectReason = "Player is dead";
			return false;
		}

		// In multiplayer, block actions from disconnected seats
		if (IsMultiplayer && DisconnectedSeats.Contains(action.PlayerId))
		{
			rejectReason = "Player disconnected";
			return false;
		}

		// Validate phase rules
		if (Phase == TurnPhase.GameOver)
		{
			rejectReason = "Game is over";
			return false;
		}

		// Phase-specific validation
		switch (action.Type)
		{
			case GameAction.ActionType.DrawCard:
				if (Phase != TurnPhase.Start && Phase != TurnPhase.Action)
				{
					rejectReason = $"Cannot draw in phase {Phase}";
					return false;
				}
				if (_rules != null && _rules.MaxDrawsPerTurn > 0 && _drawsThisTurn >= _rules.MaxDrawsPerTurn)
				{
					rejectReason = $"Max draws per turn reached ({_rules.MaxDrawsPerTurn})";
					return false;
				}
				break;

			case GameAction.ActionType.PlayCard:
			case GameAction.ActionType.EquipCard:
				if (Phase != TurnPhase.Action)
				{
					rejectReason = $"Cannot play cards in phase {Phase}";
					return false;
				}
				if (_rules != null && _rules.MaxCardsPlayedPerTurn > 0 && _cardsPlayedThisTurn >= _rules.MaxCardsPlayedPerTurn)
				{
					rejectReason = $"Max cards played per turn reached ({_rules.MaxCardsPlayedPerTurn})";
					return false;
				}
				break;

			case GameAction.ActionType.EndTurn:
				// Can end turn from Action or End phase
				if (Phase != TurnPhase.Action && Phase != TurnPhase.End)
				{
					rejectReason = $"Cannot end turn in phase {Phase}";
					return false;
				}
				break;

			case GameAction.ActionType.ActivateEquipment:
				if (Phase != TurnPhase.Action)
				{
					rejectReason = $"Cannot activate equipment in phase {Phase}";
					return false;
				}
				break;

			case GameAction.ActionType.PassPriority:
				if (Phase != TurnPhase.Action)
				{
					rejectReason = $"Cannot pass priority in phase {Phase}";
					return false;
				}
				break;
		}

		// Execute the action
		ExecuteActionInternal(action);
		OnActionExecuted?.Invoke(action);
		return true;
	}

	/// <summary>
	/// Internal action execution - increments counters and delegates to GameNode for effect resolution.
	/// </summary>
	private void ExecuteActionInternal(GameAction action)
	{
		switch (action.Type)
		{
			case GameAction.ActionType.DrawCard:
				_drawsThisTurn++;
				break;
			case GameAction.ActionType.PlayCard:
			case GameAction.ActionType.EquipCard:
				_cardsPlayedThisTurn++;
				break;
		}
		GD.Print($"[GameManager] Executed {action} (CardsPlayedThisTurn={_cardsPlayedThisTurn}, DrawsThisTurn={_drawsThisTurn})");
	}

	/// <summary>
	/// Advance to the next turn phase. Call after phase-specific logic completes.
	/// </summary>
	public void AdvancePhase()
	{
		switch (Phase)
		{
			case TurnPhase.Start:
				Phase = TurnPhase.Action;
				ResetTurnCounters();
				GD.Print($"[GameManager] Phase -> {Phase}");
				OnPhaseChanged?.Invoke(Phase);
				break;
			case TurnPhase.Action:
				Phase = TurnPhase.End;
				GD.Print($"[GameManager] Phase -> {Phase}");
				OnPhaseChanged?.Invoke(Phase);
				break;
			case TurnPhase.End:
				// NextTurn handles moving to next player and setting phase to DrawMonster
				NextTurn();
				break;
		}
	}

	/// <summary>
	/// Begin a new turn for the current player: set phase to Start, auto-draw, then advance to Action.
	/// Resolves passive equipment bonuses and revives dead players at start of their turn.
	/// </summary>
	public void BeginTurn()
	{
		Phase = TurnPhase.Start;
		GD.Print($"[GameManager] Phase -> {Phase}");
		OnPhaseChanged?.Invoke(Phase);

		// Revive dead player at start of their turn
		var playerState = GetPlayerState(CurrentPlayerIndex);
		if (playerState != null && playerState.IsDead)
		{
			int restoreHp = _rules != null ? _rules.StartingHP : 2;
			playerState.Revive(restoreHp);
			GD.Print($"[GameManager] Player {CurrentPlayerIndex} revived with {restoreHp} HP at start of turn.");
		}

		// Auto-draw cards per turn
		if (_rules != null && _rules.DrawPerTurn > 0)
		{
			for (int i = 0; i < _rules.DrawPerTurn; i++)
			{
				var drawAction = GameAction.DrawCard(CurrentPlayerIndex);
				if (!TryExecuteAction(drawAction, out _))
				{
					GD.Print($"[GameManager] Auto-draw {i + 1}/{_rules.DrawPerTurn} failed");
					break;
				}
			}
		}

		// Resolve passive equipment bonuses (Block/Damage from equipped cards)
		_ResolvePassiveEquipmentBonuses();

		// Advance to Action phase
		AdvancePhase();
	}

	/// <summary>
	/// Resolve passive equipment bonuses for the current player.
	/// Sums Block and Damage from equipped cards in PlayerState.EquippedItemIds.
	/// </summary>
	private void _ResolvePassiveEquipmentBonuses()
	{
		if (_rules == null) return;

		var playerState = GetPlayerState(CurrentPlayerIndex);
		if (playerState == null) return;

		// Get deck manager for card data lookup
		var deckManager = DeckManager.Instance;
		if (deckManager == null) return;

		int totalBlock = 0;
		int totalDamage = 0;

		foreach (var itemId in playerState.EquippedItemIds)
		{
			var cardData = deckManager.GetCardData(itemId);
			if (cardData != null && (cardData.IsPassiveEquipment || cardData.Category == CardCategory.Equipment))
			{
				if (cardData.Block > 0)
				{
					totalBlock += cardData.Block;
				}
				if (cardData.Damage > 0)
				{
					totalDamage += cardData.Damage;
				}
			}
		}

		if (totalBlock > 0)
		{
			// Apply block to current turn shield via GameNode
			// We'll use an event or direct call - for now, log it
			GD.Print($"[GameManager] Player {CurrentPlayerIndex} passive equipment grants {totalBlock} Block.");
			// The actual block application will be handled by GameNode via OnActionExecuted or we can expose it
		}

		if (totalDamage > 0)
		{
			GD.Print($"[GameManager] Player {CurrentPlayerIndex} passive equipment grants {totalDamage} Damage per turn.");
		}
	}

	public void NextTurn()
	{
		GD.Print($"[GameManager] NextTurn() - advancing from player {CurrentPlayerIndex}");
		SetCurrentPlayer(CurrentPlayerIndex + 1);
		BeginTurn();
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

		// Begin the first player's turn
		BeginTurn();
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
	/// Manually set the local player ID (hotseat seat). Clamped to [0, PlayerCount-1].
	/// Does NOT change the active turn player - only which seat the local human is viewing.
	/// </summary>
	public void SetLocalPlayer(int playerId)
	{
		LocalPlayerId = playerId;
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

		// Reset multiplayer flag so subsequent Solo games work cleanly
		IsMultiplayer = false;
		PendingPlayerCount = 0;
		DisconnectedSeats.Clear();
		FollowActiveTurn = true;

		GD.Print("[GameManager] ResetSession() complete - all session state cleared (IsMultiplayer reset).");
	}

	/// <summary>
	/// Force-skip the turn of a disconnected player in multiplayer.
	/// Call this from the host when a disconnected player hasn't rejoined and the table is soft-locked.
	/// Advances CurrentPlayerIndex to the next connected player.
	/// </summary>
	public void ForceSkipDisconnectedTurn(int seatIndex)
	{
		if (!IsMultiplayer)
		{
			GD.PushWarning("[GameManager] ForceSkipDisconnectedTurn called but not in multiplayer mode.");
			return;
		}

		if (!DisconnectedSeats.Contains(seatIndex))
		{
			GD.Print($"[GameManager] Seat {seatIndex} is not disconnected, cannot force skip.");
			return;
		}

		if (CurrentPlayerIndex != seatIndex)
		{
			GD.Print($"[GameManager] Current player ({CurrentPlayerIndex}) is not the disconnected seat ({seatIndex}), no skip needed.");
			return;
		}

		GD.Print($"[GameManager] Force-skipping disconnected seat {seatIndex}.");
		
		// If we're the host, broadcast the force-skip to all peers via RPC
		if (NetworkManager.Instance != null && NetworkManager.Instance.IsHost)
		{
			NetworkManager.Instance.BroadcastForceSkipDisconnectedTurn(seatIndex);
		}
		else
		{
			// Local execution (should only happen on host, but safety fallback)
			NextTurn();
		}
	}

	#region Mid-Match Rejoin Serialization (Phase 3)

	/// <summary>
	/// Serialize the full match state for a rejoining peer.
	/// </summary>
	public string SerializeMatchStateSnapshot()
	{
		var jsonOptions = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
		
		var snapshot = new NetworkManager.MatchStateSnapshot
		{
			TurnIndex = CurrentPlayerIndex, // Using CurrentPlayerIndex as turn index for now
			TurnPhase = (int)Phase,
			SharedSeed = NetworkManager.Instance?.SharedSeed ?? 0,
			CurrentPlayerIndex = CurrentPlayerIndex,
			ActivePlayerCount = PlayerCount,
			DisconnectedSeats = new List<int>(DisconnectedSeats)
		};

		// Serialize each player state
		for (int i = 0; i < PlayerCount; i++)
		{
			var state = GetPlayerState(i);
			if (state != null)
			{
				var deck = DeckManager.Instance?.Decks.TryGetValue(i, out var d) == true ? d : null;
				
				snapshot.Players.Add(new NetworkManager.PlayerStateSnapshot
				{
					PlayerId = i,
					CharacterId = state.CharacterId,
					Money = state.Money,
					Souls = state.Souls,
					HP = state.HP,
					MaxHP = state.MaxHP,
					IsDead = state.IsDead,
					EquippedItemIds = state.EquippedItemIds != null ? new List<string>(state.EquippedItemIds) : new List<string>(),
					DrawPile = deck?.DrawPile != null ? new List<string>(deck.DrawPile) : new List<string>(),
					DiscardPile = deck?.DiscardPile != null ? new List<string>(deck.DiscardPile) : new List<string>(),
					Hand = deck?.HandCardIds != null ? new List<string>(deck.HandCardIds) : new List<string>()
				});
			}
		}

		// Serialize active monster if any
		// Active monster serialization is handled by GameNode directly
		// if (GameNode.Instance != null && GameNode.Instance.ActiveMonster != null)

		return System.Text.Json.JsonSerializer.Serialize(snapshot, jsonOptions);
	}

	/// <summary>
	/// Apply a full match state snapshot received from host during rejoin.
	/// </summary>
	public void ApplyMatchStateSnapshot(string jsonSnapshot)
	{
		if (string.IsNullOrEmpty(jsonSnapshot)) return;

		try
		{
			var snapshot = System.Text.Json.JsonSerializer.Deserialize<NetworkManager.MatchStateSnapshot>(jsonSnapshot);
			if (snapshot == null) return;

			GD.Print($"[GameManager] Applying match state snapshot: turn={snapshot.TurnIndex}, phase={snapshot.TurnPhase}, players={snapshot.Players.Count}");

			// Restore turn state
			Phase = (TurnPhase)snapshot.TurnPhase;
			CurrentPlayerIndex = snapshot.CurrentPlayerIndex;
			PlayerCount = snapshot.ActivePlayerCount;

			// Clear and restore disconnected seats
			DisconnectedSeats.Clear();
			foreach (int seat in snapshot.DisconnectedSeats)
				DisconnectedSeats.Add(seat);

			// Restore each player state
			var deckManager = DeckManager.Instance;
			foreach (var playerSnap in snapshot.Players)
			{
				var state = GetPlayerState(playerSnap.PlayerId);
				if (state == null)
				{
					// PlayerState might not exist yet if called before GameNode creates them
					// We'll let GameNode handle creating PlayerState and then call a restore method
					continue;
				}

				state.Money = playerSnap.Money;
				state.Souls = playerSnap.Souls;
				state.HP = playerSnap.HP;
				state.MaxHP = playerSnap.MaxHP;
				state.IsDead = playerSnap.IsDead;
				// EquippedItemIds is read-only, recreate the internal list
				// Note: we can't directly modify the read-only list, but PlayerState has EquipItem method
				// For now, we'll leave it as-is and the GameNode will re-equip based on the snapshot data
				// The actual re-equipping should be done by GameNode after state restoration

				// Restore deck if deck manager exists
				if (deckManager != null && deckManager.Decks.TryGetValue(playerSnap.PlayerId, out var deck))
				{
					deck.DrawPile.Clear();
					deck.DrawPile.AddRange(playerSnap.DrawPile);
					deck.DiscardPile.Clear();
					deck.DiscardPile.AddRange(playerSnap.DiscardPile);
					deck.HandCardIds.Clear();
					deck.HandCardIds.AddRange(playerSnap.Hand);
					// OnDeckChanged is an event, cannot invoke from outside; will be triggered when GameNode refreshes
				}
			}

			// Restore active monster if exists - handled by GameNode when it receives snapshot

			// Fire events to update UI
			OnCurrentPlayerChanged?.Invoke(CurrentPlayerIndex);
			OnPhaseChanged?.Invoke(Phase);

			GD.Print("[GameManager] Match state snapshot applied successfully");
		}
		catch (System.Exception ex)
		{
			GD.PrintErr($"[GameManager] Failed to apply match state snapshot: {ex.Message}");
		}
	}

	#endregion
}

public enum TurnPhase
{
	Idle,
	Start,
	Action,
	End,
	DrawMonster,
	CombatResolution,
	Rewards,
	BuyPhase,
	InteractionPhase,
	GameOver
}
