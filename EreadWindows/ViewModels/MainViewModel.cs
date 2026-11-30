using CommunityToolkit.Mvvm.ComponentModel;
using EreadWindows.Core.Models;

namespace EreadWindows.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    private string _documentTitle = "Eread";

    [ObservableProperty]
    private int _currentPageIndex;

    [ObservableProperty]
    private int _pageCount;

    [ObservableProperty]
    private double _pdfZoomFactor = 1.0;

    [ObservableProperty]
    private int _activeRightTab;

    [ObservableProperty]
    private bool _isThreePaneMode;

    [ObservableProperty]
    private string _statusMessage = "就绪";

    [ObservableProperty]
    private int _dictionaryZoomPercent = 100;

    [ObservableProperty]
    private int _geminiZoomPercent = 100;

    [ObservableProperty]
    private bool _autoPronounceEnabled = true;

    [ObservableProperty]
    private bool _geminiCompactModeEnabled = true;

    [ObservableProperty]
    private AiProviderKind _selectedAiProvider = AiProviderCatalog.DefaultProvider;

    [ObservableProperty]
    private bool _isDarkModeEnabled;

    [ObservableProperty]
    private bool _pdfDarkReadingEnabled;

    [ObservableProperty]
    private GeminiWebStatus _geminiStatus = GeminiWebStatus.Ready;

    public void LoadFromSettings(AppSettings settings)
    {
        ActiveRightTab = settings.ActiveRightTab;
        IsThreePaneMode = settings.IsThreePaneMode;
        PdfZoomFactor = settings.PdfZoomFactor;
        DictionaryZoomPercent = settings.DictionaryZoomPercent;
        GeminiZoomPercent = settings.GeminiZoomPercent;
        AutoPronounceEnabled = settings.AutoPronounceEnabled;
        SelectedAiProvider = AiProviderCatalog.Normalize(settings.SelectedAiProvider);
        GeminiCompactModeEnabled = settings.GeminiCompactModeEnabled;
        IsDarkModeEnabled = settings.IsDarkModeEnabled;
        PdfDarkReadingEnabled = settings.PdfDarkReadingEnabled;
    }
}

