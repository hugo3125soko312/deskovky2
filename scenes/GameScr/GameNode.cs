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

	/// <summary>Optional HUD instance, wired in Game.tscn.</summary>
	[Export] private GameHUD _hud;

	private readonly PlayerState[] _playerStates = new PlayerState[4];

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

				// Wire card play handling for this player's hand
				_handLoaders[i].CardPlayed += _OnCardPlayed;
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

		// Start the first encounter
		_SpawnMonster();

		// Initial camera focus (snap immediately on first ready)
		_OnCurrentPlayerChanged(0);
		_ApplyCameraView(GameManager.Instance.IsDeckView, snapImmediate: true);

		// Initialize HUD and wire its buttons
		if (_hud != null)
		{
			_hud.Initialize(_playerStates, this);
			_hud.OnDrawCard += _OnHudDrawCard;
			_hud.OnEndTurn += _OnHudEndTurn;
			_hud.OnToggleCamera += _OnHudToggleCamera;
			_hud.OnBackToMenu += _OnHudBackToMenu;
			_hud.OnPlayAgain += _OnHudPlayAgain;
			_UpdateHud();
		}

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

			// Populate starting draw pile with all 6 cards, shuffle, then draw 3.
			deckManager.AddCardsToDrawPile(i,
				"card_strike_1", "card_strike_2",
				"card_defend_1", "card_defend_2",
				"card_heal", "card_fireball");
			deckManager.ShuffleDrawPile(i);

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

		/// <summary>
		/// Spawn (or respawn) the active monster for the current encounter.
		/// </summary>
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

		/// <summary>
		/// Handle a card played from a hand loader: apply stats, discard the card, and resolve the encounter.
		/// Called only when it is this loader's player's turn and no menu is open (guarded in PlayerHandLoader).
		/// </summary>
		private void _OnCardPlayed(int playerId, int handIndex, CardData data)
		{
			if (data == null)
			{
				GD.PushWarning("[GameNode] _OnCardPlayed called with null CardData.");
				return;
			}

			var state = _playerStates.Length > playerId ? _playerStates[playerId] : null;
			if (state == null)
			{
				GD.PushWarning($"[GameNode] _OnCardPlayed: no PlayerState for player {playerId}.");
				return;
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

			// Update HUD if present
			_UpdateHud();
		}

		/// <summary>
		/// Called when the active monster is defeated: grant rewards and spawn a new monster.
		/// </summary>
		private void _OnMonsterDefeated(int playerId)
		{
			var state = _playerStates.Length > playerId ? _playerStates[playerId] : null;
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

		/// <summary>
		/// Resolve the monster's turn: if alive, the monster hits the current player for AttackDamage,
		/// reduced by the player's current turn block. Called by End Turn.
		/// </summary>
		private void _ResolveMonsterTurn()
		{
			if (_activeMonster == null || _activeMonster.HP <= 0)
				return;

			int currentPlayer = GameManager.Instance.CurrentPlayerIndex;
			var state = _playerStates.Length > currentPlayer ? _playerStates[currentPlayer] : null;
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

		/// <summary>Refresh all HUD stat labels from current game state.</summary>
		private void _UpdateHud()
		{
			if (_hud == null) return;

			int current = GameManager.Instance.CurrentPlayerIndex;
			var state = _playerStates.Length > current ? _playerStates[current] : null;

			_hud.SetTurnInfo(
				GameManager.Instance.Phase.ToString(),
				state != null ? $"Player {current}" : "—",
				state != null ? state.HP : 0,
				state != null ? state.MaxHP : 0,
				state != null ? state.Money : 0,
				state != null ? state.Souls : 0,
				_currentTurnBlock,
				_activeMonster != null ? $"{_activeMonster.Name} ({_activeMonster.HP}/{_activeMonster.MaxHP})" : "None"
			);

			if (DeckManager.Instance != null)
			{
				int draw = DeckManager.Instance.Decks.TryGetValue(current, out var deck) ? deck.DrawPile.Count : 0;
				int hand = DeckManager.Instance.Decks.TryGetValue(current, out var d2) ? d2.HandCardIds.Count : 0;
				int discard = DeckManager.Instance.Decks.TryGetValue(current, out var d3) ? d3.DiscardPile.Count : 0;
				_hud.SetPileCounts(draw, hand, discard);
			}

			// Enable/disable play controls based on game state
			bool gameOver = GameManager.Instance.Phase == TurnPhase.GameOver;
			_hud.SetPlayEnabled(!gameOver);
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
		if (_hud != null) _hud.ShowWinOverlay(playerIndex);
		_UpdateHud();
	}

	private void _OnPhaseChanged(TurnPhase phase)
	{
		GD.Print($"[GameNode] EVENT: Phase changed -> {phase}");
	}
}
