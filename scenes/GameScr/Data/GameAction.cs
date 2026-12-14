using Godot;
using System;

/// <summary>
/// Network-serializable game action representing player intent.
/// Decouples player input from game-state mutation so Phase 3 multiplayer
/// only needs to serialize/RPC these actions.
/// </summary>
[Serializable]
public class GameAction
{
	public enum ActionType
	{
		DrawCard,
		PlayCard,
		EquipCard,
		ActivateEquipment,
		EndTurn,
		PassPriority
	}

	/// <summary>Type of action being performed.</summary>
	public ActionType Type { get; set; }

	/// <summary>ID of the player performing the action.</summary>
	public int PlayerId { get; set; }

	/// <summary>Index of the card in the player's hand (for PlayCard, EquipCard).</summary>
	public int HandIndex { get; set; } = -1;

	/// <summary>Target player ID (for targeted effects, -1 for self/none).</summary>
	public int TargetPlayerId { get; set; } = -1;

	/// <summary>Equipment slot index (for EquipCard, ActivateEquipment).</summary>
	public int SlotIndex { get; set; } = -1;

	/// <summary>Card ID (for PlayCard, EquipCard - the card being played).</summary>
	public string CardId { get; set; } = "";

	/// <summary>Create a DrawCard action.</summary>
	public static GameAction DrawCard(int playerId)
	{
		return new GameAction { Type = ActionType.DrawCard, PlayerId = playerId };
	}

	/// <summary>Create a PlayCard action.</summary>
	public static GameAction PlayCard(int playerId, int handIndex, int targetPlayerId = -1)
	{
		return new GameAction { Type = ActionType.PlayCard, PlayerId = playerId, HandIndex = handIndex, TargetPlayerId = targetPlayerId };
	}

	/// <summary>Create an EquipCard action.</summary>
	public static GameAction EquipCard(int playerId, int handIndex, int slotIndex = -1)
	{
		return new GameAction { Type = ActionType.EquipCard, PlayerId = playerId, HandIndex = handIndex, SlotIndex = slotIndex };
	}

	/// <summary>Create an ActivateEquipment action.</summary>
	public static GameAction ActivateEquipment(int playerId, int slotIndex)
	{
		return new GameAction { Type = ActionType.ActivateEquipment, PlayerId = playerId, SlotIndex = slotIndex };
	}

	/// <summary>Create an EndTurn action.</summary>
	public static GameAction EndTurn(int playerId)
	{
		return new GameAction { Type = ActionType.EndTurn, PlayerId = playerId };
	}

	/// <summary>Create a PassPriority action.</summary>
	public static GameAction PassPriority(int playerId)
	{
		return new GameAction { Type = ActionType.PassPriority, PlayerId = playerId };
	}

	public override string ToString()
	{
		return $"GameAction(Type={Type}, PlayerId={PlayerId}, HandIndex={HandIndex}, TargetPlayerId={TargetPlayerId}, SlotIndex={SlotIndex}, CardId={CardId})";
	}
}