using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChatSnippet.Services;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Views;

/// <summary>
/// 卡片签名：新建 / 编辑保存前问一句「这张卡是谁写的」。
/// 结果同时落到卡片的 Author 与设置里的默认签名（勾了「记住」才改设置）。
/// </summary>
public static class CardSignature
{
    /// <summary>自测与批量导入时跳过弹窗（这些路径没有用户在场）</summary>
    public static bool Suppress { get; set; }

    /// <summary>截图自测：窗口显示后自动拍一张再按默认签名确认</summary>
    public static bool Demo { get; set; }

    /// <summary>
    /// 返回签名文本；返回 null 表示用户取消（调用方应放弃这次保存）。
    /// 返回空串表示「跳过签名」：新建卡就没有作者，编辑卡保留原作者。
    /// </summary>
    public static string? Ask(Window? owner, Card card)
    {
        var settings = AppSettings.Load();
        var initial = string.IsNullOrWhiteSpace(card.Author) ? settings.SignatureOrDefault() : card.Author.Trim();
        var editing = !string.IsNullOrWhiteSpace(card.Author);

        var win = new Window
        {
            Title = editing ? "更新签名" : "新卡片签名",
            Width = 430,
            Height = 250,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F5F5FA")),
            FontFamily = new FontFamily("Microsoft YaHei UI")
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = editing ? "这张卡的作者会改成签名里这个人：" : "写上你的名字，卡片会记上作者，同步到飞书「作者」列：",
            FontSize = 12.5,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#5A6072")),
            TextWrapping = TextWrapping.Wrap
        });
        if (editing)
            root.Children.Add(new TextBlock
            {
                Text = "当前作者：" + card.Author.Trim(),
                FontSize = 11,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A90A0")),
                Margin = new Thickness(0, 4, 0, 0)
            });

        var box = new TextBox
        {
            Text = initial,
            Padding = new Thickness(8, 7, 8, 7),
            FontSize = 13,
            Margin = new Thickness(0, 12, 0, 0)
        };
        root.Children.Add(box);

        var remember = new CheckBox
        {
            Content = "记住这个名字，以后默认用它",
            FontSize = 11.5,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#5A6072")),
            Margin = new Thickness(0, 10, 0, 0),
            IsChecked = true   // 默认勾上：勾一次以后就不再问
        };
        root.Children.Add(remember);

        string? result = null;
        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var skip = new Button
        {
            Content = "跳过",
            Width = 76,
            Padding = new Thickness(0, 6, 0, 6),
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = editing ? "不改作者，保留原来的名字" : "这次不签，卡片先没有作者"
        };
        var cancel = new Button { Content = "取消", Width = 76, Padding = new Thickness(0, 6, 0, 6), Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button
        {
            Content = "签名并保存",
            Width = 106,
            Padding = new Thickness(0, 6, 0, 6),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#7C4DFF")),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            IsDefault = true
        };

        skip.Click += (_, _) => { result = ""; win.Close(); };
        cancel.Click += (_, _) => { result = null; win.Close(); };
        ok.Click += (_, _) =>
        {
            var name = box.Text.Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(win, "签名不能为空；不想签就点「跳过」。", "签名", MessageBoxButton.OK, MessageBoxImage.Information);
                box.Focus();
                return;
            }
            result = name;
            if (remember.IsChecked == true && settings.AuthorSignature.Trim() != name)
            {
                settings.AuthorSignature = name;
                settings.Save();
            }
            win.Close();
        };

        btns.Children.Add(skip);
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        root.Children.Add(btns);
        win.Content = root;

        win.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
            if (!Demo) return;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                        (int)win.ActualWidth, (int)win.ActualHeight, 96, 96,
                        System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(win);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var fs = System.IO.File.Create(System.IO.Path.Combine(
                        System.IO.Directory.GetCurrentDirectory(), "shot_signature.png"));
                    enc.Save(fs);
                }
                catch { /* 截图失败不影响自测结论 */ }
                result = initial.Length > 0 ? initial : "示例用户";
                win.Close();
            };
            timer.Start();
        };
        win.ShowDialog();
        return result;
    }

    /// <summary>
    /// 保存前统一走这里：自测/导入路径直接放行；用户点取消返回 false（放弃保存）。
    /// 设置里已经有签名（勾过「记住」或在设置里填过）就不再弹窗，直接按记住的名字签——
    /// 反复弹窗问同一个人没有意义，要换名字去设置里改。
    /// </summary>
    public static bool Apply(Window? owner, Card card)
    {
        if (Suppress) return true;
        var settings = AppSettings.Load();
        var remembered = settings.AuthorSignature.Trim();
        if (remembered.Length > 0)
        {
            card.Author = remembered;
            card.AuthorAt = DateTime.Now;
            return true;
        }
        var name = Ask(owner, card);
        if (name == null) return false;
        if (name.Length > 0)
        {
            card.Author = name;
            card.AuthorAt = DateTime.Now;
        }
        return true;
    }
}


