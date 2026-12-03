using Godot;

/// <summary>
/// Data for a single card. A [GlobalClass] Resource so individual card assets
/// can be authored as .tres files and referenced by the CardCatalog.
/// </summary>
[GlobalClass]
public partial class CardData : Resource
{
	[Export] public string CardId { get; set; } = "";
	[Export] public string Title { get; set; } = "";
	[Export(PropertyHint.MultilineText)] public string Description { get; set; } = "";
	[Export] public Texture2D BackgroundTexture { get; set; }
	[Export] public Texture2D IconTexture { get; set; }

	/// <summary>Damage dealt to the active monster when played (default 0).</summary>
	[Export] public int Damage { get; set; }
	/// <summary>Block granted to the current player for this turn when played (default 0).</summary>
	[Export] public int Block { get; set; }
	/// <summary>HP restored to the current player when played (default 0).</summary>
	[Export] public int HealAmount { get; set; }
	/// <summary>Souls granted when the card defeats the active monster (default 0).</summary>
	[Export] public int SoulReward { get; set; }
}
