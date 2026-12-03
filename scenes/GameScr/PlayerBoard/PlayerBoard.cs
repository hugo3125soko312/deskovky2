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

	/// <summary>Optional default portrait texture (only applied when non-null).</summary>
	[Export] public Texture2D DefaultPortraitTexture;
	/// <summary>Optional default main-item icon texture.</summary>
	[Export] public Texture2D DefaultItemIcon;
	/// <summary>Optional soul dot icon texture.</summary>
	[Export] public Texture2D SoulIconTexture;

	[Export] public Color CurrentPlayerColor = new Color(1, 0.8f, 0.2f, 1); // gold highlight
	[Export] public Color NormalColor = new Color(1, 1, 1, 1);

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

	private readonly TextureRect[] _soulDots = new TextureRect[4];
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

		GD.Print($"[PlayerBoard PlayerId={PlayerId}] _Ready() complete.");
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
}
