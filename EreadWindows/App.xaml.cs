using System.Diagnostics;
using System.Reflection;
using EreadWindows.Core.Diagnostics;
using EreadWindows.Core.Dict;
using EreadWindows.Services;
using EreadWindows.Views;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;

namespace EreadWindows;

public partial class App : Application
{
    public static App CurrentApp => (App)Current;

    public SettingsService SettingsService { get; }
    public LocalDictServer LocalDictServer { get; }
    public DictionaryRepository DictionaryRepository { get; }
    public LookupHistoryStore LookupHistoryStore { get; }
    public MainWindow? MainWindow { get; private set; }

    private Task<CoreWebView2Environment>? _sharedWebViewEnvTask;
    private readonly object _webViewEnvLock = new();
    private int _shutdownStarted;

    public static string AppDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Eread");

    private static string LegacyAppDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EreadWindows");

    public static string LogsDirectory { get; } = Path.Combine(AppDataDirectory, "logs");

    public static string CrashLogPath { get; } = Path.Combine(LogsDirectory, "crash.log");

    public static string WebView2UserDataFolder { get; } = Path.Combine(AppDataDirectory, "WebView2Data");

    public static string AppVersion { get; } = ResolveAppVersion();

    private static string ResolveAppVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            int plusIndex = infoVer.IndexOf('+');
            return plusIndex > 0 ? infoVer[..plusIndex] : infoVer;
        }

        var ver = asm.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "1.0.0";
    }

    public App()
    {
        MigrateLegacyAppDataIfNeeded();
        Directory.CreateDirectory(AppDataDirectory);
        SettingsService = new SettingsService(Path.Combine(AppDataDirectory, "settings.json"));
        SettingsService.Load();

        // Sync root Application.RequestedTheme with persisted setting BEFORE XAML/Window creation
        // so WinUI 3 controls never inherit a mismatched Windows OS theme (e.g. white text on light chrome).
        try
        {
            RequestedTheme = SettingsService.Current.IsDarkModeEnabled
                ? ApplicationTheme.Dark
                : ApplicationTheme.Light;
        }
        catch
        {
        }

        InitializeComponent();

        LocalDictServer = new LocalDictServer();
        DictionaryRepository = new DictionaryRepository();
        LookupHistoryStore = new LookupHistoryStore(Path.Combine(AppDataDirectory, "lookup_history.json"));
        LookupHistoryStore.Load();

        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Debug.WriteLine($"[EreadWindows] AppDomain unhandled exception: {args.ExceptionObject}");
            CrashLogger.Log(CrashLogPath, "AppDomain.UnhandledException", args.ExceptionObject, AppVersion);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Debug.WriteLine($"[EreadWindows] Unobserved task exception: {args.Exception}");
            CrashLogger.Log(CrashLogPath, "TaskScheduler.UnobservedTaskException", args.Exception, AppVersion);
            args.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        SettingsService.Load();

        // Start embedded loopback Kestrel server (http://127.0.0.1:0) and connect DictionaryRepository
        try
        {
            LocalDictServer.StartAsync().GetAwaiter().GetResult();
            DictionaryRepository.BaseUrl = LocalDictServer.BaseUrl;
            LocalDictServer.ConfigureHandlers(
                lookupHandler: (q, dark) => DictionaryRepository.LookupAsync(q, dark),
                resourceHandler: (dictId, path) => DictionaryRepository.ResolveResource(dictId, path));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[EreadWindows] Failed to start LocalDictServer: {ex}");
            CrashLogger.Log(CrashLogPath, "LocalDictServer.StartAsync", ex, AppVersion);
        }

        MainWindow = new MainWindow(SettingsService, LocalDictServer, DictionaryRepository, LookupHistoryStore);
        MainWindow.Closed += async (_, _) => await ShutdownServicesAsync();
        MainWindow.Activate();
    }

    /// <summary>
    /// Creates or returns the shared persistent CoreWebView2Environment so both WebView2 panes
    /// share %LocalAppData%\Eread\WebView2Data and AI sign-in state persists across restarts.
    /// </summary>
    public Task<CoreWebView2Environment> GetSharedWebView2EnvironmentAsync()
    {
        lock (_webViewEnvLock)
        {
            if (_sharedWebViewEnvTask is null || _sharedWebViewEnvTask.IsFaulted)
            {
                Directory.CreateDirectory(WebView2UserDataFolder);
                var options = new CoreWebView2EnvironmentOptions
                {
                    AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required"
                };
                _sharedWebViewEnvTask = CoreWebView2Environment.CreateWithOptionsAsync(
                    null,
                    WebView2UserDataFolder,
                    options).AsTask();
            }

            return _sharedWebViewEnvTask;
        }
    }

    private static void MigrateLegacyAppDataIfNeeded()
    {
        try
        {
            if (Directory.Exists(AppDataDirectory) || !Directory.Exists(LegacyAppDataDirectory))
            {
                return;
            }

            try
            {
                Directory.Move(LegacyAppDataDirectory, AppDataDirectory);
                return;
            }
            catch (Exception moveEx)
            {
                Debug.WriteLine($"[Eread] Direct move of legacy AppData failed, copying core files: {moveEx.Message}");
            }

            Directory.CreateDirectory(AppDataDirectory);
            foreach (var fileName in new[] { "settings.json", "lookup_history.json" })
            {
                string src = Path.Combine(LegacyAppDataDirectory, fileName);
                string dst = Path.Combine(AppDataDirectory, fileName);
                if (File.Exists(src) && !File.Exists(dst))
                {
                    File.Copy(src, dst, overwrite: false);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Eread] Legacy AppData migration skipped: {ex.Message}");
        }
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Debug.WriteLine($"[EreadWindows] Xaml unhandled exception: {e.Exception}");
        CrashLogger.Log(CrashLogPath, "Xaml.UnhandledException", e.Exception, AppVersion);
        e.Handled = true;
    }

    private async Task ShutdownServicesAsync()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
        {
            return;
        }

        try
        {
            SettingsService.FlushSave();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[EreadWindows] Failed to flush settings: {ex}");
        }

        try
        {
            LookupHistoryStore.FlushSave();
            LookupHistoryStore.Dispose();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[EreadWindows] Failed to flush lookup history: {ex}");
        }

        try
        {
            await LocalDictServer.DisposeAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[EreadWindows] Failed to stop LocalDictServer: {ex}");
        }

        try
        {
            DictionaryRepository.Dispose();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[EreadWindows] Failed to dispose DictionaryRepository: {ex}");
        }
    }
}
