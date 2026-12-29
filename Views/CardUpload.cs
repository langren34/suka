using System.Windows;
using ChatSnippet.Services;

namespace ChatSnippet.Views;

/// <summary>卡片编辑器里的「上传」动作：把当前卡片提交到飞书待校验表，等人工审核。</summary>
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
        if (settings.FeishuBitablePendingTableId.Trim().Length == 0)
        {
            MessageBox.Show(owner, "还没有填待校验表 table_id：设置 → 连接器 → 多维表格同步。",
                "无法上传", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var (ok, message) = await FeishuBitable.UploadCardAsync(settings, store, card);
            App.Log((ok ? "上传待校验成功：" : "上传待校验失败：") + message);
            MessageBox.Show(owner, message, ok ? "上传结果" : "上传失败",
                MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            App.Log("上传待校验异常：" + ex);
            MessageBox.Show(owner, "上传异常：" + ex.Message, "上传失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
