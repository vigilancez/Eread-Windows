using EreadWindows.Core.Models;
using Xunit;

namespace EreadWindows.Tests;

public class WorkspaceLayoutHelperTests
{
    [Fact]
    public void NormalizePaneOrder_FillsMissingAndRemovesDuplicates()
    {
        var normalized = WorkspaceLayoutHelper.NormalizePaneOrder(
            [WorkspacePaneKind.Gemini, WorkspacePaneKind.Gemini]);

        Assert.Equal(
            [WorkspacePaneKind.Gemini, WorkspacePaneKind.Pdf, WorkspacePaneKind.Dictionary],
            normalized);
    }

    [Fact]
    public void NormalizePaneOrder_NullFallsBackToDefault()
    {
        var normalized = WorkspaceLayoutHelper.NormalizePaneOrder(null);
        Assert.Equal(
            [WorkspacePaneKind.Pdf, WorkspacePaneKind.Dictionary, WorkspacePaneKind.Gemini],
            normalized);
    }

    [Fact]
    public void ReorderPane_DragGeminiToLeftPlacesPdfInMiddleAndDictOnRight()
    {
        var initial = new[]
        {
            WorkspacePaneKind.Pdf,
            WorkspacePaneKind.Dictionary,
            WorkspacePaneKind.Gemini
        };

        var reordered = WorkspaceLayoutHelper.ReorderPane(initial, sourceIndex: 2, targetIndex: 0);

        Assert.Equal(
            [WorkspacePaneKind.Gemini, WorkspacePaneKind.Pdf, WorkspacePaneKind.Dictionary],
            reordered);
    }

    [Fact]
    public void ReorderPane_DragPdfToRightShiftsOthersLeft()
    {
        var initial = new[]
        {
            WorkspacePaneKind.Pdf,
            WorkspacePaneKind.Dictionary,
            WorkspacePaneKind.Gemini
        };

        var reordered = WorkspaceLayoutHelper.ReorderPane(initial, sourceIndex: 0, targetIndex: 2);

        Assert.Equal(
            [WorkspacePaneKind.Dictionary, WorkspacePaneKind.Gemini, WorkspacePaneKind.Pdf],
            reordered);
    }

    [Fact]
    public void NormalizeThreePaneWeights_ClampsAndSumsToOne()
    {
        var (pdf, dict, gemini) = WorkspaceLayoutHelper.NormalizeThreePaneWeights(0.95, 0.02, 0.03);

        Assert.InRange(pdf, WorkspaceLayoutHelper.MinPaneWeight, WorkspaceLayoutHelper.MaxPaneWeight);
        Assert.InRange(dict, WorkspaceLayoutHelper.MinPaneWeight, WorkspaceLayoutHelper.MaxPaneWeight);
        Assert.InRange(gemini, WorkspaceLayoutHelper.MinPaneWeight, WorkspaceLayoutHelper.MaxPaneWeight);
        Assert.Equal(1.0, pdf + dict + gemini, precision: 6);
    }

    [Fact]
    public void NormalizeThreePaneWeights_InvalidValuesFallbackToDefaults()
    {
        var (pdf, dict, gemini) = WorkspaceLayoutHelper.NormalizeThreePaneWeights(double.NaN, -1, 0);

        Assert.Equal(WorkspaceLayoutHelper.DefaultThreePanePdfWeight, pdf);
        Assert.Equal(WorkspaceLayoutHelper.DefaultThreePaneDictWeight, dict);
        Assert.Equal(WorkspaceLayoutHelper.DefaultThreePaneGeminiWeight, gemini);
    }

    [Fact]
    public void AppSettings_DefaultThreePanePropertiesAreValid()
    {
        var settings = new AppSettings();
        Assert.False(settings.IsThreePaneMode);
        Assert.False(settings.IsPdfOnRightInTwoPane);
        Assert.Equal(
            [WorkspacePaneKind.Pdf, WorkspacePaneKind.Dictionary, WorkspacePaneKind.Gemini],
            settings.PaneOrder);
        Assert.Equal(1.0, settings.ThreePanePdfWeight + settings.ThreePaneDictWeight + settings.ThreePaneGeminiWeight, precision: 6);
    }
}

