using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ChatSnippet.Services;

/// <summary>
/// 剪切板历史存储：独立数据库 <c>%APPDATA%\ChatSnippet\clipboard.db</c> + 同目录 <c>clip-assets</c>。
/// 与 cards.db 完全分离，删掉这两个东西只会清空历史，不影响任何卡片数据。
/// </summary>
public sealed class ClipStore
{
    private const int SchemaVersion = 1;

    public string DbPath { get; }
    public string AssetsDir { get; }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "clipboard.db");

    public ClipStore(string dbPath)
    {
        DbPath = dbPath;
        AssetsDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dbPath))!, "clip-assets");
        Directory.CreateDirectory(AssetsDir);
        Init();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection($"Data Source={DbPath}");
        conn.Open();
        return conn;
    }

    private void Init()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(DbPath))!);
        using var conn = Open();
        using (var check = conn.CreateCommand())
        {
            check.CommandText = "PRAGMA user_version";
            var version = Convert.ToInt32(check.ExecuteScalar() ?? 0);
            if (version > SchemaVersion)
                throw new InvalidOperationException($"剪切板数据库版本 {version} 比程序支持的 {SchemaVersion} 新，已跳过加载以免损坏数据");
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS clip_items(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    kind TEXT NOT NULL,
                    hash TEXT NOT NULL,
                    text TEXT NOT NULL DEFAULT '',
                    source TEXT NOT NULL DEFAULT '',
                    created_at INTEGER NOT NULL,
                    used_at INTEGER NOT NULL,
                    pinned INTEGER NOT NULL DEFAULT 0,
                    bytes INTEGER NOT NULL DEFAULT 0,
                    width INTEGER NOT NULL DEFAULT 0,
                    height INTEGER NOT NULL DEFAULT 0,
                    asset TEXT
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_clip_hash ON clip_items(hash);
                CREATE INDEX IF NOT EXISTS idx_clip_used ON clip_items(pinned DESC, used_at DESC);
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>入库：内容哈希已存在时只把它提到最前、刷新时间，不新增行</summary>
    public (bool Added, ClipItem Item) Add(ClipDraft draft)
    {
        var hash = Hash(draft);
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();

        using var conn = Open();
        using var find = conn.CreateCommand();
        find.CommandText = "SELECT id, kind, text, source, created_at, pinned, bytes, width, height, asset FROM clip_items WHERE hash = $h";
        find.Parameters.AddWithValue("$h", hash);
        using (var reader = find.ExecuteReader())
        {
            if (reader.Read())
            {
                var existing = Read(reader, hash);
                reader.Close();
                using var touch = conn.CreateCommand();
                touch.CommandText = "UPDATE clip_items SET used_at = $u WHERE id = $id";
                touch.Parameters.AddWithValue("$u", now);
                touch.Parameters.AddWithValue("$id", existing.Id);
                touch.ExecuteNonQuery();
                existing.CreatedAt = now;
                return (false, existing);
            }
        }

        var item = new ClipItem
        {
            Kind = draft.Kind,
            Hash = hash,
            Text = draft.Kind == "image" ? "" : draft.Text,
            Source = draft.Source,
            CreatedAt = now,
            Bytes = DraftBytes(draft),
            Width = draft.Width,
            Height = draft.Height
        };

        // 大内容/富文本/图片写附件文件，库里只留指针，避免数据库越滚越大
        if (draft.Kind == "rich")
        {
            var json = JsonSerializer.Serialize(new RichPayload { Plain = draft.Text, Html = draft.Html, Rtf = draft.Rtf });
            item.AssetPath = WriteAsset($"r-{hash[..16]}.json", Encoding.UTF8.GetBytes(json));
        }
        else if (draft.Kind == "image" && draft.PngBytes != null)
        {
            item.AssetPath = WriteAsset($"i-{hash[..16]}.png", draft.PngBytes);
        }
        else if (draft.Text.Length > 4000)
        {
            item.AssetPath = WriteAsset($"t-{hash[..16]}.txt", Encoding.UTF8.GetBytes(draft.Text));
        }

        using var insert = conn.CreateCommand();
        insert.CommandText = """
            INSERT INTO clip_items(kind, hash, text, source, created_at, used_at, pinned, bytes, width, height, asset)
            VALUES ($k, $h, $t, $s, $c, $c, 0, $b, $w, $ht, $a);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("$k", item.Kind);
        insert.Parameters.AddWithValue("$h", item.Hash);
        insert.Parameters.AddWithValue("$t", item.Text);
        insert.Parameters.AddWithValue("$s", item.Source);
        insert.Parameters.AddWithValue("$c", item.CreatedAt);
        insert.Parameters.AddWithValue("$b", item.Bytes);
        insert.Parameters.AddWithValue("$w", item.Width);
        insert.Parameters.AddWithValue("$ht", item.Height);
        insert.Parameters.AddWithValue("$a", (object?)item.AssetPath ?? DBNull.Value);
        item.Id = Convert.ToInt64(insert.ExecuteScalar() ?? 0L);
        return (true, item);
    }

    private string WriteAsset(string name, byte[] bytes)
    {
        var path = Path.Combine(AssetsDir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>按时间倒序查询；搜索命中纯文本内容</summary>
    public List<ClipItem> Query(string? search = null, int limit = 400)
    {
        var result = new List<ClipItem>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        var keyword = (search ?? "").Trim();
        cmd.CommandText = keyword.Length == 0
            ? "SELECT id, kind, text, source, created_at, pinned, bytes, width, height, asset FROM clip_items ORDER BY pinned DESC, used_at DESC LIMIT $n"
            : """
              SELECT id, kind, text, source, created_at, pinned, bytes, width, height, asset FROM clip_items
              WHERE text LIKE $q COLLATE NOCASE
              ORDER BY pinned DESC, used_at DESC LIMIT $n
              """;
        if (keyword.Length > 0) cmd.Parameters.AddWithValue("$q", "%" + keyword + "%");
        cmd.Parameters.AddWithValue("$n", limit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) result.Add(Read(reader, null));
        return result;
    }

    private static ClipItem Read(SqliteDataReader r, string? hash) => new()
    {
        Id = r.GetInt64(0),
        Kind = r.GetString(1),
        Text = r.GetString(2),
        Source = r.GetString(3),
        CreatedAt = r.GetInt64(4),
        Pinned = r.GetInt64(5) != 0,
        Bytes = r.GetInt64(6),
        Width = (int)r.GetInt64(7),
        Height = (int)r.GetInt64(8),
        AssetPath = r.IsDBNull(9) ? "" : r.GetString(9),
        Hash = hash ?? ""
    };

    public (int Count, int Images, long Bytes) Stats()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*), SUM(kind = 'image'), COALESCE(SUM(bytes), 0) FROM clip_items";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return (0, 0, 0);
        return (r.GetInt32(0), r.IsDBNull(1) ? 0 : r.GetInt32(1), r.IsDBNull(2) ? 0 : r.GetInt64(2));
    }

    /// <summary>把一条记录提到最前（复制/粘贴时调用，不改内容）</summary>
    public void Touch(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clip_items SET used_at = $u WHERE id = $id";
        cmd.Parameters.AddWithValue("$u", DateTimeOffset.Now.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void TogglePin(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clip_items SET pinned = 1 - pinned, used_at = $u WHERE id = $id";
        cmd.Parameters.AddWithValue("$u", DateTimeOffset.Now.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void Delete(long id)
    {
        using var conn = Open();
        string? asset = null;
        using (var read = conn.CreateCommand())
        {
            read.CommandText = "SELECT asset FROM clip_items WHERE id = $id";
            read.Parameters.AddWithValue("$id", id);
            asset = read.ExecuteScalar() as string;
        }
        using (var del = conn.CreateCommand())
        {
            del.CommandText = "DELETE FROM clip_items WHERE id = $id";
            del.Parameters.AddWithValue("$id", id);
            del.ExecuteNonQuery();
        }
        TryDeleteAsset(asset);
    }

    /// <summary>清空历史；keepPinned 为真时保留置顶记录</summary>
    public int Clear(bool keepPinned)
    {
        using var conn = Open();
        var assets = new List<string>();
        using (var q = conn.CreateCommand())
        {
            q.CommandText = keepPinned ? "SELECT asset FROM clip_items WHERE pinned = 0" : "SELECT asset FROM clip_items";
            using var r = q.ExecuteReader();
            while (r.Read()) if (!r.IsDBNull(0)) assets.Add(r.GetString(0));
        }
        using (var del = conn.CreateCommand())
        {
            del.CommandText = keepPinned ? "DELETE FROM clip_items WHERE pinned = 0" : "DELETE FROM clip_items";
            var affected = del.ExecuteNonQuery();
            foreach (var a in assets) TryDeleteAsset(a);
            return affected;
        }
    }

    /// <summary>
    /// 上限淘汰：只删「未置顶」里最旧的，直到条数、图片数、总字节都在限制内。
    /// 置顶记录既不参与删除也不占条数（与 vPaste 的收藏豁免一致）。
    /// </summary>
    public int EnforceLimits(int maxItems, int maxImages, long maxBytes)
    {
        var deleted = 0;
        using var conn = Open();
        while (true)
        {
            long id = 0;
            string? asset = null;
            int count, images;
            long bytes;
            using (var stat = conn.CreateCommand())
            {
                stat.CommandText = """
                    SELECT COUNT(*), SUM(kind = 'image'), COALESCE(SUM(bytes), 0),
                           COALESCE(SUM(CASE WHEN pinned = 0 THEN 1 ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN pinned = 0 AND kind = 'image' THEN 1 ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN pinned = 0 THEN bytes ELSE 0 END), 0)
                    FROM clip_items
                    """;
                using var r = stat.ExecuteReader();
                if (!r.Read()) break;
                count = r.GetInt32(3);
                images = r.GetInt32(4);
                bytes = r.GetInt64(5);
            }

            var over = count > maxItems || images > maxImages || bytes > maxBytes;
            if (!over) break;

            using (var pick = conn.CreateCommand())
            {
                pick.CommandText = "SELECT id, asset FROM clip_items WHERE pinned = 0 ORDER BY used_at ASC LIMIT 1";
                using var r = pick.ExecuteReader();
                if (!r.Read()) break;
                id = r.GetInt64(0);
                asset = r.IsDBNull(1) ? null : r.GetString(1);
            }

            using (var del = conn.CreateCommand())
            {
                del.CommandText = "DELETE FROM clip_items WHERE id = $id";
                del.Parameters.AddWithValue("$id", id);
                del.ExecuteNonQuery();
            }
            TryDeleteAsset(asset);
            deleted++;
            if (deleted > 2000) break; // 防御：异常数据不至于无限删
        }
        return deleted;
    }

    private static void TryDeleteAsset(string? path)
    {
        try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); }
        catch { /* 附件删不掉不影响主体 */ }
    }

    /// <summary>读取富文本附件（HTML + RTF + 纯文本）</summary>
    public sealed class RichPayload
    {
        public string Plain { get; set; } = "";
        public string Html { get; set; } = "";
        public string Rtf { get; set; } = "";
    }

    public static RichPayload? ReadRich(ClipItem item)
    {
        try
        {
            if (string.IsNullOrEmpty(item.AssetPath) || !File.Exists(item.AssetPath)) return null;
            return JsonSerializer.Deserialize<RichPayload>(File.ReadAllText(item.AssetPath));
        }
        catch { return null; }
    }

    private static string Hash(ClipDraft d)
    {
        using var sha = SHA256.Create();
        var ms = new MemoryStream();
        void W(string s) { var b = Encoding.UTF8.GetBytes(s); ms.Write(b, 0, b.Length); ms.WriteByte(0); }
        W(d.Kind);
        W(d.Text);
        W(d.Html);
        W(d.Rtf);
        if (d.PngBytes != null) ms.Write(d.PngBytes, 0, d.PngBytes.Length);
        ms.Position = 0;
        return Convert.ToHexString(sha.ComputeHash(ms)).ToLowerInvariant();
    }

    private static long DraftBytes(ClipDraft d)
    {
        long n = 0;
        if (d.Kind != "image") n += Encoding.UTF8.GetByteCount(d.Text);
        n += Encoding.UTF8.GetByteCount(d.Html) + Encoding.UTF8.GetByteCount(d.Rtf);
        if (d.PngBytes != null) n += d.PngBytes.Length;
        return n;
    }
}
