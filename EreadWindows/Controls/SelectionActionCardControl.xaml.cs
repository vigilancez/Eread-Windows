using System.Numerics;
using EreadWindows.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EreadWindows.Controls;

/// <summary>
/// Unified floating 7-button highlight selection menu shared across PDF, Reflowable (EPUB/TXT/MD/Clipboard),
/// Web, Offline Dictionary, and AI Assistant panes. Matches the canonical PDF card visual style and
/// automatically wraps into two compact rows when hosted in a narrow pane.
/// </summary>
public sealed partial class SelectionActionCardControl : UserControl
{
    private bool _isWord;

    public event Action? DictLookupClicked;
    public event Action? LiteralTranslateClicked;
    public event Action? WhyTranslateClicked;
    public event Action? ContextTranslateClicked;
    public event Action? AiWordDeepClicked;
    public event Action? ReadAloudClicked;
    public event Action? CopyClicked;
    public event Action? DismissClicked;

    public SelectionActionCardControl()
    {
        InitializeComponent();
        CardRoot.Translation = new Vector3(0, 0, 24);
    }

    public void Prepare(string selectedPreviewText, bool isWord, double availablePaneWidth)
    {
        _isWord = isWord;
        SelectedPreviewText.Text = selectedPreviewText;
        CardAiWordDeepButton.Visibility = isWord ? Visibility.Visible : Visibility.Collapsed;
        UpdateResponsiveLayout(availablePaneWidth);
    }

    public void UpdateResponsiveLayout(double availablePaneWidth)
    {
        double singleRowThreshold = _isWord ? 485.0 : 415.0;
        bool useTwoRows = availablePaneWidth > 0 && availablePaneWidth < singleRowThreshold;
        ButtonsOuterPanel.Orientation = useTwoRows ? Orientation.Vertical : Orientation.Horizontal;
    }

    public void UpdateShortcutTooltips(PdfActionShortcutSettings shortcuts)
    {
        SetActionTooltip(CardDictLookupButton, PdfSelectionAction.DictLookup, shortcuts);
        SetActionTooltip(CardLiteralTranslateButton, PdfSelectionAction.LiteralTranslate, shortcuts);
        SetActionTooltip(CardWhyTranslateButton, PdfSelectionAction.WhyTranslate, shortcuts);
        SetActionTooltip(CardContextTranslateButton, PdfSelectionAction.ContextTranslate, shortcuts);
        SetActionTooltip(CardAiWordDeepButton, PdfSelectionAction.AiWordDeep, shortcuts);
        SetActionTooltip(CardReadAloudButton, PdfSelectionAction.ReadAloud, shortcuts);
        SetActionTooltip(CardCopyButton, PdfSelectionAction.Copy, shortcuts);
    }

    private static void SetActionTooltip(Button button, PdfSelectionAction action, PdfActionShortcutSettings shortcuts)
    {
        string desc = PdfActionShortcutSettings.GetActionDescription(action);
        var binding = shortcuts.GetBinding(action);
        string tip = binding.IsBound
            ? $"{desc}（快捷键：{binding.ToDisplayString()}）"
            : $"{desc}（未绑定快捷键，可在偏好设置中自定义）";
        ToolTipService.SetToolTip(button, tip);
    }

    private void CardDictLookup_Click(object sender, RoutedEventArgs e) => DictLookupClicked?.Invoke();
    private void CardLiteralTranslate_Click(object sender, RoutedEventArgs e) => LiteralTranslateClicked?.Invoke();
    private void CardWhyTranslate_Click(object sender, RoutedEventArgs e) => WhyTranslateClicked?.Invoke();
    private void CardContextTranslate_Click(object sender, RoutedEventArgs e) => ContextTranslateClicked?.Invoke();
    private void CardAiWordDeep_Click(object sender, RoutedEventArgs e) => AiWordDeepClicked?.Invoke();
    private void CardReadAloud_Click(object sender, RoutedEventArgs e) => ReadAloudClicked?.Invoke();
    private void CardCopy_Click(object sender, RoutedEventArgs e) => CopyClicked?.Invoke();
    private void DismissSelectionButton_Click(object sender, RoutedEventArgs e) => DismissClicked?.Invoke();
}
