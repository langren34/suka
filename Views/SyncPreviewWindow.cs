using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChatSnippet.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Views;

/// <summary>预览行：把 ChangeItem 包一层，勾选状态可通知界面</summary>
public sealed class SyncPreviewRow : INotifyPropertyChanged
{
    private bool _selected = true;
    private int _no;

    public SyncPreviewRow(int no, FeishuBitable.ChangeItem item)
    {
        _no = no;
        Item = item;
    }

    public FeishuBitable.ChangeItem Item { get; }

    public int No
    {
        get => _no;
        set { _no = value; OnPropertyChanged(); }
    }

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            Item.Selected = value;
            OnPropertyChanged();
            SelectionChanged?.Invoke();
        }
    }

    public string Title => string.IsNullOrWhiteSpace(Item.Title) ? "(无标题)" : Item.Title;
    public string DateText => Item.DateText;
    public string KindText => Item.KindText;
    public string CatText => Item.CatText;

    public System.Windows.Media.Brush KindBackground => Item.Kind switch
    {
        "new" => Brush("#E9F5EC"),
        "update" => Brush("#FBEFDD"),
        _ => Brush("#FCEBEB")
    };

    public System.Windows.Media.Brush KindForeground => Item.Kind switch
    {
        "new" => Brush("#2E7D43"),
        "update" => Brush("#B0721A"),
        _ => Brush("#B23A3A")
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    public Action? SelectionChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
}

/// <summary>
/// 手动同步预览：列出正式表里有、本地还没有（或已更新）的内容，
/// 用户勾选后只把选中的那几条同步到本地。
/// </summary>
public sealed class SyncPreviewWindow : Window
{
    private readonly ObservableCollection<SyncPreviewRow> _rows;
    private readonly CardStore _store;
    private readonly MainWindow _host;
    private readonly Button _syncButton;
    private readonly TextBlock _countText;

    public SyncPreviewWindow(List<FeishuBitable.ChangeItem> items, CardStore store, MainWindow host)
    {
        _store = store;
        _host = host;
        _rows = new ObservableCollection<SyncPreviewRow>(items.Select((it, i) => new SyncPreviewRow(i + 1, it)));

        Title = $"同步预览 - {App.DisplayName}";
        Width = 760;
        Height = 620;
        MinWidth = 640;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = true;
        Background = Brush("#F6F7FA");
        FontFamily = new FontFamily("Microsoft YaHei UI");

        var root = new Grid { Margin = new Thickness(24) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new StackPanel();
        heading.Children.Add(new TextBlock
        {
            Text = "选择要同步到本地的内容", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Brush("#272B38")
        });
        heading.Children.Add(new TextBlock
        {
            Text = "这些是飞书正式表里有、本地还没有（或已改得更晚）的卡片。只同步勾选中的，没勾的原样不动。",
            FontSize = 12,
            Foreground = Brush("#858B9A"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 7, 0, 0)
        });
        root.Children.Add(heading);

        var bar = new DockPanel { Margin = new Thickness(0, 16, 0, 10) };
        _countText = new TextBlock
        {
            FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brush("#5941BC"),
            VerticalAlignment = VerticalAlignment.Center
        };
        bar.Children.Add(_countText);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var all = MakeLinkButton("全选");
        all.Click += (_, _) => SetAll(true);
        var none = MakeLinkButton("全不选");
        none.Margin = new Thickness(14, 0, 0, 0);
        none.Click += (_, _) => SetAll(false);
        var invert = MakeLinkButton("反选");
        invert.Margin = new Thickness(14, 0, 0, 0);
        invert.Click += (_, _) => { foreach (var r in _rows) r.Selected = !r.Selected; };
        tools.Children.Add(all);
        tools.Children.Add(none);
        tools.Children.Add(invert);
        bar.Children.Add(tools);
        bar.SetValue(Grid.RowProperty, 1);
        root.Children.Add(bar);

        var listBorder = new Border
        {
            Background = Brushes.White,
            BorderBrush = Brush("#E5E3EF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(2)
        };
        var list = new ItemsControl { ItemsSource = _rows, Margin = new Thickness(6, 4, 6, 4) };
        list.ItemTemplate = BuildRowTemplate();
        listBorder.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = list
        };
        listBorder.SetValue(Grid.RowProperty, 2);
        root.Children.Add(listBorder);

        var hint = new TextBlock
        {
            Text = "标题、分类、关键词、正文会以正式表为准；本地富文本格式会被纯文本覆盖。删除类条目同步后本地卡片也会删掉。",
            FontSize = 11,
            Foreground = Brush("#858B9A"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 10, 2, 12)
        };
        hint.SetValue(Grid.RowProperty, 3);
        root.Children.Add(hint);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = MakeButton("取消", false);
        cancel.Click += (_, _) => Close();
        actions.Children.Add(cancel);
        _syncButton = MakeButton("同步勾选内容", true);
        _syncButton.Margin = new Thickness(10, 0, 0, 0);
        _syncButton.Click += Sync_Click;
        actions.Children.Add(_syncButton);
        actions.SetValue(Grid.RowProperty, 4);
        root.Children.Add(actions);

        Content = root;

        foreach (var row in _rows) row.SelectionChanged = UpdateCount;
        UpdateCount();
    }

    private static DataTemplate BuildRowTemplate()
    {
        var template = new DataTemplate();
        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.SetValue(Grid.MarginProperty, new Thickness(4, 3, 4, 3));

        foreach (var width in new[] { "34", "54", "*", "170" })
        {
            var col = new FrameworkElementFactory(typeof(ColumnDefinition));
            col.SetValue(ColumnDefinition.WidthProperty,
                width == "*" ? new GridLength(1, GridUnitType.Star) : (GridLength)new GridLengthConverter().ConvertFromString(width)!);
            grid.AppendChild(col);
        }

        // 勾选
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        check.SetValue(Grid.ColumnProperty, 0);
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new System.Windows.Data.Binding(nameof(SyncPreviewRow.Selected)) { Mode = System.Windows.Data.BindingMode.TwoWay });
        grid.AppendChild(check);

        // 序号
        var no = new FrameworkElementFactory(typeof(TextBlock));
        no.SetValue(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SyncPreviewRow.No)));
        no.SetValue(TextBlock.ForegroundProperty, Brush("#9AA0B2"));
        no.SetValue(TextBlock.FontSizeProperty, 12.0);
        no.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        no.SetValue(Grid.ColumnProperty, 1);
        grid.AppendChild(no);

        // 标题 + 类型 + 分类
        var titlePanel = new FrameworkElementFactory(typeof(StackPanel));
        titlePanel.SetValue(Grid.ColumnProperty, 2);
        titlePanel.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 12, 0));

        var titleRow = new FrameworkElementFactory(typeof(StackPanel));
        titleRow.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

        var tag = new FrameworkElementFactory(typeof(Border));
        tag.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        tag.SetValue(Border.PaddingProperty, new Thickness(6, 1, 6, 1));
        tag.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        tag.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        tag.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(SyncPreviewRow.KindBackground)));
        var tagText = new FrameworkElementFactory(typeof(TextBlock));
        tagText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SyncPreviewRow.KindText)));
        tagText.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(SyncPreviewRow.KindForeground)));
        tagText.SetValue(TextBlock.FontSizeProperty, 11.0);
        tag.AppendChild(tagText);
        titleRow.AppendChild(tag);

        var titleText = new FrameworkElementFactory(typeof(TextBlock));
        titleText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SyncPreviewRow.Title)));
        titleText.SetValue(TextBlock.FontSizeProperty, 13.0);
        titleText.SetValue(TextBlock.ForegroundProperty, Brush("#303542"));
        titleText.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        titleText.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        titleRow.AppendChild(titleText);
        titlePanel.AppendChild(titleRow);

        var catText = new FrameworkElementFactory(typeof(TextBlock));
        catText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SyncPreviewRow.CatText)));
        catText.SetValue(TextBlock.FontSizeProperty, 11.0);
        catText.SetValue(TextBlock.ForegroundProperty, Brush("#9AA0B2"));
        catText.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 0, 0));
        titlePanel.AppendChild(catText);
        grid.AppendChild(titlePanel);

        // 日期
        var date = new FrameworkElementFactory(typeof(TextBlock));
        date.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SyncPreviewRow.DateText)));
        date.SetValue(TextBlock.FontSizeProperty, 12.0);
        date.SetValue(TextBlock.ForegroundProperty, Brush("#6B7180"));
        date.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        date.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        date.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        date.SetValue(Grid.ColumnProperty, 3);
        grid.AppendChild(date);

        template.VisualTree = grid;
        return template;
    }

    private void SetAll(bool value)
    {
        foreach (var row in _rows) row.Selected = value;
    }

    private void UpdateCount()
    {
        var picked = _rows.Count(r => r.Selected);
        _countText.Text = $"共 {_rows.Count} 条待同步，已勾选 {picked} 条";
        _syncButton.IsEnabled = picked > 0;
        _syncButton.Content = picked > 0 ? $"同步勾选内容（{picked}）" : "同步勾选内容";
    }

    private void Sync_Click(object sender, RoutedEventArgs e)
    {
        var picked = _rows.Where(r => r.Selected).Select(r => r.Item).ToList();
        if (picked.Count == 0) return;
        _syncButton.IsEnabled = false;
        _syncButton.Content = "正在同步…";
        try
        {
            var (created, updated, removed) = FeishuBitable.Apply(_store, picked);
            _host.RefreshCards();
            App.Log($"飞书手动同步（勾选 {picked.Count} 条）：新增 {created}、更新 {updated}、删除 {removed}");
            MessageBox.Show(this, $"同步完成。\n\n新增：{created} 张\n更新：{updated} 张\n删除：{removed} 张",
                "同步结果", MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
        }
        catch (Exception ex)
        {
            App.Log("飞书手动同步失败：" + ex);
            MessageBox.Show(this, "同步失败：" + ex.Message, "同步失败", MessageBoxButton.OK, MessageBoxImage.Error);
            _syncButton.Content = "重试";
            _syncButton.IsEnabled = true;
        }
    }

    private static Button MakeLinkButton(string text)
    {
        var button = new Button
        {
            Content = text,
            FontSize = 12,
            Foreground = Brush("#6551C5"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 0, 2, 0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        return button;
    }

    private static Button MakeButton(string text, bool primary)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(18, 9, 18, 9),
            Background = primary ? Brush("#7657E8") : Brushes.White,
            Foreground = primary ? Brushes.White : Brush("#6551C5"),
            BorderBrush = primary ? Brush("#7657E8") : Brush("#D8D2EB"),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        button.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        return button;
    }

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
}
