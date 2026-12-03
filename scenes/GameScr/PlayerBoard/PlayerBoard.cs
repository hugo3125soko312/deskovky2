using Godot;
using System;
using System.Collections.Generic;

/// <summary>
/// Player board UI panel reflecting the hand-drawn design:
///   - postava (character portrait/name slot)
///   - main item (equipped unique item slot)
///   - stats box (HP, money, souls)
///   - soul indicator (4 dots, fill as souls are gained)
///   - current-player highlight ring (shown when this player is the active turn player)
///
/// One PlayerBoard exists per player. It listens to PlayerState events and GameManager
/// current-player changes to stay in sync.
/// </summary>
public partial class PlayerBoard : Control
{
	[Export] public int PlayerId;

	[Export(PropertyHint.File, "*.png,*.jpg")]
	public string PortraitTexturePath;

	[Export(PropertyHint.File, "*.png,*.jpg")]
	public string ItemIconPath;

	[Export(PropertyHint.File, "*.png,*.jpg")]
	public string SoulIconPath;

	[Export] public Color CurrentPlayerColor = new Color(1, 0.8f, 0.2f, 1); // gold highlight
	[Export] public Color NormalColor = new Color(1, 1, 1, 1);

	// Node references (set in _Ready)
	private TextureRect _portrait;
	private TextureRect _mainItemIcon;
	private Label _characterNameLabel;
	private Label _statsLabel;
	private TextureRect[] _soulDots = new TextureRect[4];
	private Control _currentPlayerHighlight;

	private PlayerState _playerState;

	public override void _Ready()
	{
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] _Ready() started. PortraitTexturePath={PortraitTexturePath}");

		_portrait = GetNodeOrNull<TextureRect>("Portrait");
		_mainItemIcon = GetNodeOrNull<TextureRect>("MainItem/Icon");
		_characterNameLabel = GetNodeOrNull<Label>("CharacterName");
		_statsLabel = GetNodeOrNull<Label>("Stats");

		for (int i = 0; i < 4; i++)
			_soulDots[i] = GetNodeOrNull<TextureRect>($"SoulIndicator/SoulDot{i}");

		_currentPlayerHighlight = GetNodeOrNull<Control>("CurrentPlayerHighlight");

		GD.Print($"[PlayerBoard PlayerId={PlayerId}] Nodes found - portrait:{_portrait != null}, mainItemIcon:{_mainItemIcon != null}, characterName:{_characterNameLabel != null}, stats:{_statsLabel != null}, soulDots:{_soulDots.Length}, highlight:{_currentPlayerHighlight != null}");

		if (_currentPlayerHighlight != null)
			_currentPlayerHighlight.Visible = false;

		// Set portrait if path assigned
		if (!string.IsNullOrEmpty(PortraitTexturePath) && _portrait != null && ResourceLoader.Exists(PortraitTexturePath))
		{
			_portrait.Texture = GD.Load<Texture2D>(PortraitTexturePath);
			GD.Print($"[PlayerBoard PlayerId={PlayerId}] Portrait texture loaded from {PortraitTexturePath}");
		}
		else
		{
			GD.PushWarning($"[PlayerBoard PlayerId={PlayerId}] Portrait texture NOT loaded. Path={PortraitTexturePath}, exists={ResourceLoader.Exists(PortraitTexturePath)}");
		}

		// Hide all soul dots initially, then fill based on state
		UpdateSouls(0);

		// Listen for player state changes via a global lookup (GameManager could hold them)
		// For now, we expose SetPlayerState so GameManager/wiring can hook it up.
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] _Ready() complete.");
	}

	/// <summary>
	/// Hook this board to a PlayerState so stats/souls update live.
	/// </summary>
	public void SetPlayerState(PlayerState state, string characterName)
	{
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] SetPlayerState(characterName={characterName})");

		_playerState = state;

		if (_characterNameLabel != null)
			_characterNameLabel.Text = characterName;

		if (_statsLabel != null)
			_UpdateStatsLabel();

		state.OnMoneyChanged += _ => _UpdateStatsLabel();
		state.OnSoulsChanged += souls => UpdateSouls(souls);
		state.OnHpChanged += (hp, maxHp) => _UpdateStatsLabel();

		GD.Print($"[PlayerBoard PlayerId={PlayerId}] Connected to PlayerState events.");
	}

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
	/// Show/hide the current-player highlight ring.
	/// </summary>
	public void SetCurrentPlayer(bool isCurrent)
	{
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] SetCurrentPlayer(isCurrent={isCurrent})");

		if (_currentPlayerHighlight != null)
			_currentPlayerHighlight.Visible = isCurrent;

		if (_portrait != null)
			_portrait.Modulate = isCurrent ? CurrentPlayerColor : NormalColor;
	}

	/// <summary>
	/// Set the equipped main item icon.
	/// </summary>
	public void SetMainItem(string iconPath)
	{
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] SetMainItem(iconPath={iconPath})");

		if (_mainItemIcon == null) return;
		if (string.IsNullOrEmpty(iconPath) || !ResourceLoader.Exists(iconPath))
		{
			_mainItemIcon.Texture = null;
			GD.Print($"[PlayerBoard PlayerId={PlayerId}] Main item texture cleared.");
			return;
		}
		_mainItemIcon.Texture = GD.Load<Texture2D>(iconPath);
		GD.Print($"[PlayerBoard PlayerId={PlayerId}] Main item texture loaded from {iconPath}");
	}
}
