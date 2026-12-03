using Godot;
using System;
using System.Collections.Generic;

/// <summary>
/// Holds the per-player state: money, souls, HP, owned/equipped items, and death penalty logic.
/// Each player in the game (local now, networked in the future) has their own PlayerState instance.
/// This is a plain C# model (no Node / SceneTree lifetime) so it can be owned directly by GameManager.
/// </summary>
public class PlayerState
{
	/// <summary>Unique identifier for this player (local = 0 initially, network ID later).</summary>
	public int PlayerId { get; set; }

	/// <summary>ID of the character this player is playing.</summary>
	public string CharacterId { get; set; } = "";

	/// <summary>Current money the player can spend on items.</summary>
	public int Money { get; private set; }

	/// <summary>Current souls. First to 4 wins.</summary>
	public int Souls { get; private set; }

	/// <summary>Current health points.</summary>
	public int HP { get; private set; }

	/// <summary>Maximum health points.</summary>
	public int MaxHP { get; private set; }

	private readonly List<string> _ownedItemIds = new();
	/// <summary>IDs of items the player owns (read-only).</summary>
	public IReadOnlyList<string> OwnedItemIds => _ownedItemIds;

	private readonly List<string> _equippedItemIds = new();
	/// <summary>IDs of items currently equipped (read-only).</summary>
	public IReadOnlyList<string> EquippedItemIds => _equippedItemIds;

	/// <summary>Whether the player is currently dead (awaiting respawn/penalty application).</summary>
	public bool IsDead { get; private set; }

	/// <summary>Fired when money changes.</summary>
	public event Action<int> OnMoneyChanged;
	/// <summary>Fired when souls change.</summary>
	public event Action<int> OnSoulsChanged;
	/// <summary>Fired when HP changes.</summary>
	public event Action<int, int> OnHpChanged; // current, max
	/// <summary>Fired when the player dies.</summary>
	public event Action OnDied;

	public void Initialize(string characterId, int startingMoney, int startingHp)
	{
		CharacterId = characterId;
		Money = startingMoney;
		MaxHP = startingHp;
		HP = startingHp;
		Souls = 0;
		IsDead = false;
		_ownedItemIds.Clear();
		_equippedItemIds.Clear();

		GD.Print($"[PlayerState PlayerId={PlayerId}] Initialize(characterId={characterId}, money={startingMoney}, hp={startingHp})");
		OnMoneyChanged?.Invoke(Money);
		OnSoulsChanged?.Invoke(Souls);
		OnHpChanged?.Invoke(HP, MaxHP);
	}

	public void AddMoney(int amount)
	{
		if (IsDead)
		{
			GD.Print($"[PlayerState PlayerId={PlayerId}] AddMoney({amount}) - ignored, player is dead.");
			return;
		}
		int oldMoney = Money;
		Money += amount;
		GD.Print($"[PlayerState PlayerId={PlayerId}] AddMoney({amount}): {oldMoney} -> {Money}");
		OnMoneyChanged?.Invoke(Money);
	}

	public bool SpendMoney(int amount)
	{
		if (IsDead)
		{
			GD.Print($"[PlayerState PlayerId={PlayerId}] SpendMoney({amount}) - ignored, player is dead.");
			return false;
		}
		if (amount < 0 || Money < amount)
		{
			GD.PushWarning($"[PlayerState PlayerId={PlayerId}] SpendMoney({amount}) failed - insufficient money (have {Money}).");
			return false;
		}
		int oldMoney = Money;
		Money -= amount;
		GD.Print($"[PlayerState PlayerId={PlayerId}] SpendMoney({amount}): {oldMoney} -> {Money}");
		OnMoneyChanged?.Invoke(Money);
		return true;
	}

	public void AddSoul(int amount = 1)
	{
		if (IsDead)
		{
			GD.Print($"[PlayerState PlayerId={PlayerId}] AddSoul({amount}) - ignored, player is dead.");
			return;
		}
		int oldSouls = Souls;
		Souls += amount;
		if (Souls > 4) Souls = 4;
		GD.Print($"[PlayerState PlayerId={PlayerId}] AddSoul({amount}): {oldSouls} -> {Souls}");
		OnSoulsChanged?.Invoke(Souls);

		if (Souls >= 4)
		{
			GD.Print($"[PlayerState PlayerId={PlayerId}] WIN CONDITION REACHED - {Souls} souls!");
			// OnWon removed: GameManager.CheckWinCondition handles win detection via OnSoulsChanged.
		}
	}

	public void TakeDamage(int amount)
	{
		if (IsDead || amount <= 0) return;
		int oldHp = HP;
		HP -= amount;
		if (HP < 0) HP = 0;
		GD.Print($"[PlayerState PlayerId={PlayerId}] TakeDamage({amount}): HP {oldHp} -> {HP}");
		OnHpChanged?.Invoke(HP, MaxHP);

		if (HP <= 0)
			Die();
	}

	public void Heal(int amount)
	{
		if (IsDead || amount <= 0) return;
		int oldHp = HP;
		HP += amount;
		if (HP > MaxHP) HP = MaxHP;
		GD.Print($"[PlayerState PlayerId={PlayerId}] Heal({amount}): HP {oldHp} -> {HP}");
		OnHpChanged?.Invoke(HP, MaxHP);
	}

	public void AddItem(string itemId)
	{
		if (IsDead)
		{
			GD.Print($"[PlayerState PlayerId={PlayerId}] AddItem({itemId}) - ignored, player is dead.");
			return;
		}
		if (!_ownedItemIds.Contains(itemId))
		{
			_ownedItemIds.Add(itemId);
			GD.Print($"[PlayerState PlayerId={PlayerId}] AddItem({itemId}) - owned items: {string.Join(", ", _ownedItemIds)}");
		}
	}

	public bool RemoveItem(string itemId)
	{
		if (IsDead)
		{
			GD.Print($"[PlayerState PlayerId={PlayerId}] RemoveItem({itemId}) - ignored, player is dead.");
			return false;
		}
		bool removed = _ownedItemIds.Remove(itemId);
		if (removed)
			GD.Print($"[PlayerState PlayerId={PlayerId}] RemoveItem({itemId}) - removed. owned items: {string.Join(", ", _ownedItemIds)}");
		else
			GD.Print($"[PlayerState PlayerId={PlayerId}] RemoveItem({itemId}) - item not owned.");
		return removed;
	}

	public void EquipItem(string itemId)
	{
		if (IsDead || !_ownedItemIds.Contains(itemId)) return;
		if (!_equippedItemIds.Contains(itemId))
		{
			_equippedItemIds.Add(itemId);
			GD.Print($"[PlayerState PlayerId={PlayerId}] EquipItem({itemId}) - equipped items: {string.Join(", ", _equippedItemIds)}");
		}
	}

	public void UnequipItem(string itemId)
	{
		if (IsDead) return;
		_equippedItemIds.Remove(itemId);
		GD.Print($"[PlayerState PlayerId={PlayerId}] UnequipItem({itemId})");
	}

	/// <summary>
	/// Apply death penalty: lose a portion of money and non-unique items. Unique items are protected.
	/// </summary>
	/// <param name="uniqueItemIds">Item IDs that must not be lost on death.</param>
	public void Die(HashSet<string> uniqueItemIds = null)
	{
		if (IsDead) return;
		IsDead = true;

		GD.Print($"[PlayerState PlayerId={PlayerId}] DIE() - applying death penalty");

		// Lose half of money (rounded down)
		int moneyLost = Money / 2;
		Money -= moneyLost;
		GD.Print($"[PlayerState PlayerId={PlayerId}] Death penalty: lost {moneyLost} money (was {Money + moneyLost}, now {Money})");
		OnMoneyChanged?.Invoke(Money);

		// Lose a random non-unique owned item, if any exist
		var rng = new Random();
		var losableItems = new List<string>();
		foreach (var id in _ownedItemIds)
		{
			if (uniqueItemIds == null || !uniqueItemIds.Contains(id))
				losableItems.Add(id);
		}

		if (losableItems.Count > 0)
		{
			string itemToLose = losableItems[rng.Next(losableItems.Count)];
			RemoveItem(itemToLose);
			_equippedItemIds.Remove(itemToLose);
			GD.Print($"[PlayerState PlayerId={PlayerId}] Death penalty: lost item '{itemToLose}'");
		}
		else
		{
			GD.Print($"[PlayerState PlayerId={PlayerId}] Death penalty: no losable items (all unique/protected).");
		}

		OnDied?.Invoke();
		GD.Print($"[PlayerState PlayerId={PlayerId}] Player died.");
	}

	public void Revive(int restoreHp)
	{
		IsDead = false;
		HP = Math.Clamp(restoreHp, 1, MaxHP);
		OnHpChanged?.Invoke(HP, MaxHP);
		GD.Print($"[PlayerState PlayerId={PlayerId}] Revive({restoreHp}) - revived with {HP} HP.");
	}
}
