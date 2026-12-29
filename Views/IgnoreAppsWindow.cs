using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using ColorConverter = System.Windows.Media.ColorConverter;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using Brush = System.Windows.Media.Brush;
using Image = System.Windows.Controls.Image;

namespace ChatSnippet.Views;

/// <summary>
/// 「忽略的应用」进程选择器（v1.2.12）：自动列出正在运行的程序，带真实图标与显示名，
/// 分「最近复制过的应用 / 其他正在运行的程序」两组，每行一个开关，
/// 打开＝该程序里复制的内容不记录。结果回写为逗号分隔的进程名。
/// </summary>
public static class IgnoreAppsWindow
{
    private sealed class ProcRow
    {
        public string Exe = "";
        public string Name = "";
        public string Sub = "";
        public string Group = "";
        public ImageSource? Icon;
        public string Letter = "";
        public Brush LetterBg = Brushes.Gray;
        public bool On;
        public ToggleButton Toggle = null!;
        public Border Row = null!;
        public bool Recent;
    }

    private sealed record ProcInfo(string Exe, string Display, string Sub, ImageSource? Icon, int Recent, bool HasWindow);

    /// <summary>弹出选择器；返回新的忽略名单（逗号分隔），取消返回 null</summary>
    public static string? Show(Window owner, string current)
    {
        var (win, read) = Build(owner, current);
        win.ShowDialog();
        return read();
    }

    /// <summary>诊断/截图用：只构造窗口，不阻塞</summary>
    internal static (Window Win, Func<string?> Read) BuildForDemo(Window owner, string current)
    {
        _demoHighlight = true;
        return Build(owner, current);
    }

    private static bool _demoHighlight;

    /// <summary>自测钩子：当前窗口里的开关行、保存按钮与取到图标的行数</summary>
    internal static List<(string Exe, ToggleButton Toggle)> DemoRows { get; } = new();
    internal static Button? DemoSave { get; set; }
    internal static int DemoIconCount { get; set; }

    private static (Window Win, Func<string?> Read) Build(Window owner, string current)
    {
        var win = new Window
        {
            Title = "忽略的应用",
            Width = 520,
            Height = 646,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            MinWidth = 460,
            MinHeight = 420,
            Background = Solid("#F5F5FA"),
            FontFamily = new FontFamily("Microsoft YaHei UI")
        };

        var root = new DockPanel { Margin = new Thickness(16, 14, 16, 0) };

        // 顶部：说明 + 搜索
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new TextBlock
        {
            Text = "打开开关的程序，在它里面复制的内容不会被记录（比如密码管理器、网盘）。",
            FontSize = 12.5,
            Foreground = Solid("#5F5F5F"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });
        var search = new TextBox
        {
            FontSize = 12.5,
            Padding = new Thickness(8, 5, 8, 5),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "按应用名或进程名筛选"
        };
        head.Children.Add(search);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        // 底部：提示 + 按钮
        var foot = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        foot.Children.Add(new TextBlock
        {
            Text = "列表按当前运行的程序生成，没打开的程序不会出现；打开开关＝该程序里复制的内容不入库。",
            FontSize = 11,
            Foreground = Solid("#8C8C9C"),
            TextWrapping = TextWrapping.Wrap
        });
        var result = (string?)null;
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 14)
        };
        var cancel = new Button { Content = "取消", Width = 84, Padding = new Thickness(0, 6, 0, 6), Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button
        {
            Content = "保存",
            Width = 84,
            Padding = new Thickness(0, 6, 0, 6),
            Background = Solid(Services.Theme.Active.Accent),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            IsDefault = true
        };
        bar.Children.Add(cancel);
        bar.Children.Add(ok);
        DemoSave = ok;
        foot.Children.Add(bar);
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);

        // 中部：进程列表
        var list = new StackPanel();
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 6, 0),
            Content = list
        };
        root.Children.Add(scroll);

        var ignoreSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in current.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            ignoreSet.Add(s);

        DemoRows.Clear();
        DemoIconCount = 0;
        var procs = LoadProcesses();
        var running = new HashSet<string>(procs.Select(x => x.Exe), StringComparer.OrdinalIgnoreCase);

        // 名单里已有但当前没运行的，放最前面保留，避免保存时被清掉
        var keep = new List<ProcInfo>();
        foreach (var saved in ignoreSet.Where(x => !running.Contains(x)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            keep.Add(new ProcInfo(saved, Pretty(saved), saved + " · 当前未运行", TryIconFor(saved, null), 0, false));

        var all = new List<ProcInfo>();
        all.AddRange(keep);
        all.AddRange(procs);

        var rows = new List<ProcRow>();
        var children = new List<(UIElement Ui, string Group, ProcRow? Row)>();
        var lastGroup = "";
        foreach (var p in all)
        {
            var isKeep = keep.Contains(p);
            var group = isKeep ? "已保存但没在运行"
                : p.Recent > 0 ? "最近复制过的应用"
                : "其他正在运行的程序";
            if (group != lastGroup)
            {
                var header = new TextBlock
                {
                    Text = group,
                    FontSize = 11,
                    Foreground = Solid("#8C8C9C"),
                    Margin = new Thickness(4, children.Count == 0 ? 0 : 8, 0, 6)
                };
                list.Children.Add(header);
                children.Add((header, group, null));
                lastGroup = group;
            }

            var row = new ProcRow
            {
                Exe = p.Exe,
                Name = p.Display,
                Sub = p.Sub,
                Group = group,
                Icon = p.Icon,
                Letter = (p.Display.Length > 0 ? p.Display[..1] : "?").ToUpperInvariant(),
                LetterBg = LetterBrush(p.Exe),
                On = ignoreSet.Contains(p.Exe),
                Recent = p.Recent > 0
            };
            if (p.Icon != null) DemoIconCount++;
            row.Row = BuildRow(row);
            rows.Add(row);
            DemoRows.Add((row.Exe, row.Toggle));
            list.Children.Add(row.Row);
            children.Add((row.Row, group, row));
        }

        if (all.Count == 0)
            list.Children.Add(new TextBlock { Text = "没有读到你正在运行的程序", FontSize = 12.5, Foreground = Solid("#8C8C8C") });

        if (_demoHighlight)
        {
            _demoHighlight = false;
            foreach (var r in rows.Where(r => r.Recent).Take(2)) r.Toggle.IsChecked = true;
        }

        search.TextChanged += (_, _) =>
        {
            var q = search.Text.Trim();
            foreach (var r in rows)
                r.Row.Visibility = q.Length == 0
                    || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || r.Exe.Contains(q, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            // 组标题：该组一行都没剩就一起藏起来
            for (var i = 0; i < children.Count; i++)
            {
                if (children[i].Row != null) continue;
                var group = children[i].Group;
                var any = children.Skip(i + 1).TakeWhile(c => c.Group == group)
                                  .Any(c => c.Row != null && c.Row.Row.Visibility == Visibility.Visible);
                children[i].Ui.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            }
        };

        cancel.Click += (_, _) => win.Close();
        ok.Click += (_, _) =>
        {
            result = string.Join(", ", rows.Where(r => r.Toggle.IsChecked == true).Select(r => r.Exe));
            win.Close();
        };

        win.Content = root;
        win.Loaded += (_, _) => search.Focus();
        return (win, () => result);
    }

    private static Border BuildRow(ProcRow row)
    {
        var name = new TextBlock
        {
            Text = row.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Solid("#1B1B1B"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        text.Children.Add(name);
        if (row.Sub.Length > 0)
        {
            text.Children.Add(new TextBlock
            {
                Text = row.Sub,
                FontSize = 11,
                Foreground = Solid("#8C8C9C"),
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        // 图标：有就贴程序图标，读不到就用首字母色块占位
        FrameworkElement icon;
        if (row.Icon != null)
        {
            icon = new Image { Source = row.Icon, Width = 26, Height = 26, Stretch = Stretch.Uniform };
        }
        else
        {
            icon = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(5),
                Background = row.LetterBg,
                Child = new TextBlock
                {
                    Text = row.Letter,
                    Foreground = Brushes.White,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }
        var iconBox = new Border
        {
            Width = 26,
            Height = 26,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = icon
        };

        var pill = new Border
        {
            Width = 38,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = Solid(row.On ? Services.Theme.Active.Accent : "#C9C9C9")
        };
        var knob = new System.Windows.Shapes.Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = Brushes.White,
            HorizontalAlignment = row.On ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Margin = row.On ? new Thickness(0, 0, 3, 0) : new Thickness(3, 0, 0, 0)
        };
        var face = new Grid();
        face.Children.Add(pill);
        face.Children.Add(knob);

        var toggle = new ToggleButton
        {
            IsChecked = row.On,
            Cursor = Cursors.Hand,
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
            Content = face
        };
        var tpl = new ControlTemplate(typeof(ToggleButton));
        tpl.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
        toggle.Template = tpl;
        toggle.Checked += (_, _) =>
        {
            pill.Background = Solid(Services.Theme.Active.Accent);
            knob.HorizontalAlignment = HorizontalAlignment.Right;
            knob.Margin = new Thickness(0, 0, 3, 0);
        };
        toggle.Unchecked += (_, _) =>
        {
            pill.Background = Solid("#C9C9C9");
            knob.HorizontalAlignment = HorizontalAlignment.Left;
            knob.Margin = new Thickness(3, 0, 0, 0);
        };
        row.Toggle = toggle;

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(toggle);

        var dock = new DockPanel();
        DockPanel.SetDock(iconBox, Dock.Left);
        dock.Children.Add(iconBox);
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(text);

        return new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(6),
            BorderBrush = Solid("#E5E5E5"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = dock
        };
    }

    private static readonly HashSet<string> _gui = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, ImageSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> _pathCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>枚举当前进程：最近在剪贴板里出现过的排最前，其次是有窗口的可见程序</summary>
    private static List<ProcInfo> LoadProcesses()
    {
        var self = System.IO.Path.GetFileName(Environment.ProcessPath ?? "") ?? "";
        _gui.Clear();
        _pathCache.Clear();

        // 最近复制来源：clipboard.db 每条记录都记了 source 进程名
        // （演示/诊断模式下监听器未启动，这里直接只读打开同一个库拿统计）
        var recent = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var clip = App.Clip;
            if (clip == null)
            {
                try { clip = new Services.ClipStore(Services.ClipStore.DefaultPath); } catch { clip = null; }
            }
            if (clip != null)
                foreach (var item in clip.Query(null, 400))
                {
                    if (string.IsNullOrWhiteSpace(item.Source)) continue;
                    var exe = item.Source.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? item.Source : item.Source + ".exe";
                    recent[exe] = recent.TryGetValue(exe, out var n) ? n + 1 : 1;
                }
        }
        catch { /* 剪贴板库还没准备好时按纯进程排 */ }

        var map = new Dictionary<string, ProcInfo>(StringComparer.OrdinalIgnoreCase);
        Process[] all;
        try { all = Process.GetProcesses(); }
        catch { return new List<ProcInfo>(); }

        foreach (var p in all)
        {
            try
            {
                var exe = p.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p.ProcessName : p.ProcessName + ".exe";
                if (exe.Equals(self, StringComparison.OrdinalIgnoreCase)) continue;

                var title = "";
                try { title = p.MainWindowTitle?.Trim() ?? ""; } catch { }
                if (title.Length > 0) _gui.Add(exe);

                string? path = null;
                try { path = p.MainModule?.FileName; } catch { }

                var desc = "";
                if (!string.IsNullOrEmpty(path))
                {
                    try { desc = (FileVersionInfo.GetVersionInfo(path).FileDescription ?? "").Trim(); } catch { }
                    _pathCache[exe] = path;
                }
                if (title.Length > 0) _pathCache.TryAdd(exe, path ?? "");

                if (map.ContainsKey(exe)) continue;
                var display = desc.Length > 0 ? desc : Pretty(exe);
                map[exe] = new ProcInfo(exe, display, "", null, recent.TryGetValue(exe, out var c) ? c : 0, title.Length > 0);
            }
            catch { }
            finally { p.Dispose(); }
        }

        var list = map.Values
            .OrderByDescending(x => x.Recent)
            .ThenByDescending(x => x.HasWindow)
            .ThenBy(x => x.Display, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 副标题与图标：写库时拿到过路径的直接用，取不到就留空走首字母占位
        var result = new List<ProcInfo>(list.Count);
        foreach (var info in list)
        {
            var sub = info.Exe;
            if (info.Recent > 0) sub += $" · 最近复制 {info.Recent} 次";
            var icon = TryIconFor(info.Exe, _pathCache.TryGetValue(info.Exe, out var pth) ? pth : null);
            if (icon == null) sub += " · 读不到图标";
            result.Add(info with { Sub = sub, Icon = icon });
        }
        return result;
    }

    /// <summary>从 exe 取程序图标（同一个进程只读一次）</summary>
    private static ImageSource? TryIconFor(string exe, string? path)
    {
        if (_iconCache.TryGetValue(exe, out var cached)) return cached;
        ImageSource? src = null;
        try
        {
            if (string.IsNullOrEmpty(path)) _pathCache.TryGetValue(exe, out path);
            if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
            {
                using var ico = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (ico != null)
                {
                    var bmp = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                        ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    src = bmp;
                }
            }
        }
        catch { /* 权限不足或资源损坏：留空 */ }
        _iconCache[exe] = src;
        return src;
    }

    private static string Pretty(string exe)
    {
        var name = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
        if (name.Length == 0) return exe;
        return char.ToUpperInvariant(name[0]) + name[1..];
    }

    private static readonly string[] _letters =
    {
        "#6E58E2", "#3B7DD8", "#2F9E7A", "#C2703C", "#8E5BC9", "#2F86C9", "#6B7186"
    };

    private static Brush LetterBrush(string key)
    {
        var hash = 0;
        foreach (var ch in key) hash = (hash * 31 + ch) & 0x7FFFFFFF;
        return Solid(_letters[hash % _letters.Length]);
    }

    private static SolidColorBrush Solid(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}


