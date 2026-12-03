using Godot;

/// <summary>
/// View for a single instantiated card. Wired via [Export] references in Card.tscn
/// so no fragile string node paths or ResourceLoader/GD.Load lookups are needed.
/// </summary>
public partial class CardView : Node2D
{
	[Export] public TextureRect BackgroundTexture { get; private set; }
	[Export] public RichTextLabel TitleLabel { get; private set; }
	[Export] public RichTextLabel DescLabel { get; private set; }
	[Export] public TextureRect IconTexture { get; private set; }

	/// <summary>
	/// Bind this view to a CardData resource, populating all visuals.
	/// </summary>
	public void Bind(CardData data)
	{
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
}
