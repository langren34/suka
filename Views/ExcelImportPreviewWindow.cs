using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChatSnippet.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Views;

/// <summary>Excel 导入前预览：显示有效、重复和错误行，并明确重复处理策略。</summary>
public sealed class ExcelImportPreviewWindow : Window
{
    private readonly ExcelImportPlan _plan;
    private readonly CardStore _store;
    private readonly MainWindow _host;
    private readonly RadioButton _skip = new() { Content = "跳过重复卡片（推荐）", IsChecked = true, Margin = new Thickness(0, 4, 20, 4) };
    private readonly RadioButton _update = new() { Content = "更新重复卡片", Margin = new Thickness(0, 4, 0, 4) };
    private readonly Button _importButton;

    public ExcelImportPreviewWindow(ExcelImportPlan plan, CardStore store, MainWindow host)
    {
        _plan = plan;
        _store = store;
        _host = host;
        Title = $"Excel 导入预览 - {App.DisplayName}";
        Width = 650;
        Height = 590;
        MinWidth = 560;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = true;
        Background = Brush("#F6F7FA");
        FontFamily = new FontFamily("Microsoft YaHei UI");

        var root = new Grid { Margin = new Thickness(26) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new StackPanel();
        heading.Children.Add(new TextBlock { Text = "确认导入内容", FontSize = 23, FontWeight = FontWeights.Bold, Foreground = Brush("#272B38") });
        heading.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(plan.FilePath),
            FontSize = 12,
            Foreground = Brush("#858B9A"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 7, 0, 0)
        });
        root.Children.Add(heading);

        var summary = new Border
        {
            Background = Brushes.White,
            BorderBrush = Brush("#E5E3EF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 13, 16, 13),
            Margin = new Thickness(0, 18, 0, 14)
        };
        summary.Child = new TextBlock
        {
            Text = $"通过校验 {plan.Drafts.Count} 张    新增 {plan.NewCount} 张    重复 {plan.DuplicateCount} 张    错误 {plan.Issues.Count} 行"
                   + (plan.Warnings.Count > 0 ? $"    图片待补 {plan.Warnings.Count} 张" : ""),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("#5941BC"),
            TextWrapping = TextWrapping.Wrap
        };
        summary.SetValue(Grid.RowProperty, 1);
        root.Children.Add(summary);

        var mode = new StackPanel();
        mode.Children.Add(new TextBlock { Text = "重复卡片处理方式", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brush("#424857") });
        var radios = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 4) };
        radios.Children.Add(_skip);
        radios.Children.Add(_update);
        mode.Children.Add(radios);
        mode.Children.Add(new TextBlock
        {
            Text = "优先按“卡片ID”匹配；未填写的行按分类路径和标题生成固定编号。",
            FontSize = 11,
            Foreground = Brush("#858B9A"),
            TextWrapping = TextWrapping.Wrap
        });
        mode.SetValue(Grid.RowProperty, 2);
        root.Children.Add(mode);

        var issueBorder = new Border
        {
            Background = Brushes.White,
            BorderBrush = Brush("#E5E3EF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 14, 0, 14)
        };
        var issuePanel = new StackPanel();
        issuePanel.Children.Add(new TextBlock
        {
            Text = plan.Issues.Count == 0 ? "校验结果" : "以下行不会导入，请修正后重新选择文件",
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            Foreground = plan.Issues.Count == 0 ? Brush("#43896A") : Brush("#B34B55")
        });
        issuePanel.Children.Add(new TextBlock
        {
            Text = plan.Issues.Count == 0
                ? "全部有效行均已通过校验。图片已在预览前读取，正式导入后将内嵌到 cards.db。"
                : string.Join("\n", plan.Issues.Take(100).Select(x => $"第 {x.Row} 行：{x.Message}"))
                    + (plan.Issues.Count > 100 ? $"\n……另有 {plan.Issues.Count - 100} 条错误" : ""),
            FontSize = 12,
            Foreground = Brush("#646B7B"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 9, 0, 0)
        });
        if (plan.Warnings.Count > 0)
        {
            var warnHead = new TextBlock
            {
                Text = $"以下 {plan.Warnings.Count} 张卡片仍会导入，但图片未能下载（已用原链接占位）",
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Foreground = Brush("#B7791F"),
                Margin = new Thickness(0, 12, 0, 0)
            };
            var warnBody = new TextBlock
            {
                Text = string.Join("\n", plan.Warnings.Take(80).Select(x => $"第 {x.Row} 行：{x.Message}"))
                       + (plan.Warnings.Count > 80 ? $"\n……另有 {plan.Warnings.Count - 80} 条" : "")
                       + "\n如需图片：在「设置 → 数据 → 飞书图片认证」填入飞书 Cookie 后重新导入；或把这些图片另存到本地，用本地路径的 img 块填入模板。",
                FontSize = 12,
                Foreground = Brush("#8A6D3B"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 7, 0, 0)
            };
            issuePanel.Children.Add(warnHead);
            issuePanel.Children.Add(warnBody);
        }
        issueBorder.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = issuePanel };
        issueBorder.SetValue(Grid.RowProperty, 3);
        root.Children.Add(issueBorder);

        var backup = new TextBlock
        {
            Text = "正式导入前自动备份数据库；有效行使用一个事务写入，失败时整批回滚。",
            FontSize = 11,
            Foreground = Brush("#858B9A"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 14)
        };
        backup.SetValue(Grid.RowProperty, 4);
        root.Children.Add(backup);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = MakeButton("取消", false);
        cancel.Click += (_, _) => Close();
        actions.Children.Add(cancel);
        _importButton = MakeButton("开始导入", true);
        _importButton.Margin = new Thickness(10, 0, 0, 0);
        _importButton.IsEnabled = plan.Drafts.Count > 0;
        _importButton.Click += Import_Click;
        actions.Children.Add(_importButton);
        actions.SetValue(Grid.RowProperty, 5);
        root.Children.Add(actions);
        Content = root;
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        _importButton.IsEnabled = false;
        _importButton.Content = "正在导入…";
        try
        {
            var update = _update.IsChecked == true;
            var result = await Task.Run(() => _store.ImportCards(
                _plan.Drafts.Select(d => d.Card).ToList(), update));
            _host.RefreshCards();
            var message = $"导入完成。\n\n新增：{result.Inserted} 张\n更新：{result.Updated} 张\n跳过重复：{result.Skipped} 张\n校验错误：{_plan.Issues.Count} 行\n\n数据库备份：\n{result.BackupPath}";
            MessageBox.Show(this, message, "导入结果", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            App.Log("Excel 正式导入失败：" + ex);
            MessageBox.Show(this, "导入失败，数据库已回滚，原卡片未改变。\n\n" + ex.Message,
                "导入失败", MessageBoxButton.OK, MessageBoxImage.Error);
            _importButton.Content = "重新导入";
            _importButton.IsEnabled = true;
        }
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
