using Godot;
using System;

public partial class OptionsManager : Control
{
	[Export] private VBoxContainer _settingsListContainer;
	[Export] private HBoxContainer _boolRowTemplate;
	[Export] private HBoxContainer _textRowTemplate;
	[Export] private Button _backButton;

	[Export(PropertyHint.File, "*.tscn")]
	private string _mainMenuScenePath = "res://scenes/MainMenuScr/MainMenuScene.tscn";

	/// <summary>True when opened as an in-game overlay from PauseMenu.</summary>
	public bool IsOverlayMode { get; set; } = false;

	/// <summary>Fired when Back is pressed while in overlay mode.</summary>
	public event Action OnBackRequested;

	public override void _Ready()
	{
		// Keep options responsive even if all players paused the game
		ProcessMode = ProcessModeEnum.Always;

		if (_backButton == null) _backButton = GetNodeOrNull<Button>("VBoxContainer/BackButton");
		if (_backButton != null) _backButton.Pressed += OnBackButtonPressed;

		if (_settingsListContainer == null || _boolRowTemplate == null || _textRowTemplate == null)
		{
			GD.PrintErr("[OptionsManager] Missing [Export] assignments! Assign them in the Inspector.");
			return;
		}

		_boolRowTemplate.Visible = false;
		_textRowTemplate.Visible = false;

		foreach (var setting in GlobalSettings.Instance.Settings)
		{
			if (setting.Value.VariantType == Variant.Type.Bool)
				BuildBoolRow(setting.Key, setting.Value.AsBool());
			else
				BuildTextRow(setting.Key, setting.Value.ToString());
		}

		_boolRowTemplate.QueueFree();
		_textRowTemplate.QueueFree();
	}

	private void BuildBoolRow(string settingName, bool currentValue)
	{
		var row = (HBoxContainer)_boolRowTemplate.Duplicate();
		row.Visible = true;

		var label  = row.GetNode<Label>("SettingLabel");
		var toggle = row.GetNode<CheckBox>("CheckBox");

		label.Text = settingName;
		toggle.ButtonPressed = currentValue;

		toggle.Toggled += pressed => GlobalSettings.Instance.SetSetting(settingName, pressed);

		_settingsListContainer.AddChild(row);
	}

	private void BuildTextRow(string settingName, string currentValue)
	{
		var row = (HBoxContainer)_textRowTemplate.Duplicate();
		row.Visible = true;

		var label = row.GetNode<Label>("SettingLabel");
		var input = row.GetNode<LineEdit>("LineEdit");

		label.Text = settingName;
		input.Text = currentValue;

		input.TextChanged += newText => GlobalSettings.Instance.SetSetting(settingName, newText);

		_settingsListContainer.AddChild(row);
	}

	private void OnBackButtonPressed()
	{
		if (IsOverlayMode)
		{
			OnBackRequested?.Invoke();
			return;
		}

		Error err = GetTree().ChangeSceneToFile(_mainMenuScenePath);
		if (err != Error.Ok) GD.PrintErr($"[OptionsManager] Failed to load Main Menu: {err}");
	}
}
