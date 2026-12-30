using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChatSnippet.Services;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Views;

/// <summary>
/// 界面调参窗（v1.2.68）：左边一排滑块，右边就是真的面板——拖一下，面板上的卡片立刻跟着变。
/// 不是做主题编辑器，目的是把「这里再窄两像素」这种话换成手上一拖，参数还能存下来下次照旧。
/// </summary>
public sealed class UiTunerWindow : Window
{
    readonly SearchPanel _panel;
    readonly List<(Slider Slider, TextBlock Value, Func<double> Get)> _rows = new();
    readonly List<Button> _swatches = new();

    public UiTunerWindow(SearchPanel panel)
    {
        _panel = panel;
        Title = "速卡 · 界面调参";
        Width = 436;
        Height = 566;
        MinWidth = 380;
        MinHeight = 480;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Theme.Solid("#FAFAFA");
        FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");
        ShowInTaskbar = false;
        Topmost = false;

        var root = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        root.Children.Add(new TextBlock
        {
            Text = "拖滑块，右边的面板会立刻变；关掉这个窗就自动存下来，下次启动照这套显示。",
            FontSize = 12, Foreground = Theme.Solid("#5F5F5F"), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        });

        Group(root, "面板");
        root.Children.Add(SliderRow("宽度", 380, 940, UiTuner.PanelWidth, "px", 4, v =>
        {
            UiTuner.PanelWidth = v;
            _panel.Width = v;
        }, () => UiTuner.PanelWidth));
        root.Children.Add(SliderRow("高度", 420, 980, UiTuner.PanelHeight, "px", 4, v =>
        {
            UiTuner.PanelHeight = v;
            _panel.Height = v;
        }, () => UiTuner.PanelHeight));

        Group(root, "卡片");
        root.Children.Add(SliderRow("最多列数", 1, 2, UiTuner.MaxCols, "列", 1, v =>
        {
            UiTuner.MaxCols = (int)Math.Round(v);
            _panel.RefreshCardWidthsForTuner();
        }, () => UiTuner.MaxCols));
        root.Children.Add(SliderRow("最大卡片宽", 240, 620, UiTuner.CardMaxWidth, "px", 4, v =>
        {
            UiTuner.CardMaxWidth = v;
            _panel.RefreshCardWidthsForTuner();
        }, () => UiTuner.CardMaxWidth));
        root.Children.Add(SliderRow("卡片间距", 0, 24, UiTuner.CardGap, "px", 1, v =>
        {
            UiTuner.CardGap = v;
            _panel.ApplyTunerResources();
        }, () => UiTuner.CardGap));
        root.Children.Add(SliderRow("圆角", 0, 20, UiTuner.CardRadius, "px", 1, v =>
        {
            UiTuner.CardRadius = v;
            _panel.ApplyTunerResources();
        }, () => UiTuner.CardRadius));
        root.Children.Add(SliderRow("描边深浅", 0, 60, UiTuner.StrokePercent, "%", 1, v =>
        {
            UiTuner.StrokePercent = v;
            _panel.ApplyTunerResources();
        }, () => UiTuner.StrokePercent));

        Group(root, "文字");
        root.Children.Add(SliderRow("标题字号", 11, 18, UiTuner.TitleSize, "pt", .5, v =>
        {
            UiTuner.TitleSize = v;
            _panel.ApplyTunerResources();
        }, () => UiTuner.TitleSize));
        root.Children.Add(SliderRow("正文字号", 10, 16, UiTuner.BodySize, "pt", .5, v =>
        {
            UiTuner.BodySize = v;
            _panel.ApplyTunerResources();
        }, () => UiTuner.BodySize));

        Group(root, "主色");
        root.Children.Add(SwatchRow());

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 2)
        };
        bar.Children.Add(SmallBtn("复制参数", CopyJson));
        bar.Children.Add(SmallBtn("恢复默认", ResetAll, 10));
        bar.Children.Add(SmallBtn("关闭", Close, 10, primary: true));
        root.Children.Add(bar);

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = root
        };
        RefreshSwatches();
    }

    static void Group(Panel host, string title) => host.Children.Add(new TextBlock
    {
        Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold,
        Foreground = Theme.Solid("#333333"), Margin = new Thickness(0, 12, 0, 6)
    });

    Button SmallBtn(string text, Action onClick, double left = 0, bool primary = false)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(left, 0, 0, 0),
            FontSize = 12,
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = primary ? null : Theme.Solid("#F2F3F7"),
            BorderBrush = Theme.Solid(primary ? "#00000000" : "#1F000000"),
            BorderThickness = new Thickness(1),
            Foreground = primary ? Brushes.White : Theme.Solid("#333333")
        };
        if (primary) b.SetResourceReference(BackgroundProperty, "AccentBrush");
        b.Click += (_, _) => onClick();
        return b;
    }

    FrameworkElement SliderRow(string label, double min, double max, double value, string unit,
        double step, Action<double> onChange, Func<double> get)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });

        var lb = new TextBlock
        {
            Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Theme.Solid("#1B1B1B")
        };
        Grid.SetColumn(lb, 0);

        var sl = new Slider
        {
            Minimum = min, Maximum = max, Value = value, SmallChange = step, LargeChange = step * 4,
            VerticalAlignment = VerticalAlignment.Center, TickFrequency = step,
            IsSnapToTickEnabled = step > 0, Margin = new Thickness(0, 0, 10, 0)
        };
        Grid.SetColumn(sl, 1);

        var val = new TextBlock
        {
            Text = Fmt(value, unit), FontSize = 11.5, TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Solid("#5F5F5F")
        };
        Grid.SetColumn(val, 2);

        sl.ValueChanged += (_, _) =>
        {
            val.Text = Fmt(sl.Value, unit);
            onChange(sl.Value);
        };
        grid.Children.Add(lb);
        grid.Children.Add(sl);
        grid.Children.Add(val);
        _rows.Add((sl, val, get));
        return grid;
    }

    static string Fmt(double v, string unit) => unit == "%" || unit == "列"
        ? $"{(int)Math.Round(v)}{unit}"
        : $"{v.ToString("0.#")}{unit}";

    FrameworkElement SwatchRow()
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        void Add(string label, string hex)
        {
            var b = new Button
            {
                Tag = hex, Content = label, FontSize = 11, Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 8, 8), Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(2), BorderBrush = Theme.Solid("#00000000"),
                Background = Theme.Solid("#F2F3F7"), Foreground = Theme.Solid("#333333")
            };
            b.Click += (_, _) =>
            {
                UiTuner.Accent = hex;
                UiTuner.ApplyAccent();
                _panel.ApplyTheme();
                RefreshSwatches();
            };
            _swatches.Add(b);
            row.Children.Add(b);
        }
        Add("跟随主题", "");
        Add("紫", "#6E58E2");
        Add("蓝", "#0F6CBD");
        Add("青", "#0E9587");
        Add("橙", "#C2410C");

        var hex = new TextBox
        {
            Width = 96, FontSize = 11.5, Padding = new Thickness(6, 4, 6, 4),
            Text = UiTuner.Accent, ToolTip = "自己填一个 #RRGGBB，回车生效",
            VerticalAlignment = VerticalAlignment.Center
        };
        hex.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            var t = hex.Text.Trim();
            if (t.Length == 7 && t[0] == '#')
            {
                UiTuner.Accent = t.ToUpperInvariant();
                UiTuner.ApplyAccent();
                _panel.ApplyTheme();
                RefreshSwatches();
            }
        };
        row.Children.Add(hex);
        return row;
    }

    void RefreshSwatches()
    {
        foreach (var b in _swatches)
        {
            var on = string.Equals((string)b.Tag, UiTuner.Accent, StringComparison.OrdinalIgnoreCase);
            b.BorderBrush = on ? Theme.Solid("#1B1B1B") : Theme.Solid("#00000000");
        }
    }

    void ResetAll()
    {
        UiTuner.Reset();
        UiTuner.ApplyAccent();
        foreach (var (slider, value, get) in _rows) slider.Value = get();
        _panel.Width = UiTuner.PanelWidth;
        _panel.Height = UiTuner.PanelHeight;
        _panel.ApplyTunerResources();
        RefreshSwatches();
    }

    void CopyJson()
    {
        var json = JsonSerializer.Serialize(new
        {
            panelWidth = UiTuner.PanelWidth, panelHeight = UiTuner.PanelHeight,
            maxCols = UiTuner.MaxCols, cardMaxWidth = UiTuner.CardMaxWidth,
            cardGap = UiTuner.CardGap, cardRadius = UiTuner.CardRadius,
            strokePercent = UiTuner.StrokePercent, titleSize = UiTuner.TitleSize,
            bodySize = UiTuner.BodySize, accent = UiTuner.Accent
        }, new JsonSerializerOptions { WriteIndented = true });
        try { Clipboard.SetText(json); } catch { /* 剪贴板被占用就忽略 */ }
    }
}
