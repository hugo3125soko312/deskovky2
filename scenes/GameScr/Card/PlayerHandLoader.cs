using Godot;
using System.Collections.Generic;

/// <summary>
/// Visual representation of one player's hand/deck. Instantiates card nodes from a template,
/// fans them in an arc, and supports adding/removing cards at runtime.
///
/// Designed to be used once per player (multiplayer-ready). Does not depend on a global
/// CardDatabase — card data is supplied explicitly via InitializeHand / AddCard.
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

	private readonly List<Node2D> _handCards = new();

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
	/// Initialize this hand from a dictionary of card ID -> data. Clears any existing cards.
	/// </summary>
	public void InitializeHand(Dictionary<string, CardDataStruct> initialDeckDict)
	{
		if (initialDeckDict == null)
		{
			GD.PushWarning("[PlayerHandLoader WARNING] Passed dictionary to InitializeHand() is null!");
			return;
		}

		GD.Print($"[PlayerHandLoader '{Name}'] InitializeHand() - loading {initialDeckDict.Count} cards");

		ClearHand();

		foreach (var entry in initialDeckDict)
		{
			InstantiateAndAddCard(entry.Key, entry.Value);
		}

		GD.Print($"[PlayerHandLoader '{Name}'] InitializeHand complete - {_handCards.Count} cards in hand");
		UpdateHandLayout();
	}

	/// <summary>
	/// Add a card to this hand by ID + data.
	/// </summary>
	public void AddCard(string cardId, CardDataStruct data)
	{
		GD.Print($"[PlayerHandLoader '{Name}'] AddCard(cardId={cardId})");
		InstantiateAndAddCard(cardId, data);
		UpdateHandLayout();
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

	private void InstantiateAndAddCard(string cardId, CardDataStruct data)
	{
		GD.Print($"[PlayerHandLoader '{Name}'] InstantiateAndAddCard(cardId={cardId}, title={data.Title})");

		if (CardTemplateScene == null)
		{
			GD.PushError($"[PlayerHandLoader ERROR] Cannot instantiate card '{cardId}'. CardTemplateScene is unassigned!");
			return;
		}

		Node2D cardInstance = CardTemplateScene.Instantiate<Node2D>();
		AddChild(cardInstance);

		TextureRect bgTexture = cardInstance.GetNodeOrNull<TextureRect>("CardTemplate/BackgroundTexture");
		RichTextLabel titleLabel = cardInstance.GetNodeOrNull<RichTextLabel>("CardTemplate/BackgroundTexture/CardLayout/TitleMargin/TitleLabel");
		RichTextLabel descLabel = cardInstance.GetNodeOrNull<RichTextLabel>("CardTemplate/BackgroundTexture/CardLayout/DescMargin/DescLabel");
		TextureRect iconTexture = cardInstance.GetNodeOrNull<TextureRect>("CardTemplate/BackgroundTexture/CardLayout/IconMargin/HBoxContainer/IconTexture");

		if (bgTexture == null)
			GD.PushWarning($"[PlayerHandLoader WARNING] 'BackgroundTexture' node missing in card template for '{cardId}'.");
		else if (!string.IsNullOrEmpty(data.BackgroundPath))
			bgTexture.Texture = ResourceLoader.Exists(data.BackgroundPath) ? GD.Load<Texture2D>(data.BackgroundPath) : null;

		if (iconTexture == null)
			GD.PushWarning($"[PlayerHandLoader WARNING] 'IconTexture' node missing in card template for '{cardId}'.");
		else if (!string.IsNullOrEmpty(data.IconPath))
			iconTexture.Texture = ResourceLoader.Exists(data.IconPath) ? GD.Load<Texture2D>(data.IconPath) : null;

		if (titleLabel != null)
		{
			titleLabel.Text = data.Title;
			titleLabel.AddThemeColorOverride("font_color", Colors.White);
		}
		else
			GD.PushWarning($"[PlayerHandLoader WARNING] 'TitleLabel' node missing in card template for '{cardId}'.");

		if (descLabel != null)
		{
			descLabel.Text = data.Description;
			descLabel.AddThemeColorOverride("font_color", Colors.White);
		}
		else
			GD.PushWarning($"[PlayerHandLoader WARNING] 'DescLabel' node missing in card template for '{cardId}'.");

		_handCards.Add(cardInstance);
		GD.Print($"[PlayerHandLoader '{Name}'] Card '{cardId}' instantiated and added. Total cards: {_handCards.Count}");
	}

	private void UpdateHandLayout()
	{
		int count = _handCards.Count;
		if (count == 0)
		{
			GD.Print($"[PlayerHandLoader '{Name}'] UpdateHandLayout() - no cards to layout");
			return;
		}

		GD.Print($"[PlayerHandLoader '{Name}'] UpdateHandLayout() - laying out {count} cards");

		// All positions are relative to HandCenterPosition (this node's Position).
		if (count == 1)
		{
			_handCards[0].Position = Vector2.Zero;
			_handCards[0].RotationDegrees = 0.0f;
			_handCards[0].ZIndex = 0;
			return;
		}

		float totalWidth = (count - 1) * CardSpacing;
		float startX = -totalWidth / 2.0f;

		for (int i = 0; i < count; i++)
		{
			float t = (float)i / (count - 1);
			float normalizedIndex = (t * 2.0f) - 1.0f;

			float xPos = startX + (i * CardSpacing);
			float yPos = (normalizedIndex * normalizedIndex) * ArcHeight;
			float rotationAngle = normalizedIndex * MaxHandAngle;

			_handCards[i].Position = new Vector2(xPos, yPos);
			_handCards[i].RotationDegrees = rotationAngle;
			_handCards[i].ZIndex = i;
		}
	}
}
