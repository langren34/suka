using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Views;

/// <summary>插入链接对话框：输入显示名 + 链接地址（无需先选中文字）</summary>
public static class LinkDialog
{
    public static (string text, string url)? Show(Window owner, string? prefillText = null)
    {
        var win = new Window
        {
            Title = "插入链接",
            Width = 480,
            Height = 260,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F5F5FA")),
            FontFamily = new FontFamily("Microsoft YaHei UI")
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "显示文字（留空则显示链接地址）", Margin = new Thickness(0, 0, 0, 6) });
        var textBox = new TextBox
        {
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 0, 12),
            Text = prefillText ?? ""
        };
        root.Children.Add(textBox);
        root.Children.Add(new TextBlock { Text = "链接地址（https:// 开头）", Margin = new Thickness(0, 0, 0, 6) });
        var urlBox = new TextBox { Padding = new Thickness(6) };
        root.Children.Add(urlBox);

        (string, string)? result = null;
        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var cancel = new Button { Content = "取消", Width = 80, Padding = new Thickness(0, 6, 0, 6), Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button
        {
            Content = "插入",
            Width = 80,
            Padding = new Thickness(0, 6, 0, 6),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#7C4DFF")),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            IsDefault = true
        };
        cancel.Click += (_, _) => win.Close();
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(urlBox.Text)) { urlBox.Focus(); return; }
            result = (textBox.Text.Trim(), urlBox.Text.Trim());
            win.Close();
        };
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        root.Children.Add(btns);

        win.Content = root;
        win.Loaded += (_, _) =>
        {
            if (string.IsNullOrEmpty(prefillText)) { textBox.Focus(); textBox.SelectAll(); }
            else urlBox.Focus(); // 已带入选区文字，直接填链接地址
        };
        win.ShowDialog();
        return result;
    }
}
