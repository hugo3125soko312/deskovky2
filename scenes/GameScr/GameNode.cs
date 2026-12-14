using Godot;
using System;
using System.Collections.Generic;

/// <summary>
/// Orchestrator attached to the GameNode root in Game.tscn.
/// Wires together GameManager (turn flow + camera), DeckManager (per-player decks),
/// PlayerState (per-player money/souls/HP/items), PlayerBoard UI, and PlayerHandLoader
/// per-player card hands.
///
/// Sets up a dynamic circular table (2-6 players), connects current-player /
/// camera-toggle events, and drives the camera between deck view and full-game view.
/// </summary>
public partial class GameNode : Node2D
{
	[Export(PropertyHint.Range, "2,6,1")]
	public int PlayerCount { get; set; } = 4;

	/// <summary>Scene for a single player board (instantiated once per seat).</summary>
	[Export] public PackedScene PlayerBoardScene;

	/// <summary>Scene for a single card template (used by each hand loader).</summary>
	[Export] public PackedScene CardTemplateScene;

	/// <summary>Scene for the center table UI (Draw/Discard/Active zones).</summary>
	[Export] public PackedScene CenterTableScene;

	/// <summary>Data-driven game rules config (player counts, starting resources, equipment slots, draw/turn params, win condition).</summary>
	[Export] public GameRulesConfig Rules { get; set; }

	// Circular table layout
	[Export] public float BoardRadiusX { get; set; } = 550f;
	[Export] public float BoardRadiusY { get; set; } = 320f;
	[Export] public float HandRadiusX { get; set; } = 400f;
	[Export] public float HandRadiusY { get; set; } = 240f;
	[Export] public Vector2 TableCenter { get; set; } = new Vector2(960, 540);
	[Export] public int LocalPlayerId { get; set; } = 0;

	// Camera tween settings
	[Export] public Vector2 DeckViewOffset = new Vector2(0, -300);
	[Export] public Vector2 DeckViewZoom = new Vector2(1.2f, 1.2f);
	[Export] public Vector2 FullViewCenter = new Vector2(960, 540);
	[Export] public Vector2 FullViewZoom = new Vector2(0.6f, 0.6f);
	[Export] public float CameraTweenDuration = 0.35f;

	// Node references (wired via [Export] in Game.tscn)
	[Export] private Camera2D _camera;

	/// <summary>Optional HUD instance, wired in Game.tscn.</summary>
	[Export] private GameHUD _hud;

	private readonly List<PlayerState> _playerStates = new();
	private readonly List<PlayerBoard> _boards = new();
	private readonly List<PlayerHandLoader> _handLoaders = new();
	private readonly List<Node2D> _seatNodes = new();

	private CenterTableUI _centerTable;
	private Tween _cameraTween;

	// --- Minimal active encounter (single rotating monster) ---
	public class Monster
	{
		public string Id;
		public string Name;
		public int MaxHP;
		public int HP;
		public int SoulReward;
		public int MoneyReward;
		public int AttackDamage;
	}

	private Monster _activeMonster;
	private int _monsterIdCounter;
	private int _currentTurnBlock; // block granted to current player this turn (reset on End Turn)

	/// <summary>Currently active monster, or null when no encounter is active.</summary>
	public Monster ActiveMonster => _activeMonster;

	/// <summary>Block granted to the current player this turn (reset on End Turn).</summary>
	public int CurrentTurnBlock => _currentTurnBlock;

	private const int StartingMonsterHP = 12;
	private const int MonsterAttackDamage = 3;
	private const int MonsterDefeatSouls = 1;
	private const int MonsterDefeatMoney = 5;

	public override void _Ready()
	{
		GD.Print($"[GameNode] _Ready() started. PlayerCount={PlayerCount}");

		// Ensure rules config (fallback to defaults if not assigned)
		if (Rules == null)
		{
			GD.PushWarning("[GameNode] Rules not assigned, using default GameRulesConfig.");
			Rules = new GameRulesConfig();
		}
		if (!Rules.IsValid(out string err))
		{
			GD.PushError($"[GameNode] Invalid GameRulesConfig: {err}");
		}

		// Clamp PlayerCount using rules
		PlayerCount = Rules.ClampPlayerCount(PlayerCount);
		if (PlayerCount == 0) PlayerCount = Rules.DefaultPlayerCount;

		// Validate autoloads
		if (GameManager.Instance == null)
			GD.PushError("[GameNode] GameManager autoload missing.");
		else
			GD.Print("[GameNode] GameManager autoload found.");

		if (DeckManager.Instance == null)
			GD.PushError("[GameNode] DeckManager autoload missing.");
		else
			GD.Print("[GameNode] DeckManager autoload found.");

		// Validate exports
		if (PlayerBoardScene == null)
			GD.PushError("[GameNode] PlayerBoardScene is not assigned in Game.tscn.");
		if (CardTemplateScene == null)
			GD.PushError("[GameNode] CardTemplateScene is not assigned in Game.tscn.");
		if (CenterTableScene == null)
			GD.PushError("[GameNode] CenterTableScene is not assigned in Game.tscn.");
		if (_camera == null)
			GD.PushError("[GameNode] _camera is not wired in Game.tscn.");

		// Reset session so re-entering Game.tscn from MainMenu always starts clean
		GameManager.Instance.ResetSession();

		// Clear any previous table content, then build the circular table
		ClearTable();
		BuildCircularTable(PlayerCount);

		// Apply equipment slot count from rules to all boards
		foreach (var board in _boards)
		{
			board?.SetSlotCount(Rules.EquipmentSlotsPerPlayer);
		}

		// Setup players via GameManager (creates decks via DeckManager)
		var handPositions = new Vector2[_handLoaders.Count];
		for (int i = 0; i < _handLoaders.Count; i++)
			handPositions[i] = _handLoaders[i].Position;

		GD.Print($"[GameNode] Calling GameManager.SetupPlayers(PlayerCount={PlayerCount}, positions={handPositions.Length}, SoulsToWin={Rules.SoulsToWin})");
		GameManager.Instance.SetupPlayers(PlayerCount, handPositions, Rules.SoulsToWin);

		// Create one PlayerState per player (plain model, NOT added as a child node)
		for (int i = 0; i < PlayerCount; i++)
		{
			GD.Print($"[GameNode] Creating PlayerState for player {i}");
			var state = new PlayerState();
			state.PlayerId = i;
			_playerStates.Add(state);

			// Connect board
			if (_boards[i] != null)
			{
				string characterName = $"Player {i}";
				_boards[i].SetPlayerState(state, characterName);
				GD.Print($"[GameNode] Connected PlayerBoard_{i} to PlayerState_{i}");
			}
			else
			{
				GD.PushWarning($"[GameNode] PlayerBoard_{i} is null, skipping connection.");
			}

			// Initialize the state using rules
			state.Initialize(characterId: $"char_{i}", startingMoney: Rules.StartingMoney, startingHp: Rules.StartingHP);
			GD.Print($"[GameNode] PlayerState_{i} initialized: money={state.Money}, hp={state.HP}/{state.MaxHP}");

			// Register with GameManager for win condition / death observation
			GameManager.Instance.RegisterPlayerState(i, state);

			// Bind hand loader to DeckManager data and sync initial hand view
			if (_handLoaders[i] != null)
			{
				_handLoaders[i].BindPlayer(i);
				_handLoaders[i].Visible = true;

				// Wire card play handling for this player's hand
				_handLoaders[i].CardPlayed += _OnCardPlayed;
			}
		}

		// Connect GameManager events via named methods so they can be cleanly unsubscribed
		GameManager.Instance.OnCurrentPlayerChanged += _OnCurrentPlayerChanged;
		GameManager.Instance.OnCameraViewToggled += _OnCameraViewToggled;
		GameManager.Instance.OnPlayerWon += _OnPlayerWon;
		GameManager.Instance.OnPhaseChanged += _OnPhaseChanged;

		// Connect DeckManager deck changes to update center table pile counts
		if (DeckManager.Instance != null)
		{
			DeckManager.Instance.OnDeckChanged += _OnDeckChanged;
		}

		GD.Print("[GameNode] GameManager and DeckManager events connected.");

		// Spawn starting cards through DeckManager (drives PlayerHandLoader views via OnDeckChanged)
		_SpawnStartingCards();

		// Start the first encounter
		_SpawnMonster();

		// Initial camera focus (snap immediately on first ready)
		_OnCurrentPlayerChanged(0);
		_ApplyCameraView(GameManager.Instance.IsDeckView, snapImmediate: true);

		// Initialize HUD and wire its buttons
		if (_hud != null)
		{
			_hud.Initialize(_playerStates.ToArray(), this);
			_hud.OnDrawCard += _OnHudDrawCard;
			_hud.OnEndTurn += _OnHudEndTurn;
			_hud.OnToggleCamera += _OnHudToggleCamera;
			_hud.OnBackToMenu += _OnHudBackToMenu;
			_hud.OnPlayAgain += _OnHudPlayAgain;
			_UpdateHud();
		}

		GD.Print($"[GameNode] _Ready() complete with {PlayerCount} players (Rules: {Rules.ResourceName}).");
	}

	public override void _ExitTree()
	{
		// Unsubscribe all GameManager events to avoid dangling references after scene change
		if (GameManager.Instance != null)
		{
			GameManager.Instance.OnCurrentPlayerChanged -= _OnCurrentPlayerChanged;
			GameManager.Instance.OnCameraViewToggled -= _OnCameraViewToggled;
			GameManager.Instance.OnPlayerWon -= _OnPlayerWon;
			GameManager.Instance.OnPhaseChanged -= _OnPhaseChanged;
			GD.Print("[GameNode] GameManager events unsubscribed.");
		}

		// Unsubscribe DeckManager events
		if (DeckManager.Instance != null)
		{
			DeckManager.Instance.OnDeckChanged -= _OnDeckChanged;
		}

		// Unsubscribe hand loader events
		foreach (var loader in _handLoaders)
		{
			if (loader != null)
				loader.CardPlayed -= _OnCardPlayed;
		}

		// Kill any active camera tween
		if (_cameraTween != null)
		{
			_cameraTween.Kill();
			_cameraTween = null;
		}

		ClearTable();

		base._ExitTree();
	}

	/// <summary>
	/// Remove all dynamically created table content (seats, boards, hand loaders, center UI).
	/// Called before rebuilding and on exit tree.
	/// </summary>
	private void ClearTable()
	{
		foreach (var node in _seatNodes)
		{
			if (node != null && node.IsInsideTree())
				node.QueueFree();
		}
		_seatNodes.Clear();

		foreach (var board in _boards)
		{
			if (board != null && board.IsInsideTree())
				board.QueueFree();
		}
		_boards.Clear();

		foreach (var loader in _handLoaders)
		{
			if (loader != null && loader.IsInsideTree())
				loader.QueueFree();
		}
		_handLoaders.Clear();

		_playerStates.Clear();

		if (_centerTable != null && _centerTable.IsInsideTree())
		{
			_centerTable.QueueFree();
			_centerTable = null;
		}
	}

	/// <summary>
	/// Build a circular table with `count` seats arranged around an ellipse.
	/// Seat 0 (LocalPlayerId) is always at the bottom, facing up (0° rotation).
	/// Remaining seats are spaced evenly clockwise, oriented inward toward center.
	/// Boards scale slightly when count >= 5.
	/// </summary>
	private void BuildCircularTable(int count)
	{
		count = Mathf.Clamp(count, 2, 6);
		PlayerCount = count;

		var playerSeats = GetNodeOrNull<Node2D>("PlayerSeats");
		var playerHands = GetNodeOrNull<Node2D>("PlayerHands");
		var playerBoards = GetNodeOrNull<Node2D>("UILayer/PlayerBoards");
		var centerZones = GetNodeOrNull<Node2D>("CenterZones");

		if (playerSeats == null)
			GD.PushWarning("[GameNode] PlayerSeats container not found in scene.");
		if (playerHands == null)
			GD.PushWarning("[GameNode] PlayerHands container not found in scene.");
		if (playerBoards == null)
			GD.PushWarning("[GameNode] UILayer/PlayerBoards container not found in scene.");
		if (centerZones == null)
			GD.PushWarning("[GameNode] CenterZones container not found in scene.");

		// Instantiate center table UI
		if (CenterTableScene != null && centerZones != null)
		{
			_centerTable = CenterTableScene.Instantiate<CenterTableUI>();
			_centerTable.Name = "CenterTableUI";
			_centerTable.Position = TableCenter;
			centerZones.AddChild(_centerTable);
			GD.Print("[GameNode] CenterTableUI instantiated at TableCenter.");
		}

		float angleStep = 2f * Mathf.Pi / count;
		float boardScale = count >= 5 ? 0.8f : 1f;

		for (int i = 0; i < count; i++)
		{
			// Seat angle: start at bottom (screen-down = PI/2), go clockwise (increasing screen angle)
			float angle = Mathf.Pi / 2f + i * angleStep;

			// Board position (UI/screen space)
			var boardPos = TableCenter + new Vector2(BoardRadiusX * Mathf.Cos(angle), BoardRadiusY * Mathf.Sin(angle));
			// Hand position (game space, slightly tighter ellipse)
			var handPos = TableCenter + new Vector2(HandRadiusX * Mathf.Cos(angle), HandRadiusY * Mathf.Sin(angle));

			// Rotation: face inward toward table center
			var dirToCenter = TableCenter - handPos;
			float rotation = Mathf.Atan2(dirToCenter.X, -dirToCenter.Y);

			// ---- Seat marker ----
			var seat = new Marker2D { Name = $"Seat_{i}", Position = handPos };
			if (playerSeats != null)
				playerSeats.AddChild(seat);
			_seatNodes.Add(seat);

			// ---- Hand loader (Node2D + PlayerHandLoader) ----
			var loader = new PlayerHandLoader
			{
				Name = $"PlayerHandLoader_{i}",
				Position = handPos,
				CardTemplateScene = CardTemplateScene,
				HandCenterPosition = handPos
			};
			if (playerHands != null)
				playerHands.AddChild(loader);
			_handLoaders.Add(loader);

			// ---- Player board ----
			var board = PlayerBoardScene.Instantiate<PlayerBoard>();
			board.Name = $"PlayerBoard_{i}";
			board.PlayerId = i;
			board.Position = boardPos;
			board.Rotation = rotation;
			board.Scale = Vector2.One * boardScale;
			if (playerBoards != null)
				playerBoards.AddChild(board);
			_boards.Add(board);

			GD.Print($"[GameNode] Seat {i}: angle={angle * 180f / Mathf.Pi:F1}°, boardPos={boardPos}, handPos={handPos}, rotation={rotation * 180f / Mathf.Pi:F1}°");
		}

		GD.Print($"[GameNode] Built circular table with {count} seats (scale={boardScale}).");
	}

	/// <summary>
	/// Update center table pile counts.
	/// </summary>
	public void UpdatePileCounts(int drawCount, int discardCount)
	{
		_centerTable?.UpdatePileCounts(drawCount, discardCount);
	}

	/// <summary>
	/// Show a card in the Active Zone.
	/// </summary>
	public void ShowActiveCard(CardData data)
	{
		_centerTable?.ShowActiveCard(data);
	}

	/// <summary>
	/// Clear the Active Zone.
	/// </summary>
	public void ClearActiveCard()
	{
		_centerTable?.ClearActiveCard();
	}

	private void _SpawnStartingCards()
	{
		GD.Print("[GameNode] _SpawnStartingCards() - giving each player a starting hand");

		var deckManager = DeckManager.Instance;
		if (deckManager == null)
		{
			GD.PushError("[GameNode] DeckManager.Instance is null; cannot spawn starting cards.");
			return;
		}

		for (int i = 0; i < PlayerCount; i++)
		{
			if (_handLoaders[i] == null)
			{
				GD.PushWarning($"[GameNode] PlayerHandLoader_{i} is null, cannot spawn cards.");
				continue;
			}

			GD.Print($"[GameNode] Spawning starting cards for player {i} via DeckManager");

			// Populate starting draw pile with all 6 cards, shuffle, then draw StartingHandSize.
			deckManager.AddCardsToDrawPile(i,
				"card_strike_1", "card_strike_2",
				"card_defend_1", "card_defend_2",
				"card_heal", "card_fireball");
			deckManager.ShuffleDrawPile(i);

			// Draw StartingHandSize cards into the hand (triggers OnDeckChanged -> PlayerHandLoader sync)
			for (int draw = 0; draw < Rules.StartingHandSize; draw++)
			{
				string cardId = deckManager.DrawFromDeck(i);
				if (cardId == null)
				{
					GD.Print($"[GameNode]   Player {i} draw pile empty after {draw} cards.");
					break;
				}
				GD.Print($"[GameNode]   Player {i} drew card: {cardId}");
			}
		}
	}

	private void _SpawnMonster()
	{
		var monster = new Monster
		{
			Id = $"monster_{++_monsterIdCounter}",
			Name = "Goblin",
			MaxHP = StartingMonsterHP,
			HP = StartingMonsterHP,
			SoulReward = MonsterDefeatSouls,
			MoneyReward = MonsterDefeatMoney,
			AttackDamage = MonsterAttackDamage,
		};
		_activeMonster = monster;
		GD.Print($"[GameNode] Spawned {monster.Name} (HP={monster.HP}/{monster.MaxHP}, reward={monster.SoulReward} soul / {monster.MoneyReward} money).");
	}

	private void _OnCardPlayed(int playerId, int handIndex, CardData data)
	{
		if (data == null)
		{
			GD.PushWarning("[GameNode] _OnCardPlayed called with null CardData.");
			return;
		}

		var state = _playerStates.Count > playerId ? _playerStates[playerId] : null;
		if (state == null)
		{
			GD.PushWarning($"[GameNode] _OnCardPlayed: no PlayerState for player {playerId}.");
			return;
		}

		// Show the played card in the active zone
		ShowActiveCard(data);

		// If the card grants an equipment icon, place it in the player's next free equipment slot
		if (data.EquipmentIcon != null && _boards.Count > playerId && _boards[playerId] != null)
		{
			// Find next free slot (simplified: use current equipped item count as index)
			int equipIndex = state.EquippedItemIds.Count;
			if (equipIndex < Rules.EquipmentSlotsPerPlayer)
			{
				_boards[playerId].SetEquipmentSlot(equipIndex, data.EquipmentIcon, data.EquipmentTooltip);
				GD.Print($"[GameNode] Player {playerId} equipped item visual at slot {equipIndex}.");
			}
			else
			{
				GD.PushWarning($"[GameNode] Player {playerId} has no free equipment slots (max {Rules.EquipmentSlotsPerPlayer}).");
			}
		}

		// Apply block to current turn shield
		if (data.Block > 0)
		{
			_currentTurnBlock += data.Block;
			GD.Print($"[GameNode] Player {playerId} gained {data.Block} block (turn block now {_currentTurnBlock}).");
		}

		// Apply healing
		if (data.HealAmount > 0)
		{
			state.Heal(data.HealAmount);
			GD.Print($"[GameNode] Player {playerId} healed {data.HealAmount} HP (now {state.HP}/{state.MaxHP}).");
		}

		// Apply damage to the active monster
		if (data.Damage > 0 && _activeMonster != null)
		{
			_activeMonster.HP -= data.Damage;
			GD.Print($"[GameNode] Player {playerId} dealt {data.Damage} damage to {_activeMonster.Name} (HP={_activeMonster.HP}/{_activeMonster.MaxHP}).");

			if (_activeMonster.HP <= 0)
			{
				_OnMonsterDefeated(playerId);
			}
		}

		// Discard the played card from hand
		var deckManager = DeckManager.Instance;
		if (deckManager != null)
		{
			deckManager.DiscardFromHand(playerId, handIndex);
			GD.Print($"[GameNode] Discarded card {data.CardId} from player {playerId} hand index {handIndex}.");
		}

		// Update center table counts
		_UpdateCenterTableCounts();

		// Update HUD if present
		_UpdateHud();
	}

	private void _OnMonsterDefeated(int playerId)
	{
		var state = _playerStates.Count > playerId ? _playerStates[playerId] : null;
		if (state != null)
		{
			state.AddSoul(_activeMonster.SoulReward);
			state.AddMoney(_activeMonster.MoneyReward);
			GD.Print($"[GameNode] {_activeMonster.Name} defeated! Player {playerId} gained {_activeMonster.SoulReward} soul (now {state.Souls}) and {_activeMonster.MoneyReward} money (now {state.Money}).");
		}

		// Respawn a fresh monster (rotating encounter)
		_SpawnMonster();
		_UpdateHud();
	}

	private void _ResolveMonsterTurn()
	{
		if (_activeMonster == null || _activeMonster.HP <= 0)
			return;

		int currentPlayer = GameManager.Instance.CurrentPlayerIndex;
		var state = _playerStates.Count > currentPlayer ? _playerStates[currentPlayer] : null;
		if (state == null)
			return;

		int incoming = _activeMonster.AttackDamage;
		int blocked = Math.Min(incoming, _currentTurnBlock);
		_currentTurnBlock -= blocked;
		int actualDamage = incoming - blocked;

		GD.Print($"[GameNode] {_activeMonster.Name} attacks player {currentPlayer} for {incoming} (blocked {blocked}, actual {actualDamage}).");

		if (actualDamage > 0)
		{
			state.TakeDamage(actualDamage);
		}

		_UpdateHud();
	}

	private void _UpdateHud()
	{
		if (_hud == null) return;

		int current = GameManager.Instance.CurrentPlayerIndex;
		var state = _playerStates.Count > current ? _playerStates[current] : null;

		_hud.SetTurnInfo(
			GameManager.Instance.Phase.ToString(),
			state != null ? $"Player {current}" : "—",
			state != null ? state.HP : 0,
			state != null ? state.MaxHP : 0,
			state != null ? state.Money : 0,
			state != null ? state.Souls : 0,
			_currentTurnBlock,
			_activeMonster != null ? $"{_activeMonster.Name} ({_activeMonster.HP}/{_activeMonster.MaxHP})" : "None",
			Rules != null ? Rules.SoulsToWin : 4
		);

		if (DeckManager.Instance != null)
		{
			int draw = DeckManager.Instance.Decks.TryGetValue(current, out var deck) ? deck.DrawPile.Count : 0;
			int hand = DeckManager.Instance.Decks.TryGetValue(current, out var d2) ? d2.HandCardIds.Count : 0;
			int discard = DeckManager.Instance.Decks.TryGetValue(current, out var d3) ? d3.DiscardPile.Count : 0;
			_hud.SetPileCounts(draw, hand, discard);

			// Update center table zone counts (show current player's piles)
			UpdatePileCounts(draw, discard);
		}

		// Enable/disable play controls based on game state
		bool gameOver = GameManager.Instance.Phase == TurnPhase.GameOver;
		_hud.SetPlayEnabled(!gameOver);
	}

	private void _UpdateCenterTableCounts()
	{
		if (DeckManager.Instance == null) return;
		int current = GameManager.Instance.CurrentPlayerIndex;
		int draw = DeckManager.Instance.Decks.TryGetValue(current, out var deck) ? deck.DrawPile.Count : 0;
		int discard = DeckManager.Instance.Decks.TryGetValue(current, out var d3) ? d3.DiscardPile.Count : 0;
		UpdatePileCounts(draw, discard);
	}

	/// <summary>
	/// Called when a player's deck changes (draw/discard/hand). Updates center table pile counts
	/// if the changed deck belongs to the current player.
	/// </summary>
	private void _OnDeckChanged(int playerId)
	{
		if (DeckManager.Instance == null) return;
		int current = GameManager.Instance.CurrentPlayerIndex;
		if (playerId == current)
		{
			_UpdateCenterTableCounts();
		}
	}

	/// <summary>HUD: Draw Card button.</summary>
	private void _OnHudDrawCard()
	{
		if (GameManager.Instance.Phase == TurnPhase.GameOver) return;
		int current = GameManager.Instance.CurrentPlayerIndex;
		var deckManager = DeckManager.Instance;
		if (deckManager == null) return;
		string cardId = deckManager.DrawFromDeck(current);
		GD.Print($"[GameNode] HUD Draw Card -> player {current} drew {cardId ?? "none"}");
		_UpdateHud();
	}

	/// <summary>HUD: End Turn button.</summary>
	private void _OnHudEndTurn()
	{
		if (GameManager.Instance.Phase == TurnPhase.GameOver) return;
		_ResolveMonsterTurn();
		GameManager.Instance.NextTurn();
		_currentTurnBlock = 0;
		_UpdateHud();
	}

	/// <summary>HUD: Camera View (C) button.</summary>
	private void _OnHudToggleCamera()
	{
		GameManager.Instance.ToggleCameraView();
	}

	/// <summary>HUD: Back to Menu button.</summary>
	private void _OnHudBackToMenu()
	{
		GameManager.Instance.ClearPauseVotes();
		GameManager.Instance.ResetSession();
		GetTree().ChangeSceneToFile("res://scenes/MainMenuScr/MainMenuScene.tscn");
	}

	/// <summary>HUD: Play Again button.</summary>
	private void _OnHudPlayAgain()
	{
		GameManager.Instance.ClearPauseVotes();
		GameManager.Instance.ResetSession();
		_SpawnMonster();
		_currentTurnBlock = 0;
		_UpdateHud();
		GD.Print("[GameNode] Play Again - session reset and new encounter started.");
	}

	private void _OnCurrentPlayerChanged(int index)
	{
		GD.Print($"[GameNode] _OnCurrentPlayerChanged(index={index})");

		// Update board highlights
		for (int i = 0; i < _boards.Count; i++)
		{
			if (_boards[i] != null)
			{
				_boards[i].SetCurrentPlayer(i == index);
				GD.Print($"[GameNode]   PlayerBoard_{i}.SetCurrentPlayer({i == index})");
			}
		}

		// Refresh center table pile counts for the new current player
		_UpdateCenterTableCounts();

		// Move camera to current player's deck in deck view
		_MoveCameraToPlayer(index, snapImmediate: false);
	}

	private void _MoveCameraToPlayer(int playerIndex, bool snapImmediate)
	{
		if (_camera == null) return;
		if (!GameManager.Instance.IsDeckView) return;
		if (_handLoaders == null || playerIndex < 0 || playerIndex >= _handLoaders.Count || _handLoaders[playerIndex] == null) return;

		var targetPos = _handLoaders[playerIndex].GlobalPosition + DeckViewOffset;
		var targetZoom = DeckViewZoom;

		if (snapImmediate)
		{
			_camera.Position = targetPos;
			_camera.Zoom = targetZoom;
			GD.Print($"[GameNode] Camera snapped to player {playerIndex} deck at {targetPos}, zoom={targetZoom}");
			return;
		}

		// Cancel any active camera tween before starting a new one
		if (_cameraTween != null)
		{
			_cameraTween.Kill();
			_cameraTween = null;
		}

		_cameraTween = CreateTween().SetParallel(true);
		_cameraTween.TweenProperty(_camera, "position", targetPos, CameraTweenDuration);
		_cameraTween.TweenProperty(_camera, "zoom", targetZoom, CameraTweenDuration);
		_cameraTween.SetTrans(Tween.TransitionType.Cubic);
		_cameraTween.SetEase(Tween.EaseType.Out);
		_cameraTween.TweenCallback(Callable.From(() => _cameraTween = null));
		_cameraTween.Play();

		GD.Print($"[GameNode] Camera tweening to player {playerIndex} deck at {targetPos}, zoom={targetZoom}, duration={CameraTweenDuration}");
	}

	/// Delegate-compatible wrapper for GameManager.OnCameraViewToggled (Action<bool>).
	private void _OnCameraViewToggled(bool isDeckView)
	{
		_ApplyCameraView(isDeckView, snapImmediate: false);
	}

	private void _ApplyCameraView(bool isDeckView, bool snapImmediate)
	{
		GD.Print($"[GameNode] _ApplyCameraView(isDeckView={isDeckView}, snapImmediate={snapImmediate})");

		if (_camera == null)
		{
			GD.PushWarning("[GameNode] _ApplyCameraView: _camera is null!");
			return;
		}

		if (_cameraTween != null)
		{
			_cameraTween.Kill();
			_cameraTween = null;
		}

		if (isDeckView)
		{
			int idx = GameManager.Instance.CurrentPlayerIndex;
			if (_handLoaders != null && idx >= 0 && idx < _handLoaders.Count && _handLoaders[idx] != null)
			{
				var targetPos = _handLoaders[idx].GlobalPosition + DeckViewOffset;
				var targetZoom = DeckViewZoom;

				if (snapImmediate)
				{
					_camera.Position = targetPos;
					_camera.Zoom = targetZoom;
					GD.Print($"[GameNode] Camera (deck view) snapped to player {idx} deck at {targetPos}, zoom={targetZoom}");
				}
				else
				{
					_cameraTween = CreateTween().SetParallel(true);
					_cameraTween.TweenProperty(_camera, "position", targetPos, CameraTweenDuration);
					_cameraTween.TweenProperty(_camera, "zoom", targetZoom, CameraTweenDuration);
					_cameraTween.SetTrans(Tween.TransitionType.Cubic);
					_cameraTween.SetEase(Tween.EaseType.Out);
					_cameraTween.TweenCallback(Callable.From(() => _cameraTween = null));
					_cameraTween.Play();

					GD.Print($"[GameNode] Camera (deck view) tweening to player {idx} deck at {targetPos}, zoom={targetZoom}, duration={CameraTweenDuration}");
				}
			}
			else
			{
				GD.PushWarning($"[GameNode] Camera (deck view): _handLoaders[{idx}] is null");
			}
		}
		else
		{
			// Full game space view - zoom out to show all players
			if (snapImmediate)
			{
				_camera.Position = FullViewCenter;
				_camera.Zoom = FullViewZoom;
				GD.Print("[GameNode] Camera (full view) snapped to center, zoom=0.6");
			}
			else
			{
				_cameraTween = CreateTween().SetParallel(true);
				_cameraTween.TweenProperty(_camera, "position", FullViewCenter, CameraTweenDuration);
				_cameraTween.TweenProperty(_camera, "zoom", FullViewZoom, CameraTweenDuration);
				_cameraTween.SetTrans(Tween.TransitionType.Cubic);
				_cameraTween.SetEase(Tween.EaseType.Out);
				_cameraTween.TweenCallback(Callable.From(() => _cameraTween = null));
				_cameraTween.Play();

				GD.Print("[GameNode] Camera (full view) tweening to center, zoom=0.6");
			}
		}
	}

	private void _OnPlayerWon(int playerIndex)
	{
		GD.Print($"[GameNode] EVENT: PLAYER {playerIndex} WINS!");
		if (_hud != null) _hud.ShowWinOverlay(playerIndex, Rules != null ? Rules.SoulsToWin : 4);
		_UpdateHud();
	}

	private void _OnPhaseChanged(TurnPhase phase)
	{
		GD.Print($"[GameNode] EVENT: Phase changed -> {phase}");
	}
}
