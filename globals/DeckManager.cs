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

	/// <summary>Template scene for a single card instance (instantiated per card in hand).</summary>
	[Export] public PackedScene CardTemplateScene;

	/// <summary>Default catalog of card data (loaded from .tres if unassigned).</summary>
	[Export] public CardCatalog DefaultCatalog;

	/// <summary>Lookup from card ID to CardData resource.</summary>
	public readonly Dictionary<string, CardData> CardDatabase = new();

	/// <summary>Fired whenever a deck changes (for UI refresh / network sync).</summary>
	public event Action<int> OnDeckChanged;

	public override void _Ready()
	{
		Instance = this;
		GD.Print("[DeckManager] _Ready() started.");

		if (CardTemplateScene == null)
		{
			GD.PushWarning("[DeckManager] CardTemplateScene is NOT assigned. Assign Card.tscn on this autoload node.");
		}
		else
		{
			GD.Print("[DeckManager] CardTemplateScene assigned via inspector.");
		}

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
	/// Shuffle a player's draw pile.
	/// </summary>
	public void ShuffleDrawPile(int playerId)
	{
		GD.Print($"[DeckManager] ShuffleDrawPile(playerId={playerId})");

		if (!TryGetDeck(playerId, out var deck)) return;
		var rng = new Random();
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
