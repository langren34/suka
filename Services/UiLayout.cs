using System;
using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

namespace ChatSnippet.Services;

/// <summary>
/// 面板的固定外观数值（v1.2.71 起不再提供界面调参，这套值就是最终形态）。
/// 卡片模板里这些键都走 DynamicResource，启动时由 <see cref="ApplyResources"/> 写进窗口资源；
/// 强调色只跟随设置里的主题（速卡紫 / Win11 蓝 / 速卡青 / 速卡橙），不再单独存一份自定义色。
/// </summary>
internal static class UiLayout
{
    // 窗口：竖长窄面板，起来时分类导航收着
    public const double PanelWidth = 384;
    public const double PanelHeight = 888;

    // 卡片
    public const int MaxCols = 2;
    public const double CardMaxWidth = 444;
    public const double CardGap = 12;
    public const double CardRadius = 9;

    /// <summary>常规描边的黑色占比（百分数）：22 就是看得清又不抢眼的那一档，深色只留给选中</summary>
    public const double StrokePercent = 22;

    // 文字
    public const double TitleSize = 14;
    public const double BodySize = 12;

    /// <summary>把几何与字号写进窗口资源（模板里这几个键都是 DynamicResource，写进去立刻重画一遍）</summary>
    public static void ApplyResources(ResourceDictionary r)
    {
        var a = (byte)Math.Round(Math.Clamp(StrokePercent, 0, 60) / 100 * 255);
        var stroke = new SolidColorBrush(Color.FromArgb(a, 0, 0, 0));
        stroke.Freeze();
        r["WinStroke"] = stroke;

        var gap = Math.Round(CardGap);
        r["CardMargin"] = new Thickness(0, 0, gap, gap);
        var radius = Math.Round(CardRadius);
        r["CardRadius"] = new CornerRadius(radius);
        var head = Math.Max(0, radius - 1);
        r["CardHeaderRadius"] = new CornerRadius(head, head, 0, 0);
        r["CardRingRadius"] = new CornerRadius(head);
        r["CardTitleSize"] = Math.Round(TitleSize * 2) / 2;
        r["CardBodySize"] = Math.Round(BodySize * 2) / 2;
        r["CardBodyLine"] = Math.Round(BodySize * 2) / 2 + 7;
    }

    /// <summary>强调色只由设置里的主题决定，这里只是把它重新应用一次（窗口重建、主题切换后调）</summary>
    public static void ApplyAccent() => Theme.Apply(Theme.Current);
}
