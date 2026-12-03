using System.Diagnostics;
using EreadWindows.Core.Models;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace EreadWindows.Views;

public sealed partial class SettingsDialog : ContentDialog
{
    private bool _isLoading = true;
    private bool _isUpdatingPromptEditor;
    private readonly PdfActionShortcutSettings _shortcuts;
    private readonly AiPromptSettings _aiPrompts;
    private readonly Dictionary<PdfSelectionAction, Button> _captureButtons = new();
    private PdfSelectionAction? _recordingAction;
    private bool _suppressNextEscapeClose;

    public event Action<bool>? DarkModeChanged;
    public event Action<bool>? PdfDarkReadingChanged;
    public event Action<WordLookupGesture>? LookupGestureChanged;
    public event Action<bool>? AutoPronounceChanged;
    public event Action<bool>? GeminiCompactModeChanged;
    public event Action<bool>? ThreePaneModeChanged;
    public event Action<double>? SplitRatioPresetSelected;
    public event Action<PdfActionShortcutSettings>? PdfActionShortcutsChanged;
    public event Action<AiPromptSettings>? AiPromptsChanged;

    public bool OpenUserGuideRequested { get; private set; }

    public SettingsDialog(AppSettings current)
    {
        InitializeComponent();

        AboutVersionText.Text = $"Eread v{App.AppVersion}";

        _shortcuts = (current.PdfActionShortcuts ?? new PdfActionShortcutSettings()).Clone();
        _shortcuts.Normalize();

        _aiPrompts = (current.AiPrompts ?? new AiPromptSettings()).Clone();
        _aiPrompts.Normalize();

        DarkModeToggle.IsOn = current.IsDarkModeEnabled;
        PdfDarkReadingToggle.IsOn = current.PdfDarkReadingEnabled;
        GestureComboBox.SelectedIndex = current.WordLookupGesture == WordLookupGesture.SingleClickSelectClickAgainLookup ? 1 : 0;
        AutoPronounceToggle.IsOn = current.AutoPronounceEnabled;
        GeminiCompactToggle.IsOn = current.GeminiCompactModeEnabled;
        ThreePaneModeToggle.IsOn = current.IsThreePaneMode;

        InitializePromptEditor();
        BuildShortcutRows();
        RefreshShortcutButtons();

        AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(SettingsDialog_PreviewKeyDown), handledEventsToo: true);
        AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SettingsDialog_PointerPressed), handledEventsToo: true);
        Closing += SettingsDialog_Closing;

        _isLoading = false;
    }

    private void InitializePromptEditor()
    {
        PromptKindComboBox.Items.Clear();
        foreach (var kind in AiPromptSettings.OrderedKinds)
        {
            PromptKindComboBox.Items.Add(new ComboBoxItem
            {
                Content = AiPromptSettings.GetLabel(kind),
                Tag = kind
            });
        }

        PromptKindComboBox.SelectedIndex = 0;
        LoadSelectedPromptIntoEditor();
    }

    private AiPromptKind GetSelectedPromptKind()
    {
        if (PromptKindComboBox.SelectedItem is ComboBoxItem item && item.Tag is AiPromptKind kind)
        {
            return kind;
        }
        return AiPromptKind.WordLookup;
    }

    private void LoadSelectedPromptIntoEditor()
    {
        var kind = GetSelectedPromptKind();
        _isUpdatingPromptEditor = true;
        try
        {
            PromptTemplateTextBox.Text = _aiPrompts.GetEffectiveTemplate(kind);
        }
        finally
        {
            _isUpdatingPromptEditor = false;
        }

        UpdatePromptEditorStatus(kind);
    }

    private void UpdatePromptEditorStatus(AiPromptKind kind)
    {
        bool customized = _aiPrompts.IsCustomized(kind);
        string status = customized ? "已自定义" : "默认模板";
        PromptPlaceholderHintText.Text = $"{AiPromptSettings.GetPlaceholderHint(kind)} · {status}";
        ResetPromptButton.IsEnabled = customized;
    }

    private void PromptKindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PromptKindComboBox.SelectedIndex < 0)
        {
            return;
        }
        LoadSelectedPromptIntoEditor();
    }

    private void PromptTemplateTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (_recordingAction.HasValue)
        {
            CancelRecording();
        }
    }

    private void PromptTemplateTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading || _isUpdatingPromptEditor)
        {
            return;
        }

        var kind = GetSelectedPromptKind();
        _aiPrompts.SetCustomTemplate(kind, PromptTemplateTextBox.Text);
        UpdatePromptEditorStatus(kind);
        AiPromptsChanged?.Invoke(_aiPrompts.Clone());
    }

    private void ResetPromptButton_Click(object sender, RoutedEventArgs e)
    {
        var kind = GetSelectedPromptKind();
        _aiPrompts.ResetToDefault(kind);
        LoadSelectedPromptIntoEditor();
        AiPromptsChanged?.Invoke(_aiPrompts.Clone());
    }

    private void BuildShortcutRows()
    {
        ShortcutsRowsPanel.Children.Clear();
        _captureButtons.Clear();

        foreach (var action in PdfActionShortcutSettings.OrderedActions)
        {
            var capturedAction = action;

            var row = new Grid
            {
                ColumnSpacing = 8
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelPanel = new StackPanel
            {
                Spacing = 1,
                VerticalAlignment = VerticalAlignment.Center
            };
            labelPanel.Children.Add(new TextBlock
            {
                Text = PdfActionShortcutSettings.GetActionLabel(capturedAction),
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            labelPanel.Children.Add(new TextBlock
            {
                Text = PdfActionShortcutSettings.GetActionDescription(capturedAction),
                FontSize = 11,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(labelPanel, 0);
            row.Children.Add(labelPanel);

            var captureBtn = new Button
            {
                MinWidth = 142,
                Height = 30,
                Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(6),
                FontSize = 12,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(captureBtn, "点击后按下要绑定的键盘按键、组合键或鼠标侧键");
            captureBtn.Click += (_, _) => ToggleRecording(capturedAction);
            Grid.SetColumn(captureBtn, 1);
            row.Children.Add(captureBtn);
            _captureButtons[capturedAction] = captureBtn;

            var clearBtn = new Button
            {
                Content = "清除",
                Height = 30,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(6),
                FontSize = 11.5
            };
            ToolTipService.SetToolTip(clearBtn, $"清除「{PdfActionShortcutSettings.GetActionLabel(capturedAction)}」的快捷键绑定");
            clearBtn.Click += (_, _) => ClearActionShortcut(capturedAction);
            Grid.SetColumn(clearBtn, 2);
            row.Children.Add(clearBtn);

            ShortcutsRowsPanel.Children.Add(row);
        }
    }

    private void ToggleRecording(PdfSelectionAction action)
    {
        if (_recordingAction == action)
        {
            CancelRecording("已取消快捷键录制。");
            return;
        }

        _recordingAction = action;
        RefreshShortcutButtons();
        ShowShortcutStatus($"正在为「{PdfActionShortcutSettings.GetActionLabel(action)}」录制快捷键：请按下键盘按键、组合键或鼠标侧键（Esc 取消，Backspace 清除）。");
    }

    private void CancelRecording(string? statusMessage = null)
    {
        _recordingAction = null;
        RefreshShortcutButtons();
        if (!string.IsNullOrWhiteSpace(statusMessage))
        {
            ShowShortcutStatus(statusMessage);
        }
    }

    private void ClearActionShortcut(PdfSelectionAction action)
    {
        _recordingAction = null;
        _shortcuts.SetBinding(action, ShortcutBinding.Unbound);
        RefreshShortcutButtons();
        PdfActionShortcutsChanged?.Invoke(_shortcuts.Clone());
        ShowShortcutStatus($"已清除「{PdfActionShortcutSettings.GetActionLabel(action)}」的快捷键绑定。");
    }

    private void CommitRecordedBinding(PdfSelectionAction targetAction, ShortcutBinding newBinding)
    {
        newBinding.Normalize();
        if (!newBinding.IsBound)
        {
            return;
        }

        var conflict = _shortcuts.FindConflict(targetAction, newBinding);
        if (conflict.HasValue)
        {
            _shortcuts.SetBinding(conflict.Value, ShortcutBinding.Unbound);
        }

        _shortcuts.SetBinding(targetAction, newBinding);
        _recordingAction = null;
        RefreshShortcutButtons();
        PdfActionShortcutsChanged?.Invoke(_shortcuts.Clone());

        string keyText = newBinding.ToDisplayString();
        string targetLabel = PdfActionShortcutSettings.GetActionLabel(targetAction);
        if (conflict.HasValue)
        {
            string conflictLabel = PdfActionShortcutSettings.GetActionLabel(conflict.Value);
            ShowShortcutStatus($"已将「{keyText}」绑定到「{targetLabel}」（已自动解除「{conflictLabel}」的原绑定）。");
        }
        else
        {
            ShowShortcutStatus($"已将「{keyText}」绑定到「{targetLabel}」，立即生效。");
        }
    }

    private void RefreshShortcutButtons()
    {
        var primaryStyle = Application.Current.Resources["EreadPrimaryButtonStyle"] as Style;

        foreach (var (action, btn) in _captureButtons)
        {
            bool isRecording = _recordingAction == action;
            if (isRecording)
            {
                btn.Content = "请按键 / 鼠标侧键…";
                btn.Style = primaryStyle;
            }
            else
            {
                var binding = _shortcuts.GetBinding(action);
                btn.Content = binding.ToDisplayString();
                btn.Style = null;
            }
        }
    }

    private void ShowShortcutStatus(string message)
    {
        ShortcutStatusText.Text = message;
        ShortcutStatusText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void SettingsDialog_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_recordingAction.HasValue)
        {
            return;
        }

        var targetAction = _recordingAction.Value;
        int vk = (int)e.Key;

        // Ignore bare modifier presses until the user hits the main key
        if (ShortcutBinding.IsModifierKey(vk))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            _suppressNextEscapeClose = true;
            CancelRecording("已取消快捷键录制。");
            DispatcherQueue.TryEnqueue(() => _suppressNextEscapeClose = false);
            return;
        }

        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        bool ctrlDown = (ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        var altState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu);
        bool altDown = (altState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        var shiftState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        bool shiftDown = (shiftState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

        // Plain Backspace clears the binding
        if (e.Key == VirtualKey.Back && !ctrlDown && !altDown && !shiftDown)
        {
            e.Handled = true;
            ClearActionShortcut(targetAction);
            return;
        }

        e.Handled = true;
        CommitRecordedBinding(targetAction, new ShortcutBinding(vk, ctrlDown, altDown, shiftDown));
    }

    private void SettingsDialog_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_recordingAction.HasValue)
        {
            return;
        }

        var props = e.GetCurrentPoint(this).Properties;
        int mouseVk = props.IsXButton1Pressed
            ? ShortcutBinding.VkXButton1
            : props.IsXButton2Pressed
                ? ShortcutBinding.VkXButton2
                : 0;

        if (mouseVk == 0)
        {
            return;
        }

        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        bool ctrlDown = (ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        var altState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu);
        bool altDown = (altState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        var shiftState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        bool shiftDown = (shiftState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

        e.Handled = true;
        CommitRecordedBinding(_recordingAction.Value, new ShortcutBinding(mouseVk, ctrlDown, altDown, shiftDown));
    }

    private void SettingsDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (_suppressNextEscapeClose)
        {
            args.Cancel = true;
            _suppressNextEscapeClose = false;
            return;
        }
        _recordingAction = null;
    }

    private void ResetShortcutsButton_Click(object sender, RoutedEventArgs e)
    {
        _recordingAction = null;
        _shortcuts.ResetToDefaults();
        RefreshShortcutButtons();
        PdfActionShortcutsChanged?.Invoke(_shortcuts.Clone());
        ShowShortcutStatus("已恢复 PDF 划词二级菜单默认快捷键。");
    }

    private void DarkModeToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        DarkModeChanged?.Invoke(DarkModeToggle.IsOn);
    }

    private void PdfDarkReadingToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        PdfDarkReadingChanged?.Invoke(PdfDarkReadingToggle.IsOn);
    }

    private void GestureComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        var gesture = GestureComboBox.SelectedIndex == 1
            ? WordLookupGesture.SingleClickSelectClickAgainLookup
            : WordLookupGesture.SingleClickSelectDoubleClickLookup;
        LookupGestureChanged?.Invoke(gesture);
    }

    private void AutoPronounceToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        AutoPronounceChanged?.Invoke(AutoPronounceToggle.IsOn);
    }

    private void GeminiCompactToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        GeminiCompactModeChanged?.Invoke(GeminiCompactToggle.IsOn);
    }

    private void ThreePaneModeToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        ThreePaneModeChanged?.Invoke(ThreePaneModeToggle.IsOn);
    }

    private void Split50_Click(object sender, RoutedEventArgs e) => SplitRatioPresetSelected?.Invoke(0.50);
    private void Split56_Click(object sender, RoutedEventArgs e) => SplitRatioPresetSelected?.Invoke(0.56);
    private void Split65_Click(object sender, RoutedEventArgs e) => SplitRatioPresetSelected?.Invoke(0.65);
    private void Split70_Click(object sender, RoutedEventArgs e) => SplitRatioPresetSelected?.Invoke(0.70);

    private void OpenUserGuideButton_Click(object sender, RoutedEventArgs e)
    {
        _recordingAction = null;
        OpenUserGuideRequested = true;
        Hide();
    }

    private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(App.AppDataDirectory);
            Directory.CreateDirectory(App.LogsDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = App.AppDataDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsDialog] Failed to open app data folder: {ex.Message}");
        }
    }
}
