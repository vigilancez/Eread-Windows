using System.Diagnostics;
using System.Text.Json;
using EreadWindows.Core.Models;

namespace EreadWindows.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _settingsPath;
    private readonly object _lock = new();
    private CancellationTokenSource? _saveDebounceCts;

    public AppSettings Current { get; private set; } = new();
    public string SettingsDirectory => Path.GetDirectoryName(_settingsPath) ?? AppContext.BaseDirectory;

    public SettingsService(string settingsPath)
    {
        _settingsPath = settingsPath;
    }

    public AppSettings Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_settingsPath))
                {
                    var json = File.ReadAllText(_settingsPath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (loaded is not null)
                    {
                        Normalize(loaded);
                        Current = loaded;
                        return Current;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SettingsService] Load failed, using defaults: {ex.Message}");
            }

            Current = new AppSettings();
            return Current;
        }
    }

    public void Update(Action<AppSettings> mutator, bool immediate = false)
    {
        lock (_lock)
        {
            mutator(Current);
            Normalize(Current);
        }

        if (immediate)
        {
            FlushSave();
        }
        else
        {
            ScheduleDebouncedSave();
        }
    }

    public void ScheduleDebouncedSave()
    {
        CancellationToken token;
        lock (_lock)
        {
            _saveDebounceCts?.Cancel();
            _saveDebounceCts?.Dispose();
            _saveDebounceCts = new CancellationTokenSource();
            token = _saveDebounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    FlushSave();
                }
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer save request
            }
        }, CancellationToken.None);
    }

    public void FlushSave()
    {
        lock (_lock)
        {
            _saveDebounceCts?.Cancel();
            _saveDebounceCts?.Dispose();
            _saveDebounceCts = null;

            try
            {
                var dir = Path.GetDirectoryName(_settingsPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var json = JsonSerializer.Serialize(Current, JsonOptions);
                var tmpPath = _settingsPath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, _settingsPath, overwrite: true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SettingsService] Save failed: {ex.Message}");
            }
        }
    }

    private static void Normalize(AppSettings s)
    {
        s.WindowWidth = Math.Clamp(s.WindowWidth, 720, 7680);
        s.WindowHeight = Math.Clamp(s.WindowHeight, 500, 4320);
        if (s.HistoryWindowWidth.HasValue)
        {
            s.HistoryWindowWidth = Math.Clamp(s.HistoryWindowWidth.Value, 360, 4096);
        }
        if (s.HistoryWindowHeight.HasValue)
        {
            s.HistoryWindowHeight = Math.Clamp(s.HistoryWindowHeight.Value, 320, 4096);
        }
        s.SplitRatio = Math.Clamp(s.SplitRatio, 0.25, 0.80);
        s.ActiveRightTab = s.ActiveRightTab == 1 ? 1 : 0;
        s.PaneOrder = WorkspaceLayoutHelper.NormalizePaneOrder(s.PaneOrder);
        var (pdfW, dictW, geminiW) = WorkspaceLayoutHelper.NormalizeThreePaneWeights(
            s.ThreePanePdfWeight,
            s.ThreePaneDictWeight,
            s.ThreePaneGeminiWeight);
        s.ThreePanePdfWeight = pdfW;
        s.ThreePaneDictWeight = dictW;
        s.ThreePaneGeminiWeight = geminiW;
        s.LastPdfPageIndex = Math.Max(0, s.LastPdfPageIndex);
        s.PdfZoomFactor = Math.Clamp(s.PdfZoomFactor, 0.50, 3.00);
        s.LastReflowableChapterIndex = Math.Max(0, s.LastReflowableChapterIndex);
        s.LastReflowableScrollRatio = Math.Clamp(s.LastReflowableScrollRatio, 0.0, 1.0);
        s.ReflowableZoomPercent = Math.Clamp(s.ReflowableZoomPercent, 60, 220);
        s.OpenTabs ??= new List<EreadWindows.Core.Documents.PersistedReaderTab>();
        foreach (var tab in s.OpenTabs)
        {
            if (tab is null) continue;
            tab.PositionIndex = Math.Max(0, tab.PositionIndex);
            tab.ScrollRatio = Math.Clamp(tab.ScrollRatio, 0.0, 1.0);
        }
        s.DictionaryZoomPercent = Math.Clamp(s.DictionaryZoomPercent, 50, 150);
        s.GeminiZoomPercent = Math.Clamp(s.GeminiZoomPercent, 50, 150);
        s.SelectedAiProvider = AiProviderCatalog.Normalize(s.SelectedAiProvider);
        s.FloatingButtonRelX = Math.Clamp(s.FloatingButtonRelX, 0.0, 1.0);
        s.FloatingButtonRelY = Math.Clamp(s.FloatingButtonRelY, 0.0, 1.0);
        s.DictionaryFolders ??= new List<string>();
        s.DisabledDictionaryIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        s.DictionaryOrder = NormalizeIdOrder(s.DictionaryOrder);
        s.PdfActionShortcuts ??= new PdfActionShortcutSettings();
        s.PdfActionShortcuts.Normalize();
        s.AiPrompts ??= new AiPromptSettings();
        s.AiPrompts.Normalize();
    }

    private static List<string> NormalizeIdOrder(List<string>? raw)
    {
        var result = new List<string>();
        if (raw is null) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in raw)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                string trimmed = id.Trim();
                if (seen.Add(trimmed))
                {
                    result.Add(trimmed);
                }
            }
        }
        return result;
    }
}

