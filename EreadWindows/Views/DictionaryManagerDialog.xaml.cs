using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EreadWindows.Core.Dict;
using EreadWindows.Core.Models;
using EreadWindows.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace EreadWindows.Views;

public sealed partial class DictionaryManagerItem : ObservableObject
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string MetaSummary { get; init; }
    public required string RelativePath { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OrderLabel))]
    private int _orderNumber;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ItemOpacity))]
    private bool _enabled;

    [ObservableProperty]
    private bool _canMoveUp;

    [ObservableProperty]
    private bool _canMoveDown;

    public string OrderLabel => OrderNumber.ToString(CultureInfo.InvariantCulture);
    public double ItemOpacity => Enabled ? 1.0 : 0.55;
}

public sealed partial class DictionaryManagerDialog : ContentDialog
{
    private readonly IntPtr _hwnd;
    private readonly SettingsService _settingsService;
    private readonly DictionaryRepository _repository;
    private readonly bool _isDarkMode;
    private readonly ObservableCollection<DictionaryManagerItem> _dictItems = new();
    private List<string> _lastCommittedOrder = new();
    private bool _suppressToggleEvents;

    public event Action<IReadOnlyList<LoadedDictionaryInfo>>? DictionariesUpdated;

    public DictionaryManagerDialog(
        IntPtr hwnd,
        SettingsService settingsService,
        DictionaryRepository repository,
        bool isDarkMode = false)
    {
        _hwnd = hwnd;
        _settingsService = settingsService;
        _repository = repository;
        _isDarkMode = isDarkMode;
        InitializeComponent();
        RequestedTheme = isDarkMode ? ElementTheme.Dark : ElementTheme.Light;
        DictionariesListView.ItemsSource = _dictItems;
        RefreshUi();
    }

    private void RefreshUi()
    {
        RebuildFoldersUi();
        RebuildDictionariesUi(_repository.GetLoadedDictionaries());
    }

    private void RebuildFoldersUi()
    {
        FoldersListPanel.Children.Clear();
        var folders = _settingsService.Current.DictionaryFolders;
        if (folders.Count == 0)
        {
            FoldersListPanel.Children.Add(new TextBlock
            {
                Text = "尚未添加任何本地词典目录。点击右上角「添加目录」选择存放 .mdx / .mdd 的文件夹。",
                FontSize = 12,
                Foreground = ThemeHelper.TextSecondaryBrush(_isDarkMode),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (var folder in folders.ToList())
        {
            string pathCopy = folder;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var pathText = new TextBlock
            {
                Text = pathCopy,
                FontSize = 12,
                Foreground = ThemeHelper.TextPrimaryBrush(_isDarkMode),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(pathText, 0);

            var removeBtn = new Button
            {
                Content = "移除",
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2)
            };
            removeBtn.Click += async (_, _) => await RemoveFolderAsync(pathCopy);
            Grid.SetColumn(removeBtn, 1);

            row.Children.Add(pathText);
            row.Children.Add(removeBtn);
            FoldersListPanel.Children.Add(row);
        }
    }

    private void RebuildDictionariesUi(IReadOnlyList<LoadedDictionaryInfo> dicts)
    {
        DictCountHeader.Text = $"已加载词典 ({dicts.Count})";
        _suppressToggleEvents = true;
        try
        {
            _dictItems.Clear();
            for (int i = 0; i < dicts.Count; i++)
            {
                var info = dicts[i];
                var tags = new List<string>
                {
                    $"{info.EntryCount:N0} 词条",
                    FormatBytes(info.FileSizeBytes)
                };
                if (info.HasMdd) tags.Add("MDD");
                if (info.HasExternalCss) tags.Add("CSS");

                _dictItems.Add(new DictionaryManagerItem
                {
                    Id = info.Id,
                    Title = info.Title,
                    MetaSummary = string.Join(" · ", tags),
                    RelativePath = info.RelativePath,
                    OrderNumber = i + 1,
                    Enabled = info.Enabled,
                    CanMoveUp = i > 0,
                    CanMoveDown = i < dicts.Count - 1
                });
            }
        }
        finally
        {
            _suppressToggleEvents = false;
        }

        _lastCommittedOrder = _dictItems.Select(x => x.Id).ToList();
        bool hasDicts = dicts.Count > 0;
        EmptyDictsHintText.Visibility = hasDicts ? Visibility.Collapsed : Visibility.Visible;
        DictionariesListView.Visibility = hasDicts ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshOrderBadges()
    {
        for (int i = 0; i < _dictItems.Count; i++)
        {
            _dictItems[i].OrderNumber = i + 1;
            _dictItems[i].CanMoveUp = i > 0;
            _dictItems[i].CanMoveDown = i < _dictItems.Count - 1;
        }
    }

    private async Task CommitDictionaryOrderAsync()
    {
        RefreshOrderBadges();
        var currentOrder = _dictItems.Select(x => x.Id).ToList();
        if (currentOrder.SequenceEqual(_lastCommittedOrder, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        _lastCommittedOrder = currentOrder;
        var updated = await _repository.SetDictionaryOrderAsync(currentOrder);
        _settingsService.Update(s => s.DictionaryOrder = new List<string>(currentOrder), immediate: true);
        DictionariesUpdated?.Invoke(updated);
    }

    private async void DictionariesListView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        await CommitDictionaryOrderAsync();
    }

    private async void MoveUpButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string dictId }) return;
        int idx = FindItemIndex(dictId);
        if (idx <= 0) return;

        _suppressToggleEvents = true;
        try
        {
            _dictItems.Move(idx, idx - 1);
        }
        finally
        {
            _suppressToggleEvents = false;
        }
        await CommitDictionaryOrderAsync();
    }

    private async void MoveDownButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string dictId }) return;
        int idx = FindItemIndex(dictId);
        if (idx < 0 || idx >= _dictItems.Count - 1) return;

        _suppressToggleEvents = true;
        try
        {
            _dictItems.Move(idx, idx + 1);
        }
        finally
        {
            _suppressToggleEvents = false;
        }
        await CommitDictionaryOrderAsync();
    }

    private async void DictToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents) return;
        if (sender is not ToggleSwitch { Tag: string dictId } toggle) return;

        int idx = FindItemIndex(dictId);
        if (idx < 0) return;

        var item = _dictItems[idx];
        bool isOn = toggle.IsOn;
        if (item.Enabled == isOn) return;

        item.Enabled = isOn;
        var updated = await _repository.SetDictionaryEnabledAsync(dictId, isOn);
        _settingsService.Update(s =>
        {
            if (isOn) s.DisabledDictionaryIds.Remove(dictId);
            else s.DisabledDictionaryIds.Add(dictId);
        });
        DictionariesUpdated?.Invoke(updated);
    }

    private int FindItemIndex(string dictId)
    {
        for (int i = 0; i < _dictItems.Count; i++)
        {
            if (_dictItems[i].Id.Equals(dictId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private async void AddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder
        };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, _hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        string path = folder.Path;
        _settingsService.Update(s =>
        {
            if (!s.DictionaryFolders.Any(f => f.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                s.DictionaryFolders.Add(path);
            }
        }, immediate: true);

        await RescanAndRefreshAsync();
    }

    private async Task RemoveFolderAsync(string path)
    {
        _settingsService.Update(s =>
        {
            s.DictionaryFolders.RemoveAll(f => f.Equals(path, StringComparison.OrdinalIgnoreCase));
        }, immediate: true);

        await RescanAndRefreshAsync();
    }

    private async void RescanButton_Click(object sender, RoutedEventArgs e)
    {
        await RescanAndRefreshAsync();
    }

    private async Task RescanAndRefreshAsync()
    {
        AddFolderButton.IsEnabled = false;
        RescanButton.IsEnabled = false;
        BusyBar.Visibility = Visibility.Visible;

        try
        {
            var s = _settingsService.Current;
            var updated = await _repository.ConfigureAndScanAsync(
                s.DictionaryFolders,
                s.DisabledDictionaryIds,
                s.DictionaryOrder);
            RebuildFoldersUi();
            RebuildDictionariesUi(updated);
            DictionariesUpdated?.Invoke(updated);
        }
        finally
        {
            BusyBar.Visibility = Visibility.Collapsed;
            AddFolderButton.IsEnabled = true;
            RescanButton.IsEnabled = true;
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024L)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", bytes / (1024.0 * 1024.0));
        }
        if (bytes >= 1024L)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0} KB", bytes / 1024.0);
        }
        return $"{bytes} B";
    }
}
