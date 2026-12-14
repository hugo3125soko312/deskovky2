using Godot;
using System;
using System.Collections.Generic;

/// <summary>
/// Player board UI panel reflecting the hand-drawn design:
///   - postava (character portrait/name slot)
///   - main item (equipped unique item slot)
///   - configurable equipment/passive slot row (default 8 slots)
///   - stats box (HP, money, souls)
///   - soul indicator (4 dots, fill as souls are gained)
///   - current-player turn indicator (yellow orb, glows only when this player is active)
///
/// One PlayerBoard exists per player. It listens to PlayerState events and GameManager
/// current-player changes to stay in sync. EquipmentSlotCount, EmptySlotTexture and
/// TurnIndicatorTexture are Inspector-configurable; the slot row rebuilds automatically.
/// </summary>
public partial class PlayerBoard : Control
{
	[Export] public int PlayerId;

	/// <summary>Number of equipment/passive slots to generate (default 8). Rebuilds the slot row when changed.</summary>
	[Export] public int EquipmentSlotCount
	{
		get => _equipmentSlotCount;
		set
		{
			if (value == _equipmentSlotCount) return;
			_equipmentSlotCount = Mathf.Clamp(value, 0, 32);
			_BuildSlotRow();
		}
	}
	private int _equipmentSlotCount = 8;

	/// <summary>Texture shown in each empty equipment slot (assigned slot_bracket.svg).</summary>
	[Export] public Texture2D EmptySlotTexture;
	/// <summary>Texture shown in the turn indicator (assigned turn_orb.svg).</summary>
	[Export] public Texture2D TurnIndicatorTexture;

	/// <summary>Optional default portrait texture (only applied when non-null).</summary>
	[Export] public Texture2D DefaultPortraitTexture;
	/// <summary>Optional default main-item icon texture.</summary>
	[Export] public Texture2D DefaultItemIcon;
	/// <summary>Optional soul dot icon texture.</summary>
	[Export] public Texture2D SoulIconTexture;

	[Export] public Color CurrentPlayerColor = new Color(1, 0.8f, 0.2f, 1); // gold highlight
	[Export] public Color NormalColor = new Color(1, 1, 1, 1);
	[Export] public Color TargetHighlightColor = new Color(0.2f, 1, 0.2f, 1); // green highlight for target

	// Node references (wired via [Export] in PlayerBoard.tscn)
	[Export] private TextureRect _portrait;
	[Export] private TextureRect _mainItemIcon;
	[Export] private Label _characterNameLabel;
	[Export] private Label _statsLabel;
	[Export] private TextureRect _soulDot0;
	[Export] private TextureRect _soulDot1;
	[Export] private TextureRect _soulDot2;
	[Export] private TextureRect _soulDot3;
	[Export] private Control _currentPlayerHighlight;
	[Export] private Container _equipmentSlotsContainer;
	[Export] private TextureRect _turnIndicator;
	[Export] private PanelContainer _disconnectedOverlay;
	[Export] private Label _disconnectedLabel;

	private readonly TextureRect[] _soulDots = new TextureRect[4];
	private readonly List<TextureRect> _equipmentSlotNodes = new();
	private PlayerState _playerState;

	public override void _Ready()
	{
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] _Ready() started.");

		_soulDots[0] = _soulDot0;
		_soulDots[1] = _soulDot1;
		_soulDots[2] = _soulDot2;
		_soulDots[3] = _soulDot3;

		if (_currentPlayerHighlight != null)
			_currentPlayerHighlight.Visible = false;

		if (_turnIndicator != null)
		{
			if (TurnIndicatorTexture != null)
				_turnIndicator.Texture = TurnIndicatorTexture;
			_turnIndicator.Visible = false;
		}

		// Set portrait only when a texture is assigned (no warning when unassigned)
		if (DefaultPortraitTexture != null && _portrait != null)
		{
			_portrait.Texture = DefaultPortraitTexture;
			GD.Print($"[PlayerBoard PlayerId={PlayerId}] Default portrait texture assigned.");
		}

		if (DefaultItemIcon != null && _mainItemIcon != null)
		{
			_mainItemIcon.Texture = DefaultItemIcon;
		}

		if (SoulIconTexture != null)
		{
			for (int i = 0; i < 4; i++)
			{
				if (_soulDots[i] != null)
					_soulDots[i].Texture = SoulIconTexture;
			}
		}

		// Hide all soul dots initially, then fill based on state
		UpdateSouls(0);

		// Build the configurable equipment/passive slot row
		_BuildSlotRow();

		GD.Print($"[PlayerBoard PlayerId={PlayerId}] _Ready() complete.");
	}

	/// <summary>
	/// Rebuilds the equipment/passive slot row to match EquipmentSlotCount.
	/// Clears any previously generated slot nodes first.
	/// </summary>
	private void _BuildSlotRow()
	{
		if (_equipmentSlotsContainer == null)
		{
			GD.PushWarning($"[PlayerBoard PlayerId={PlayerId}] _BuildSlotRow: _equipmentSlotsContainer is null.");
			return;
		}

		// Remove previously generated slot nodes so we never leak or duplicate.
		foreach (var slot in _equipmentSlotNodes)
		{
			if (IsInstanceValid(slot))
				slot.QueueFree();
		}
		_equipmentSlotNodes.Clear();

		if (_equipmentSlotCount <= 0)
			return;

		for (int i = 0; i < _equipmentSlotCount; i++)
		{
			var slot = new TextureRect
			{
				Name = $"EquipmentSlot_{i}",
				Texture = EmptySlotTexture,
				StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
				CustomMinimumSize = new Vector2(48, 48),
				TooltipText = $"Equipment slot {i}",
				ExpandMode = TextureRect.ExpandModeEnum.FitWidthProportional,
				MouseFilter = Control.MouseFilterEnum.Pass,
			};
			_equipmentSlotNodes.Add(slot);
			_equipmentSlotsContainer.AddChild(slot);
		}

		GD.Print($"[PlayerBoard PlayerId={PlayerId}] Built {_equipmentSlotCount} equipment slots.");
	}

	/// <summary>
	/// Hook this board to a PlayerState so stats/souls update live.
	/// Uses named method groups so they can be cleanly unsubscribed in _ExitTree().
	/// </summary>
	public void SetPlayerState(PlayerState state, string characterName)
	{
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] SetPlayerState(characterName={characterName})");

		// Unsubscribe from any previous state before rebinding
		if (_playerState != null)
		{
			_playerState.OnMoneyChanged -= _OnMoneyChanged;
			_playerState.OnSoulsChanged -= _OnSoulsChanged;
			_playerState.OnHpChanged -= _OnHpChanged;
		}

		_playerState = state;

		if (_characterNameLabel != null)
			_characterNameLabel.Text = characterName;

		if (_playerState != null)
		{
			_UpdateStatsLabel();
			_playerState.OnMoneyChanged += _OnMoneyChanged;
			_playerState.OnSoulsChanged += _OnSoulsChanged;
			_playerState.OnHpChanged += _OnHpChanged;
		}

		GD.Print($"[PlayerBoard PlayerId={PlayerId}] Connected to PlayerState events.");
	}

	public override void _ExitTree()
	{
		if (_playerState != null)
		{
			_playerState.OnMoneyChanged -= _OnMoneyChanged;
			_playerState.OnSoulsChanged -= _OnSoulsChanged;
			_playerState.OnHpChanged -= _OnHpChanged;
			_playerState = null;
		}
		base._ExitTree();
	}

	/// <summary>Reflects Inspector changes to EquipmentSlotCount at runtime (editor tool support).</summary>
	public override bool _Set(StringName property, Variant value)
	{
		if (property == "EquipmentSlotCount")
		{
			EquipmentSlotCount = value.AsInt32();
			return true;
		}
		return base._Set(property, value);
	}

	private void _OnMoneyChanged(int money) => _UpdateStatsLabel();
	private void _OnSoulsChanged(int souls) => UpdateSouls(souls);
	private void _OnHpChanged(int hp, int maxHp) => _UpdateStatsLabel();

	private void _UpdateStatsLabel()
	{
		if (_statsLabel == null || _playerState == null) return;
		_statsLabel.Text =
			$"HP: {_playerState.HP}/{_playerState.MaxHP}\n" +
			$"Money: {_playerState.Money}\n" +
			$"Souls: {_playerState.Souls}/4";
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] Stats updated: HP={_playerState.HP}/{_playerState.MaxHP}, Money={_playerState.Money}, Souls={_playerState.Souls}/4");
	}

	public void UpdateSouls(int souls)
	{
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] UpdateSouls(souls={souls})");

		int filled = Mathf.Clamp(souls, 0, 4);
		for (int i = 0; i < 4; i++)
		{
			if (_soulDots[i] != null)
				_soulDots[i].Modulate = i < filled ? new Color(1, 1, 1, 1) : new Color(1, 1, 1, 0.25f);
		}
		_UpdateStatsLabel();
	}

	/// <summary>
	/// Show/hide the current-player highlight ring and turn indicator orb.
	/// </summary>
	public void SetCurrentPlayer(bool isCurrent)
	{
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] SetCurrentPlayer(isCurrent={isCurrent})");

		if (_currentPlayerHighlight != null)
			_currentPlayerHighlight.Visible = isCurrent;

		if (_turnIndicator != null)
			_turnIndicator.Visible = isCurrent;

		if (_portrait != null)
			_portrait.Modulate = isCurrent ? CurrentPlayerColor : NormalColor;
	}

	/// <summary>
	/// Set the equipped main item icon.
	/// </summary>
	public void SetMainItem(Texture2D iconTexture)
	{
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] SetMainItem(texture={iconTexture != null})");

		if (_mainItemIcon == null) return;
		_mainItemIcon.Texture = iconTexture;

		if (iconTexture == null)
			GD.Print($"[PlayerBoard PlayerId={PlayerId}] Main item texture cleared.");
		else
			GD.Print($"[PlayerBoard PlayerId={PlayerId}] Main item texture set.");
	}

	/// <summary>
	/// Set the icon (and optional tooltip) on the equipment slot at the given index.
	/// </summary>
	public void SetEquipmentSlot(int index, Texture2D icon, string tooltip = "")
	{
		if (index < 0 || index >= _equipmentSlotNodes.Count)
		{
			GD.PushWarning($"[PlayerBoard PlayerId={PlayerId}] SetEquipmentSlot: index {index} out of range (0-{_equipmentSlotNodes.Count - 1}).");
			return;
		}

		var slot = _equipmentSlotNodes[index];
		if (!IsInstanceValid(slot)) return;

		slot.Texture = icon;
		if (!string.IsNullOrEmpty(tooltip))
			slot.TooltipText = tooltip;

		GD.Print($"[PlayerBoard PlayerId={PlayerId}] SetEquipmentSlot({index}) set.");
	}

	/// <summary>
	/// Clear all equipment slot icons back to the empty slot texture.
	/// </summary>
	public void ClearEquipmentSlots()
	{
		for (int i = 0; i < _equipmentSlotNodes.Count; i++)
		{
			var slot = _equipmentSlotNodes[i];
			if (!IsInstanceValid(slot)) continue;
			slot.Texture = EmptySlotTexture;
			slot.TooltipText = $"Equipment slot {i}";
		}
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] ClearEquipmentSlots() cleared {_equipmentSlotNodes.Count} slots.");
	}

	/// <summary>
	/// Change the slot count at runtime and rebuild the row.
	/// </summary>
	public void SetSlotCount(int count)
	{
		EquipmentSlotCount = count;
	}

	/// <summary>
	/// Show/hide the target selection highlight.
	/// </summary>
	public void SetTargetHighlight(bool isTarget)
	{
		if (_portrait != null)
			_portrait.Modulate = isTarget ? TargetHighlightColor : (IsCurrentPlayer() ? CurrentPlayerColor : NormalColor);
	}

	/// <summary>
	/// Check if this board is currently the active player.
	/// </summary>
	private bool IsCurrentPlayer()
	{
		return GameManager.Instance != null && GameManager.Instance.CurrentPlayerIndex == PlayerId;
	}

	/// <summary>
	/// Handle GUI input for target selection.
	/// </summary>
	public override void _GuiInput(InputEvent @event)
	{
		if (@event is InputEventMouseButton mouseButton && mouseButton.ButtonIndex == MouseButton.Left && mouseButton.Pressed)
		{
			if (GameManager.Instance == null) return;
			if (GameManager.Instance.IsLocalMenuOpen) return;

			// Only allow target selection when it's not this player's turn (they target others)
			int localPlayerId = GameManager.Instance.LocalPlayerId;
			var targetState = GameManager.Instance.GetPlayerState(PlayerId);
			if (PlayerId != localPlayerId && targetState != null && !targetState.IsDead)
			{
				// Emit target selected signal
				TargetSelected?.Invoke(this, PlayerId);
			}
		}
	}

	/// <summary>
	/// Show/hide the disconnected overlay banner.
	/// </summary>
	public void SetDisconnected(bool isDisconnected, string statusText = "DISCONNECTED")
	{
		if (_disconnectedOverlay != null)
		{
			_disconnectedOverlay.Visible = isDisconnected;
			if (isDisconnected && _disconnectedLabel != null)
				_disconnectedLabel.Text = statusText;
		}
	}

	/// <summary>
	/// Raised when this player board is clicked as a target.
	/// </summary>
	public event Action<PlayerBoard, int> TargetSelected;
}
