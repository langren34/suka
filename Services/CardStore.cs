using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ChatSnippet;

public sealed record CardImportResult(int Inserted, int Updated, int Skipped, string BackupPath);
public sealed record CardFontNormalizationResult(int Scanned, int Updated, int Unchanged, string BackupPath);

/// <summary>卡片存储：SQLite 持久化 + 内存搜索打分</summary>
public sealed class CardStore
{
    private readonly string _dbPath;
    private readonly bool _seedIfEmpty;
    public List<Card> Cards { get; private set; } = new();
    public string DatabasePath => _dbPath;

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public CardStore(string? databasePath = null, bool seedIfEmpty = true)
    {
        // 环境变量 CHATSNIPPET_DB 可把数据目录指到别处，便于用副本库做验证，不碰真实卡片
        _dbPath = databasePath
                  ?? Environment.GetEnvironmentVariable("CHATSNIPPET_DB")
                  ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "cards.db");
        _seedIfEmpty = seedIfEmpty;
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);

        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS cards(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    title TEXT NOT NULL,
                    cat1 TEXT DEFAULT '',
                    cat2 TEXT DEFAULT '',
                    cat3 TEXT DEFAULT '',
                    keywords TEXT DEFAULT '',
                    blocks TEXT DEFAULT '[]',
                    favorite INTEGER DEFAULT 0,
                    updated_at TEXT DEFAULT '',
                    rich_xaml TEXT DEFAULT '',
                    plain_text TEXT DEFAULT '',
                    source_id TEXT DEFAULT '',
                    ocr_text TEXT DEFAULT '',
                    ocr_key TEXT DEFAULT '',
                    uid TEXT DEFAULT '',
                    pending_id TEXT DEFAULT '',
                    author TEXT DEFAULT '',
                    author_at TEXT DEFAULT ''
                );
                """;
            cmd.ExecuteNonQuery();
        }
        MigrateRichColumns();

        Reload();
        if (_seedIfEmpty && Cards.Count == 0) Seed();
    }

    /// <summary>老库升级：补富文本与外部导入编号列，并建立非空编号唯一索引。</summary>
    private void MigrateRichColumns()
    {
        using var c = Open();
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(cards)";
            using var r = cmd.ExecuteReader();
            while (r.Read()) existing.Add(r.GetString(1));
        }
        foreach (var col in new[] { "rich_xaml", "plain_text", "source_id", "ocr_text", "ocr_key", "uid", "pending_id", "author", "author_at" })
        {
            if (existing.Contains(col)) continue;
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"ALTER TABLE cards ADD COLUMN {col} TEXT DEFAULT ''";
            cmd.ExecuteNonQuery();
        }
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS ux_cards_source_id ON cards(source_id) WHERE source_id IS NOT NULL AND source_id <> ''";
            cmd.ExecuteNonQuery();
        }
        BackfillUids();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS ux_cards_uid ON cards(uid) WHERE uid IS NOT NULL AND uid <> ''";
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>老库补卡片码：按 id + 标题 + 更新时间派生，重复执行结果不变</summary>
    private void BackfillUids()
    {
        using var c = Open();
        var rows = new List<(long Id, string Title, string Updated)>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT id,title,IFNULL(updated_at,'') FROM cards WHERE IFNULL(uid,'') = ''";
            using var r = cmd.ExecuteReader();
            while (r.Read()) rows.Add((r.GetInt64(0), r.IsDBNull(1) ? "" : r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2)));
        }
        foreach (var (id, title, updated) in rows)
        {
            var when = DateTime.TryParse(updated, out var d) ? d : DateTime.Now;
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE cards SET uid=$uid WHERE id=$id";
            cmd.Parameters.AddWithValue("$uid", Services.CardCode.Derive(id, title, when));
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection($"Data Source={_dbPath}");
        c.Open();
        return c;
    }

    private static Card Read(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        Title = r.IsDBNull(1) ? "" : r.GetString(1),
        Cat1 = r.IsDBNull(2) ? "" : r.GetString(2),
        Cat2 = r.IsDBNull(3) ? "" : r.GetString(3),
        Cat3 = r.IsDBNull(4) ? "" : r.GetString(4),
        KeywordsRaw = r.IsDBNull(5) ? "" : r.GetString(5),
        Blocks = (r.IsDBNull(6) ? null : JsonSerializer.Deserialize<List<ContentBlock>>(r.GetString(6), JsonOpt)) ?? new(),
        Favorite = !r.IsDBNull(7) && r.GetInt64(7) != 0,
        UpdatedAt = r.IsDBNull(8) || !DateTime.TryParse(r.GetString(8), out var d) ? DateTime.Now : d,
        RichXaml = r.IsDBNull(9) ? "" : r.GetString(9),
        PlainText = r.IsDBNull(10) ? "" : r.GetString(10),
        SourceId = r.IsDBNull(11) ? "" : r.GetString(11),
        OcrText = r.IsDBNull(12) ? "" : r.GetString(12),
        OcrKey = r.IsDBNull(13) ? "" : r.GetString(13),
        Uid = r.IsDBNull(14) ? "" : r.GetString(14),
        PendingRecordId = r.IsDBNull(15) ? "" : r.GetString(15),
        Author = r.FieldCount > 16 && !r.IsDBNull(16) ? r.GetString(16) : "",
        AuthorAt = r.FieldCount > 17 && !r.IsDBNull(17) && DateTime.TryParse(r.GetString(17), out var aa) ? aa : null
    };

    public void Reload()
    {
        var list = new List<Card>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id,title,cat1,cat2,cat3,keywords,blocks,favorite,updated_at,rich_xaml,plain_text,source_id,ocr_text,ocr_key,uid,pending_id,author,author_at FROM cards";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Read(r));
        Cards = list;
    }

    public void Save(Card card)
    {
        card.UpdatedAt = DateTime.Now;
        if (string.IsNullOrWhiteSpace(card.Uid)) card.Uid = Services.CardCode.New();
        var blocksJson = JsonSerializer.Serialize(card.Blocks, JsonOpt);
        using var c = Open();

        if (card.Id == 0)
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = """
                    INSERT INTO cards(title,cat1,cat2,cat3,keywords,blocks,favorite,updated_at,rich_xaml,plain_text,source_id,uid,pending_id,author,author_at)
                    VALUES($t,$c1,$c2,$c3,$k,$b,$f,$u,$rx,$pt,$sid,$uid,$pend,$au,$aat)
                    """;
                Bind(cmd, card, blocksJson);
                BindIdentity(cmd, card);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT last_insert_rowid()";
                card.Id = (long)(cmd.ExecuteScalar() ?? 0L);
            }
        }
        else
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                UPDATE cards SET title=$t,cat1=$c1,cat2=$c2,cat3=$c3,keywords=$k,blocks=$b,favorite=$f,updated_at=$u,
                    rich_xaml=$rx,plain_text=$pt,source_id=$sid,uid=$uid,pending_id=$pend,author=$au,author_at=$aat
                WHERE id=$id
                """;
            Bind(cmd, card, blocksJson);
            BindIdentity(cmd, card);
            cmd.Parameters.AddWithValue("$id", card.Id);
            cmd.ExecuteNonQuery();
        }
        Reload();
        Services.OcrQueue.OnCardSaved(card);
    }

    /// <summary>后台识别写回图片文字：只改 ocr_text / ocr_key，不动正文与更新时间</summary>
    public void SetOcrText(long id, string text, string key)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE cards SET ocr_text=$t, ocr_key=$k WHERE id=$id";
        cmd.Parameters.AddWithValue("$t", text ?? "");
        cmd.Parameters.AddWithValue("$k", key ?? "");
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        var cached = Cards.FirstOrDefault(x => x.Id == id);
        cached?.InvalidateSearchCaches();
    }

    private static void Bind(SqliteCommand cmd, Card card, string blocksJson)
    {
        cmd.Parameters.AddWithValue("$t", card.Title ?? "");
        cmd.Parameters.AddWithValue("$c1", card.Cat1 ?? "");
        cmd.Parameters.AddWithValue("$c2", card.Cat2 ?? "");
        cmd.Parameters.AddWithValue("$c3", card.Cat3 ?? "");
        cmd.Parameters.AddWithValue("$k", card.KeywordsRaw ?? "");
        cmd.Parameters.AddWithValue("$b", blocksJson);
        cmd.Parameters.AddWithValue("$f", card.Favorite ? 1L : 0L);
        cmd.Parameters.AddWithValue("$u", card.UpdatedAt.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$rx", card.RichXaml ?? "");
        cmd.Parameters.AddWithValue("$pt", card.PlainText ?? "");
        cmd.Parameters.AddWithValue("$sid", card.SourceId ?? "");
        cmd.Parameters.AddWithValue("$au", card.Author ?? "");
        cmd.Parameters.AddWithValue("$aat", card.AuthorAt is { } at ? at.ToString("yyyy-MM-dd HH:mm:ss") : "");
    }

    /// <summary>卡片码与待校验记录号：身份相关字段，导入覆盖正文时不能乱动</summary>
    private static void BindIdentity(SqliteCommand cmd, Card card)
    {
        if (string.IsNullOrWhiteSpace(card.Uid)) card.Uid = Services.CardCode.New();
        cmd.Parameters.AddWithValue("$uid", card.Uid);
        cmd.Parameters.AddWithValue("$pend", card.PendingRecordId ?? "");
    }

    /// <summary>
    /// 只改分类：不动正文，但更新时间要跟着走。
    /// 分类是会上传的字段之一，时间戳不动的话批量上传会按「和表里一致」跳过，看着像没反应。
    /// </summary>
    public void MoveCategory(Card card, string c1, string c2, string c3)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE cards SET cat1=$c1,cat2=$c2,cat3=$c3,updated_at=$u WHERE id=$id";
        cmd.Parameters.AddWithValue("$c1", c1 ?? "");
        cmd.Parameters.AddWithValue("$c2", c2 ?? "");
        cmd.Parameters.AddWithValue("$c3", c3 ?? "");
        cmd.Parameters.AddWithValue("$u", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$id", card.Id);
        cmd.ExecuteNonQuery();
        Reload();
    }

    public void Delete(long id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM cards WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        Reload();
    }

    /// <summary>
    /// 只改收藏这一列：不写整张卡、不重载全库、不动更新时间。
    /// 之前走 Save() 会 Reload() 整个库并换掉所有 Card 实例，导致星标不变色、下一次刷新重算全部缓存（明显卡顿）。
    /// </summary>
    public void SetFavorite(Card card, bool favorite)
    {
        card.Favorite = favorite; // 属性变化会通知界面，星标立即变色
        if (card.Id <= 0) return;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE cards SET favorite=$f WHERE id=$id";
        cmd.Parameters.AddWithValue("$f", favorite ? 1L : 0L);
        cmd.Parameters.AddWithValue("$id", card.Id);
        cmd.ExecuteNonQuery();
    }

    public void ToggleFavorite(Card card) => SetFavorite(card, !card.Favorite);

    /// <summary>按卡片码找卡：跨端同步以码为准，不依赖飞书 record_id</summary>
    public Card? FindByUid(string? uid)
    {
        if (string.IsNullOrWhiteSpace(uid)) return null;
        return Cards.FirstOrDefault(c => string.Equals(c.Uid, uid.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>只改「已上传到待校验表」的记录号：不算内容变更，不动更新时间</summary>
    public void SetPendingRecordId(Card card, string recordId)
    {
        card.PendingRecordId = recordId ?? "";
        if (card.Id <= 0) return;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE cards SET pending_id=$p WHERE id=$id";
        cmd.Parameters.AddWithValue("$p", card.PendingRecordId);
        cmd.Parameters.AddWithValue("$id", card.Id);
        cmd.ExecuteNonQuery();
        // 库里缓存的可能是另一个实例（Save 会 Reload 换新对象），同步过去，避免调用方与 store 状态不一致
        var cached = Cards.FirstOrDefault(x => x.Id == card.Id);
        if (cached != null && !ReferenceEquals(cached, card)) cached.PendingRecordId = card.PendingRecordId;
    }

    /// <summary>
    /// 只改「这张卡在正式表里的记录号」（单表模式上传后立刻挂上，下次改动直接覆盖同一行）：
    /// 不算内容变更，不动更新时间。
    /// </summary>
    public void SetSourceId(Card card, string recordId)
    {
        card.SourceId = recordId ?? "";
        if (card.Id <= 0) return;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE cards SET source_id=$s WHERE id=$id";
        cmd.Parameters.AddWithValue("$s", card.SourceId);
        cmd.Parameters.AddWithValue("$id", card.Id);
        cmd.ExecuteNonQuery();
        var cached = Cards.FirstOrDefault(x => x.Id == card.Id);
        if (cached != null && !ReferenceEquals(cached, card)) cached.SourceId = card.SourceId;
    }

    /// <summary>自测用：直接读库里的收藏值，确认写盘生效</summary>
    public bool FavoriteInDb(long id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT favorite FROM cards WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        var v = cmd.ExecuteScalar();
        return v != null && Convert.ToInt64(v) != 0;
    }

    /// <summary>导入预览使用与正式导入一致的匹配规则：优先固定编号，其次仅匹配尚未绑定的同分类同标题手工卡。</summary>
    public Card? FindImportMatch(Card card)
    {
        if (!string.IsNullOrWhiteSpace(card.SourceId))
        {
            var byId = Cards.FirstOrDefault(c => string.Equals(c.SourceId, card.SourceId, StringComparison.OrdinalIgnoreCase));
            if (byId != null) return byId;
        }
        return Cards.FirstOrDefault(c => string.IsNullOrWhiteSpace(c.SourceId)
            && string.Equals(c.Title.Trim(), card.Title.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(c.Cat1.Trim(), card.Cat1.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(c.Cat2.Trim(), card.Cat2.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(c.Cat3.Trim(), card.Cat3.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public string CreateBackup()
    {
        var dir = Path.Combine(Path.GetDirectoryName(_dbPath)!, "backups");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"cards_before_import_{DateTime.Now:yyyyMMdd_HHmmss_fff}.db");
        using var source = Open();
        using var destination = new SqliteConnection($"Data Source={path}");
        destination.Open();
        source.BackupDatabase(destination);
        return path;
    }

    /// <summary>
    /// 分类重命名：只改这一层级的名字，卡片正文不变；改到已存在的同名分类即合并。
    /// 更新时间一起刷新——分类是要上传的字段，时间不动会让批量上传把它判成「和表里一致」。
    /// </summary>
    public int RenameCategory(string c1, string c2, string c3, int level, string newName)
    {
        newName = (newName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(newName)) return 0;
        using var c = Open();
        using var cmd = c.CreateCommand();
        switch (level)
        {
            case 1:
                cmd.CommandText = "UPDATE cards SET cat1=$new,updated_at=$u WHERE cat1=$p1";
                cmd.Parameters.AddWithValue("$p1", c1 ?? "");
                break;
            case 2:
                cmd.CommandText = "UPDATE cards SET cat2=$new,updated_at=$u WHERE cat1=$p1 AND cat2=$p2";
                cmd.Parameters.AddWithValue("$p1", c1 ?? "");
                cmd.Parameters.AddWithValue("$p2", c2 ?? "");
                break;
            default:
                cmd.CommandText = "UPDATE cards SET cat3=$new,updated_at=$u WHERE cat1=$p1 AND cat2=$p2 AND cat3=$p3";
                cmd.Parameters.AddWithValue("$p1", c1 ?? "");
                cmd.Parameters.AddWithValue("$p2", c2 ?? "");
                cmd.Parameters.AddWithValue("$p3", c3 ?? "");
                break;
        }
        cmd.Parameters.AddWithValue("$new", newName);
        cmd.Parameters.AddWithValue("$u", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        var n = cmd.ExecuteNonQuery();
        Reload();
        return n;
    }

    /// <summary>清除分类：把该分类（含其子级）下卡片的这一级分类清空，卡片移入上级/未分类，不删卡片</summary>
    public int ClearCategory(string c1, string c2, string c3, int level)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        switch (level)
        {
            case 1:
                cmd.CommandText = "UPDATE cards SET cat1='',cat2='',cat3='',updated_at=$u WHERE cat1=$p1";
                cmd.Parameters.AddWithValue("$p1", c1 ?? "");
                break;
            case 2:
                cmd.CommandText = "UPDATE cards SET cat2='',cat3='',updated_at=$u WHERE cat1=$p1 AND cat2=$p2";
                cmd.Parameters.AddWithValue("$p1", c1 ?? "");
                cmd.Parameters.AddWithValue("$p2", c2 ?? "");
                break;
            default:
                cmd.CommandText = "UPDATE cards SET cat3='',updated_at=$u WHERE cat1=$p1 AND cat2=$p2 AND cat3=$p3";
                cmd.Parameters.AddWithValue("$p1", c1 ?? "");
                cmd.Parameters.AddWithValue("$p2", c2 ?? "");
                cmd.Parameters.AddWithValue("$p3", c3 ?? "");
                break;
        }
        cmd.Parameters.AddWithValue("$u", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        var n = cmd.ExecuteNonQuery();
        Reload();
        return n;
    }

    /// <summary>修正 Excel 导入卡片的默认 Georgia 字体，不改更新时间、正文、链接、图片或其他卡片属性。</summary>
    public CardFontNormalizationResult NormalizeImportedFonts()
    {
        var targets = Cards.Where(c => !string.IsNullOrWhiteSpace(c.SourceId)
                                       && !string.IsNullOrWhiteSpace(c.RichXaml)).ToList();
        var updates = new List<(long Id, string RichXaml)>();
        var unchanged = 0;
        foreach (var card in targets)
        {
            var doc = Services.RichTextConverter.Deserialize(card.RichXaml)
                      ?? throw new InvalidDataException($"卡片 {card.Id} 富文本无法读取，已停止字体修复");
            var before = Services.RichTextConverter.ToPlainText(doc);
            if (!Services.RichTextConverter.NormalizeFontFamily(doc))
            {
                unchanged++;
                continue;
            }
            if (Services.RichTextConverter.ToPlainText(doc) != before)
                throw new InvalidDataException($"卡片 {card.Id} 字体修复前后正文不一致");
            var normalized = Services.RichTextConverter.Serialize(doc);
            var roundtrip = Services.RichTextConverter.Deserialize(normalized)
                            ?? throw new InvalidDataException($"卡片 {card.Id} 修复后富文本无法回读");
            if (Services.RichTextConverter.ToPlainText(roundtrip) != before)
                throw new InvalidDataException($"卡片 {card.Id} 修复后回读正文不一致");
            updates.Add((card.Id, normalized));
        }
        if (updates.Count == 0) return new CardFontNormalizationResult(targets.Count, 0, unchanged, "");

        var backup = CreateBackup();
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var update in updates)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE cards SET rich_xaml=$rx WHERE id=$id";
            cmd.Parameters.AddWithValue("$rx", update.RichXaml);
            cmd.Parameters.AddWithValue("$id", update.Id);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidDataException($"卡片 {update.Id} 字体修复写入失败");
        }
        tx.Commit();
        Reload();
        return new CardFontNormalizationResult(targets.Count, updates.Count, unchanged, backup);
    }

    /// <summary>整批事务导入；任何数据库错误都会回滚，导入前始终创建独立备份。</summary>
    public CardImportResult ImportCards(IReadOnlyCollection<Card> cards, bool updateExisting)
    {
        var backup = CreateBackup();
        var inserted = 0;
        var updated = 0;
        var skipped = 0;
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var card in cards)
        {
            var existingId = FindExistingId(c, tx, card);
            if (existingId > 0 && !updateExisting)
            {
                skipped++;
                continue;
            }

            card.UpdatedAt = DateTime.Now;
            var blocksJson = JsonSerializer.Serialize(card.Blocks, JsonOpt);
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            if (existingId > 0)
            {
                cmd.CommandText = """
                    UPDATE cards SET title=$t,cat1=$c1,cat2=$c2,cat3=$c3,keywords=$k,blocks=$b,favorite=$f,
                        updated_at=$u,rich_xaml=$rx,plain_text=$pt,source_id=$sid WHERE id=$id
                    """;
                cmd.Parameters.AddWithValue("$id", existingId);
                updated++;
            }
            else
            {
                cmd.CommandText = """
                    INSERT INTO cards(title,cat1,cat2,cat3,keywords,blocks,favorite,updated_at,rich_xaml,plain_text,source_id,uid,pending_id,author,author_at)
                    VALUES($t,$c1,$c2,$c3,$k,$b,$f,$u,$rx,$pt,$sid,$uid,$pend,$au,$aat)
                    """;
                BindIdentity(cmd, card);
                inserted++;
            }
            Bind(cmd, card, blocksJson);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        Reload();
        return new CardImportResult(inserted, updated, skipped, backup);
    }

    private static long FindExistingId(SqliteConnection c, SqliteTransaction tx, Card card)
    {
        if (!string.IsNullOrWhiteSpace(card.SourceId))
        {
            using var bySource = c.CreateCommand();
            bySource.Transaction = tx;
            bySource.CommandText = "SELECT id FROM cards WHERE source_id=$sid LIMIT 1";
            bySource.Parameters.AddWithValue("$sid", card.SourceId);
            var value = bySource.ExecuteScalar();
            if (value != null && value != DBNull.Value) return (long)value;
        }
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT id FROM cards
            WHERE (source_id IS NULL OR source_id='') AND title=$t AND cat1=$c1 AND cat2=$c2 AND cat3=$c3
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$t", card.Title.Trim());
        cmd.Parameters.AddWithValue("$c1", card.Cat1.Trim());
        cmd.Parameters.AddWithValue("$c2", card.Cat2.Trim());
        cmd.Parameters.AddWithValue("$c3", card.Cat3.Trim());
        var result = cmd.ExecuteScalar();
        return result == null || result == DBNull.Value ? 0 : (long)result;
    }

    /// <summary>多词命中打分：标题 10 分 > 相似关键词 8 分 > 图片文字 5 分 > 内容 4 分 > 分类 3 分，收藏微加分</summary>
    public List<Card> Search(string query)
    {
        var terms = (query ?? "").Split(
            new[] { ' ', '\t', '\n', '\r', ',', '，', '、' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (terms.Length == 0)
            return Cards
                .OrderByDescending(c => c.Favorite)
                .ThenByDescending(c => c.UpdatedAt)
                .ToList();

        // 关键词统一转小写，命中判断全部走卡片自身缓存的小写镜像：连打时不再逐卡拼字符串
        var lowered = new string[terms.Length];
        for (var i = 0; i < terms.Length; i++) lowered[i] = terms[i].ToLowerInvariant();

        var scored = new List<(Card Card, int Score)>();
        foreach (var card in Cards)
        {
            var score = 0;
            var s = card.Searcher;

            foreach (var t in lowered)
            {
                if (s.Title.Length > 0 && s.Title.Contains(t, StringComparison.Ordinal)) score += 10;
                if (s.Keywords.Length > 0 && s.Keywords.Contains(t, StringComparison.Ordinal)) score += 8;
                if (s.Category.Length > 0 && s.Category.Contains(t, StringComparison.Ordinal)) score += 3;
                if (s.Content.Length > 0 && s.Content.Contains(t, StringComparison.Ordinal)) score += 4;
                // 图片文字识别结果（系统 OCR）：让截图里的单号、错误码也能搜到
                if (s.Ocr.Length > 0 && s.Ocr.Contains(t, StringComparison.Ordinal)) score += 5;
                if (s.Plain.Length > 0 && s.Plain.Contains(t, StringComparison.Ordinal)) score += 4;
            }

            if (score > 0)
                scored.Add((card, score + (card.Favorite ? 1 : 0)));
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Card.UpdatedAt)
            .Select(x => x.Card)
            .ToList();
    }

    /// <summary>首次运行（数据库为空）放入一张使用说明卡，便于直接上手</summary>
    private void Seed()
    {
        Save(new Card
        {
            Title = "使用说明 · 先看这张",
            Cat1 = "使用说明",
            KeywordsRaw = "使用说明\n怎么用\n快捷键\n帮助\n新手",
            Blocks =
            {
                new ContentBlock
                {
                    Type = "text",
                    Content = string.Join("\n", new[]
                    {
                        "欢迎使用速卡 · 聊天速查，这张卡就是使用说明，可点「编辑」随时改。",
                        "1. 呼出：Alt+S；点「复制」写入剪贴板，双击卡片同样复制。",
                        "2. 富文本卡点「粘贴」自动逐段粘到聊天窗口，Esc 停止。",
                        "3. 管理：左侧分类右键可新建卡片、重命名、清除。",
                        "",
                        "更多细节：",
                        "· 搜索：打开后直接输入，标题、正文、关键词都参与匹配。",
                        "· 快捷键：托盘图标右键「设置」可改呼出键。",
                        "· 批量导入：设置 → 数据 → Excel 批量导入，支持飞书知识库模板。",
                        "· 数据位置：卡片存在本机 cards.db，设置 → 数据 可备份与恢复。"
                    })
                }
            }
        });
    }
}

