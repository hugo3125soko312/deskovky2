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

	/// <summary>Singleton instance for cross-system access (e.g., from GameManager serialization).</summary>
	public static GameNode Instance { get; private set; }

	// Hotseat seat switching
	private int _selectedTargetPlayerId = -1;
	private int _lastLocalPlayerId = 0;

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

		// Determine PlayerCount from GameManager (set by PlayModeLobby or hotseat)
		if (GameManager.Instance != null && GameManager.Instance.PendingPlayerCount > 0)
		{
			PlayerCount = GameManager.Instance.PendingPlayerCount;
			GD.Print($"[GameNode] Using PendingPlayerCount from GameManager: {PlayerCount}");
		}

		// Clamp PlayerCount using rules
		PlayerCount = Rules.ClampPlayerCount(PlayerCount);
		if (PlayerCount == 0) PlayerCount = Rules.DefaultPlayerCount;

		// Set singleton instance
		Instance = this;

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

		// Assign rules to GameManager for action validation
		GameManager.Instance.Rules = Rules;

		// Apply deterministic seed from NetworkManager if in multiplayer
		if (GameManager.Instance.IsMultiplayer && NetworkManager.Instance != null)
		{
			DeckManager.Instance.SetRandomSeed(NetworkManager.Instance.SharedSeed);
			GD.Print($"[GameNode] Applied SharedSeed={NetworkManager.Instance.SharedSeed} to DeckManager");
		}

		// Create one PlayerState per player (plain model, NOT added as a child node)
		for (int i = 0; i < PlayerCount; i++)
		{
			GD.Print($"[GameNode] Creating PlayerState for player {i}");
			var state = new PlayerState();
			state.PlayerId = i;
			_playerStates.Add(state);

			// Connect board - use seat name from NetworkManager if multiplayer
			if (_boards[i] != null)
			{
				string characterName = GameManager.Instance.IsMultiplayer && NetworkManager.Instance != null
					? NetworkManager.Instance.GetSeatName(i)
					: $"Player {i}";
				_boards[i].SetPlayerState(state, characterName);
				GD.Print($"[GameNode] Connected PlayerBoard_{i} to PlayerState_{i} as '{characterName}'");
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

				// Wire target selection from player boards
				if (_boards.Count > i && _boards[i] != null)
				{
					_boards[i].TargetSelected += _OnTargetSelected;
				}
			}
		}

		// Connect GameManager events via named methods so they can be cleanly unsubscribed
		GameManager.Instance.OnCurrentPlayerChanged += _OnCurrentPlayerChanged;
		GameManager.Instance.OnCameraViewToggled += _OnCameraViewToggled;
		GameManager.Instance.OnPlayerWon += _OnPlayerWon;
		GameManager.Instance.OnPhaseChanged += _OnPhaseChanged;
		GameManager.Instance.OnLocalPlayerChanged += _OnLocalPlayerChanged;

		// Connect DeckManager deck changes to update center table pile counts
		if (DeckManager.Instance != null)
		{
			DeckManager.Instance.OnDeckChanged += _OnDeckChanged;
		}

		// Connect NetworkManager events for multiplayer
		if (GameManager.Instance.IsMultiplayer && NetworkManager.Instance != null)
		{
			NetworkManager.Instance.OnSeatDisconnected += _OnSeatDisconnected;
			NetworkManager.Instance.OnSeatRejoined += _OnSeatRejoined;
			NetworkManager.Instance.OnServerDisconnectedEvent += _OnServerDisconnected;
			NetworkManager.Instance.OnActionRejected += _OnActionRejected;
			GD.Print("[GameNode] NetworkManager events connected.");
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
			_hud.OnSwitchSeat += _OnHudSwitchSeat;
			_hud.OnFollowTurnToggled += _OnHudFollowTurn;
			_hud.OnBackToMenu += _OnHudBackToMenu;
			_hud.OnPlayAgain += _OnHudPlayAgain;
			_hud.OnSkipDisconnectedTurn += _OnHudSkipDisconnectedTurn;
			_hud.OnRejoinPressed += _OnHudRejoinPressed;
			_hud.OnMainMenuFromDisconnect += _OnHudMainMenuFromDisconnect;
			_UpdateHud();
		}

		// Apply any cached match state snapshot received before GameNode was ready (mid-match rejoin)
		if (GameManager.Instance.IsMultiplayer && NetworkManager.Instance != null && !string.IsNullOrEmpty(NetworkManager.Instance.PendingMatchSnapshotJson))
		{
			GD.Print("[GameNode] Applying cached match state snapshot from NetworkManager");
			GameManager.Instance.ApplyMatchStateSnapshot(NetworkManager.Instance.PendingMatchSnapshotJson);
			NetworkManager.Instance.PendingMatchSnapshotJson = null;
			_UpdateHud();
		}

		GD.Print($"[GameNode] _Ready() complete with {PlayerCount} players (Rules: {Rules.ResourceName}, Multiplayer={GameManager.Instance.IsMultiplayer}).");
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
			GameManager.Instance.OnLocalPlayerChanged -= _OnLocalPlayerChanged;
			GD.Print("[GameNode] GameManager events unsubscribed.");
		}

		// Unsubscribe DeckManager events
		if (DeckManager.Instance != null)
		{
			DeckManager.Instance.OnDeckChanged -= _OnDeckChanged;
		}

		// Unsubscribe NetworkManager events
		if (NetworkManager.Instance != null)
		{
			NetworkManager.Instance.OnSeatDisconnected -= _OnSeatDisconnected;
			NetworkManager.Instance.OnSeatRejoined -= _OnSeatRejoined;
			NetworkManager.Instance.OnServerDisconnectedEvent -= _OnServerDisconnected;
			NetworkManager.Instance.OnActionRejected -= _OnActionRejected;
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

		// Clear singleton instance
		if (Instance == this)
			Instance = null;

		base._ExitTree();
	}

	#region NetworkManager Event Handlers (Phase 3)

	private void _OnSeatDisconnected(int seatIndex)
	{
		GD.Print($"[GameNode] Seat {seatIndex} disconnected");

		if (seatIndex >= 0 && seatIndex < _boards.Count && _boards[seatIndex] != null)
		{
			_boards[seatIndex].SetDisconnected(true);
		}

		_hud?.ShowFeedback($"Player {seatIndex + 1} disconnected");

		// If the disconnected player is the current turn player and we're the host, show skip option
		if (NetworkManager.Instance != null && NetworkManager.Instance.IsHost &&
			GameManager.Instance.CurrentPlayerIndex == seatIndex &&
			GameManager.Instance.DisconnectedSeats.Contains(seatIndex))
		{
			_hud?.ShowSkipDisconnectedButton(seatIndex);
		}

		_UpdateHud();
	}

	private void _OnSeatRejoined(int seatIndex, long peerId)
	{
		GD.Print($"[GameNode] Seat {seatIndex} rejoined (peer {peerId})");

		if (seatIndex >= 0 && seatIndex < _boards.Count && _boards[seatIndex] != null)
		{
			_boards[seatIndex].SetDisconnected(false);
		}

		_hud?.ShowFeedback($"Player {seatIndex + 1} rejoined");

		// Hide skip button if it was shown
		_hud?.HideSkipDisconnectedButton();

		// If we're the host, send full match state to the rejoined peer
		if (NetworkManager.Instance != null && NetworkManager.Instance.IsHost)
		{
			NetworkManager.Instance.SendFullMatchStateToRejoinedPeer(seatIndex, peerId);
		}

		_UpdateHud();
	}

	private void _OnServerDisconnected()
	{
		GD.Print("[GameNode] Server disconnected - showing reconnect overlay");
		_hud?.ShowServerDisconnectedOverlay();
	}

	private void _OnActionRejected(string reason)
	{
		GD.Print($"[GameNode] Action rejected: {reason}");
		_hud?.ShowFeedback(reason);
	}

	private void _OnHudSkipDisconnectedTurn(int seatIndex)
	{
		GD.Print($"[GameNode] Skip disconnected turn requested for seat {seatIndex}");
		GameManager.Instance?.ForceSkipDisconnectedTurn(seatIndex);
		_hud?.HideSkipDisconnectedButton();
	}

	private void _OnHudRejoinPressed()
	{
		GD.Print("[GameNode] Rejoin pressed from server disconnected overlay");
		NetworkManager.Instance?.RejoinLastSession();
	}

	private void _OnHudMainMenuFromDisconnect()
	{
		GD.Print("[GameNode] Main Menu pressed from server disconnected overlay");
		GameManager.Instance.ClearPauseVotes();
		GameManager.Instance.ResetSession();
		if (NetworkManager.Instance != null)
			NetworkManager.Instance.DisconnectSession();
		GetTree().ChangeSceneToFile("res://scenes/MainMenuScr/MainMenuScene.tscn");
	}

	#endregion

	/// <summary>
	/// Restore monster state from snapshot (for mid-match rejoin).
	/// </summary>
	public void RestoreMonster(NetworkManager.MonsterSnapshot snap)
	{
		if (snap == null) return;

		_activeMonster = new Monster
		{
			Id = snap.Id,
			Name = snap.Name,
			MaxHP = snap.MaxHP,
			HP = snap.HP,
			SoulReward = snap.SoulReward,
			MoneyReward = snap.MoneyReward,
			AttackDamage = snap.AttackDamage
		};

		GD.Print($"[GameNode] Restored monster: {_activeMonster.Name} HP={_activeMonster.HP}/{_activeMonster.MaxHP}");
		_UpdateHud();
	}

	/// <summary>
	/// Called when the local player (hotseat seat) changes. Re-orients the circular table
	/// so the new local player is at the bottom (0° rotation).
	/// </summary>
	private void _OnLocalPlayerChanged(int localPlayerId)
	{
		GD.Print($"[GameNode] _OnLocalPlayerChanged(localPlayerId={localPlayerId})");
		UpdateSeatOrientation(localPlayerId, animate: true);
		_UpdateHud();
	}

	/// <summary>
	/// Re-orients the circular table so the specified localPlayerId is at the bottom (0° rotation).
	/// Preserves PlayerState and DeckManager decks - only repositions visual nodes.
	/// </summary>
	public void UpdateSeatOrientation(int localPlayerId, bool animate = true)
	{
		if (localPlayerId < 0 || localPlayerId >= PlayerCount)
		{
			GD.PushWarning($"[GameNode] UpdateSeatOrientation: localPlayerId {localPlayerId} out of range [0, {PlayerCount - 1}]");
			return;
		}

		GD.Print($"[GameNode] UpdateSeatOrientation(localPlayerId={localPlayerId}, animate={animate})");

		_lastLocalPlayerId = localPlayerId;
		GameManager.Instance.LocalPlayerId = localPlayerId;

		// Angle for local player at bottom (screen-down = PI/2 in Godot screen coordinates)
		// Other seats spaced evenly clockwise
		float angleStep = 2f * Mathf.Pi / PlayerCount;
		float boardScale = PlayerCount >= 5 ? 0.8f : 1f;

		for (int i = 0; i < PlayerCount; i++)
		{
			// Calculate seat's angle relative to the new local player
			// Local player is at index 0 visually (bottom), others follow clockwise
			int visualIndex = (i - localPlayerId + PlayerCount) % PlayerCount;
			float angle = Mathf.Pi / 2f + visualIndex * angleStep;

			// Board position (UI/screen space)
			var boardPos = TableCenter + new Vector2(BoardRadiusX * Mathf.Cos(angle), BoardRadiusY * Mathf.Sin(angle));
			// Hand position (game space, slightly tighter ellipse)
			var handPos = TableCenter + new Vector2(HandRadiusX * Mathf.Cos(angle), HandRadiusY * Mathf.Sin(angle));

			// Rotation: face inward toward table center
			var dirToCenter = TableCenter - handPos;
			float rotation = Mathf.Atan2(dirToCenter.X, -dirToCenter.Y);

			// ---- Seat marker ----
			if (_seatNodes.Count > i && _seatNodes[i] != null)
			{
				_seatNodes[i].Position = handPos;
			}

			// ---- Hand loader ----
			if (_handLoaders.Count > i && _handLoaders[i] != null)
			{
				_handLoaders[i].Position = handPos;
				_handLoaders[i].HandCenterPosition = handPos;
				_handLoaders[i].UpdateHandLayout();

				// Update IsLocalPlayer flag and expand/collapse hand
				_handLoaders[i].IsLocalPlayer = (i == localPlayerId);
			}

			// ---- Player board ----
			if (_boards.Count > i && _boards[i] != null)
			{
				var board = _boards[i];
				board.Scale = Vector2.One * boardScale;
				
				if (animate)
				{
					var tween = CreateTween().SetParallel(true);
					tween.TweenProperty(board, "rotation", rotation, 0.4f);
					tween.TweenProperty(board, "position", boardPos, 0.4f);
					tween.SetTrans(Tween.TransitionType.Cubic);
					tween.SetEase(Tween.EaseType.Out);
					tween.Play();
				}
				else
				{
					board.Rotation = rotation;
					board.Position = boardPos;
				}
			}
		}

		// Update target selection default to next alive player after local
		_UpdateDefaultTarget();

		GD.Print($"[GameNode] Seat orientation updated: local player {localPlayerId} at bottom (0° visual).");
	}

	/// <summary>
	/// Update the default target selection to the next alive player after local player.
	/// </summary>
	private void _UpdateDefaultTarget()
	{
		int localId = GameManager.Instance.LocalPlayerId;
		for (int offset = 1; offset < PlayerCount; offset++)
		{
			int candidate = (localId + offset) % PlayerCount;
			var state = _playerStates.Count > candidate ? _playerStates[candidate] : null;
			if (state != null && !state.IsDead)
			{
				_selectedTargetPlayerId = candidate;
				_UpdateTargetHighlights();
				return;
			}
		}
		_selectedTargetPlayerId = -1;
		_UpdateTargetHighlights();
	}

	/// <summary>
	/// Update visual highlights on PlayerBoards to show the selected target.
	/// </summary>
	private void _UpdateTargetHighlights()
	{
		for (int i = 0; i < _boards.Count; i++)
		{
			if (_boards[i] != null)
			{
				bool isTarget = (i == _selectedTargetPlayerId);
				_boards[i].SetTargetHighlight(isTarget);
			}
		}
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

		// Get all card IDs from the catalog
		var catalog = deckManager.DefaultCatalog;
		var allCardIds = new List<string>();
		if (catalog != null)
		{
			foreach (var card in catalog.Cards)
			{
				if (card != null && !string.IsNullOrEmpty(card.CardId))
				{
					allCardIds.Add(card.CardId);
				}
			}
		}
		if (allCardIds.Count == 0)
		{
			// Fallback to hardcoded list
			allCardIds = new List<string>
			{
				"card_strike_1", "card_strike_2",
				"card_defend_1", "card_defend_2",
				"card_heal", "card_fireball",
				"card_armor", "card_ring",
				"card_gold", "card_curse",
				"card_soul", "card_block_item"
			};
		}

		for (int i = 0; i < PlayerCount; i++)
		{
			if (_handLoaders[i] == null)
			{
				GD.PushWarning($"[GameNode] PlayerHandLoader_{i} is null, cannot spawn cards.");
				continue;
			}

			GD.Print($"[GameNode] Spawning starting cards for player {i} via DeckManager");

			// Populate starting draw pile with all cards from catalog, shuffle, then draw StartingHandSize.
			deckManager.AddCardsToDrawPile(i, allCardIds.ToArray());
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
		RequestLocalPlayCard(handIndex, _selectedTargetPlayerId);
	}

	private void _OnTargetSelected(PlayerBoard board, int targetPlayerId)
	{
		GD.Print($"[GameNode] _OnTargetSelected(targetPlayerId={targetPlayerId})");
		_selectedTargetPlayerId = targetPlayerId;
		_UpdateTargetHighlights();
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

	/// <summary>HUD: Draw Card button - routes through GameManager action pipeline.</summary>
	private void _OnHudDrawCard()
	{
		RequestLocalDraw();
	}

	/// <summary>
	/// Request a draw action through the GameManager action pipeline.
	/// </summary>
	public void RequestLocalDraw()
	{
		if (GameManager.Instance.Phase == TurnPhase.GameOver) return;
		int current = GameManager.Instance.CurrentPlayerIndex;
		var action = GameAction.DrawCard(current);

		// Route through NetworkManager for multiplayer sync
		if (GameManager.Instance.IsMultiplayer && NetworkManager.Instance != null)
		{
			NetworkManager.Instance.SubmitGameAction(action);
		}
		else
		{
			// Offline/hotseat: execute locally
			if (!GameManager.Instance.TryExecuteAction(action, out string reason))
			{
				GD.Print($"[GameNode] Draw rejected: {reason}");
				_hud?.ShowFeedback(reason);
				return;
			}
			var deckManager = DeckManager.Instance;
			if (deckManager != null)
			{
				deckManager.DrawFromDeck(current);
			}
		}
		_UpdateHud();
	}

	/// <summary>HUD: End Turn button - routes through GameManager action pipeline.</summary>
	private void _OnHudEndTurn()
	{
		RequestLocalEndTurn();
	}

	/// <summary>
	/// Request an end turn action through the GameManager action pipeline.
	/// </summary>
	public void RequestLocalEndTurn()
	{
		if (GameManager.Instance.Phase == TurnPhase.GameOver) return;
		int current = GameManager.Instance.CurrentPlayerIndex;
		var action = GameAction.EndTurn(current);

		// Route through NetworkManager for multiplayer sync
		if (GameManager.Instance.IsMultiplayer && NetworkManager.Instance != null)
		{
			NetworkManager.Instance.SubmitGameAction(action);
		}
		else
		{
			// Offline/hotseat: execute locally
			if (!GameManager.Instance.TryExecuteAction(action, out string reason))
			{
				GD.Print($"[GameNode] EndTurn rejected: {reason}");
				_hud?.ShowFeedback(reason);
				return;
			}
			_ResolveMonsterTurn();
			GameManager.Instance.NextTurn();
			_currentTurnBlock = 0;
		}
		_UpdateHud();
	}

	/// <summary>
	/// Request a play card action through the GameManager action pipeline.
	/// </summary>
	/// <param name="handIndex">Index of the card in hand to play.</param>
	/// <param name="targetPlayerId">Target player ID (-1 for default).</param>
	public void RequestLocalPlayCard(int handIndex, int targetPlayerId = -1)
	{
		if (GameManager.Instance.Phase == TurnPhase.GameOver) return;
		int current = GameManager.Instance.CurrentPlayerIndex;
		var action = GameAction.PlayCard(current, handIndex, targetPlayerId);

		// Route through NetworkManager for multiplayer sync
		if (GameManager.Instance.IsMultiplayer && NetworkManager.Instance != null)
		{
			NetworkManager.Instance.SubmitGameAction(action);
		}
		else
		{
			// Offline/hotseat: execute locally
			if (!GameManager.Instance.TryExecuteAction(action, out string reason))
			{
				GD.Print($"[GameNode] PlayCard rejected: {reason}");
				_hud?.ShowFeedback(reason);
				return;
			}
			_ExecuteCardEffect(current, handIndex, targetPlayerId);
		}
		_UpdateHud();
	}

	/// <summary>
	/// Execute the actual card effect after validation passes through the action pipeline.
	/// </summary>
	private void _ExecuteCardEffect(int playerId, int handIndex, int targetPlayerId)
	{
		var deckManager = DeckManager.Instance;
		if (deckManager == null) return;

		// Get the card from hand
		var handCards = deckManager.GetHandCardIds(playerId);
		if (handCards == null || handIndex < 0 || handIndex >= handCards.Count) return;

		string cardId = handCards[handIndex];
		var cardData = deckManager.GetCardData(cardId);
		if (cardData == null) return;

		// Handle equipment cards
		if (cardData.IsPassiveEquipment || cardData.Category == CardCategory.Equipment)
		{
			// Remove from hand and equip
			deckManager.RemoveCardFromHand(playerId, handIndex);
			_EquipCard(playerId, cardData);
		}
		else
		{
			// Resolve immediate effects
			_ResolveCardEffects(playerId, cardData, targetPlayerId);
			// Move to discard pile
			deckManager.DiscardFromHand(playerId, handIndex);
		}

		_UpdateCenterTableCounts();
	}

	/// <summary>
	/// Equip a passive equipment card.
	/// </summary>
	private void _EquipCard(int playerId, CardData cardData)
	{
		var state = _playerStates.Count > playerId ? _playerStates[playerId] : null;
		if (state == null) return;

		// Add to equipped items
		state.EquipItem(cardData.CardId);

		// Update board visual
		if (_boards.Count > playerId && _boards[playerId] != null)
		{
			int equipIndex = state.EquippedItemIds.Count - 1;
			if (equipIndex < Rules.EquipmentSlotsPerPlayer)
			{
				_boards[playerId].SetEquipmentSlot(equipIndex, cardData.EquipmentIcon ?? cardData.IconTexture, cardData.EquipmentTooltip);
				GD.Print($"[GameNode] Player {playerId} equipped {cardData.Title} at slot {equipIndex}.");
			}
		}

		// Show in active zone temporarily
		ShowActiveCard(cardData);
	}

	/// <summary>
	/// Resolve immediate card effects (damage, block, heal, money, souls).
	/// Card is already removed from hand by caller.
	/// </summary>
	private void _ResolveCardEffects(int playerId, CardData cardData, int targetPlayerId)
	{
		var state = _playerStates.Count > playerId ? _playerStates[playerId] : null;
		if (state == null) return;

		// Show the played card in the active zone
		ShowActiveCard(cardData);

		// Apply block to current turn shield
		if (cardData.Block > 0)
		{
			_currentTurnBlock += cardData.Block;
			GD.Print($"[GameNode] Player {playerId} gained {cardData.Block} block (turn block now {_currentTurnBlock}).");
		}

		// Apply healing
		if (cardData.HealAmount > 0)
		{
			state.Heal(cardData.HealAmount);
			GD.Print($"[GameNode] Player {playerId} healed {cardData.HealAmount} HP (now {state.HP}/{state.MaxHP}).");
		}

		// Apply money gain
		if (cardData.MoneyGain > 0)
		{
			state.AddMoney(cardData.MoneyGain);
			GD.Print($"[GameNode] Player {playerId} gained {cardData.MoneyGain} money (now {state.Money}).");
		}

		// Apply damage to the active monster
		if (cardData.Damage > 0 && _activeMonster != null)
		{
			_activeMonster.HP -= cardData.Damage;
			GD.Print($"[GameNode] Player {playerId} dealt {cardData.Damage} damage to {_activeMonster.Name} (HP={_activeMonster.HP}/{_activeMonster.MaxHP}).");

			if (_activeMonster.HP <= 0)
			{
				_OnMonsterDefeated(playerId);
			}
		}

		// Apply soul reward directly
		if (cardData.SoulReward > 0)
		{
			state.AddSoul(cardData.SoulReward);
			GD.Print($"[GameNode] Player {playerId} gained {cardData.SoulReward} soul (now {state.Souls}).");
			GameManager.Instance.CheckWinCondition(playerId, state.Souls);
		}
	}

	/// <summary>HUD: Camera View (C) button.</summary>
	private void _OnHudToggleCamera()
	{
		GameManager.Instance.ToggleCameraView();
	}

	/// <summary>HUD: Switch Seat button - cycles LocalPlayerId manually.</summary>
	private void _OnHudSwitchSeat()
	{
		GameManager.Instance.FollowActiveTurn = false; // Manual switching disables auto-follow
		int nextId = (GameManager.Instance.LocalPlayerId + 1) % GameManager.Instance.PlayerCount;
		GameManager.Instance.SetLocalPlayer(nextId);
	}

	/// <summary>HUD: Follow Turn toggle - enables/disables auto-follow of active turn player.</summary>
	private void _OnHudFollowTurn(bool follow)
	{
		GameManager.Instance.FollowActiveTurn = follow;
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		// Lock camera & turn hotkeys while the local player's Escape menu is open
		if (GameManager.Instance.IsLocalMenuOpen) return;

		var input = KeyListener.Instance;
		if (input == null) return;

		// Rotate local player seat left/right (hotseat seat switching)
		if (@event.IsActionPressed("player_prev"))
		{
			GD.Print("[GameNode] InputMap action 'player_prev' -> cycle local player -1");
			int prevId = (GameManager.Instance.LocalPlayerId - 1 + GameManager.Instance.PlayerCount) % GameManager.Instance.PlayerCount;
			GameManager.Instance.SetLocalPlayer(prevId);
			return;
		}

		if (@event.IsActionPressed("player_next"))
		{
			GD.Print("[GameNode] InputMap action 'player_next' -> cycle local player +1");
			int nextId = (GameManager.Instance.LocalPlayerId + 1) % GameManager.Instance.PlayerCount;
			GameManager.Instance.SetLocalPlayer(nextId);
		}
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

		// Handle phase transitions
		switch (phase)
		{
			case TurnPhase.Start:
				// GameManager.BeginTurn() already handles auto-draw
				break;
			case TurnPhase.Action:
				// Player can now play cards
				break;
			case TurnPhase.End:
				// Turn is ending, will auto-advance to next player
				break;
		}

		_UpdateHud();
	}
}
