using System.Text.Json;
using EreadWindows.Core.Models;
using Xunit;

namespace EreadWindows.Tests;

public class PdfActionShortcutTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Fact]
    public void Defaults_CoverAllSixPdfSecondaryMenuActions()
    {
        var shortcuts = new PdfActionShortcutSettings();

        Assert.Equal("Alt + 1", shortcuts.GetBinding(PdfSelectionAction.DictLookup).ToDisplayString());
        Assert.Equal("Alt + 2", shortcuts.GetBinding(PdfSelectionAction.LiteralTranslate).ToDisplayString());
        Assert.Equal("Alt + 3", shortcuts.GetBinding(PdfSelectionAction.WhyTranslate).ToDisplayString());
        Assert.Equal("Alt + 4", shortcuts.GetBinding(PdfSelectionAction.ContextTranslate).ToDisplayString());
        Assert.Equal("Alt + 5", shortcuts.GetBinding(PdfSelectionAction.AiWordDeep).ToDisplayString());
        Assert.Equal("Alt + 6", shortcuts.GetBinding(PdfSelectionAction.ReadAloud).ToDisplayString());
        Assert.Equal("Ctrl + C", shortcuts.GetBinding(PdfSelectionAction.Copy).ToDisplayString());
    }

    [Fact]
    public void TryMatch_MatchesKeyboardCombosFunctionKeysAndMouseSideButtons()
    {
        var shortcuts = new PdfActionShortcutSettings();
        shortcuts.SetBinding(PdfSelectionAction.DictLookup, new ShortcutBinding(0x7C)); // F13
        shortcuts.SetBinding(PdfSelectionAction.LiteralTranslate, new ShortcutBinding(ShortcutBinding.VkXButton1));
        shortcuts.SetBinding(PdfSelectionAction.WhyTranslate, new ShortcutBinding(ShortcutBinding.VkXButton2, ctrl: true));

        Assert.True(shortcuts.TryMatch(0x7C, false, false, false, out var dictAction));
        Assert.Equal(PdfSelectionAction.DictLookup, dictAction);

        Assert.True(shortcuts.TryMatch(ShortcutBinding.VkXButton1, false, false, false, out var literalAction));
        Assert.Equal(PdfSelectionAction.LiteralTranslate, literalAction);

        Assert.True(shortcuts.TryMatch(ShortcutBinding.VkXButton2, true, false, false, out var whyAction));
        Assert.Equal(PdfSelectionAction.WhyTranslate, whyAction);

        Assert.False(shortcuts.TryMatch(ShortcutBinding.VkXButton2, false, false, false, out _));
        Assert.Equal("F13", shortcuts.GetBinding(PdfSelectionAction.DictLookup).ToDisplayString());
        Assert.Equal("鼠标侧键1", shortcuts.GetBinding(PdfSelectionAction.LiteralTranslate).ToDisplayString());
        Assert.Equal("Ctrl + 鼠标侧键2", shortcuts.GetBinding(PdfSelectionAction.WhyTranslate).ToDisplayString());
    }

    [Fact]
    public void Normalize_ClearsModifierOnlyAndEscapeKeys()
    {
        var ctrlOnly = new ShortcutBinding(0x11, ctrl: true);
        ctrlOnly.Normalize();
        Assert.False(ctrlOnly.IsBound);
        Assert.Equal("未绑定", ctrlOnly.ToDisplayString());

        var esc = new ShortcutBinding(ShortcutBinding.VkEscape);
        esc.Normalize();
        Assert.False(esc.IsBound);
    }

    [Fact]
    public void FindConflict_DetectsDuplicateOnAnotherActionOnly()
    {
        var shortcuts = new PdfActionShortcutSettings();
        var alt2 = new ShortcutBinding(0x32, alt: true);

        Assert.Equal(PdfSelectionAction.LiteralTranslate, shortcuts.FindConflict(PdfSelectionAction.DictLookup, alt2));
        Assert.Null(shortcuts.FindConflict(PdfSelectionAction.LiteralTranslate, alt2));
        Assert.Null(shortcuts.FindConflict(PdfSelectionAction.DictLookup, ShortcutBinding.Unbound));
    }

    [Fact]
    public void JsonRoundTrip_PreservesCustomAndUnboundShortcuts()
    {
        var original = new AppSettings();
        original.PdfActionShortcuts.SetBinding(PdfSelectionAction.WhyTranslate, new ShortcutBinding(0x51, shift: true)); // Shift + Q
        original.PdfActionShortcuts.SetBinding(PdfSelectionAction.AiWordDeep, ShortcutBinding.Unbound);

        string json = JsonSerializer.Serialize(original, JsonOptions);
        var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);

        Assert.NotNull(loaded);
        loaded!.PdfActionShortcuts.Normalize();
        Assert.Equal("Shift + Q", loaded.PdfActionShortcuts.GetBinding(PdfSelectionAction.WhyTranslate).ToDisplayString());
        Assert.False(loaded.PdfActionShortcuts.GetBinding(PdfSelectionAction.AiWordDeep).IsBound);
        Assert.Equal("Alt + 1", loaded.PdfActionShortcuts.GetBinding(PdfSelectionAction.DictLookup).ToDisplayString());
    }

    [Fact]
    public void LegacyJsonWithoutShortcuts_LoadsDefaultsCleanly()
    {
        var loaded = JsonSerializer.Deserialize<AppSettings>("{\"splitRatio\": 0.6}", JsonOptions);
        Assert.NotNull(loaded);
        loaded!.PdfActionShortcuts.Normalize();
        Assert.Equal("Alt + 2", loaded.PdfActionShortcuts.GetBinding(PdfSelectionAction.LiteralTranslate).ToDisplayString());
        Assert.True(loaded.AutoShowPdfSelectionMenu);

        var silenced = JsonSerializer.Deserialize<AppSettings>("{\"autoShowPdfSelectionMenu\": false}", JsonOptions);
        Assert.NotNull(silenced);
        Assert.False(silenced!.AutoShowPdfSelectionMenu);
    }

    [Fact]
    public void ResetToDefaults_RestoresAllBindings()
    {
        var shortcuts = new PdfActionShortcutSettings();
        foreach (var action in PdfActionShortcutSettings.OrderedActions)
        {
            shortcuts.SetBinding(action, ShortcutBinding.Unbound);
        }

        shortcuts.ResetToDefaults();

        foreach (var action in PdfActionShortcutSettings.OrderedActions)
        {
            Assert.True(shortcuts.GetBinding(action).IsBound);
        }
    }
}

