using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ChatSnippet.Views;

/// <summary>内容块类型信息（XAML ComboBox 数据源）</summary>
public sealed class BlockTypeInfo
{
    public string Value { get; set; } = "text";
    public string Label { get; set; } = "";
}

/// <summary>卡片编辑器：新建 / 编辑卡片</summary>
public partial class CardEditor : Window
{
    private readonly CardStore _store;
    private readonly Card _card;
    private readonly ObservableCollection<ContentBlock> _blocks;

    public CardEditor(CardStore store, Card? existing)
    {
        InitializeComponent();
        _store = store;
        _card = existing ?? new Card();

        Title = _card.Id == 0 ? "新建卡片" : "编辑卡片";
        DeleteBtn.Visibility = _card.Id == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_card.Id != 0)
        {
            TimeLine.Text = "更新于 " + _card.ExactTime;
            TimeLine.ToolTip = _card.ExactTimeTip;
            TimeLine.Visibility = Visibility.Visible;
        }

        TitleBox.Text = _card.Title;
        Cat1Box.Text = _card.Cat1;
        Cat2Box.Text = _card.Cat2;
        Cat3Box.Text = _card.Cat3;
        KeywordsBox.Text = _card.KeywordsRaw;
        FavoriteBox.IsChecked = _card.Favorite;

        _blocks = new ObservableCollection<ContentBlock>(_card.Blocks);
        BlocksList.ItemsSource = _blocks;
    }

    private void AddText_Click(object sender, RoutedEventArgs e)
        => _blocks.Add(new ContentBlock { Type = "text" });

    private void AddImg_Click(object sender, RoutedEventArgs e)
    {
        var block = new ContentBlock { Type = "img" };
        if (TryPickImage(block))
            _blocks.Add(block);
    }

    private void AddLink_Click(object sender, RoutedEventArgs e)
        => _blocks.Add(new ContentBlock { Type = "hyperlink" });

    private void BrowseImg_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ContentBlock b)
            TryPickImage(b);
    }

    private void RemoveBlock_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ContentBlock b)
            _blocks.Remove(b);
    }

    /// <summary>图片选择器：选完把本地路径和宽高写入块</summary>
    private static bool TryPickImage(ContentBlock block)
    {
        var ofd = new OpenFileDialog
        {
            Title = "选择图片",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp|所有文件|*.*"
        };
        if (ofd.ShowDialog() != true || string.IsNullOrWhiteSpace(ofd.FileName)) return false;

        block.Src = ofd.FileName;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(ofd.FileName);
            bmp.EndInit();
            block.Width = bmp.PixelWidth;
            block.Height = bmp.PixelHeight;
        }
        catch
        {
            // 取不到尺寸就保留 0，不影响复制
        }
        return true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveCard()) return;
        Close();
    }

    /// <summary>把界面内容写进卡片并落库；返回是否成功</summary>
    private bool SaveCard()
    {
        if (string.IsNullOrWhiteSpace(TitleBox.Text))
        {
            MessageBox.Show(this, "请填写标题", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            TitleBox.Focus();
            return false;
        }

        _card.Title = TitleBox.Text.Trim();
        _card.Cat1 = Cat1Box.Text.Trim();
        _card.Cat2 = Cat2Box.Text.Trim();
        _card.Cat3 = Cat3Box.Text.Trim();
        _card.KeywordsRaw = KeywordsBox.Text;
        _card.Favorite = FavoriteBox.IsChecked == true;
        _card.Blocks = _blocks.Where(IsBlockValid).ToList();

        if (!CardSignature.Apply(this, _card)) return false;
        _store.Save(_card);
        return true;
    }

    /// <summary>上传：先保存，再把这张卡直接写入飞书正式表</summary>
    private async void Upload_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveCard()) return;
        UploadBtn.IsEnabled = false;
        var old = UploadBtn.Content;
        UploadBtn.Content = "上传中";
        try
        {
            await CardUpload.UploadAsync(this, _store, _card);
        }
        finally
        {
            UploadBtn.Content = old;
            UploadBtn.IsEnabled = true;
        }
    }

    private static bool IsBlockValid(ContentBlock b) => b.Type switch
    {
        "text" => !string.IsNullOrWhiteSpace(b.Content),
        "img" => !string.IsNullOrWhiteSpace(b.Src),
        "hyperlink" => !string.IsNullOrWhiteSpace(b.Url),
        _ => false
    };

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_card.Id == 0) { Close(); return; }
        if (MessageBox.Show(this, $"确定删除「{_card.Title}」吗？", "删除确认",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _store.Delete(_card.Id);
        Close();
    }
}
