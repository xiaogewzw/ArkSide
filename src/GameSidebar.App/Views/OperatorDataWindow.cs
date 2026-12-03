using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using GameSidebar.App.Storage;

namespace GameSidebar.App.Views;

public sealed class OperatorDataWindow : Window
{
    private readonly OperatorCatalogStore _store;
    private readonly Action _reloadCatalog;
    private readonly TextBlock _activeFile = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _updatedAt = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _files = new()
    {
        MinHeight = 104,
        ItemTemplate = new FuncDataTemplate<string>((name, _) =>
        {
            var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(label, name);
            return label;
        })
    };
    private string? _selectedFileName;
    private bool _refreshingSelection;

    public OperatorDataWindow(OperatorCatalogStore store, Action reloadCatalog)
    {
        _store = store;
        _reloadCatalog = reloadCatalog;
        Title = "更换数据";
        Icon = AppIcon.Load();
        Width = 460; Height = 365;
        MinWidth = 380; MinHeight = 345;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var openFolder = new Button { Content = "打开数据目录" };
        var refresh = new Button { Content = "刷新列表" };
        var restore = new Button { Content = "恢复默认" };
        var intro = new StackPanel { Spacing = 8, Children =
        {
            _activeFile, _updatedAt,
            new TextBlock { Text = "选中文件后立即校验并切换。把自定义 JSON 复制到数据目录即可选择。", TextWrapping = TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { openFolder, refresh } }
        } };
        var footer = new StackPanel { Spacing = 8, Children =
        {
            _status, restore
        } };
        var content = new Grid { Margin = new Thickness(16), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 10,
            Children = { intro, _files, footer } };
        Grid.SetRow(_files, 1);
        Grid.SetRow(footer, 2);
        Content = content;

        Opened += (_, _) => Refresh();
        Activated += (_, _) => Refresh();
        _files.SelectionChanged += (_, _) =>
        {
            if (!_refreshingSelection && _files.SelectedItem is string name)
                ApplyChange(() => _store.SelectCatalog(name), $"已切换到 {name}。");
        };
        refresh.Click += (_, _) =>
        {
            _status.Text = "";
            Refresh();
        };
        openFolder.Click += async (_, _) =>
        {
            try
            {
                var folder = _store.EnsureImportDirectory();
                if (!await Launcher.LaunchDirectoryInfoAsync(folder))
                    _status.Text = $"请手动打开目录：{folder.FullName}";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _status.Text = $"无法打开数据目录：{e.Message}";
            }
        };
        restore.Click += (_, _) => ApplyChange(_store.RestoreDefault, "已恢复自动选择最新内置数据。");
    }

    private void Refresh()
    {
        _selectedFileName = null;
        try
        {
            _selectedFileName = _store.SelectedFileName;
            ShowCatalog(_store.Load());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _activeFile.Text = _selectedFileName is { } name ? $"无法读取 {name}" : "当前干员数据无法读取";
            _updatedAt.Text = "";
        }

        try { SyncListSelection(_store.ListImportFiles()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SyncListSelection([]);
            _status.Text = $"无法读取导入目录：{e.Message}";
        }
    }

    private void ApplyChange(Func<OperatorCatalog> change, string message)
    {
        try
        {
            ShowCatalog(change());
            _reloadCatalog();
            _status.Text = message;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _status.Text = $"无法更新干员数据：{e.Message}";
        }
        SyncListSelection();
    }

    private void SyncListSelection(IReadOnlyList<string>? files = null)
    {
        _refreshingSelection = true;
        try
        {
            if (files is not null && (_files.ItemsSource is not IEnumerable<string> previous || !previous.SequenceEqual(files)))
                _files.ItemsSource = files;
            _files.SelectedItem = _selectedFileName;
        }
        finally { _refreshingSelection = false; }
    }

    private void ShowCatalog(OperatorCatalog catalog)
    {
        var name = Path.GetFileName(catalog.FilePath);
        _selectedFileName = catalog.IsDefault ? null : name;
        _activeFile.Text = catalog.IsDefault ? $"自动选择 {name}" : $"当前选择 {name}";
        _updatedAt.Text = catalog.UpdatedAt is { } date ? $"当前数据更新于 {date}" : "当前数据未标注更新时间";
    }
}
