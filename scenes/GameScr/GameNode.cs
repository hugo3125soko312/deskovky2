using Godot;
using System;
using System.Collections.Generic;

/// <summary>
/// Orchestrator attached to the GameNode root in Game.tscn.
/// Wires together GameManager (turn flow + camera), DeckManager (per-player decks),
/// PlayerState (per-player money/souls/HP/items), PlayerBoard UI, and PlayerHandLoader
/// per-player card hands.
///
/// Sets up the initial players, connects current-player / camera-toggle events, and
/// drives the camera between deck view and full-game view.
/// </summary>
public partial class GameNode : Node2D
{
	[Export] public int PlayerCount = 1;

	// Node references
	private Node2D _handP0;
	private Node2D _handP1;
	private Node2D _handP2;
	private Node2D _handP3;
	private PlayerBoard _boardP0;
	private PlayerBoard _boardP1;
	private PlayerBoard _boardP2;
	private PlayerBoard _boardP3;
	private Camera2D _camera;

	private readonly PlayerState[] _playerStates = new PlayerState[4];
	private readonly Node2D[] _handGroups = new Node2D[4];
	private readonly PlayerBoard[] _boards = new PlayerBoard[4];

	public override void _Ready()
	{
		GD.Print($"[GameNode] _Ready() started. PlayerCount={PlayerCount}");

		// Cache node references - note: PlayerHandGroup nodes are under PlayerDeckLayer CanvasLayer
		_handP0 = GetNodeOrNull<Node2D>("PlayerDeckLayer/PlayerHandGroup_P0");
		_handP1 = GetNodeOrNull<Node2D>("PlayerDeckLayer/PlayerHandGroup_P1");
		_handP2 = GetNodeOrNull<Node2D>("PlayerDeckLayer/PlayerHandGroup_P2");
		_handP3 = GetNodeOrNull<Node2D>("PlayerDeckLayer/PlayerHandGroup_P3");
		_handGroups[0] = _handP0;
		_handGroups[1] = _handP1;
		_handGroups[2] = _handP2;
		_handGroups[3] = _handP3;

		GD.Print($"[GameNode] Hand groups - P0:{_handP0 != null}, P1:{_handP1 != null}, P2:{_handP2 != null}, P3:{_handP3 != null}");

		// PlayerBoards now live under UILayer CanvasLayer (so camera movement doesn't hide them)
		_boardP0 = GetNodeOrNull<PlayerBoard>("UILayer/PlayerBoard_P0");
		_boardP1 = GetNodeOrNull<PlayerBoard>("UILayer/PlayerBoard_P1");
		_boardP2 = GetNodeOrNull<PlayerBoard>("UILayer/PlayerBoard_P2");
		_boardP3 = GetNodeOrNull<PlayerBoard>("UILayer/PlayerBoard_P3");
		_boards[0] = _boardP0;
		_boards[1] = _boardP1;
		_boards[2] = _boardP2;
		_boards[3] = _boardP3;

		GD.Print($"[GameNode] Player boards - P0:{_boardP0 != null}, P1:{_boardP1 != null}, P2:{_boardP2 != null}, P3:{_boardP3 != null}");

		_camera = GetNodeOrNull<Camera2D>("Camera2D");
		GD.Print($"[GameNode] Camera2D found: {_camera != null}");

		// Validate autoloads
		if (GameManager.Instance == null)
			GD.PushError("[GameNode] GameManager autoload missing.");
		else
			GD.Print("[GameNode] GameManager autoload found.");

		if (DeckManager.Instance == null)
			GD.PushError("[GameNode] DeckManager autoload missing.");
		else
			GD.Print("[GameNode] DeckManager autoload found.");

		// Setup players via GameManager (creates decks via DeckManager)
		var positions = new Vector2[]
		{
			new Vector2(960, 920),
			new Vector2(1700, 540),
			new Vector2(960, 160),
			new Vector2(220, 540),
		};
		GD.Print($"[GameNode] Calling GameManager.SetupPlayers(PlayerCount={PlayerCount}, positions={positions.Length})");
		GameManager.Instance.SetupPlayers(PlayerCount, positions);

		// Create one PlayerState per player (as child nodes, not autoload singleton)
		for (int i = 0; i < PlayerCount; i++)
		{
			GD.Print($"[GameNode] Creating PlayerState for player {i}");
			var state = new PlayerState();
			state.Name = $"PlayerState_P{i}";
			state.PlayerId = i;
			AddChild(state);
			_playerStates[i] = state;

			// Connect board
			if (_boards[i] != null)
			{
				string characterName = $"Player {i}";
				_boards[i].SetPlayerState(state, characterName);
				GD.Print($"[GameNode] Connected PlayerBoard_P{i} to PlayerState_P{i}");
			}
			else
			{
				GD.PushWarning($"[GameNode] PlayerBoard_P{i} is null, skipping connection.");
			}

			// Initialize the state
			state.Initialize(characterId: $"char_{i}", startingMoney: 20, startingHp: 10);
			GD.Print($"[GameNode] PlayerState_P{i} initialized: money={state.Money}, hp={state.HP}/{state.MaxHP}");

			// Register with GameManager for win condition / death observation
			GameManager.Instance.RegisterPlayerState(i, state);
		}

		// Connect GameManager events
		GameManager.Instance.OnCurrentPlayerChanged += _OnCurrentPlayerChanged;
		GameManager.Instance.OnCameraViewToggled += _OnCameraViewToggled;
		GameManager.Instance.OnPlayerWon += _OnPlayerWon;
		GameManager.Instance.OnPhaseChanged += _OnPhaseChanged;

		GD.Print("[GameNode] GameManager events connected.");

		// Spawn starting cards on each player's hand loader
		_SpawnStartingCards();

		// Initial camera focus
		_OnCurrentPlayerChanged(0);
		_OnCameraViewToggled(GameManager.Instance.IsDeckView);

		GD.Print("[GameNode] _Ready() complete.");
	}

	public override void _ExitTree()
	{
		if (GameManager.Instance != null)
		{
			GameManager.Instance.OnCurrentPlayerChanged -= _OnCurrentPlayerChanged;
			GameManager.Instance.OnCameraViewToggled -= _OnCameraViewToggled;
			GameManager.Instance.OnPlayerWon -= _OnPlayerWon;
			GameManager.Instance.OnPhaseChanged -= _OnPhaseChanged;
		}
	}

	private void _OnPlayerWon(int idx) => GD.Print($"[GameNode] EVENT: PLAYER {idx} WINS!");
	private void _OnPhaseChanged(TurnPhase phase) => GD.Print($"[GameNode] EVENT: Phase changed -> {phase}");

	private void _SpawnStartingCards()
	{
		GD.Print("[GameNode] _SpawnStartingCards() - giving each player a starting hand");

		var startingCards = new[]
		{
			("card_strike_1", CardDatabase.Cards["card_strike_1"]),
			("card_defend_1", CardDatabase.Cards["card_defend_1"]),
			("card_heal",     CardDatabase.Cards["card_heal"]),
		};

		// PlayerHandLoader IS the script attached to each PlayerHandGroup_P0..P3 node
		var handLoaders = new PlayerHandLoader[4]
		{
			_handP0 as PlayerHandLoader,
			_handP1 as PlayerHandLoader,
			_handP2 as PlayerHandLoader,
			_handP3 as PlayerHandLoader,
		};

		for (int i = 0; i < PlayerCount; i++)
		{
			if (handLoaders[i] == null)
			{
				GD.PushWarning($"[GameNode] PlayerHandLoader_P{i} is null, cannot spawn cards.");
				continue;
			}

			GD.Print($"[GameNode] Spawning {startingCards.Length} starting cards for player {i}");
			foreach (var (cardId, data) in startingCards)
			{
				handLoaders[i].AddCard(cardId, data);
				GD.Print($"[GameNode]   Player {i} got card: {cardId} ({data.Title})");
			}
		}
	}

	private void _OnCurrentPlayerChanged(int index)
	{
		GD.Print($"[GameNode] _OnCurrentPlayerChanged(index={index})");

		// Update board highlights
		for (int i = 0; i < PlayerCount; i++)
		{
			if (_boards[i] != null)
			{
				_boards[i].SetCurrentPlayer(i == index);
				GD.Print($"[GameNode]   PlayerBoard_P{i}.SetCurrentPlayer({i == index})");
			}
		}

		// Move camera to current player's deck in deck view
		if (GameManager.Instance.IsDeckView && _camera != null && _handGroups[index] != null)
		{
			var targetPos = _handGroups[index].GlobalPosition + new Vector2(0, -300);
			_camera.Position = targetPos;
			_camera.Zoom = new Vector2(1.2f, 1.2f);
			GD.Print($"[GameNode] Camera moved to player {index} deck at {targetPos}, zoom=1.2");
		}
		else
		{
			GD.PushWarning($"[GameNode] Camera not moved: IsDeckView={GameManager.Instance.IsDeckView}, _camera={_camera != null}, _handGroups[{index}]={_handGroups[index] != null}");
		}
	}

	private void _OnCameraViewToggled(bool isDeckView)
	{
		GD.Print($"[GameNode] _OnCameraViewToggled(isDeckView={isDeckView})");

		if (_camera == null)
		{
			GD.PushWarning("[GameNode] _OnCameraViewToggled: _camera is null!");
			return;
		}

		if (isDeckView)
		{
			int idx = GameManager.Instance.CurrentPlayerIndex;
			if (_handGroups[idx] != null)
			{
				var targetPos = _handGroups[idx].GlobalPosition + new Vector2(0, -300);
				_camera.Position = targetPos;
				_camera.Zoom = new Vector2(1.2f, 1.2f);
				GD.Print($"[GameNode] Camera (deck view) moved to player {idx} deck at {targetPos}, zoom=1.2");
			}
			else
			{
				GD.PushWarning($"[GameNode] Camera (deck view): _handGroups[{idx}] is null");
			}
		}
		else
		{
			// Full game space view - zoom out to show all players
			_camera.Position = new Vector2(960, 540);
			_camera.Zoom = new Vector2(0.6f, 0.6f);
			GD.Print("[GameNode] Camera (full view) centered at (960, 540), zoom=0.6");
		}
	}
}
