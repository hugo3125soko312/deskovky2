using Godot;

/// <summary>
/// Data-driven configuration for game rules: player counts, starting resources,
/// equipment slots, draw/turn parameters, and win conditions.
/// Assigned to GameNode in Game.tscn; fallback to defaults if not set.
/// </summary>
[GlobalClass]
public partial class GameRulesConfig : Resource
{
	/// <summary>Minimum number of players allowed at the table.</summary>
	[Export] public int MinPlayers { get; set; } = 2;

	/// <summary>Maximum number of players allowed at the table.</summary>
	[Export] public int MaxPlayers { get; set; } = 6;

	/// <summary>Default player count when starting a new match.</summary>
	[Export] public int DefaultPlayerCount { get; set; } = 4;

	/// <summary>Number of equipment/passive slots per player.</summary>
	[Export] public int EquipmentSlotsPerPlayer { get; set; } = 8;

	/// <summary>Starting health points for each player.</summary>
	[Export] public int StartingHP { get; set; } = 2;

	/// <summary>Starting money for each player.</summary>
	[Export] public int StartingMoney { get; set; } = 3;

	/// <summary>Starting hand size (cards drawn at match start).</summary>
	[Export] public int StartingHandSize { get; set; } = 3;

	/// <summary>Number of souls required to win the game.</summary>
	[Export] public int SoulsToWin { get; set; } = 4;

	/// <summary>Cards drawn per turn.</summary>
	[Export] public int DrawPerTurn { get; set; } = 1;

	/// <summary>Maximum cards a player may play per turn (0 = unlimited).</summary>
	[Export] public int MaxCardsPlayedPerTurn { get; set; } = 1;

	/// <summary>Maximum draws a player may perform per turn (0 = unlimited).</summary>
	[Export] public int MaxDrawsPerTurn { get; set; } = 1;

	/// <summary>Maximum active cards displayed in the center active zone.</summary>
	[Export] public int MaxActiveCardsDisplayed { get; set; } = 1;

	/// <summary>Clamp a player count to the allowed range [MinPlayers, MaxPlayers].</summary>
	public int ClampPlayerCount(int count)
	{
		return Mathf.Clamp(count, MinPlayers, MaxPlayers);
	}

	/// <summary>Validate that the configuration is internally consistent.</summary>
	public bool IsValid(out string error)
	{
		if (MinPlayers < 1)
		{
			error = "MinPlayers must be >= 1";
			return false;
		}
		if (MaxPlayers < MinPlayers)
		{
			error = "MaxPlayers must be >= MinPlayers";
			return false;
		}
		if (DefaultPlayerCount < MinPlayers || DefaultPlayerCount > MaxPlayers)
		{
			error = "DefaultPlayerCount must be within [MinPlayers, MaxPlayers]";
			return false;
		}
		if (EquipmentSlotsPerPlayer < 0)
		{
			error = "EquipmentSlotsPerPlayer must be >= 0";
			return false;
		}
		if (StartingHP < 1)
		{
			error = "StartingHP must be >= 1";
			return false;
		}
		if (StartingMoney < 0)
		{
			error = "StartingMoney must be >= 0";
			return false;
		}
		if (StartingHandSize < 0)
		{
			error = "StartingHandSize must be >= 0";
			return false;
		}
		if (SoulsToWin < 1)
		{
			error = "SoulsToWin must be >= 1";
			return false;
		}
		if (DrawPerTurn < 0)
		{
			error = "DrawPerTurn must be >= 0";
			return false;
		}
		if (MaxCardsPlayedPerTurn < 0)
		{
			error = "MaxCardsPlayedPerTurn must be >= 0";
			return false;
		}
		if (MaxDrawsPerTurn < 0)
		{
			error = "MaxDrawsPerTurn must be >= 0";
			return false;
		}
		if (MaxActiveCardsDisplayed < 0)
		{
			error = "MaxActiveCardsDisplayed must be >= 0";
			return false;
		}
		error = "";
		return true;
	}
}