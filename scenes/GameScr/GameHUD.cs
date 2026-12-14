using Godot;
using System;

/// <summary>
/// Minimal in-game HUD: shows current player / turn phase, draw/hand/discard pile counts,
/// active monster HP + player block, and a win overlay. Built with C# events (no [Signal])
/// to stay consistent with DeckManager/GameManager.
///
/// The HUD root containers use mouse_filter = Ignore so cards underneath remain clickable.
/// </summary>
public partial class GameHUD : Control
{
	// --- Stat labels ---
	private Label _turnPhaseLabel;
	private Label _currentPlayerLabel;
	private Label _hpLabel;
	private Label _moneyLabel;
	private Label _soulsLabel;
	private Label _blockLabel;
	private Label _monsterLabel;
	private Label _drawCountLabel;
	private Label _handCountLabel;
	private Label _discardCountLabel;

	// --- Buttons ---
	private Button _drawCardButton;
	private Button _endTurnButton;
	private Button _cameraToggleButton;

	// --- Win overlay ---
	private PanelContainer _winOverlay;
	private Label _winMessageLabel;
	private Button _backToMenuButton;
	private Button _playAgainButton;

	/// <summary>Raised when Draw Card is clicked.</summary>
	public event Action OnDrawCard;
	/// <summary>Raised when End Turn is clicked.</summary>
	public event Action OnEndTurn;
	/// <summary>Raised when Camera View (C) is clicked.</summary>
	public event Action OnToggleCamera;
	/// <summary>Raised when Back to Menu is clicked.</summary>
	public event Action OnBackToMenu;
	/// <summary>Raised when Play Again is clicked.</summary>
	public event Action OnPlayAgain;

	private PlayerState[] _playerStates;
	private GameNode _gameNode;

	public override void _Ready()
	{
		// Find nodes by path (HUD is authored in GameHUD.tscn with these children)
		_turnPhaseLabel = GetNodeOrNull<Label>("TopBar/TurnPhaseLabel");
		_currentPlayerLabel = GetNodeOrNull<Label>("TopBar/CurrentPlayerLabel");
		_hpLabel = GetNodeOrNull<Label>("StatsPanel/HPLabel");
		_moneyLabel = GetNodeOrNull<Label>("StatsPanel/MoneyLabel");
		_soulsLabel = GetNodeOrNull<Label>("StatsPanel/SoulsLabel");
		_blockLabel = GetNodeOrNull<Label>("StatsPanel/BlockLabel");
		_monsterLabel = GetNodeOrNull<Label>("StatsPanel/MonsterLabel");
		_drawCountLabel = GetNodeOrNull<Label>("PileBar/DrawCountLabel");
		_handCountLabel = GetNodeOrNull<Label>("PileBar/HandCountLabel");
		_discardCountLabel = GetNodeOrNull<Label>("PileBar/DiscardCountLabel");

		_drawCardButton = GetNodeOrNull<Button>("ButtonBar/DrawCardButton");
		_endTurnButton = GetNodeOrNull<Button>("ButtonBar/EndTurnButton");
		_cameraToggleButton = GetNodeOrNull<Button>("ButtonBar/CameraToggleButton");

		_winOverlay = GetNodeOrNull<PanelContainer>("WinOverlay");
		_winMessageLabel = GetNodeOrNull<Label>("WinOverlay/WinMessageLabel");
		_backToMenuButton = GetNodeOrNull<Button>("WinOverlay/BackToMenuButton");
		_playAgainButton = GetNodeOrNull<Button>("WinOverlay/PlayAgainButton");

		if (_drawCardButton != null) _drawCardButton.Pressed += () => { GD.Print($"[GameHUD] Draw Card clicked"); OnDrawCard?.Invoke(); };
		if (_endTurnButton != null) _endTurnButton.Pressed += () => { GD.Print($"[GameHUD] End Turn clicked"); OnEndTurn?.Invoke(); };
		if (_cameraToggleButton != null) _cameraToggleButton.Pressed += () => { GD.Print($"[GameHUD] Camera View clicked"); OnToggleCamera?.Invoke(); };
		if (_backToMenuButton != null) _backToMenuButton.Pressed += () => { GD.Print($"[GameHUD] Back to Menu clicked"); OnBackToMenu?.Invoke(); };
		if (_playAgainButton != null) _playAgainButton.Pressed += () => { GD.Print($"[GameHUD] Play Again clicked"); OnPlayAgain?.Invoke(); };

		// Win overlay starts hidden
		if (_winOverlay != null) _winOverlay.Hide();

		GD.Print($"[GameHUD '{Name}'] _Ready() complete.");
	}

	public override void _ExitTree()
	{
		OnDrawCard = null;
		OnEndTurn = null;
		OnToggleCamera = null;
		OnBackToMenu = null;
		OnPlayAgain = null;
		base._ExitTree();
	}

	/// <summary>
	/// Initialize the HUD with player states and the GameNode reference.
	/// </summary>
	public void Initialize(PlayerState[] playerStates, GameNode gameNode)
	{
		_playerStates = playerStates;
		_gameNode = gameNode;
		GD.Print($"[GameHUD '{Name}'] Initialize(playerStates={playerStates?.Length ?? 0}, gameNode={gameNode?.Name ?? "null"})");
	}

	/// <summary>Update the turn info line (phase, current player).</summary>
	public void SetTurnInfo(string phase, string currentPlayer, int hp, int maxHp, int money, int souls, int block, string monster, int soulsToWin = 4)
	{
		if (_turnPhaseLabel != null) _turnPhaseLabel.Text = $"Phase: {phase}";
		if (_currentPlayerLabel != null) _currentPlayerLabel.Text = $"Current: {currentPlayer}";
		if (_hpLabel != null) _hpLabel.Text = $"HP: {hp}/{maxHp}";
		if (_moneyLabel != null) _moneyLabel.Text = $"Money: {money}";
		if (_soulsLabel != null) _soulsLabel.Text = $"Souls: {souls}/{soulsToWin}";
		if (_blockLabel != null) _blockLabel.Text = $"Block: {block}";
		if (_monsterLabel != null) _monsterLabel.Text = $"Monster: {monster}";
	}

	/// <summary>Update draw / hand / discard pile counts.</summary>
	public void SetPileCounts(int draw, int hand, int discard)
	{
		if (_drawCountLabel != null) _drawCountLabel.Text = $"Draw: {draw}";
		if (_handCountLabel != null) _handCountLabel.Text = $"Hand: {hand}";
		if (_discardCountLabel != null) _discardCountLabel.Text = $"Discard: {discard}";
	}

	/// <summary>Enable or disable the play controls (Draw / End Turn / Camera).</summary>
	public void SetPlayEnabled(bool enabled)
	{
		if (_drawCardButton != null) _drawCardButton.Disabled = !enabled;
		if (_endTurnButton != null) _endTurnButton.Disabled = !enabled;
		if (_cameraToggleButton != null) _cameraToggleButton.Disabled = !enabled;
	}

	/// <summary>Show the win overlay.</summary>
	public void ShowWinOverlay(int winningPlayer, int soulsToWin = 4)
	{
		if (_winOverlay != null) _winOverlay.Show();
		if (_winMessageLabel != null) _winMessageLabel.Text = $"Player {winningPlayer} wins! ({soulsToWin} souls)";
		if (_drawCardButton != null) _drawCardButton.Disabled = true;
		if (_endTurnButton != null) _endTurnButton.Disabled = true;
		if (_cameraToggleButton != null) _cameraToggleButton.Disabled = true;
	}

	/// <summary>Hide the win overlay.</summary>
	public void HideWinOverlay()
	{
		if (_winOverlay != null) _winOverlay.Hide();
	}
}
