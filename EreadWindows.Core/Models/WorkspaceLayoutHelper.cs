namespace EreadWindows.Core.Models;

/// <summary>
/// Pure helper methods for validating, normalizing, and reordering workspace panes
/// and three-pane width weights.
/// </summary>
public static class WorkspaceLayoutHelper
{
    public const double DefaultThreePanePdfWeight = 0.44;
    public const double DefaultThreePaneDictWeight = 0.28;
    public const double DefaultThreePaneGeminiWeight = 0.28;
    public const double MinPaneWeight = 0.14;
    public const double MaxPaneWeight = 0.72;

    public static readonly WorkspacePaneKind[] DefaultPaneOrder =
    [
        WorkspacePaneKind.Pdf,
        WorkspacePaneKind.Dictionary,
        WorkspacePaneKind.Gemini
    ];

    /// <summary>
    /// Ensures <paramref name="order"/> contains each of Pdf, Dictionary, and Gemini exactly once.
    /// </summary>
    public static List<WorkspacePaneKind> NormalizePaneOrder(IList<WorkspacePaneKind>? order)
    {
        var result = new List<WorkspacePaneKind>(3);
        if (order is not null)
        {
            foreach (var pane in order)
            {
                if (Enum.IsDefined(pane) && !result.Contains(pane))
                {
                    result.Add(pane);
                }
            }
        }

        foreach (var fallback in DefaultPaneOrder)
        {
            if (!result.Contains(fallback))
            {
                result.Add(fallback);
            }
        }

        return result;
    }

    /// <summary>
    /// Clamps and normalizes the 3 pane weights so each is within valid bounds and their sum equals 1.0.
    /// </summary>
    public static (double Pdf, double Dict, double Gemini) NormalizeThreePaneWeights(
        double pdf,
        double dict,
        double gemini)
    {
        if (double.IsNaN(pdf) || double.IsInfinity(pdf) || pdf <= 0 ||
            double.IsNaN(dict) || double.IsInfinity(dict) || dict <= 0 ||
            double.IsNaN(gemini) || double.IsInfinity(gemini) || gemini <= 0)
        {
            return (DefaultThreePanePdfWeight, DefaultThreePaneDictWeight, DefaultThreePaneGeminiWeight);
        }

        double sum = pdf + dict + gemini;
        if (sum <= 1e-6)
        {
            return (DefaultThreePanePdfWeight, DefaultThreePaneDictWeight, DefaultThreePaneGeminiWeight);
        }

        double p = pdf / sum;
        double d = dict / sum;
        double g = gemini / sum;

        // Enforce minimum and maximum bounds while keeping sum == 1.0
        double[] values = [p, d, g];
        for (int iter = 0; iter < 4; iter++)
        {
            for (int i = 0; i < 3; i++)
            {
                values[i] = Math.Clamp(values[i], MinPaneWeight, MaxPaneWeight);
            }

            double currentSum = values[0] + values[1] + values[2];
            double diff = 1.0 - currentSum;
            if (Math.Abs(diff) < 1e-9) break;

            // Distribute remaining delta across non-clamped entries
            var adjustable = new List<int>(3);
            for (int i = 0; i < 3; i++)
            {
                if ((diff > 0 && values[i] < MaxPaneWeight - 1e-6) ||
                    (diff < 0 && values[i] > MinPaneWeight + 1e-6))
                {
                    adjustable.Add(i);
                }
            }

            if (adjustable.Count == 0) break;
            double share = diff / adjustable.Count;
            foreach (int idx in adjustable)
            {
                values[idx] = Math.Clamp(values[idx] + share, MinPaneWeight, MaxPaneWeight);
            }
        }

        double finalSum = values[0] + values[1] + values[2];
        return (values[0] / finalSum, values[1] / finalSum, values[2] / finalSum);
    }

    /// <summary>
    /// Moves the pane at <paramref name="sourceIndex"/> to <paramref name="targetIndex"/>
    /// by removing and reinserting (shifting intermediate panes smoothly).
    /// </summary>
    public static List<WorkspacePaneKind> ReorderPane(
        IReadOnlyList<WorkspacePaneKind> currentOrder,
        int sourceIndex,
        int targetIndex)
    {
        var list = NormalizePaneOrder(currentOrder.ToList());
        if (sourceIndex < 0 || sourceIndex >= list.Count ||
            targetIndex < 0 || targetIndex >= list.Count ||
            sourceIndex == targetIndex)
        {
            return list;
        }

        var item = list[sourceIndex];
        list.RemoveAt(sourceIndex);
        list.Insert(targetIndex, item);
        return list;
    }

    public static double GetWeight(AppSettings settings, WorkspacePaneKind pane) => pane switch
    {
        WorkspacePaneKind.Pdf => settings.ThreePanePdfWeight,
        WorkspacePaneKind.Dictionary => settings.ThreePaneDictWeight,
        WorkspacePaneKind.Gemini => settings.ThreePaneGeminiWeight,
        _ => DefaultThreePaneDictWeight
    };

    public static void SetWeight(AppSettings settings, WorkspacePaneKind pane, double weight)
    {
        switch (pane)
        {
            case WorkspacePaneKind.Pdf:
                settings.ThreePanePdfWeight = weight;
                break;
            case WorkspacePaneKind.Dictionary:
                settings.ThreePaneDictWeight = weight;
                break;
            case WorkspacePaneKind.Gemini:
                settings.ThreePaneGeminiWeight = weight;
                break;
        }
    }
}

