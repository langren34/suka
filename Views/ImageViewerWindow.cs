using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using ImageSource = System.Windows.Media.ImageSource;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Views;

/// <summary>
/// 编辑器与阅读界面共用的独立图片查看窗口。
/// 默认在窗口内完整显示，可切到原始尺寸；缩放只改变查看效果，不回写卡片。
/// </summary>
public sealed class ImageViewerWindow : Window
{
    private readonly Image _image;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _zoomText;
    private double _zoom = 1.0;
    private bool _fit = true;

    internal ImageSource ViewSource { get; }
    internal static ImageViewerWindow? LastShownForTest { get; private set; }

    private ImageViewerWindow(ImageSource source)
    {
        ViewSource = source;
        Title = $"查看图片 · {source.Width:0}×{source.Height:0}";
        MinWidth = 360;
        MinHeight = 300;
        var work = SystemParameters.WorkArea;
        Width = Math.Min(work.Width * 0.85, Math.Max(420, source.Width + 48));
        Height = Math.Min(work.Height * 0.85, Math.Max(340, source.Height + 116));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SnapsToDevicePixels = true;
        Background = Brushes.White;
        FontFamily = new FontFamily("Microsoft YaHei UI");

        _image = new Image
        {
            Source = source,
            Stretch = Stretch.Uniform,
            Cursor = Cursors.Hand,
            ToolTip = "Ctrl + 滚轮缩放；双击切换原始尺寸 / 适应窗口"
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _image.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount < 2) return;
            if (_fit) ShowActualSize(); else FitToWindow();
            e.Handled = true;
        };

        _scroll = new ScrollViewer
        {
            Content = _image,
            Background = new SolidColorBrush(Color.FromRgb(31, 31, 31)),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false
        };
        _scroll.SizeChanged += (_, _) =>
        {
            if (_fit && IsLoaded) FitToWindow();
        };

        _zoomText = new TextBlock
        {
            Text = "100%",
            Width = 58,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(80, 80, 80)),
            FontSize = 12
        };
        var fitButton = MakeButton("适应窗口", "在窗口内完整显示图片（Ctrl+0）", FitToWindow);
        var actualButton = MakeButton("原始尺寸", "按图片实际像素显示（Ctrl+1）", ShowActualSize);
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(10, 7, 10, 7),
            Children =
            {
                MakeButton("−", "缩小", () => ZoomBy(1.0 / 1.2)),
                _zoomText,
                MakeButton("＋", "放大", () => ZoomBy(1.2)),
                actualButton,
                fitButton
            }
        };
        var bar = new Border
        {
            Child = tools,
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(225, 225, 225)),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(bar, 0);
        Grid.SetRow(_scroll, 1);
        layout.Children.Add(bar);
        layout.Children.Add(_scroll);
        Content = layout;

        Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(FitToWindow), DispatcherPriority.Loaded);
        PreviewMouseWheel += OnPreviewMouseWheel;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>从正文图片打开查看器；同一图片重复双击时激活已有窗口。</summary>
    public static ImageViewerWindow? ShowFor(Image? image)
    {
        if (image?.Source == null || image.Source.Width <= 0 || image.Source.Height <= 0) return null;
        var owner = Window.GetWindow(image);
        var existing = Application.Current.Windows.OfType<ImageViewerWindow>()
            .FirstOrDefault(w => ReferenceEquals(w.ViewSource, image.Source));
        if (existing != null)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            // 编辑器是置顶窗口时，查看器也必须置顶，否则可能创建成功却被编辑器遮住。
            if (existing.Owner?.Topmost == true || owner?.Topmost == true) existing.Topmost = true;
            existing.Show();
            existing.Activate();
            existing.Focus();
            LastShownForTest = existing;
            return existing;
        }

        var viewer = new ImageViewerWindow(image.Source);
        if (owner != null && !ReferenceEquals(owner, viewer))
        {
            viewer.Owner = owner;
            viewer.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            viewer.Topmost = owner.Topmost;
        }
        LastShownForTest = viewer;
        viewer.Show();
        viewer.Activate();
        viewer.Focus();
        return viewer;
    }

    private Button MakeButton(string text, string tip, Action action)
    {
        var button = new Button
        {
            Content = text,
            ToolTip = tip,
            Margin = new Thickness(3, 0, 3, 0),
            Padding = new Thickness(10, 4, 10, 4),
            MinHeight = 28,
            FontSize = 12,
            Cursor = Cursors.Hand
        };
        button.Click += (_, _) => action();
        return button;
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        ZoomBy(e.Delta > 0 ? 1.2 : 1.0 / 1.2);
        e.Handled = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        if (e.Key == Key.D0 || e.Key == Key.NumPad0)
        {
            FitToWindow();
            e.Handled = true;
        }
        else if (e.Key == Key.D1 || e.Key == Key.NumPad1)
        {
            ShowActualSize();
            e.Handled = true;
        }
    }

    private void ZoomBy(double factor)
    {
        _fit = false;
        _zoom = Math.Clamp(_zoom * factor, 0.05, 16);
        ApplyZoom();
    }

    private void ShowActualSize()
    {
        _fit = false;
        _zoom = 1;
        ApplyZoom();
    }

    private void FitToWindow()
    {
        if (ViewSource.Width <= 0 || ViewSource.Height <= 0 || _scroll.ActualWidth < 20 || _scroll.ActualHeight < 20) return;
        var scale = Math.Min((_scroll.ActualWidth - 4) / ViewSource.Width,
            (_scroll.ActualHeight - 4) / ViewSource.Height);
        // 小图默认保持原始大小，大图缩到窗口内；用户仍可按“＋”放大。
        _zoom = Math.Clamp(Math.Min(1, scale), 0.05, 16);
        _fit = true;
        ApplyZoom();
    }

    private void ApplyZoom()
    {
        _image.Width = Math.Max(1, ViewSource.Width * _zoom);
        _image.Height = Math.Max(1, ViewSource.Height * _zoom);
        _zoomText.Text = $"{_zoom * 100:0}%";
    }
}
