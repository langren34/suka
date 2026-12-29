using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChatSnippet.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Views;

/// <summary>
/// 免自建应用的飞书登录态获取：内嵌 WebView2 打开租户网页，用户扫码登录后，
/// 直接从浏览器内核里读 Cookie 存进设置的「飞书图片认证」，用于下载知识库私链图片。
/// </summary>
public sealed class WebLoginWindow : Window
{
    private readonly string _host;
    private readonly WebView2 _web = new();
    private readonly TextBlock _status;
    private readonly TextBlock _detail;
    private readonly Button _saveButton;
    private readonly Button _reloginButton;
    private readonly System.Windows.Threading.DispatcherTimer _timer = new();
    private bool _saved;
    private string _cookieHeader = "";

    internal static string? LastCookieHeader;
    internal static string? LastError;
    internal static bool DemoMode;

    public WebLoginWindow(string host)
    {
        _host = NormalizeHost(host);

        Title = "扫码登录飞书网页";
        Width = 780;
        Height = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F7F7FB"));
        FontFamily = new FontFamily("Microsoft YaHei UI");

        var root = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new StackPanel();
        head.Children.Add(new TextBlock
        {
            Text = "登录飞书网页，自动取登录态（Cookie）",
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2C3040"))
        });
        head.Children.Add(new TextBlock
        {
            Text = "用手机飞书扫码（或页面上的账号密码登录）。登录成功后点右下角「保存登录态」，速卡会把这份 Cookie 加密存到「飞书图片认证」，之后导入飞书知识库导出的表格时就能下载私链图片。登录态会记住，换电脑才需要再扫一次。",
            FontSize = 11,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#82889A")),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 10)
        });
        head.SetValue(Grid.RowProperty, 0);
        root.Children.Add(head);

        var frame = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E6E7EE")),
            BorderThickness = new Thickness(1),
            Child = _web
        };
        frame.SetValue(Grid.RowProperty, 1);
        root.Children.Add(frame);

        var footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel();
        _status = new TextBlock
        {
            Text = "正在加载飞书登录页…",
            FontSize = 12,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4B4F5E"))
        };
        _detail = new TextBlock
        {
            Text = "在下面的页面里扫码登录；登录完成后这里会显示已检测到登录态。",
            FontSize = 11,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A90A0")),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 12, 0)
        };
        texts.Children.Add(_status);
        texts.Children.Add(_detail);
        footer.Children.Add(texts);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _reloginButton = MakeButton("换账号重新登录", false);
        _reloginButton.Click += (_, _) => _ = ResetLoginAsync();
        actions.Children.Add(_reloginButton);
        _saveButton = MakeButton("保存登录态", true);
        _saveButton.Margin = new Thickness(10, 0, 0, 0);
        _saveButton.IsEnabled = false;
        _saveButton.Click += (_, _) =>
        {
            if (_cookieHeader.Length == 0)
            {
                _detail.Text = "页面还没加载出 Cookie，稍等一下再点；也可以关掉窗口，回到设置里手工粘贴。";
                return;
            }
            LastCookieHeader = _cookieHeader;
            _saved = true;
            DialogResult = true;
            Close();
        };
        actions.Children.Add(_saveButton);
        var cancel = MakeButton("取消", false);
        cancel.Margin = new Thickness(10, 0, 0, 0);
        cancel.Click += (_, _) => Close();
        actions.Children.Add(cancel);
        actions.SetValue(Grid.ColumnProperty, 1);
        footer.Children.Add(actions);
        footer.SetValue(Grid.RowProperty, 2);
        root.Children.Add(footer);

        Content = root;

        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += async (_, _) => await PollAsync();

        Loaded += async (_, _) => await InitAsync();
        Closed += (_, _) => _timer.Stop();
    }

    public static string NormalizeHost(string host)
    {
        var text = (host ?? "").Trim();
        if (text.Length == 0) return "feishu.cn";
        if (text.Contains("://", StringComparison.Ordinal))
        {
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri)) text = uri.Host;
        }
        text = text.TrimEnd('/');
        var slash = text.IndexOf('/');
        if (slash >= 0) text = text[..slash];
        return text.Length == 0 ? "feishu.cn" : text;
    }

    /// <summary>把 WebView2 里的 Cookie 拼成请求头可用的 name=value; ...</summary>
    internal static string BuildCookieHeader(IEnumerable<CoreWebView2Cookie> cookies)
        => BuildCookieHeader(cookies.Select(c => (c.Name ?? "", c.Value ?? "")));

    /// <summary>同名 Cookie 只取第一条（不同 path 会重复出现），保证请求头不冲突。</summary>
    internal static string BuildCookieHeader(IEnumerable<(string Name, string Value)> cookies)
    {
        var parts = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, value) in cookies)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (!seen.Add(name)) continue;
            parts.Add(name + "=" + value);
        }
        return string.Join("; ", parts);
    }

    /// <summary>是否出现了登录态特征 cookie（飞书网页登录后会有 session 类 cookie）。</summary>
    internal static bool HasSessionCookie(IEnumerable<CoreWebView2Cookie> cookies)
    {
        foreach (var cookie in cookies)
        {
            var name = cookie.Name ?? "";
            if (!name.Contains("session", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Contains("csrf", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(cookie.Value)) return true;
        }
        return false;
    }

    private static Button MakeButton(string text, bool primary)
    {
        return new Button
        {
            Content = text,
            Padding = new Thickness(18, 8, 18, 8),
            FontSize = 13,
            BorderThickness = new Thickness(1),
            Background = primary
                ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#6C4CE0"))
                : Brushes.White,
            Foreground = primary
                ? Brushes.White
                : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3C4254")),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(primary ? "#6C4CE0" : "#DDDDE7")),
            Cursor = System.Windows.Input.Cursors.Hand
        };
    }

    private async Task InitAsync()
    {
        try
        {
            var dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "webview2");
            Directory.CreateDirectory(dataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await _web.EnsureCoreWebView2Async(env);
            _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _web.CoreWebView2.NavigationCompleted += (_, _) => _ = PollAsync();
            _web.Source = new Uri($"https://{_host}/");
            _status.Text = $"正在打开 https://{_host}/ …";
            _timer.Start();
            if (DemoMode) _status.Text = "演示：等待扫码登录（未连接真实页面）";
        }
        catch (Exception ex)
        {
            LastError = "WebView2 初始化失败：" + ex.Message;
            _status.Text = "WebView2 初始化失败";
            _detail.Text = "本机可能缺少「Microsoft Edge WebView2 运行时」，安装后再试；也可以改用上一版的 Cookie 手工粘贴。" + ex.Message;
        }
    }

    private async Task ResetLoginAsync()
    {
        try
        {
            if (_web.CoreWebView2 == null) return;
            var cookies = await _web.CoreWebView2.CookieManager.GetCookiesAsync($"https://{_host}/");
            foreach (var cookie in cookies) _web.CoreWebView2.CookieManager.DeleteCookie(cookie);
            _cookieHeader = "";
            _saveButton.IsEnabled = false;
            _status.Text = "已清除本机登录态，正在重新加载…";
            _web.CoreWebView2.Navigate($"https://{_host}/");
        }
        catch (Exception ex)
        {
            _detail.Text = "清除登录态失败：" + ex.Message;
        }
    }

    private async Task PollAsync()
    {
        if (_saved || _web.CoreWebView2 == null) return;
        try
        {
            var cookies = await _web.CoreWebView2.CookieManager.GetCookiesAsync($"https://{_host}/");
            var header = BuildCookieHeader(cookies);
            if (header.Length == 0)
            {
                _status.Text = "等待页面加载…";
                _detail.Text = "页面加载出 Cookie 之后就能保存；等不到就关掉窗口，回设置里手工粘贴。";
                _saveButton.IsEnabled = false;
                return;
            }
            _cookieHeader = header;
            _saveButton.IsEnabled = true;
            if (HasSessionCookie(cookies))
            {
                _status.Text = $"已检测到登录态（{cookies.Count} 条 Cookie，含 HttpOnly）";
                _detail.Text = "点右下角「保存登录态」写入设置；之后导入飞书知识库表时图片会自动带上登录态下载。";
            }
            else
            {
                _status.Text = $"页面已加载（{cookies.Count} 条 Cookie），还没检测到登录态";
                _detail.Text = "在页面里扫码登录；确认已经登录的话，也可以直接点「保存登录态」。";
            }
        }
        catch (Exception ex)
        {
            _detail.Text = "读取登录态失败：" + ex.Message;
        }
    }

    internal WebView2 WebHost => _web;

    /// <summary>截图用：只抓网页内容（WebView2 是独立 HWND，WPF 截图抓不到它）。</summary>
    internal async Task<byte[]?> CapturePagePngAsync()
    {
        if (_web.CoreWebView2 == null) return null;
        try
        {
            using var stream = new MemoryStream();
            await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            return stream.ToArray();
        }
        catch
        {
            return null;
        }
    }

    internal void DemoFill(string header)
    {
        _cookieHeader = header;
        _saveButton.IsEnabled = true;
        _status.Text = "已获取登录态（演示数据）";
        _detail.Text = "点右下角「保存登录态」。";
    }
}
