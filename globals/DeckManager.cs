using Godot;
using System;
using System.Collections.Generic;

/// <summary>
/// Data describing one player's deck: hand (drawn cards), draw pile, and discard pile.
/// Keyed by player ID so the system is ready for multiplayer (one deck per player).
/// </summary>
[Serializable]
public class PlayerDeckData
{
	public int PlayerId;
	public Vector2 HandPosition;
	public List<string> HandCardIds;   // card IDs currently in hand (visible)
	public List<string> DrawPile;      // face-down cards waiting to be drawn
	public List<string> DiscardPile;   // played/discarded cards
}

/// <summary>
/// Manages decks for all players. Each player gets their own hand, draw pile, and discard pile.
/// Operations are keyed by player ID so the system is ready for multiplayer networking.
/// </summary>
public partial class DeckManager : Node
{
	public static DeckManager Instance { get; private set; }

	/// <summary>All player decks, keyed by player ID.</summary>
	public readonly Dictionary<int, PlayerDeckData> Decks = new();

	/// <summary>Default catalog of card data (loaded from .tres if unassigned).</summary>
	[Export] public CardCatalog DefaultCatalog;

	/// <summary>Lookup from card ID to CardData resource.</summary>
	public readonly Dictionary<string, CardData> CardDatabase = new();

	/// <summary>Fired whenever a deck changes (for UI refresh / network sync).</summary>
	public event Action<int> OnDeckChanged;

	/// <summary>Seeded RNG for deterministic shuffles (multiplayer sync). Null = use System.Random (non-deterministic).</summary>
	private RandomNumberGenerator _seededRng;

	public override void _Ready()
	{
		Instance = this;
		GD.Print("[DeckManager] _Ready() started.");

		if (DefaultCatalog == null)
		{
			DefaultCatalog = GD.Load<CardCatalog>("res://assets/Card/default_card_catalog.tres");
			if (DefaultCatalog != null)
				GD.Print("[DeckManager] DefaultCatalog loaded from res://assets/Card/default_card_catalog.tres");
			else
				GD.PushError("[DeckManager] Failed to load DefaultCatalog from res://assets/Card/default_card_catalog.tres");
		}

		RegisterCatalog(DefaultCatalog);
	}

	/// <summary>
	/// Register all cards from a CardCatalog into the local database.
	/// </summary>
	public void RegisterCatalog(CardCatalog catalog)
	{
		if (catalog == null) return;

		foreach (CardData data in catalog.Cards)
		{
			if (data == null || string.IsNullOrEmpty(data.CardId)) continue;
			RegisterCardData(data.CardId, data);
		}

		GD.Print($"[DeckManager] Registered {CardDatabase.Count} cards from catalog.");
	}

	/// <summary>
	/// Register card data so cards can be instantiated by ID later.
	/// </summary>
	public void RegisterCardData(string cardId, CardData data)
	{
		if (data == null) return;
		if (!CardDatabase.ContainsKey(cardId))
			CardDatabase[cardId] = data;
	}

	/// <summary>
	/// Set the deterministic seed for deck shuffling. Used by NetworkManager to synchronize shuffles across peers.
	/// Call with the SharedSeed from NetworkManager before any shuffling operations in a multiplayer match.
	/// </summary>
	/// <param name="seed">Deterministic seed (0 = use non-deterministic System.Random).</param>
	public void SetRandomSeed(int seed)
	{
		if (seed == 0)
		{
			_seededRng = null;
			GD.Print("[DeckManager] SetRandomSeed(0) - using non-deterministic System.Random");
		}
		else
		{
			_seededRng = new RandomNumberGenerator();
			_seededRng.Seed = (ulong)seed;
			GD.Print($"[DeckManager] SetRandomSeed({seed}) - deterministic RNG initialized");
		}
	}

	/// <summary>
	/// Get a random number generator instance (seeded if SetRandomSeed was called, otherwise new System.Random).
	/// </summary>
	private Random GetRng()
	{
		if (_seededRng != null)
		{
			// Use Godot's RandomNumberGenerator via a wrapper that implements Random interface
			return new SeededRandomWrapper(_seededRng);
		}
		return new Random();
	}

	/// <summary>
	/// Wrapper to make Godot's RandomNumberGenerator compatible with System.Random interface for Fisher-Yates.
	/// </summary>
	private class SeededRandomWrapper : Random
	{
		private readonly RandomNumberGenerator _rng;
		public SeededRandomWrapper(RandomNumberGenerator rng) => _rng = rng;
		public override int Next() => (int)_rng.Randi();
		public override int Next(int maxValue) => (int)_rng.RandiRange(0, maxValue - 1);
		public override int Next(int minValue, int maxValue) => (int)_rng.RandiRange(minValue, maxValue - 1);
	}

	/// <summary>
	/// Create a fresh deck for a player (hand, draw pile, discard pile all empty).
	/// </summary>
	public void SpawnDeckForPlayer(int playerId, Vector2 handPosition)
	{
		GD.Print($"[DeckManager] SpawnDeckForPlayer(playerId={playerId}, handPosition={handPosition})");

		if (Decks.ContainsKey(playerId))
		{
			GD.PushWarning($"[DeckManager] Deck for player {playerId} already exists.");
			return;
		}

		var deck = new PlayerDeckData
		{
			PlayerId = playerId,
			HandPosition = handPosition,
			HandCardIds = new List<string>(),
			DrawPile = new List<string>(),
			DiscardPile = new List<string>()
		};
		Decks[playerId] = deck;

		GD.Print($"[DeckManager] Deck created for player {playerId}. Total decks: {Decks.Count}");
		OnDeckChanged?.Invoke(playerId);
	}

	/// <summary>
	/// Remove a player's deck entirely.
	/// </summary>
	public void RemoveDeckForPlayer(int playerId)
	{
		GD.Print($"[DeckManager] RemoveDeckForPlayer(playerId={playerId})");

		if (!Decks.Remove(playerId))
		{
			GD.PushWarning($"[DeckManager] No deck found for player {playerId} to remove.");
			return;
		}
		GD.Print($"[DeckManager] Deck removed for player {playerId}. Remaining decks: {Decks.Count}");
		OnDeckChanged?.Invoke(playerId);
	}

	/// <summary>
	/// Remove all player decks (called when starting a fresh match).
	/// </summary>
	public void ClearAllDecks()
	{
		Decks.Clear();
		GD.Print("[DeckManager] Cleared all player decks for a fresh match.");
	}

	/// <summary>
	/// Add cards to a player's draw pile.
	/// </summary>
	public void AddCardsToDrawPile(int playerId, params string[] cardIds)
	{
		GD.Print($"[DeckManager] AddCardsToDrawPile(playerId={playerId}, count={cardIds.Length})");

		if (!TryGetDeck(playerId, out var deck)) return;
		deck.DrawPile.AddRange(cardIds);
		GD.Print($"[DeckManager] Player {playerId} draw pile now has {deck.DrawPile.Count} cards.");
		OnDeckChanged?.Invoke(playerId);
	}

	/// <summary>
	/// Shuffle a player's draw pile using deterministic RNG if seed was set.
	/// </summary>
	public void ShuffleDrawPile(int playerId)
	{
		GD.Print($"[DeckManager] ShuffleDrawPile(playerId={playerId})");

		if (!TryGetDeck(playerId, out var deck)) return;
		var rng = GetRng();
		int n = deck.DrawPile.Count;
		while (n > 1)
		{
			n--;
			int k = rng.Next(n + 1);
			var tmp = deck.DrawPile[k];
			deck.DrawPile[k] = deck.DrawPile[n];
			deck.DrawPile[n] = tmp;
		}
		GD.Print($"[DeckManager] Player {playerId} draw pile shuffled ({deck.DrawPile.Count} cards).");
		OnDeckChanged?.Invoke(playerId);
	}

	/// <summary>
	/// Draw the top card from the draw pile into the hand. Returns the card ID drawn, or null if empty.
	/// </summary>
	public string DrawFromDeck(int playerId)
	{
		GD.Print($"[DeckManager] DrawFromDeck(playerId={playerId})");

		if (!TryGetDeck(playerId, out var deck)) return null;
		if (deck.DrawPile.Count == 0)
		{
			GD.Print($"[DeckManager] Player {playerId} draw pile empty.");
			// Try reshuffling discard into draw
			if (deck.DiscardPile.Count > 0)
			{
				GD.Print($"[DeckManager] Reshuffling {deck.DiscardPile.Count} discard cards into draw pile.");
				deck.DrawPile.AddRange(deck.DiscardPile);
				deck.DiscardPile.Clear();
				ShuffleDrawPile(playerId);
			}
			else
			{
				GD.Print($"[DeckManager] Player {playerId} has no cards to draw.");
				return null;
			}
		}

		string cardId = deck.DrawPile[deck.DrawPile.Count - 1];
		deck.DrawPile.RemoveAt(deck.DrawPile.Count - 1);
		deck.HandCardIds.Add(cardId);
		GD.Print($"[DeckManager] Player {playerId} drew card '{cardId}'. Hand size: {deck.HandCardIds.Count}, Draw pile: {deck.DrawPile.Count}");
		OnDeckChanged?.Invoke(playerId);
		return cardId;
	}

	/// <summary>
	/// Add a specific card directly to a player's hand (e.g. loot reward).
	/// </summary>
	public void AddCardToHand(int playerId, string cardId)
	{
		GD.Print($"[DeckManager] AddCardToHand(playerId={playerId}, cardId={cardId})");

		if (!TryGetDeck(playerId, out var deck)) return;
		if (!CardDatabase.ContainsKey(cardId))
		{
			GD.PushWarning($"[DeckManager] Card ID '{cardId}' not registered in CardDatabase.");
			return;
		}
		deck.HandCardIds.Add(cardId);
		GD.Print($"[DeckManager] Player {playerId} hand now has {deck.HandCardIds.Count} cards.");
		OnDeckChanged?.Invoke(playerId);
	}

	/// <summary>
	/// Remove a card from a player's hand by index. Returns the removed card ID, or null if out of bounds.
	/// </summary>
	public string RemoveCardFromHand(int playerId, int handIndex)
	{
		GD.Print($"[DeckManager] RemoveCardFromHand(playerId={playerId}, handIndex={handIndex})");

		if (!TryGetDeck(playerId, out var deck)) return null;
		if (handIndex < 0 || handIndex >= deck.HandCardIds.Count)
		{
			GD.PushWarning($"[DeckManager] Hand index {handIndex} out of bounds for player {playerId} (hand size={deck.HandCardIds.Count}).");
			return null;
		}

		string cardId = deck.HandCardIds[handIndex];
		deck.HandCardIds.RemoveAt(handIndex);
		GD.Print($"[DeckManager] Player {playerId} removed card '{cardId}' from hand index {handIndex}. Hand size: {deck.HandCardIds.Count}");
		OnDeckChanged?.Invoke(playerId);
		return cardId;
	}

	/// <summary>
	/// Move a card from a player's hand to their discard pile.
	/// </summary>
	public bool DiscardFromHand(int playerId, int handIndex)
	{
		GD.Print($"[DeckManager] DiscardFromHand(playerId={playerId}, handIndex={handIndex})");

		string cardId = RemoveCardFromHand(playerId, handIndex);
		if (cardId == null) return false;

		if (TryGetDeck(playerId, out var deck))
		{
			deck.DiscardPile.Add(cardId);
			GD.Print($"[DeckManager] Player {playerId} discarded '{cardId}'. Discard pile: {deck.DiscardPile.Count}");
		}
		OnDeckChanged?.Invoke(playerId);
		return true;
	}

	/// <summary>
	/// Move all cards from discard pile back to draw pile and shuffle.
	/// </summary>
	public void ShuffleDiscardIntoDraw(int playerId)
	{
		GD.Print($"[DeckManager] ShuffleDiscardIntoDraw(playerId={playerId})");

		if (!TryGetDeck(playerId, out var deck)) return;
		if (deck.DiscardPile.Count == 0)
		{
			GD.Print($"[DeckManager] Player {playerId} discard pile empty, nothing to shuffle.");
			return;
		}
		deck.DrawPile.AddRange(deck.DiscardPile);
		GD.Print($"[DeckManager] Moved {deck.DiscardPile.Count} cards from discard to draw pile.");
		deck.DiscardPile.Clear();
		ShuffleDrawPile(playerId);
	}

	/// <summary>
	/// Get the hand card IDs for a player (read-only copy).
	/// </summary>
	public List<string> GetHandCardIds(int playerId)
	{
		if (!TryGetDeck(playerId, out var deck)) return null;
		return new List<string>(deck.HandCardIds);
	}

	/// <summary>
	/// Get card data by ID, or null if not registered.
	/// </summary>
	public CardData GetCardData(string cardId)
	{
		return CardDatabase.TryGetValue(cardId, out var data) ? data : null;
	}

	private bool TryGetDeck(int playerId, out PlayerDeckData deck)
	{
		deck = null;
		if (!Decks.TryGetValue(playerId, out PlayerDeckData found))
		{
			GD.PushWarning($"[DeckManager] No deck for player {playerId}.");
			return false;
		}
		deck = found;
		return true;
	}
}
