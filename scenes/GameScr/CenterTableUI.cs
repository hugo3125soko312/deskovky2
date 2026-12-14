using Godot;
using System;

/// <summary>
/// Controls the center table zones: Draw Pile, Discard Pile, and Active Zone.
///
/// One instance lives under GameNode's CenterZones container. It exposes methods
/// that GameNode calls to refresh pile counts and show/clear the active card.
/// </summary>
public partial class CenterTableUI : Node2D
{
	[Export] public Texture2D CardBackTexture;

	// Cached node lookups (resolved in _Ready)
	private TextureRect _drawIcon;
	private TextureRect _discardIcon;
	private TextureRect _activeIcon;
	private TextureRect _activeCardTexture;
	private Label _drawCountLabel;
	private Label _discardCountLabel;

	/// <summary>Currently displayed active card (or null when cleared).</summary>
	public CardData ActiveCard { get; private set; }

	public override void _Ready()
	{
		_drawIcon = GetNodeOrNull<TextureRect>("DrawZone/DrawIcon");
		_discardIcon = GetNodeOrNull<TextureRect>("DiscardZone/DiscardIcon");
		_activeIcon = GetNodeOrNull<TextureRect>("ActiveZone/ActiveIcon");
		_activeCardTexture = GetNodeOrNull<TextureRect>("ActiveZone/ActiveCardTexture");
		_drawCountLabel = GetNodeOrNull<Label>("DrawZone/DrawCountLabel");
		_discardCountLabel = GetNodeOrNull<Label>("DiscardZone/DiscardCountLabel");

		if (CardBackTexture != null && _drawIcon != null)
			_drawIcon.Texture = CardBackTexture;

		UpdatePileCounts(0, 0);
		ClearActiveCard();
	}

	/// <summary>
	/// Refresh draw/discard pile count labels.
	/// </summary>
	public void UpdatePileCounts(int drawCount, int discardCount)
	{
		if (_drawCountLabel != null)
			_drawCountLabel.Text = drawCount.ToString();
		if (_discardCountLabel != null)
			_discardCountLabel.Text = discardCount.ToString();
	}

	/// <summary>
	/// Show a card in the Active Zone (target / last-played card).
	/// </summary>
	public void ShowActiveCard(CardData data)
	{
		ActiveCard = data;
		if (_activeCardTexture != null && data != null && data.BackgroundTexture != null)
			_activeCardTexture.Texture = data.BackgroundTexture;
		if (_activeCardTexture != null)
			_activeCardTexture.Visible = data != null;
		if (_activeIcon != null)
			_activeIcon.Visible = data == null; // show empty frame when no card
	}

	/// <summary>
	/// Clear the Active Zone.
	/// </summary>
	public void ClearActiveCard()
	{
		ShowActiveCard(null);
	}
}
