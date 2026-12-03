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

	// Camera tween settings
	[Export] public Vector2 DeckViewOffset = new Vector2(0, -300);
	[Export] public Vector2 DeckViewZoom = new Vector2(1.2f, 1.2f);
	[Export] public Vector2 FullViewCenter = new Vector2(960, 540);
	[Export] public Vector2 FullViewZoom = new Vector2(0.6f, 0.6f);
	[Export] public float CameraTweenDuration = 0.35f;

	// Node references (wired via [Export] in Game.tscn)
	[Export] private Marker2D[] _seatMarkers;
	[Export] private PlayerHandLoader[] _handLoaders;
	[Export] private PlayerBoard[] _boards;
	[Export] private Camera2D _camera;

	private readonly PlayerState[] _playerStates = new PlayerState[4];

	private Tween _cameraTween;

	public override void _Ready()
	{
		GD.Print($"[GameNode] _Ready() started. PlayerCount={PlayerCount}");

		// Validate autoloads
		if (GameManager.Instance == null)
			GD.PushError("[GameNode] GameManager autoload missing.");
		else
			GD.Print("[GameNode] GameManager autoload found.");

		if (DeckManager.Instance == null)
			GD.PushError("[GameNode] DeckManager autoload missing.");
		else
			GD.Print("[GameNode] DeckManager autoload found.");

		// Reset session so re-entering Game.tscn from MainMenu always starts clean
		GameManager.Instance.ResetSession();

		// Validate Export wiring
		if (_seatMarkers == null || _seatMarkers.Length < 4)
			GD.PushError("[GameNode] _seatMarkers is not fully wired in Game.tscn (need Seat_P0..Seat_P3).");
		if (_handLoaders == null || _handLoaders.Length < 4)
			GD.PushError("[GameNode] _handLoaders is not fully wired in Game.tscn (need PlayerHandGroup_P0..P3).");
		if (_boards == null || _boards.Length < 4)
			GD.PushError("[GameNode] _boards is not fully wired in Game.tscn (need PlayerBoard_P0..P3).");
		if (_camera == null)
			GD.PushError("[GameNode] _camera is not wired in Game.tscn.");

		// Setup players via GameManager (creates decks via DeckManager)
		var positions = new Vector2[4];
		for (int i = 0; i < 4; i++)
		{
			positions[i] = _seatMarkers?[i]?.GlobalPosition ?? new Vector2(960 + (i - 1) * 300, 920);
		}
		GD.Print($"[GameNode] Calling GameManager.SetupPlayers(PlayerCount={PlayerCount}, positions={positions.Length})");
		GameManager.Instance.SetupPlayers(PlayerCount, positions);

		// Create one PlayerState per player (plain model, NOT added as a child node)
		for (int i = 0; i < PlayerCount; i++)
		{
			GD.Print($"[GameNode] Creating PlayerState for player {i}");
			var state = new PlayerState();
			state.PlayerId = i;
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

			// Bind hand loader to DeckManager data and sync initial hand view
			if (_handLoaders[i] != null)
			{
				_handLoaders[i].BindPlayer(i);
				// Hide hand loaders for slots beyond PlayerCount
				_handLoaders[i].Visible = true;
			}
		}

		// Hide boards/hand loaders for slots beyond PlayerCount
		for (int i = PlayerCount; i < 4; i++)
		{
			if (_boards[i] != null) _boards[i].Visible = false;
			if (_handLoaders[i] != null) _handLoaders[i].Visible = false;
		}

		// Connect GameManager events via named methods so they can be cleanly unsubscribed
		GameManager.Instance.OnCurrentPlayerChanged += _OnCurrentPlayerChanged;
		GameManager.Instance.OnCameraViewToggled += _OnCameraViewToggled;
		GameManager.Instance.OnPlayerWon += _OnPlayerWon;
		GameManager.Instance.OnPhaseChanged += _OnPhaseChanged;

		GD.Print("[GameNode] GameManager events connected.");

		// Spawn starting cards through DeckManager (drives PlayerHandLoader views via OnDeckChanged)
		_SpawnStartingCards();

		// Initial camera focus (snap immediately on first ready)
		_OnCurrentPlayerChanged(0);
		_ApplyCameraView(GameManager.Instance.IsDeckView, snapImmediate: true);

		GD.Print("[GameNode] _Ready() complete.");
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

		// Kill any active camera tween
		if (_cameraTween != null)
		{
			_cameraTween.Kill();
			_cameraTween = null;
		}

		base._ExitTree();
	}

	private void _OnPlayerWon(int idx) => GD.Print($"[GameNode] EVENT: PLAYER {idx} WINS!");
	private void _OnPhaseChanged(TurnPhase phase) => GD.Print($"[GameNode] EVENT: Phase changed -> {phase}");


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
				GD.PushWarning($"[GameNode] PlayerHandLoader_P{i} is null, cannot spawn cards.");
				continue;
			}

			GD.Print($"[GameNode] Spawning starting cards for player {i} via DeckManager");

			// Populate starting cards through DeckManager (data layer)
			deckManager.AddCardsToDrawPile(i, "card_strike_1", "card_defend_1", "card_heal");

			// Draw 3 cards into the hand (triggers OnDeckChanged -> PlayerHandLoader sync)
			for (int draw = 0; draw < 3; draw++)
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
		_MoveCameraToPlayer(index, snapImmediate: false);
	}

	private void _MoveCameraToPlayer(int playerIndex, bool snapImmediate)
	{
		if (_camera == null) return;
		if (!GameManager.Instance.IsDeckView) return;
		if (_handLoaders == null || playerIndex < 0 || playerIndex >= _handLoaders.Length || _handLoaders[playerIndex] == null) return;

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
			if (_handLoaders != null && idx >= 0 && idx < _handLoaders.Length && _handLoaders[idx] != null)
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
	}

	private void _OnPhaseChanged(TurnPhase phase)
	{
		GD.Print($"[GameNode] EVENT: Phase changed -> {phase}");
	}
}
