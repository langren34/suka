using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace ChatSnippet.Services;

/// <summary>
/// 界面调参（v1.2.68）：把面板里那些「看一眼就知道差多少」的数抽出来，用户自己拖滑块，
/// 改完即时生效并可存档到 %APPDATA%\ChatSnippet\ui-theme.json，下次启动照这套来。
/// 目的不是做主题编辑器，而是把「我说这里窄了两像素」这种来回沟通换成直接拖。
/// </summary>
public static class UiTuner
{
    // 面板
    public static double PanelWidth = 580;
    public static double PanelHeight = 620;

    // 卡片
    public static int MaxCols = 2;
    public static double CardMaxWidth = 460;
    public static double CardGap = 12;
    public static double CardRadius = 8;

    /// <summary>常规描边的黑色占比（百分数）：22 就是现在的默认，0 等于没有边</summary>
    public static double StrokePercent = 22;

    // 文字
    public static double TitleSize = 13.5;
    public static double BodySize = 12;

    /// <summary>自定义主色（#RRGGBB）；空串表示跟随设置里的主题</summary>
    public static string Accent = "";

    public static bool IsDefault =>
        Math.Abs(PanelWidth - 580) < .5 && Math.Abs(PanelHeight - 620) < .5 &&
        MaxCols == 2 && Math.Abs(CardMaxWidth - 460) < .5 && Math.Abs(CardGap - 12) < .5 &&
        Math.Abs(CardRadius - 8) < .5 && Math.Abs(StrokePercent - 22) < .5 &&
        Math.Abs(TitleSize - 13.5) < .01 && Math.Abs(BodySize - 12) < .01 && Accent.Length == 0;

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "ui-theme.json");

    sealed class Dto
    {
        public double PanelWidth { get; set; } = 580;
        public double PanelHeight { get; set; } = 620;
        public int MaxCols { get; set; } = 2;
        public double CardMaxWidth { get; set; } = 460;
        public double CardGap { get; set; } = 12;
        public double CardRadius { get; set; } = 8;
        public double StrokePercent { get; set; } = 22;
        public double TitleSize { get; set; } = 13.5;
        public double BodySize { get; set; } = 12;
        public string Accent { get; set; } = "";
    }

    /// <summary>读存档；文件坏了就当没存过，不影响启动</summary>
    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var d = JsonSerializer.Deserialize<Dto>(File.ReadAllText(FilePath));
            if (d == null) return;
            PanelWidth = Clamp(d.PanelWidth, 380, 1200, 580);
            PanelHeight = Clamp(d.PanelHeight, 420, 1200, 620);
            MaxCols = Math.Clamp(d.MaxCols, 1, 2);
            CardMaxWidth = Clamp(d.CardMaxWidth, 240, 620, 460);
            CardGap = Clamp(d.CardGap, 0, 24, 12);
            CardRadius = Clamp(d.CardRadius, 0, 20, 8);
            StrokePercent = Clamp(d.StrokePercent, 0, 60, 22);
            TitleSize = Clamp(d.TitleSize, 11, 18, 13.5);
            BodySize = Clamp(d.BodySize, 10, 16, 12);
            Accent = d.Accent ?? "";
        }
        catch { /* 存档不可读就用默认值 */ }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var d = new Dto
            {
                PanelWidth = PanelWidth, PanelHeight = PanelHeight, MaxCols = MaxCols,
                CardMaxWidth = CardMaxWidth, CardGap = CardGap, CardRadius = CardRadius,
                StrokePercent = StrokePercent, TitleSize = TitleSize, BodySize = BodySize, Accent = Accent
            };
            File.WriteAllText(FilePath, JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 写不进去不影响当前会话里已经生效的调整 */ }
    }

    public static void Reset()
    {
        PanelWidth = 580; PanelHeight = 620; MaxCols = 2; CardMaxWidth = 460;
        CardGap = 12; CardRadius = 8; StrokePercent = 22; TitleSize = 13.5; BodySize = 12; Accent = "";
    }

    /// <summary>把当前参数写进面板的资源（模板里这些键都是 DynamicResource，写进去立刻重画）</summary>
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

    /// <summary>主色：留空跟随设置里的主题；填了就用它派生全套强调色（悬停/浅底/深字/色带）。写在应用级资源上，所有窗口一起变</summary>
    public static void ApplyAccent()
    {
        var r = Application.Current?.Resources;
        if (r == null) return;
        if (Accent.Length == 0) { Theme.Apply(Theme.Current); return; }
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(Accent); }
        catch { Theme.Apply(Theme.Current); return; }

        r["AccentBrush"] = Theme.Solid(Hex(c));
        r["AccentHoverBrush"] = Theme.Solid(Hex(Mix(c, Colors.Black, 0.12)));
        r["AccentPressBrush"] = Theme.Solid(Hex(Mix(c, Colors.Black, 0.24)));
        r["AccentSoftBrush"] = Theme.Solid(Hex(Mix(c, Colors.White, 0.88)));
        r["AccentSoftHoverBrush"] = Theme.Solid(Hex(Mix(c, Colors.White, 0.80)));
        r["AccentInkBrush"] = Theme.Solid(Hex(Mix(c, Colors.Black, 0.38)));
        r["AccentLineBrush"] = Theme.Solid(Hex(Mix(c, Colors.White, 0.78)));
        r["AccentBandBrush"] = Theme.Solid(Hex(Mix(c, Colors.White, 0.96)));
        r["AccentBandLineBrush"] = Theme.Solid(Hex(Mix(c, Colors.White, 0.88)));
        r["AccentTitleBrush"] = Theme.Gradient(Hex(Mix(c, Colors.White, 0.88)), "#00FFFFFF");
    }

    static double Clamp(double v, double min, double max, double fallback) =>
        double.IsNaN(v) || double.IsInfinity(v) ? fallback : Math.Clamp(v, min, max);

    static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        255,
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
