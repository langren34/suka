using System.Windows;
using System.Windows.Media;

namespace ChatSnippet.Services;

/// <summary>
/// 强调色主题（v1.2.5）：品牌紫 / Windows 11 系统蓝，在设置-通用-外观里切换。
/// 中性色固定走 Win11 浅色规范（#F3F3F3 窗口 / #FAFAFA 内容面 / 白卡片），只有强调色随主题变化。
/// 界面里一律用 DynamicResource 取 Accent* 画刷，切换时即时全局刷新。
/// </summary>
public static class Theme
{
    public const string Purple = "purple";
    public const string Blue = "blue";
    public const string Teal = "teal";
    public const string Orange = "orange";

    /// <summary>一套强调色：主色 / 悬停 / 按下 / 浅底 / 浅底悬停 / 深字 / 描边 / 卡片头部色带 / 色带分隔线</summary>
    public sealed record Scheme(string Id, string Label, string Note,
        string Accent, string Hover, string Press, string Soft, string SoftHover, string Ink, string Line,
        string Band, string BandLine);

    public static readonly Scheme Brand = new(Purple, "速卡紫", "程序原有的品牌色，识别度高",
        "#6E58E2", "#5A45C8", "#4C3AA8", "#EFEBFD", "#E3DCFA", "#5B45C0", "#D9D1F6", "#F8F6FE", "#EDE8FB");

    public static readonly Scheme SystemBlue = new(Blue, "Windows 11 蓝", "跟随系统控件的强调蓝，最像原生应用",
        "#0F6CBD", "#115EA3", "#0C3B5E", "#E8F1FA", "#D8E7F5", "#0E5C9D", "#C9DDF0", "#F5FAFE", "#E2EDF8");

    /// <summary>v1.2.69 增补：青 / 橙两套，卡片密集时换色更容易一眼分辨</summary>
    public static readonly Scheme TealScheme = new(Teal, "速卡青", "冷静的青绿，长时间看不累",
        "#0E9587", "#0B7D71", "#096B61", "#E4F4F1", "#D2ECE7", "#0A6E64", "#C7E5E0", "#F4FBFA", "#DFF1EE");

    public static readonly Scheme OrangeScheme = new(Orange, "速卡橙", "偏暖的橙，和卡片里的暖色提示不打架",
        "#C2410C", "#A83808", "#8F3007", "#FBEBE3", "#F7DCCF", "#9A3208", "#F0D2C2", "#FDF6F2", "#F6E1D6");

    public static IEnumerable<Scheme> All => new[] { Brand, SystemBlue, TealScheme, OrangeScheme };

    /// <summary>当前主题 id（settings.json 里存这个）</summary>
    public static string Current { get; private set; } = Purple;

    public static Scheme Active => ById(Current);

    public static string Normalize(string? id) =>
        string.Equals(id, Blue, StringComparison.OrdinalIgnoreCase) ? Blue
        : string.Equals(id, Teal, StringComparison.OrdinalIgnoreCase) ? Teal
        : string.Equals(id, Orange, StringComparison.OrdinalIgnoreCase) ? Orange
        : Purple;

    public static Scheme ById(string? id) => Normalize(id) switch
    {
        Blue => SystemBlue,
        Teal => TealScheme,
        Orange => OrangeScheme,
        _ => Brand
    };

    /// <summary>把主题写进应用级资源；重复调用即热切换，所有 DynamicResource 自动更新</summary>
    public static void Apply(string? id)
    {
        Current = Normalize(id);
        var s = Active;
        var app = Application.Current;
        if (app == null) return;
        var r = app.Resources;
        r["AccentBrush"] = Solid(s.Accent);
        r["AccentHoverBrush"] = Solid(s.Hover);
        r["AccentPressBrush"] = Solid(s.Press);
        r["AccentSoftBrush"] = Solid(s.Soft);
        r["AccentSoftHoverBrush"] = Solid(s.SoftHover);
        r["AccentInkBrush"] = Solid(s.Ink);
        r["AccentLineBrush"] = Solid(s.Line);
        r["AccentBandBrush"] = Solid(s.Band);
        r["AccentBandLineBrush"] = Solid(s.BandLine);
        r["AccentTitleBrush"] = Gradient(s.Soft, "#00FFFFFF");
    }

    /// <summary>标题带用的横向渐进色：左浓右淡，末端透明，落在白卡上自然过渡</summary>
    public static LinearGradientBrush Gradient(string fromHex, string toHex)
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0.5),
            EndPoint = new System.Windows.Point(1, 0.5)
        };
        b.GradientStops.Add(new GradientStop(Parse(fromHex), 0));
        b.GradientStops.Add(new GradientStop(Parse(fromHex), 0.34));
        b.GradientStops.Add(new GradientStop(Parse(toHex), 1));
        b.Freeze();
        return b;
    }

    private static System.Windows.Media.Color Parse(string hex) =>
        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);

    public static SolidColorBrush Solid(string hex)
    {
        var b = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}






