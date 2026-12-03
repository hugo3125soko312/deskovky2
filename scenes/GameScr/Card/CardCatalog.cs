using Godot;
using System.Collections.Generic;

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
