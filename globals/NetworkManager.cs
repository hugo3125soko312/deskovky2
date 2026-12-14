using Godot;
using System;
using System.Collections.Generic;

/// <summary>
/// Host-authoritative LAN multiplayer singleton.
/// Manages ENet peer-to-seat mapping, deterministic seed sync, and offline/hotseat compatibility.
/// </summary>
public partial class NetworkManager : Node
{
	public static NetworkManager Instance { get; private set; }

	// --- Session State ---
	/// <summary>True if a network session is active (host or client).</summary>
	public bool IsOnline { get; private set; } = false;

	/// <summary>True if this peer is the host (server).</summary>
	public bool IsHost => Multiplayer.IsServer();

	/// <summary>True after the host starts the match; peers transition to Game scene together.</summary>
	public bool MatchInProgress { get; private set; } = false;

	/// <summary>Deterministic seed shared by all peers for identical deck shuffles.</summary>
	public int SharedSeed { get; private set; } = 0;

	/// <summary>Max players allowed at the table (from GameRulesConfig).</summary>
	public int MaxPlayers { get; private set; } = 6;

	// --- Seat Mapping ---
	/// <summary>peerId -> seatIndex (0..MaxPlayers-1). Host peerId is 1.</summary>
	public readonly Dictionary<long, int> PeerToSeat = new();

	/// <summary>seatIndex -> playerName (display name).</summary>
	public readonly Dictionary<int, string> SeatNames = new();

	/// <summary>Seats whose peer disconnected mid-match; reserved for rejoin.</summary>
	public readonly HashSet<int> DisconnectedSeats = new();

	// --- Events ---
	/// <summary>Fired when lobby roster changes (PeerToSeat, SeatNames, DisconnectedSeats, SharedSeed, MatchInProgress).</summary>
	public event Action OnLobbyUpdated;

	/// <summary>Fired when local peer successfully connects to a server.</summary>
	public event Action OnConnectionSucceeded;

	/// <summary>Fired when connection attempt fails.</summary>
	public event Action<string> OnConnectionFailedEvent;

	/// <summary>Fired when the server disconnects us.</summary>
	public event Action OnServerDisconnectedEvent;

	/// <summary>Fired when host starts the match; all peers receive playerCount and seed.</summary>
	public event Action<int, int> OnMatchStarted;

	/// <summary>Fired when a seat's peer disconnects mid-match.</summary>
	public event Action<int> OnSeatDisconnected;

	/// <summary>Fired when a previously disconnected seat reconnects (rejoin).</summary>
	public event Action<int, long> OnSeatRejoined;

	// --- Constants ---
	private const int DefaultPort = 7777;

	// --- Internal ---
	private ENetMultiplayerPeer _peer;
	private string _localPlayerName = "";
	private readonly Random _rng = new();

	// --- Rejoin Support ---
	/// <summary>Last server address for rejoin.</summary>
	public string LastServerAddress { get; private set; } = "";
	/// <summary>Last server port for rejoin.</summary>
	public int LastServerPort { get; private set; } = 7777;
	/// <summary>Last player name used for rejoin.</summary>
	public string LastPlayerName { get; private set; } = "";

	public override void _Ready()
	{
		Instance = this;

		// Hook multiplayer signals - use explicit delegate types for Godot 4.7 C#
		Multiplayer.PeerConnected += OnPeerConnected;
		Multiplayer.PeerDisconnected += OnPeerDisconnected;
		Multiplayer.ConnectedToServer += OnConnectedToServer;
		Multiplayer.ConnectionFailed += OnConnectionFailed;
		Multiplayer.ServerDisconnected += OnServerDisconnected;
	}

	public override void _ExitTree()
	{
		Multiplayer.PeerConnected -= OnPeerConnected;
		Multiplayer.PeerDisconnected -= OnPeerDisconnected;
		Multiplayer.ConnectedToServer -= OnConnectedToServer;
		Multiplayer.ConnectionFailed -= OnConnectionFailed;
		Multiplayer.ServerDisconnected -= OnServerDisconnected;

		if (_peer != null)
		{
			_peer.Close();
			_peer = null;
		}

		if (Instance == this)
			Instance = null;
	}

	#region Host / Join / Disconnect

	/// <summary>
	/// Host a new LAN game. Assigns host to seat 0, generates deterministic seed.
	/// </summary>
	/// <param name="port">Server port (default 7777).</param>
	/// <param name="maxPlayers">Maximum players (clamped to GameRulesConfig range).</param>
	/// <param name="playerName">Host's display name.</param>
	/// <returns>Error.Ok on success.</returns>
	public Error HostGame(int port = DefaultPort, int maxPlayers = 6, string playerName = "")
	{
		if (IsOnline)
			DisconnectSession();

		_peer = new ENetMultiplayerPeer();
		Error err = _peer.CreateServer(port, maxPlayers);
		if (err != Error.Ok)
		{
			GD.PrintErr($"[NetworkManager] Failed to create server on port {port}: {err}");
			_peer = null;
			return err;
		}

		Multiplayer.MultiplayerPeer = _peer;
		IsOnline = true;
		MaxPlayers = maxPlayers;
		_localPlayerName = string.IsNullOrWhiteSpace(playerName) ? "Host" : playerName;

		// Host is always peerId 1 -> seat 0
		PeerToSeat[1] = 0;
		SeatNames[0] = _localPlayerName;

		// Generate deterministic seed
		SharedSeed = _rng.Next(int.MinValue, int.MaxValue);

		GD.Print($"[NetworkManager] Hosting on port {port}, maxPlayers={maxPlayers}, seed={SharedSeed}");
		OnLobbyUpdated?.Invoke();
		return Error.Ok;
	}

	/// <summary>
	/// Join an existing LAN game.
	/// </summary>
	/// <param name="address">Server IP or hostname.</param>
	/// <param name="port">Server port (default 7777).</param>
	/// <param name="playerName">Client's display name.</param>
	/// <returns>Error.Ok if connection initiated.</returns>
	public Error JoinGame(string address, int port = DefaultPort, string playerName = "")
	{
		if (IsOnline)
			DisconnectSession();

		_peer = new ENetMultiplayerPeer();
		Error err = _peer.CreateClient(address, port);
		if (err != Error.Ok)
		{
			GD.PrintErr($"[NetworkManager] Failed to create client for {address}:{port}: {err}");
			_peer = null;
			return err;
		}

		Multiplayer.MultiplayerPeer = _peer;
		IsOnline = true;
		_localPlayerName = string.IsNullOrWhiteSpace(playerName) ? "Player" : playerName;

		GD.Print($"[NetworkManager] Connecting to {address}:{port} as '{_localPlayerName}'");
		return Error.Ok;
	}

/// <summary>
		/// Cleanly disconnect from current session (host or client).
		/// </summary>
		public void DisconnectSession()
		{
			if (_peer != null)
			{
				_peer.Close();
				_peer = null;
			}

			Multiplayer.MultiplayerPeer = null;
			IsOnline = false;
			MatchInProgress = false;
			SharedSeed = 0;
			MaxPlayers = 6;
			PeerToSeat.Clear();
			SeatNames.Clear();
			DisconnectedSeats.Clear();
			_localPlayerName = "";

			GD.Print("[NetworkManager] Session disconnected");
			OnLobbyUpdated?.Invoke();
		}

		/// <summary>
		/// Store last session info for rejoin capability.
		/// </summary>
		public void StoreLastSession(string address, int port, string playerName)
		{
			LastServerAddress = address;
			LastServerPort = port;
			LastPlayerName = playerName;
			GD.Print($"[NetworkManager] Stored last session: {address}:{port} as '{playerName}'");
		}

		/// <summary>
		/// Attempt to rejoin the last session (mid-match rejoin or lobby rejoin).
		/// </summary>
		public Error RejoinLastSession()
		{
			if (string.IsNullOrEmpty(LastServerAddress))
			{
				GD.PrintErr("[NetworkManager] No last session to rejoin");
				return Error.Failed;
			}

			GD.Print($"[NetworkManager] Rejoining last session: {LastServerAddress}:{LastServerPort} as '{LastPlayerName}'");
			return JoinGame(LastServerAddress, LastServerPort, LastPlayerName);
		}

		#endregion

	#region Peer Lifecycle Handlers

	private void OnPeerConnected(long peerId)
	{
		if (!IsHost) return; // Only host manages seat assignment

		GD.Print($"[NetworkManager] Peer connected: {peerId}");
		// Client will send RpcRegisterPlayer after ConnectedToServer fires on their end
	}

	private void OnPeerDisconnected(long peerId)
	{
		if (!IsHost) return; // Only host manages seat state

		if (!PeerToSeat.TryGetValue(peerId, out int seatIndex))
		{
			GD.Print($"[NetworkManager] Unknown peer disconnected: {peerId}");
			return;
		}

		GD.Print($"[NetworkManager] Peer {peerId} (seat {seatIndex}) disconnected");

		PeerToSeat.Remove(peerId);

		if (MatchInProgress)
		{
			// Mid-match: reserve seat for rejoin
			DisconnectedSeats.Add(seatIndex);
			GD.Print($"[NetworkManager] Seat {seatIndex} reserved for rejoin (name='{SeatNames.GetValueOrDefault(seatIndex)}')");
			OnSeatDisconnected?.Invoke(seatIndex);
		}
		else
		{
			// In lobby: clean up seat
			SeatNames.Remove(seatIndex);
			GD.Print($"[NetworkManager] Seat {seatIndex} freed in lobby");
		}

		OnLobbyUpdated?.Invoke();
	}

	private void OnConnectedToServer()
	{
		GD.Print("[NetworkManager] Connected to server, registering player name");
		OnConnectionSucceeded?.Invoke();

		// Send our player name to host for seat assignment
		RpcId(1, MethodName.RpcRegisterPlayer, _localPlayerName);
	}

	private void OnConnectionFailed()
	{
		GD.PrintErr("[NetworkManager] Connection failed");
		OnConnectionFailedEvent?.Invoke("Connection failed");
		DisconnectSession();
	}

	private void OnServerDisconnected()
	{
		GD.Print("[NetworkManager] Server disconnected");
		OnServerDisconnectedEvent?.Invoke();
		DisconnectSession();
	}

	#endregion

	#region RPCs (Host <-> Clients)

	/// <summary>
	/// Client -> Host: Register player name and request seat assignment (lobby) or rejoin (mid-match).
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RpcRegisterPlayer(string playerName)
	{
		if (!IsHost) return;

		long senderId = Multiplayer.GetRemoteSenderId();
		GD.Print($"[NetworkManager] RpcRegisterPlayer from peer {senderId}: '{playerName}'");

		if (MatchInProgress)
		{
			// Mid-match rejoin logic
			HandleRejoin(senderId, playerName);
		}
		else
		{
			// Lobby join logic
			HandleLobbyJoin(senderId, playerName);
		}

		// Broadcast full lobby state to all (including sender)
		RpcSyncLobby(
			new Godot.Collections.Array<long>(PeerToSeat.Keys),
			new Godot.Collections.Array<int>(PeerToSeat.Values),
			new Godot.Collections.Array<string>(SeatNames.Values),
			new Godot.Collections.Array<int>(DisconnectedSeats),
			SharedSeed,
			MatchInProgress
		);
	}

	private void HandleLobbyJoin(long peerId, string playerName)
	{
		// Find lowest free seat
		int seatIndex = -1;
		for (int i = 0; i < MaxPlayers; i++)
		{
			if (!SeatNames.ContainsKey(i))
			{
				seatIndex = i;
				break;
			}
		}

		if (seatIndex == -1)
		{
			GD.Print($"[NetworkManager] Lobby full, rejecting peer {peerId}");
			// Could send rejection RPC here; for now just don't assign
			return;
		}

		PeerToSeat[peerId] = seatIndex;
		SeatNames[seatIndex] = playerName;
		GD.Print($"[NetworkManager] Assigned peer {peerId} to seat {seatIndex} ('{playerName}')");
	}

	private void HandleRejoin(long peerId, string playerName)
	{
		// Try to match by name (case-insensitive) to a disconnected seat
		int targetSeat = -1;
		foreach (int seat in DisconnectedSeats)
		{
			if (SeatNames.TryGetValue(seat, out string existingName) &&
				string.Equals(existingName, playerName, StringComparison.OrdinalIgnoreCase))
			{
				targetSeat = seat;
				break;
			}
		}

		// If no name match and playerName is empty, allow claiming any disconnected seat
		if (targetSeat == -1 && string.IsNullOrWhiteSpace(playerName) && DisconnectedSeats.Count > 0)
		{
			targetSeat = DisconnectedSeats.GetEnumerator().Current; // first available
		}

		if (targetSeat == -1)
		{
			GD.Print($"[NetworkManager] No matching disconnected seat for peer {peerId} ('{playerName}'), rejecting rejoin");
			return;
		}

		// Reclaim seat
		DisconnectedSeats.Remove(targetSeat);
		PeerToSeat[peerId] = targetSeat;
		SeatNames[targetSeat] = playerName;

		GD.Print($"[NetworkManager] Peer {peerId} rejoined seat {targetSeat} ('{playerName}')");
		OnSeatRejoined?.Invoke(targetSeat, peerId);
	}

	/// <summary>
	/// Host -> All: Broadcast full lobby state.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RpcSyncLobby(
		Godot.Collections.Array<long> peerIds,
		Godot.Collections.Array<int> seatIndices,
		Godot.Collections.Array<string> seatNames,
		Godot.Collections.Array<int> disconnectedSeats,
		int sharedSeed,
		bool matchInProgress)
	{
		PeerToSeat.Clear();
		for (int i = 0; i < peerIds.Count; i++)
			PeerToSeat[peerIds[i]] = seatIndices[i];

		SeatNames.Clear();
		for (int i = 0; i < seatNames.Count; i++)
			SeatNames[i] = seatNames[i];

		DisconnectedSeats.Clear();
		foreach (int seat in disconnectedSeats)
			DisconnectedSeats.Add(seat);

		SharedSeed = sharedSeed;
		MatchInProgress = matchInProgress;

		GD.Print($"[NetworkManager] Lobby synced: {PeerToSeat.Count} peers, seed={SharedSeed}, matchInProgress={MatchInProgress}");
		OnLobbyUpdated?.Invoke();
	}

	/// <summary>
	/// Host -> All: Start the match, transition to Game scene.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RpcStartMatch(int playerCount, int seed)
	{
		GD.Print($"[NetworkManager] RpcStartMatch: playerCount={playerCount}, seed={seed}");
		MatchInProgress = true;
		SharedSeed = seed;
		OnMatchStarted?.Invoke(playerCount, seed);
	}

	/// <summary>
	/// Host -> All: Force-skip the turn of a disconnected player. Broadcasts to all peers so clients
	/// advance CurrentPlayerIndex and TurnPhase in lockstep with the host.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RpcForceSkipDisconnectedTurn(int seatIndex)
	{
		GD.Print($"[NetworkManager] RpcForceSkipDisconnectedTurn: seatIndex={seatIndex}");
		if (GameManager.Instance != null)
		{
			GameManager.Instance.ForceSkipDisconnectedTurn(seatIndex);
		}
	}

	/// <summary>
	/// Host -> Rejoining peer: Sync current match state (decks, HP, souls, active cards, turn index, phase).
	/// Implement in Phase 4 when GameManager/DeckManager expose serializable state.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RpcSyncMatchState(string jsonState)
	{
		GD.Print($"[NetworkManager] Received match state sync ({jsonState.Length} chars)");
		// TODO Phase 4: Deserialize and apply to GameManager/DeckManager
	}

#endregion
	#region Game Action RPC Pipeline (Phase 3)

	/// <summary>
	/// Submit a game action for execution. Routes to local execution (offline) or RPC to host (online client).
	/// Host validates and broadcasts to all peers.
	/// </summary>
	public void SubmitGameAction(GameAction action)
	{
		if (!IsOnline)
		{
			// Offline/hotseat: execute locally
			if (GameManager.Instance != null)
			{
				GameManager.Instance.TryExecuteAction(action, out _);
			}
			return;
		}

		if (!IsHost)
		{
			// Client: send action to host
			RpcId(1, MethodName.RpcRequestAction, (int)action.Type, action.PlayerId, action.HandIndex, action.TargetPlayerId, action.SlotIndex, action.CardId);
			return;
		}

		// Host: validate and execute
		long senderId = Multiplayer.GetRemoteSenderId();
		bool isLocalHostAction = (senderId == 1 || senderId == Multiplayer.GetUniqueId()); // Host's own action
		int expectedSeat = -1;
		if (PeerToSeat.TryGetValue(senderId, out expectedSeat))
		{
			if (expectedSeat != action.PlayerId)
			{
				GD.PrintErr($"[NetworkManager] Action rejected: peer {senderId} (seat {expectedSeat}) tried to act as player {action.PlayerId}");
				if (isLocalHostAction)
				{
					// Host's own action rejected - invoke locally since RpcId(1, ...) with CallLocal=false doesn't fire
					OnActionRejected?.Invoke("Not your turn / invalid seat");
				}
				else
				{
					RpcId(senderId, MethodName.RpcActionRejected, "Not your turn / invalid seat");
				}
				return;
			}
		}

		if (GameManager.Instance != null)
		{
			if (GameManager.Instance.TryExecuteAction(action, out string rejectReason))
			{
				// Success: broadcast to all peers (including host)
				RpcBroadcastAction((int)action.Type, action.PlayerId, action.HandIndex, action.TargetPlayerId, action.SlotIndex, action.CardId);
			}
			else
			{
				// Rejected by game logic
				GD.Print($"[NetworkManager] Action rejected by GameManager: {rejectReason}");
				if (isLocalHostAction)
				{
					// Host's own action rejected - invoke locally
					OnActionRejected?.Invoke(rejectReason);
				}
				else
				{
					RpcId(senderId, MethodName.RpcActionRejected, rejectReason);
				}
			}
		}
	}

	/// <summary>
	/// Client -> Host: Request a game action execution.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RpcRequestAction(int actionType, int playerId, int handIndex, int targetPlayerId, int slotIndex, string cardId)
	{
		// Only processed on host (IsHost check in SubmitGameAction)
		if (!IsHost) return;

		var action = new GameAction
		{
			Type = (GameAction.ActionType)actionType,
			PlayerId = playerId,
			HandIndex = handIndex,
			TargetPlayerId = targetPlayerId,
			SlotIndex = slotIndex,
			CardId = cardId
		};

		// Re-run validation and execution on host
		long senderId = Multiplayer.GetRemoteSenderId();
		int expectedSeat = -1;
		if (PeerToSeat.TryGetValue(senderId, out expectedSeat))
		{
			if (expectedSeat != action.PlayerId)
			{
				GD.PrintErr($"[NetworkManager] RpcRequestAction rejected: peer {senderId} (seat {expectedSeat}) tried to act as player {action.PlayerId}");
				RpcId(senderId, MethodName.RpcActionRejected, "Not your turn / invalid seat");
				return;
			}
		}

		if (GameManager.Instance != null)
		{
			if (GameManager.Instance.TryExecuteAction(action, out string rejectReason))
			{
				RpcBroadcastAction((int)action.Type, action.PlayerId, action.HandIndex, action.TargetPlayerId, action.SlotIndex, action.CardId);
			}
			else
			{
				GD.Print($"[NetworkManager] RpcRequestAction rejected by GameManager: {rejectReason}");
				RpcId(senderId, MethodName.RpcActionRejected, rejectReason);
			}
		}
	}

	/// <summary>
	/// Host -> All: Broadcast a validated game action for deterministic execution on all peers.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RpcBroadcastAction(int actionType, int playerId, int handIndex, int targetPlayerId, int slotIndex, string cardId)
	{
		var action = new GameAction
		{
			Type = (GameAction.ActionType)actionType,
			PlayerId = playerId,
			HandIndex = handIndex,
			TargetPlayerId = targetPlayerId,
			SlotIndex = slotIndex,
			CardId = cardId
		};

		GD.Print($"[NetworkManager] Broadcasting action: {action}");

		if (GameManager.Instance != null)
		{
			// Execute on all peers (including host) deterministically
			GameManager.Instance.TryExecuteAction(action, out _);
		}
	}

	/// <summary>
	/// Host -> Specific Client: Notify that an action was rejected.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RpcActionRejected(string reason)
	{
		GD.Print($"[NetworkManager] Action rejected: {reason}");
		// Notify HUD on client
		if (GameManager.Instance != null && GameManager.Instance.CurrentPlayerIndex >= 0)
		{
			// Could emit event for HUD to show feedback
			// For now, just log
		}
		// Fire event for HUD
		OnActionRejected?.Invoke(reason);
	}

	/// <summary>
	/// Fired when a client's action is rejected by the host.
	/// </summary>
	public event Action<string> OnActionRejected;

	#endregion

	#region Mid-Match Rejoin Full State Sync (Phase 3)

	/// <summary>
	/// Full match state snapshot sent to rejoining peer.
	/// </summary>
	[Serializable]
	public class MatchStateSnapshot
	{
		public int TurnIndex;
		public int TurnPhase; // GameManager.TurnPhase enum value
		public int SharedSeed;
		public int CurrentPlayerIndex;
		public int ActivePlayerCount;
		public List<PlayerStateSnapshot> Players = new();
		public List<int> DisconnectedSeats = new();
		public MonsterSnapshot ActiveMonster;
	}

	/// <summary>
	/// Cached match state snapshot for rejoining peers who receive it before GameNode is ready.
	/// </summary>
	private string _pendingMatchSnapshotJson = null;
	public string PendingMatchSnapshotJson 
	{ 
		get => _pendingMatchSnapshotJson; 
		set => _pendingMatchSnapshotJson = value; 
	}

	[Serializable]
	public class PlayerStateSnapshot
	{
		public int PlayerId;
		public string CharacterId;
		public int Money;
		public int Souls;
		public int HP;
		public int MaxHP;
		public bool IsDead;
		public List<string> EquippedItemIds = new(); // equipped item IDs
		public List<string> DrawPile = new();
		public List<string> DiscardPile = new();
		public List<string> Hand = new();
	}

	[Serializable]
	public class MonsterSnapshot
	{
		public string Id;
		public string Name;
		public int MaxHP;
		public int HP;
		public int SoulReward;
		public int MoneyReward;
		public int AttackDamage;
	}

	/// <summary>
	/// Host -> Rejoining peer: Send full match state snapshot for instant restoration.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RpcReceiveFullMatchState(string jsonSnapshot)
	{
		GD.Print($"[NetworkManager] Received full match state snapshot ({jsonSnapshot.Length} chars)");

		if (GameManager.Instance != null && GameNode.Instance != null)
		{
			// GameNode is ready - apply immediately
			GameManager.Instance.ApplyMatchStateSnapshot(jsonSnapshot);
		}
		else
		{
			// GameNode not ready yet - cache for later application
			GD.Print("[NetworkManager] GameNode not ready, caching match state snapshot for later application");
			PendingMatchSnapshotJson = jsonSnapshot;
		}
	}

	/// <summary>
	/// Called by GameNode on host when a seat rejoins mid-match. Serializes full state and sends to peer.
	/// </summary>
	public void SendFullMatchStateToRejoinedPeer(int seatIndex, long peerId)
	{
		if (!IsHost || !MatchInProgress) return;

		if (GameManager.Instance == null) return;

		string jsonSnapshot = GameManager.Instance.SerializeMatchStateSnapshot();
		if (!string.IsNullOrEmpty(jsonSnapshot))
		{
			GD.Print($"[NetworkManager] Sending full match state to rejoined peer {peerId} (seat {seatIndex})");
			RpcId(peerId, MethodName.RpcReceiveFullMatchState, jsonSnapshot);
		}
	}

	#endregion

	#region Public API

	/// <summary>
	/// Host calls this when all players are ready. Broadcasts start signal with seed.
	/// </summary>
	public void RequestStartMatch()
	{
		if (!IsHost)
		{
			GD.PrintErr("[NetworkManager] RequestStartMatch called on non-host");
			return;
		}

		if (!IsOnline)
		{
			GD.PrintErr("[NetworkManager] RequestStartMatch called offline");
			return;
		}

		int playerCount = SeatNames.Count;
		if (playerCount < 2)
		{
			GD.PrintErr("[NetworkManager] Need at least 2 players to start");
			return;
		}

		// Re-generate seed for the match (could also use existing SharedSeed)
		SharedSeed = _rng.Next(int.MinValue, int.MaxValue);
		GD.Print($"[NetworkManager] Starting match with {playerCount} players, seed={SharedSeed}");

		RpcStartMatch(playerCount, SharedSeed);
	}

	/// <summary>
	/// Get the local peer's seat index (0..MaxPlayers-1). Returns -1 if not assigned.
	/// </summary>
	public int GetLocalSeat()
	{
		if (!IsOnline) return 0; // Offline/hotseat defaults to seat 0

		long myPeerId = Multiplayer.GetUniqueId();
		if (PeerToSeat.TryGetValue(myPeerId, out int seat))
			return seat;

		// Host is peerId 1
		if (IsHost && myPeerId == 1)
			return 0;

		return -1;
	}

	/// <summary>
	/// Check if a seat is currently disconnected (mid-match).
	/// </summary>
	public bool IsSeatDisconnected(int seatIndex)
	{
		return DisconnectedSeats.Contains(seatIndex);
	}

	/// <summary>
	/// Get the display name for a seat.
	/// </summary>
	public string GetSeatName(int seatIndex)
	{
		return SeatNames.TryGetValue(seatIndex, out string name) ? name : $"Player {seatIndex + 1}";
	}

	/// <summary>
	/// Get all currently assigned seat indices.
	/// </summary>
	public IEnumerable<int> GetAssignedSeats()
	{
		return SeatNames.Keys;
	}

	/// <summary>
	/// Get the peerId for a seat, or -1 if unassigned.
	/// </summary>
	public long GetPeerForSeat(int seatIndex)
	{
		foreach (var kvp in PeerToSeat)
		{
			if (kvp.Value == seatIndex)
				return kvp.Key;
		}
		return -1;
	}

	/// <summary>
	/// Host: Broadcast a force-skip for a disconnected player's turn to all peers.
	/// </summary>
	public void BroadcastForceSkipDisconnectedTurn(int seatIndex)
	{
		if (!IsHost || !MatchInProgress) return;
		RpcForceSkipDisconnectedTurn(seatIndex);
	}

	#endregion
}