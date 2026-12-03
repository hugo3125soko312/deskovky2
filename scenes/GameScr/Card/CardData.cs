using Godot;
using System.Collections.Generic;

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
}

/// <summary>
/// Catalog of CardData entries with an O(1) lookup by card ID.
/// Authored as a .tres asset referencing all CardData resources.
/// </summary>
[GlobalClass]
public partial class CardCatalog : Resource
{
	[Export] public Godot.Collections.Array<CardData> Cards { get; set; } = new();

	private Dictionary<string, CardData> _lookup;

	/// <summary>
	/// Try to get a CardData by its CardId. Returns false if not found.
	/// </summary>
	public bool TryGetCard(string cardId, out CardData card)
	{
		EnsureLookup();
		return _lookup.TryGetValue(cardId, out card);
	}

	private void EnsureLookup()
	{
		if (_lookup == null)
		{
			_lookup = new Dictionary<string, CardData>();
			foreach (CardData data in Cards)
			{
				if (data != null && !string.IsNullOrEmpty(data.CardId))
				{
					_lookup[data.CardId] = data;
				}
			}
		}
	}
}
