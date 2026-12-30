using System.Windows;
using ChatSnippet.Services;

namespace ChatSnippet.Views;

/// <summary>
/// 卡片编辑器里的「上传」动作：两表模式提交到待校验表等人工审核；单表模式直接写进正式表。
/// </summary>
internal static class CardUpload
{
    public static async Task UploadAsync(Window owner, CardStore store, Card card)
    {
        var settings = AppSettings.Load();
        if (!settings.FeishuConnected)
        {
            MessageBox.Show(owner, "还没有填飞书自建应用的凭证：设置 → 连接器 → 飞书，填 App ID / App Secret（不用扫码）。",
                "无法上传", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!settings.FeishuBitableTwoWayConfigured)
        {
            MessageBox.Show(owner, settings.FeishuSingleTable
                    ? "还没有填正式表 table_id：设置 → 连接器 → 多维表格同步。"
                    : "还没有填待校验表 table_id：设置 → 连接器 → 多维表格同步。",
                "无法上传", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var (ok, message) = await FeishuBitable.UploadCardAsync(settings, store, card);
            App.Log((ok ? "上传成功：" : "上传失败：") + message);
            MessageBox.Show(owner, message, ok ? "上传结果" : "上传失败",
                MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            App.Log("上传异常：" + ex);
            MessageBox.Show(owner, "上传异常：" + ex.Message, "上传失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
