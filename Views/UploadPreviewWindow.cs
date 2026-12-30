using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChatSnippet.Services;
using Brushes = System.Windows.Media.Brushes;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Views;

/// <summary>上传清单里的一行：把 FeishuBitable.UploadItem 包一层，勾选状态能通知界面刷新计数</summary>
public sealed class UploadPreviewRow : INotifyPropertyChanged
{
    private bool _selected = true;

    public UploadPreviewRow(int no, FeishuBitable.UploadItem item)
    {
        No = no;
        Item = item;
        Item.Selected = true;   // 默认全选，用户自己取消
    }

    public FeishuBitable.UploadItem Item { get; }
    public int No { get; private set; }

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            Item.Selected = value;
            OnPropertyChanged(nameof(Selected));
            SelectionChanged?.Invoke();
        }
    }

    public string Title => string.IsNullOrWhiteSpace(Item.Card.Title) ? "(无标题)" : Item.Card.Title;
    public string ActionText => Item.ActionText;

    public string CatText
    {
        get
        {
            var c = Item.Card;
            var parts = new[] { c.Cat1, c.Cat2, c.Cat3 }
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToArray();
            var cat = parts.Length > 0 ? string.Join(" / ", parts) : "未分类";
            return Item.IsNew ? cat : cat + " · 覆盖表里同一行";
        }
    }

    public string DateText => Item.IsNew ? "本地新建" : "本地 " + Item.Card.UpdatedAt.ToString("MM-dd HH:mm");

    public Brush ActionBackground => Item.IsNew ? Brush("#E9F5EC") : Brush("#FBEFDD");
    public Brush ActionForeground => Item.IsNew ? Brush("#2E7D43") : Brush("#B0721A");

    public event PropertyChangedEventHandler? PropertyChanged;
    public Action? SelectionChanged;

    private void OnPropertyChanged(string name)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
}

/// <summary>
/// 批量上传预览（v1.2.72）：点面板的上传按钮先列出「哪些要上传」，默认全选、可单选取消，
/// 点确认才真正写入。每行标明这张卡算新建一行还是覆盖表里那一行。
/// </summary>
public sealed class UploadPreviewWindow : Window
{
    private readonly ObservableCollection<UploadPreviewRow> _rows;
    private readonly Button _uploadButton;
    private readonly TextBlock _countText;

    public UploadPreviewWindow(List<FeishuBitable.UploadItem> items)
    {
        _rows = new ObservableCollection<UploadPreviewRow>(items.Select((it, i) => new UploadPreviewRow(i + 1, it)));

        Title = $"批量上传 - {App.DisplayName}";
        Width = 780;
        Height = 640;
        MinWidth = 660;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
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
            Text = "选择要上传到飞书的卡片",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = Brush("#272B38")
        });
        heading.Children.Add(new TextBlock
        {
            Text = "下面是这一轮能上传的卡片，默认全选。取消勾选的不会动，已经传过的也不会重复建行。",
            FontSize = 12,
            Foreground = Brush("#858B9A"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 7, 0, 0)
        });
        root.Children.Add(heading);

        var bar = new DockPanel { Margin = new Thickness(0, 16, 0, 10) };
        _countText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(Theme.Active.Ink),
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
            BorderBrush = Brush(Theme.Active.Line),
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
            Text = "「新建」会新写一行；「覆盖」改写表里同一行，不新增重复行。单轮上限 200 张。",
            FontSize = 11,
            Foreground = Brush("#858B9A"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 12, 2, 14)
        };
        hint.SetValue(Grid.RowProperty, 3);
        root.Children.Add(hint);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = MakeButton("取消", false);
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        actions.Children.Add(cancel);
        _uploadButton = MakeButton("确认上传", true);
        _uploadButton.Margin = new Thickness(10, 0, 0, 0);
        _uploadButton.Click += (_, _) =>
        {
            if (_rows.Count(r => r.Selected) == 0) return;
            DialogResult = true;
            Close();
        };
        actions.Children.Add(_uploadButton);
        actions.SetValue(Grid.RowProperty, 4);
        root.Children.Add(actions);

        Content = root;

        foreach (var row in _rows) row.SelectionChanged = UpdateCount;
        UpdateCount();
    }

    /// <summary>用户勾中的那些（窗口确认后由调用方取）</summary>
    public List<FeishuBitable.UploadItem> PickedItems =>
        _rows.Where(r => r.Selected).Select(r => r.Item).ToList();

    /// <summary>清单行（自测/演示里改勾选状态用）</summary>
    public IReadOnlyList<UploadPreviewRow> Rows => _rows;

    private static DataTemplate BuildRowTemplate()
    {
        var template = new DataTemplate();
        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.SetValue(Grid.MarginProperty, new Thickness(4, 3, 4, 3));

        foreach (var width in new[] { "34", "54", "*", "150" })
        {
            var col = new FrameworkElementFactory(typeof(ColumnDefinition));
            col.SetValue(ColumnDefinition.WidthProperty,
                width == "*"
                    ? new GridLength(1, GridUnitType.Star)
                    : (GridLength)new GridLengthConverter().ConvertFromString(width)!);
            grid.AppendChild(col);
        }

        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        check.SetValue(Grid.ColumnProperty, 0);
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new System.Windows.Data.Binding(nameof(UploadPreviewRow.Selected)) { Mode = System.Windows.Data.BindingMode.TwoWay });
        grid.AppendChild(check);

        var no = new FrameworkElementFactory(typeof(TextBlock));
        no.SetValue(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(UploadPreviewRow.No)));
        no.SetValue(TextBlock.ForegroundProperty, Brush("#9AA0B2"));
        no.SetValue(TextBlock.FontSizeProperty, 12.0);
        no.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        no.SetValue(Grid.ColumnProperty, 1);
        grid.AppendChild(no);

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
        tag.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(UploadPreviewRow.ActionBackground)));
        var tagText = new FrameworkElementFactory(typeof(TextBlock));
        tagText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(UploadPreviewRow.ActionText)));
        tagText.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(UploadPreviewRow.ActionForeground)));
        tagText.SetValue(TextBlock.FontSizeProperty, 11.0);
        tag.AppendChild(tagText);
        titleRow.AppendChild(tag);

        var titleText = new FrameworkElementFactory(typeof(TextBlock));
        titleText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(UploadPreviewRow.Title)));
        titleText.SetValue(TextBlock.FontSizeProperty, 13.0);
        titleText.SetValue(TextBlock.ForegroundProperty, Brush("#303542"));
        titleText.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        titleText.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        titleRow.AppendChild(titleText);
        titlePanel.AppendChild(titleRow);

        var catText = new FrameworkElementFactory(typeof(TextBlock));
        catText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(UploadPreviewRow.CatText)));
        catText.SetValue(TextBlock.FontSizeProperty, 11.0);
        catText.SetValue(TextBlock.ForegroundProperty, Brush("#9AA0B2"));
        catText.SetValue(TextBlock.MarginProperty, new Thickness(0, 2, 0, 0));
        catText.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        titlePanel.AppendChild(catText);
        grid.AppendChild(titlePanel);

        var date = new FrameworkElementFactory(typeof(TextBlock));
        date.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(UploadPreviewRow.DateText)));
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
        var news = _rows.Count(r => r.Selected && r.Item.IsNew);
        var changes = picked - news;
        _countText.Text = $"共 {_rows.Count} 张待上传，已勾选 {picked} 张（新建 {news}、覆盖 {changes}）";
        _uploadButton.IsEnabled = picked > 0;
        _uploadButton.Content = picked > 0 ? $"确认上传（{picked}）" : "确认上传";
    }

    private static Button MakeLinkButton(string text) => new()
    {
        Content = text,
        FontSize = 12,
        Foreground = Brush(Theme.Active.Accent),
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(2, 0, 2, 0),
        Cursor = System.Windows.Input.Cursors.Hand
    };

    private static Button MakeButton(string text, bool primary)
    {
        var accent = Brush(Theme.Active.Accent);
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(18, 9, 18, 9),
            Background = primary ? accent : Brushes.White,
            Foreground = primary ? Brushes.White : accent,
            BorderBrush = primary ? accent : Brush(Theme.Active.Line),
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
