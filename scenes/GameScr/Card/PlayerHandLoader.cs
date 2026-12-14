using Godot;
using System;
using System.Collections.Generic;

/// <summary>
/// Visual representation of one player's hand/deck. Instantiates CardView nodes from a template,
/// fans them in an arc, and supports adding/removing cards at runtime.
///
/// Designed to be used once per player (multiplayer-ready). Card data is supplied explicitly
/// via InitializeHand / AddCard using CardData resources. The view binds to a playerId and
/// stays in sync with DeckManager via OnDeckChanged.
/// </summary>
public partial class PlayerHandLoader : Node2D
{
	[ExportCategory("Card Setup")]
	[Export] public PackedScene CardTemplateScene;

	[ExportCategory("Arc & Hand Layout")]
	[Export] public float CardSpacing { get; set; } = 140.0f;
	[Export] public float MaxHandAngle { get; set; } = 16.0f;
	[Export] public float ArcHeight { get; set; } = 30.0f;

	/// <summary>Position of this hand's center (set externally per player).</summary>
	[Export] public Vector2 HandCenterPosition { get; set; } = Vector2.Zero;

	/// <summary>
	/// Whether this hand belongs to the local player (hotseat seat). When true, hand is expanded;
	/// when false, hand is collapsed to minimize visual clutter for other players' hands.
	/// </summary>
	[Export] public bool IsLocalPlayer { get; set; } = false;

	private int _playerId = -1;
	private readonly List<Node2D> _handCards = new();

	/// <summary>Raised when a card in this hand is played (only for this loader's player on their turn).</summary>
	public event Action<int, int, CardData> CardPlayed;

	public override void _ExitTree()
	{
		if (DeckManager.Instance != null && _playerId != -1)
		{
			DeckManager.Instance.OnDeckChanged -= _OnDeckChanged;
		}

		// Unsubscribe from all card click events to avoid dangling references after scene change
		foreach (var card in _handCards)
		{
			if (IsInstanceValid(card))
			{
				var cardView = card.GetNodeOrNull<CardView>(".");
				if (cardView != null)
				{
					cardView.CardClicked -= _OnCardClicked;
				}
			}
		}
		CardPlayed = null;

		base._ExitTree();
	}

	public override void _Ready()
	{
		GD.Print($"[PlayerHandLoader '{Name}'] _Ready() - CardTemplateScene assigned: {CardTemplateScene != null}");

		if (CardTemplateScene == null)
		{
			GD.PushWarning($"[PlayerHandLoader WARNING] 'CardTemplateScene' is NOT assigned on '{Name}'. Assign Card.tscn.");
			return;
		}

		// Apply hand center offset so multiple player hands can be placed at different screen locations.
		// If HandCenterPosition is still the default (0,0), use the scene position instead.
		if (HandCenterPosition == Vector2.Zero && Position != Vector2.Zero)
		{
			HandCenterPosition = Position;
			GD.Print($"[PlayerHandLoader '{Name}'] HandCenterPosition initialized from scene Position={Position}");
		}
		else
		{
			Position = HandCenterPosition;
			GD.Print($"[PlayerHandLoader '{Name}'] Position set to HandCenterPosition={Position}");
		}
	}

	/// <summary>
	/// Initialize this hand from a list of CardData resources. Clears any existing cards.
	/// </summary>
	public void InitializeHand(List<CardData> initialDeck)
	{
		if (initialDeck == null)
		{
			GD.PushWarning("[PlayerHandLoader WARNING] Passed deck to InitializeHand() is null!");
			return;
		}

		GD.Print($"[PlayerHandLoader '{Name}'] InitializeHand() - loading {initialDeck.Count} cards");

		ClearHand();

		foreach (CardData data in initialDeck)
		{
			InstantiateAndAddCard(data);
		}

		GD.Print($"[PlayerHandLoader '{Name}'] InitializeHand complete - {_handCards.Count} cards in hand");
		UpdateHandLayout();
	}

	/// <summary>
	/// Add a card to this hand by CardData resource.
	/// </summary>
	public void AddCard(CardData data)
	{
		GD.Print($"[PlayerHandLoader '{Name}'] AddCard(title={data?.Title ?? "null"})");
		InstantiateAndAddCard(data);
		UpdateHandLayout();
	}

	/// <summary>
	/// Bind this hand loader to a player ID and subscribe to DeckManager deck changes.
	/// Immediately syncs the displayed hand from DeckManager data. Call after SetupPlayers.
	/// </summary>
	public void BindPlayer(int playerId)
	{
		// Unsubscribe any previous binding
		if (DeckManager.Instance != null && _playerId != -1)
		{
			DeckManager.Instance.OnDeckChanged -= _OnDeckChanged;
		}

		_playerId = playerId;

		if (DeckManager.Instance != null)
		{
			DeckManager.Instance.OnDeckChanged += _OnDeckChanged;
		}

		// Immediately sync the displayed hand from DeckManager data
		SyncFromDeckManager();

		GD.Print($"[PlayerHandLoader '{Name}'] BindPlayer(playerId={_playerId}) - hand synced from DeckManager.");
	}

	private void _OnDeckChanged(int changedPlayerId)
	{
		if (changedPlayerId != _playerId) return;
		SyncFromDeckManager();
	}

	private void SyncFromDeckManager()
	{
		if (DeckManager.Instance == null || _playerId < 0) return;

		var handCardIds = DeckManager.Instance.GetHandCardIds(_playerId);
		if (handCardIds == null) return;

		// Rebuild the displayed hand to match DeckManager data exactly
		ClearHand();

		foreach (string cardId in handCardIds)
		{
			CardData data = DeckManager.Instance.GetCardData(cardId);
			if (data != null)
			{
				InstantiateAndAddCard(data);
			}
		}

		UpdateHandLayout();

		GD.Print($"[PlayerHandLoader '{Name}'] SyncFromDeckManager(playerId={_playerId}) - {_handCards.Count} cards synced.");
	}

	/// <summary>
	/// Remove the card at hand index. Returns the removed card instance, or null.
	/// </summary>
	public Node2D RemoveCardAt(int index)
	{
		if (index < 0 || index >= _handCards.Count)
		{
			GD.PushWarning($"[PlayerHandLoader WARNING] Cannot remove card: Index {index} is out of bounds (Hand count: {_handCards.Count}).");
			return null;
		}

		Node2D cardToRemove = _handCards[index];
		_handCards.RemoveAt(index);
		cardToRemove.QueueFree();

		GD.Print($"[PlayerHandLoader '{Name}'] RemoveCardAt(index={index}) - hand now has {_handCards.Count} cards");
		UpdateHandLayout();
		return cardToRemove;
	}

	/// <summary>
	/// Clear all cards from this hand.
	/// </summary>
	public void ClearHand()
	{
		GD.Print($"[PlayerHandLoader '{Name}'] ClearHand() - clearing {_handCards.Count} cards");

		foreach (var card in _handCards)
		{
			if (IsInstanceValid(card))
				card.QueueFree();
		}
		_handCards.Clear();
		UpdateHandLayout();
	}

	/// <summary>
	/// Reposition this hand to a new center and relayout.
	/// </summary>
	public void SetHandPosition(Vector2 position)
	{
		GD.Print($"[PlayerHandLoader '{Name}'] SetHandPosition({position})");
		HandCenterPosition = position;
		Position = position;
		UpdateHandLayout();
	}

	private void InstantiateAndAddCard(CardData data)
	{
		GD.Print($"[PlayerHandLoader '{Name}'] InstantiateAndAddCard(title={data?.Title ?? "null"})");

		if (CardTemplateScene == null)
		{
			GD.PushError("[PlayerHandLoader ERROR] Cannot instantiate card. CardTemplateScene is unassigned!");
			return;
		}

		Node2D cardInstance = CardTemplateScene.Instantiate<Node2D>();
		AddChild(cardInstance);

		CardView cardView = cardInstance.GetNodeOrNull<CardView>(".");
		if (cardView == null)
		{
			GD.PushWarning($"[PlayerHandLoader WARNING] 'CardView' script not found on Card.tscn root.");
			return;
		}

		cardView.Bind(data);

		// Assign hand index and wire click handling
		cardView.HandIndex = _handCards.Count;
		cardView.CardClicked += _OnCardClicked;

		_handCards.Add(cardInstance);
		GD.Print($"[PlayerHandLoader '{Name}'] Card '{data.Title}' instantiated and added. Total cards: {_handCards.Count}");
	}

	private void _OnCardClicked(CardView cardView)
	{
		// Only the current player may play cards, and only when no local menu is open
		if (GameManager.Instance == null)
			return;
		if (_playerId != GameManager.Instance.CurrentPlayerIndex)
			return;
		if (GameManager.Instance.IsLocalMenuOpen)
			return;

		GD.Print($"[PlayerHandLoader '{Name}'] CardPlayed: player={_playerId}, handIndex={cardView.HandIndex}, card={cardView.BoundCard?.CardId ?? "null"}");
		CardPlayed?.Invoke(_playerId, cardView.HandIndex, cardView.BoundCard);
	}

	public void UpdateHandLayout()
	{
		int count = _handCards.Count;
		if (count == 0)
		{
			GD.Print($"[PlayerHandLoader '{Name}'] UpdateHandLayout() - no cards to layout");
			return;
		}

		GD.Print($"[PlayerHandLoader '{Name}'] UpdateHandLayout() - laying out {count} cards (IsLocalPlayer={IsLocalPlayer})");

		// Use different layout parameters for local vs remote players
		float effectiveCardSpacing = IsLocalPlayer ? CardSpacing : CardSpacing * 0.3f;
		float effectiveMaxHandAngle = IsLocalPlayer ? MaxHandAngle : MaxHandAngle * 0.2f;
		float effectiveArcHeight = IsLocalPlayer ? ArcHeight : ArcHeight * 0.3f;
		float effectiveHoverScale = IsLocalPlayer ? 1.08f : 1.0f;

		// All positions are relative to HandCenterPosition (this node's Position).
		if (count == 1)
		{
			_handCards[0].Position = Vector2.Zero;
			_handCards[0].RotationDegrees = 0.0f;
			_handCards[0].ZIndex = 0;
			_handCards[0].Scale = Vector2.One * (IsLocalPlayer ? 1.0f : 0.6f);
			return;
		}

		float totalWidth = (count - 1) * effectiveCardSpacing;
		float startX = -totalWidth / 2.0f;

		for (int i = 0; i < count; i++)
		{
			float t = (float)i / (count - 1);
			float normalizedIndex = (t * 2.0f) - 1.0f;

			float xPos = startX + (i * effectiveCardSpacing);
			float yPos = (normalizedIndex * normalizedIndex) * effectiveArcHeight;
			float rotationAngle = normalizedIndex * effectiveMaxHandAngle;

			_handCards[i].Position = new Vector2(xPos, yPos);
			_handCards[i].RotationDegrees = rotationAngle;
			_handCards[i].ZIndex = i;
			_handCards[i].Scale = Vector2.One * (IsLocalPlayer ? 1.0f : 0.6f);
		}
	}
}
