using Godot;
using System;

/// <summary>
/// View for a single instantiated card. Wired via [Export] references in Card.tscn
/// so no fragile string node paths or ResourceLoader/GD.Load lookups are needed.
///
/// Emits CardClicked when the card's background is left-clicked, and provides
/// subtle hover lift/scale feedback. BoundCard and HandIndex are normal properties
/// (not [Export]) to stay consistent with DeckManager/GameManager C# event style.
/// </summary>
public partial class CardView : Node2D
{
	[Export] public TextureRect BackgroundTexture { get; private set; }
	[Export] public RichTextLabel TitleLabel { get; private set; }
	[Export] public RichTextLabel DescLabel { get; private set; }
	[Export] public TextureRect IconTexture { get; private set; }

	/// <summary>Raised when the card is left-clicked.</summary>
	public event Action<CardView> CardClicked;

	private Node2D _cardTemplate;
	private Vector2 _baseScale = Vector2.One;
	private Vector2 _baseTemplatePosition = Vector2.Zero;
	private bool _isHovered = false;

	/// <summary>Card data currently bound to this view.</summary>
	public CardData BoundCard { get; private set; }

	/// <summary>Index of this card within its parent hand.</summary>
	public int HandIndex { get; set; } = -1;

	public override void _Ready()
	{
		_cardTemplate = GetNodeOrNull<Node2D>("CardTemplate");
		if (_cardTemplate != null)
		{
			_baseTemplatePosition = _cardTemplate.Position;
		}

		_baseScale = Scale;

		if (BackgroundTexture != null)
		{
			BackgroundTexture.MouseEntered += _OnBackgroundMouseEntered;
			BackgroundTexture.MouseExited += _OnBackgroundMouseExited;
			BackgroundTexture.GuiInput += _OnBackgroundGuiInput;
		}
	}

	public override void _ExitTree()
	{
		if (BackgroundTexture != null)
		{
			BackgroundTexture.MouseEntered -= _OnBackgroundMouseEntered;
			BackgroundTexture.MouseExited -= _OnBackgroundMouseExited;
			BackgroundTexture.GuiInput -= _OnBackgroundGuiInput;
		}
		CardClicked = null;
		base._ExitTree();
	}

	/// <summary>
	/// Bind this view to a CardData resource, populating all visuals.
	/// </summary>
	public void Bind(CardData data)
	{
		BoundCard = data;

		if (data == null)
		{
			GD.PushWarning("[CardView] Bind called with null CardData.");
			return;
		}

		if (BackgroundTexture != null && data.BackgroundTexture != null)
			BackgroundTexture.Texture = data.BackgroundTexture;

		if (IconTexture != null && data.IconTexture != null)
			IconTexture.Texture = data.IconTexture;

		if (TitleLabel != null)
		{
			TitleLabel.Text = data.Title;
			TitleLabel.AddThemeColorOverride("font_color", Colors.White);
		}

		if (DescLabel != null)
		{
			DescLabel.Text = data.Description;
			DescLabel.AddThemeColorOverride("font_color", Colors.White);
		}
	}

	private void _OnBackgroundMouseEntered()
	{
		_isHovered = true;
		_ApplyHoverVisuals();
	}

	private void _OnBackgroundMouseExited()
	{
		_isHovered = false;
		_ApplyHoverVisuals();
	}

	private void _OnBackgroundGuiInput(InputEvent @event)
	{
		if (@event is InputEventMouseButton mouseButton && mouseButton.ButtonIndex == MouseButton.Left && mouseButton.Pressed)
		{
			GD.Print($"[CardView] CardClicked: card={BoundCard?.CardId ?? "null"} handIndex={HandIndex}");
			CardClicked?.Invoke(this);
		}
	}

	private void _ApplyHoverVisuals()
	{
		var targetScale = _isHovered ? _baseScale * 1.08f : _baseScale;
		Scale = targetScale;

		if (_cardTemplate != null)
		{
			var lift = _isHovered ? -12.0f : 0.0f;
			_cardTemplate.Position = new Vector2(_baseTemplatePosition.X, _baseTemplatePosition.Y + lift);
		}
	}
}
