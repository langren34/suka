using System.IO;
using System.Text.Json;
using ClosedXML.Excel;

namespace ChatSnippet.Services;

/// <summary>生成与导入器完全匹配的 ChatSnippet 标准 Excel 模板。</summary>
public static class ExcelTemplateService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static void Create(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)
                        ?? throw new InvalidOperationException("模板保存路径无效");
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".ChatSnippet_template_{Guid.NewGuid():N}.xlsx");
        try
        {
            using var wb = new XLWorkbook();
            BuildDataSheet(wb.Worksheets.Add("卡片数据"));
            BuildInstructionSheet(wb.Worksheets.Add("填写说明"));
            BuildAiInstructionSheet(wb.Worksheets.Add("AI转换规范"));
            wb.SaveAs(tempPath);
            File.Copy(tempPath, fullPath, overwrite: true);
            var assetsDirectory = Path.Combine(directory, "ChatSnippet_assets");
            Directory.CreateDirectory(assetsDirectory);
            File.WriteAllBytes(Path.Combine(assetsDirectory, "demo.png"), CreateSampleImageBytes());
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private static void BuildDataSheet(IXLWorksheet ws)
    {
        ws.Name = "卡片数据";
        ws.TabColor = XLColor.FromHtml("#7657E8");
        ws.Column(1).Width = 16;
        ws.Column(2).Width = 16;
        ws.Column(3).Width = 16;
        ws.Column(4).Width = 34;
        ws.Column(5).Width = 88;
        ws.Column(6).Width = 28;
        ws.Column(7).Width = 10;
        ws.Column(8).Width = 28;
        ws.Column(9).Width = 24;

        ws.Range("A1:I1").Merge();
        ws.Cell("A1").Value = "ChatSnippet 聊天速查 · Excel 批量导入标准模板";
        SetFont(ws.Cell("A1").Style, 18, "#6941C6", true);
        ws.Cell("A1").Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        ws.Row(1).Height = 36;

        ws.Range("A2:I2").Merge();
        ws.Cell("A2").Value = "填写方法：先完整查看「填写说明」和「AI转换规范」，再从第 5 行开始填写。每行生成一张卡片；一级分类、问题、答案为必填项。";
        StyleNote(ws.Range("A2:I2"), "#F4F3FF", "#53389E");
        ws.Row(2).Height = 32;

        ws.Range("A3:I3").Merge();
        ws.Cell("A3").Value = "注意：第 5～9 行是可导入的完整示例。正式使用时请替换或删除示例；不要修改第 4 行表头。示例图片在 ChatSnippet_assets 文件夹，移动模板时请一起移动。";
        StyleNote(ws.Range("A3:I3"), "#FFF4E5", "#9A6700");
        ws.Row(3).Height = 40;

        var headers = new[] { "1 级分类", "2 级分类", "3 级分类", "问题", "答案", "相似问题", "语言", "卡片ID", "卡片码" };
        for (var col = 1; col <= headers.Length; col++) ws.Cell(4, col).Value = headers[col - 1];
        var header = ws.Range(4, 1, 4, 9);
        SetFont(header.Style, 10, "#FFFFFF", true);
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#7657E8");
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        header.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        header.Style.Alignment.WrapText = true;
        header.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        header.Style.Border.BottomBorderColor = XLColor.FromHtml("#53389E");
        ws.Row(4).Height = 30;

        const string image = "ChatSnippet_assets/demo.png";
        AddRow(ws, 5, "示例", "基础格式", "纯文本", "示例：纯文本卡片",
            "这里直接填写普通文字。\n第二行也会保留。", "示例\n纯文本", "zh", "demo-text-001");
        AddRow(ws, 6, "示例", "基础格式", "文字JSON", "示例：文字 JSON 卡片",
            Json(new { type = "text", content = "这是 text 内容块。\n换行使用 \\n。" }), "示例\n文字JSON", "zh", "demo-json-text-001");
        AddRow(ws, 7, "示例", "基础格式", "超链接", "示例：超链接卡片",
            Json(new { type = "hyperlink", text = "打开 Example 网站", url = "https://example.com" }), "示例\n超链接", "zh", "demo-link-001");
        AddRow(ws, 8, "示例", "图片格式", "内嵌图片", "示例：内嵌图片卡片",
            Json(new { type = "img", src = image, width = 320, height = 160 }), "示例\n内嵌图片", "zh", "demo-image-001");
        AddRow(ws, 9, "示例", "混合格式", "图文链接", "示例：文字、链接与图片混合卡片",
            Json(new object[]
            {
                new { type = "text", content = "下面是链接和内置示例图片。" },
                new { type = "hyperlink", text = "打开 Example 网站", url = "https://example.com" },
                new { type = "img", src = image, width = 320, height = 160 }
            }), "示例\n图文混合", "zh", "demo-mixed-001");

        var samples = ws.Range(5, 1, 9, 9);
        SetFont(samples.Style, 10, "#24262D");
        samples.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        samples.Style.Alignment.WrapText = true;
        samples.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        samples.Style.Border.BottomBorderColor = XLColor.FromHtml("#E4E7EC");
        for (var row = 5; row <= 9; row++)
        {
            ws.Row(row).Height = row == 9 ? 110 : 76;
            ws.Cell(row, 7).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Cell(row, 8).Style.NumberFormat.Format = "@";
            ws.Cell(row, 9).Style.NumberFormat.Format = "@";
        }
        ws.SheetView.FreezeRows(4);
        ws.Range(4, 1, 200, 9).SetAutoFilter();
        ws.SheetView.ZoomScale = 85;
    }

    private static void BuildInstructionSheet(IXLWorksheet ws)
    {
        ws.TabColor = XLColor.FromHtml("#B9AEDF");
        ws.Column(1).Width = 18;
        ws.Column(2).Width = 25;
        ws.Column(3).Width = 105;
        ws.Range("A1:C1").Merge();
        ws.Cell("A1").Value = "填写说明与格式要求";
        SetFont(ws.Cell("A1").Style, 18, "#6941C6", true);
        ws.Row(1).Height = 36;
        ws.Range("A2:C2").Merge();
        ws.Cell("A2").Value = "导入入口：ChatSnippet 设置 → 数据 → Excel 批量导入。只有「卡片数据」是导入表，本页内容不会入库。";
        StyleNote(ws.Range("A2:C2"), "#F4F3FF", "#53389E");
        ws.Row(2).Height = 32;

        ws.Cell("A4").Value = "主题";
        ws.Cell("B4").Value = "项目";
        ws.Cell("C4").Value = "要求";
        var header = ws.Range("A4:C4");
        SetFont(header.Style, 10, "#FFFFFF", true);
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#7657E8");
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        header.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        ws.Row(4).Height = 28;

        var rows = new (string Topic, string Item, string Requirement)[]
        {
            ("基本规则", "数据位置", "只填写「卡片数据」工作表；表头固定在第 4 行，数据从第 5 行开始。整行空白会自动忽略。"),
            ("基本规则", "一行一张卡", "每行只描述一个问题及对应答案；不要合并数据单元格，不要改变 A～H 列的含义。"),
            ("字段要求", "1 级分类", "必填。用于左侧分类树的第一级，例如：电脑维护。"),
            ("字段要求", "2 / 3 级分类", "列必须保留，内容可以留空。需要更细分类时依次填写，例如：硬件 / 电源。"),
            ("字段要求", "问题", "必填，作为卡片标题。建议简洁、唯一，避免同一分类下出现含义相同的标题。"),
            ("字段要求", "答案", "必填。可直接填写纯文本；需要链接、图片或混排时，填写 JSON 对象或对象数组。"),
            ("字段要求", "相似问题", "可留空，作为搜索关键词。多个关键词可在单元格内换行填写。"),
            ("字段要求", "语言", "可留空，当前仅作模板兼容字段，不写入卡片。中文内容可填 zh。"),
            ("字段要求", "卡片ID", "可留空，最长 200 个字符。建议跨文件维护同一卡片时填写固定且唯一的 ID；同文件内不能重复。"),
            ("字段要求", "卡片码", "可留空。填了就把这张卡固定成这个卡片码（SK- 开头的唯一码），用于和飞书多维表格里已有的行对齐，跨环境迁移时不会重复建卡；留空则首次上传到飞书时自动生成。同文件内不能重复。"),
            ("重复导入", "自动编号", "卡片ID留空时，程序按完整三级分类和问题标题生成稳定编号。修改这些字段后可能被识别为新卡。"),
            ("重复导入", "跳过 / 更新", "默认跳过重复卡片；需要覆盖已有卡片时在导入预览中选择“更新重复卡片”。"),
            ("JSON 格式", "通用规则", "必须使用英文双引号、英文冒号和英文逗号；不能有多余逗号或注释。type 仅支持 text、hyperlink、img。"),
            ("JSON 格式", "text", "文字键为 content。换行写为 \\n；多个文字块可用数组按顺序排列。"),
            ("JSON 格式", "hyperlink", "显示文字键为 text，地址键为 url。url 必须是完整的 http:// 或 https:// 绝对地址。"),
            ("JSON 格式", "img", "图片地址键为 src；width、height 为可选数字。只写一个尺寸时，另一个按比例计算，显示宽度最大 640。"),
            ("图片要求", "支持路径", "src 支持 HTTP/HTTPS、本地绝对路径、相对 Excel 所在目录的路径、file:// 和 base64 data URI。"),
            ("图片要求", "相对路径示例", "标准模板示例写 ChatSnippet_assets/demo.png。下载模板时会自动生成该文件夹；移动 Excel 时请一起移动素材文件夹。"),
            ("图片要求", "大小限制", "单张图片最大 20MB，解码后最多 5000 万像素。支持程序可识别的常见图片格式。"),
            ("图片要求", "导入后独立保存", "校验时图片已读取并内嵌；导入成功后，原图片网址失效或本地文件被移动，不影响已导入卡片。"),
            ("错误处理", "逐行提示", "问题或答案为空、JSON 错误、图片不存在、卡片ID重复等都会显示 Excel 行号和原因；错误行不会入库。"),
            ("数据安全", "备份与回滚", "正式导入前自动备份 cards.db 到 %APPDATA%\\ChatSnippet\\backups；数据库写入失败时整批回滚。"),
            ("使用步骤", "推荐流程", "① 备份模板；② 替换示例行；③ 保存并关闭 Excel；④ 在软件中选择文件；⑤ 检查预览与错误；⑥ 开始导入。"),
            ("注意事项", "示例数据", "「卡片数据」第 5～9 行均为可导入示例。示例图片在 Excel 同目录的 ChatSnippet_assets 文件夹，无需联网。正式建库前请替换或删除示例。"),
            ("JSON 示例", "纯文本", "第一行普通文字\n第二行普通文字（答案不是以 [ 或 { 开头时，按纯文本处理）"),
            ("JSON 示例", "text", Json(new { type = "text", content = "第一段文字\n第二行文字" })),
            ("JSON 示例", "hyperlink", Json(new { type = "hyperlink", text = "查看文档", url = "https://example.com" })),
            ("JSON 示例", "img", Json(new { type = "img", src = "ChatSnippet_assets/demo.png", width = 480, height = 270 })),
            ("JSON 示例", "混合内容", Json(new object[]
            {
                new { type = "text", content = "先显示文字" },
                new { type = "hyperlink", text = "再显示链接", url = "https://example.com" },
                new { type = "img", src = "ChatSnippet_assets/demo.png", width = 480, height = 270 }
            }))
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var row = i + 5;
            ws.Cell(row, 1).Value = rows[i].Topic;
            ws.Cell(row, 2).Value = rows[i].Item;
            ws.Cell(row, 3).Value = rows[i].Requirement;
            ws.Row(row).Height = rows[i].Topic == "JSON 示例" ? 58 : 42;
        }
        var body = ws.Range(5, 1, rows.Length + 4, 3);
        SetFont(body.Style, 10, "#24262D");
        body.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        body.Style.Alignment.WrapText = true;
        body.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        body.Style.Border.BottomBorderColor = XLColor.FromHtml("#E4E7EC");
        for (var row = 5; row <= rows.Length + 4; row++)
        {
            ws.Cell(row, 1).Style.Font.Bold = true;
            ws.Cell(row, 1).Style.Font.FontColor = XLColor.FromHtml("#53389E");
            ws.Cell(row, 2).Style.Font.Bold = true;
        }
        ws.SheetView.FreezeRows(4);
        ws.SheetView.ZoomScale = 90;
    }

    private static void BuildAiInstructionSheet(IXLWorksheet ws)
    {
        ws.TabColor = XLColor.FromHtml("#D6BBFB");
        ws.Column(1).Width = 20;
        ws.Column(2).Width = 30;
        ws.Column(3).Width = 112;
        ws.Range("A1:C1").Merge();
        ws.Cell("A1").Value = "AI 转换规范｜文档 → ChatSnippet 知识卡片";
        SetFont(ws.Cell("A1").Style, 18, "#6941C6", true);
        ws.Row(1).Height = 36;
        ws.Range("A2:C2").Merge();
        ws.Cell("A2").Value = "本页是 AI 的执行规范。转换文档前必须完整阅读本页与「填写说明」；最终只把卡片写入「卡片数据」，不得把说明文字、分析过程或 Markdown 代码围栏写入导入单元格。";
        StyleNote(ws.Range("A2:C2"), "#F4F3FF", "#53389E");
        ws.Row(2).Height = 48;

        ws.Cell("A4").Value = "模块";
        ws.Cell("B4").Value = "规则";
        ws.Cell("C4").Value = "AI 执行要求";
        var header = ws.Range("A4:C4");
        SetFont(header.Style, 10, "#FFFFFF", true);
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#7657E8");
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        header.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        ws.Row(4).Height = 28;

        var rows = new (string Topic, string Item, string Requirement)[]
        {
            ("执行流程", "先读规范", "完整阅读「填写说明」和本页后再转换；不得只凭示例猜测格式。规范与示例冲突时，以明确规则为准并报告冲突。"),
            ("执行流程", "输入与输出", "输入是用户提供的文档和本模板；输出是保留原工作表结构的 .xlsx 文件。不得用 CSV、Markdown、纯文本或 JSON 文件代替 Excel 交付。"),
            ("执行流程", "写回范围", "只填写「卡片数据」A～H 列，第 4 行表头保持原样，数据从第 5 行开始。不得修改、删除或重命名说明工作表，不得增加导入字段列。"),
            ("执行流程", "完成报告", "交付时说明生成卡片数、跳过内容及原因、无法确认的图片或链接；不得把跳过内容静默省略。"),
            ("卡片拆分", "一卡一主题", "每行是一张可独立检索和使用的卡片，聚焦一个明确问题。不要把整篇文档塞进一行，也不要把完成同一操作所必需的步骤拆到多张卡。"),
            ("卡片拆分", "标题生成", "标题使用用户可能搜索的明确问句或任务名称，简洁且能区分内容；避免“介绍”“其他”“说明”等含糊标题。"),
            ("卡片拆分", "分类生成", "按文档主题建立稳定的三级分类。一级分类必填；二、三级没有可靠依据时留空，不编造层级。同类卡片使用完全一致的分类名称。"),
            ("卡片拆分", "内容保真", "只保留源文档能够支持的事实、步骤、条件、参数、数值和结论，不补充原文没有的背景或功能，不把推测写成事实。"),
            ("卡片拆分", "不确定内容", "原文缺失、矛盾或无法确认时，不得猜测补齐；跳过对应内容并在完成报告中列出。关键条件必须与结论保留在同一卡。"),
            ("卡片拆分", "去重与合并", "同一分类下含义相同的卡片合并并保留完整信息；不同条件、版本或操作步骤不得仅因标题相似而合并。"),
            ("字段映射", "A 列｜一级分类", "必填文本。填入最主要的主题分类，例如“电脑维护”。不要写编号、说明括注或多个并列分类。"),
            ("字段映射", "B/C 列｜二三级分类", "可选文本，用于逐级细分。列必须保留；没有合适分类就留空，不把标题或关键词复制到这里。"),
            ("字段映射", "D 列｜卡片标题", "必填文本，对应模板中的卡片问题字段。标题应简洁、唯一、可检索，不使用 Markdown 标记。"),
            ("字段映射", "E 列｜答案内容", "必填。可直接写纯文本；需要链接、图片或混排时写一个 JSON 对象或对象数组。完整内容必须放在同一单元格，不能拆到多行或多列。"),
            ("字段映射", "F 列｜相似问题", "可选搜索关键词。填写同义问法、常用叫法或关键术语，多个关键词在单元格内换行；不要重复堆砌无关词。"),
            ("字段映射", "G 列｜语言", "可留空；中文内容可填 zh。该字段当前不写入卡片，不要把它当作内容分类。"),
            ("字段映射", "H 列｜卡片ID", "可选但建议填写。最长 200 字符，同一文件内必须唯一；跨批次更新同一卡片时保持不变，新卡片不得复用旧 ID。"),
            ("字段映射", "I 列｜卡片码", "可选。填 SK- 开头的唯一码即可把这张卡固定成那个码，用于跟飞书多维表格里已有的行对齐（换电脑、换环境重新导入时不会重复建卡）；留空则首次上传时自动生成。"),
            ("答案判定", "纯文本", "答案不以 { 或 [ 开头时按纯文本处理，Excel 单元格内的真实换行会保留。普通文字若必须以这两个字符开头，改用 text JSON，避免被误解析。"),
            ("答案判定", "text", "文字块格式：type 为 text，正文键为 content。JSON 内换行写两个字符 \\n；需要多个文字段落时使用对象数组。"),
            ("答案判定", "hyperlink", "链接块格式：type 为 hyperlink，显示名键为 text，地址键为 url。url 必须是完整的 http:// 或 https:// 绝对地址，不使用相对链接。"),
            ("答案判定", "img", "图片块格式：type 为 img，路径键为 src；width、height 为可选数字。只填一个尺寸时另一个按比例计算，显示宽度最大 640。"),
            ("答案判定", "混合内容", "文字、链接和图片混排时使用 JSON 数组，数组顺序就是卡片中的显示顺序。每个对象只能使用 text、hyperlink、img 三种类型。"),
            ("JSON 语法", "标点和结构", "使用英文双引号、英文冒号和英文逗号；属性名必须带双引号。不得使用注释、尾逗号、单引号、未转义换行或 Markdown 代码围栏。"),
            ("JSON 语法", "转义", "JSON 字符串中的双引号写 \\\"，反斜杠写 \\\\，换行写 \\n。Windows 图片路径优先使用 /，例如 D:/Pictures/a.png，减少转义错误。"),
            ("排版边界", "不支持的标记", "导入器不会把 Markdown、HTML、加粗、斜体、列表或代码块标记转换成富文本；不要声称这些格式已生效。需要这些格式时保留纯文本，导入后在编辑器中调整。"),
            ("图片处理", "优先相对路径", "优先把图片放入 Excel 同目录的 ChatSnippet_assets 文件夹，src 写 ChatSnippet_assets/唯一文件名.png。移动模板时必须一起移动素材文件夹。"),
            ("图片处理", "绝对路径", "本地绝对路径推荐写 D:/Pictures/example.png；若使用反斜杠必须按 JSON 规则双重转义。路径中的中文和空格可以保留。"),
            ("图片处理", "提取与命名", "文档中的必要图片应实际提取为本地文件，不得只写不存在的占位路径。文件名应唯一、可读，不覆盖无关图片；不默认使用长 Base64。"),
            ("图片处理", "可用性检查", "逐张确认文件存在、可解码且路径相对 Excel 的位置正确。单图最大 20MB、解码后最多 5000 万像素；失败项在报告中列出，不得假装已添加。"),
            ("图片处理", "导入后独立", "图片在校验时会读取并内嵌到卡片。正式导入成功后不再依赖原路径，但生成本次 Excel 时必须保证路径有效。"),
            ("编号规则", "稳定且可读", "建议使用“文档或主题-章节-序号”格式的稳定 ID，例如 network-install-001。不要在每次重新生成时随机改变同一卡片的 ID。"),
            ("编号规则", "重复处理", "同文件内 H 列不得重复。需要更新旧卡时沿用旧 ID；未填写 ID 时程序按完整三级分类和标题生成稳定编号，改动这些字段可能生成新卡。"),
            ("交付自检", "结构检查", "确认只使用「卡片数据」作为导入表，A～H 表头仍在第 4 行，数据从第 5 行开始，无合并数据单元格，无额外字段列，无遗留示例行。"),
            ("交付自检", "必填检查", "逐行确认 A、D、E 非空；整行空白可忽略，但不能留下只有分类或只有标题、缺少答案的半成品行。"),
            ("交付自检", "JSON 检查", "对每个以 { 或 [ 开头的答案实际执行 JSON 解析，并检查 type、必需键、链接协议及数组结构；不能仅凭肉眼判断。"),
            ("交付自检", "路径检查", "逐张解析 src：相对路径以 Excel 所在目录为基准，绝对路径按本机路径处理；确认文件存在且可读取。不要只检查字符串是否非空。"),
            ("交付自检", "内容检查", "标题与答案对应，步骤顺序和必要条件完整，数值与原文一致，分类一致，卡片 ID 唯一；无法核实的内容已跳过并报告。"),
            ("异常处理", "不得静默降级", "无法读取文档、图片或链接时，不得把内容改成看似完整但未经验证的版本。保留可确认部分，明确列出失败项和原因。"),
            ("示例", "纯文本", "第一行普通文字\n第二行普通文字"),
            ("示例", "text JSON", Json(new { type = "text", content = "第一段文字\n第二段文字" })),
            ("示例", "链接 JSON", Json(new { type = "hyperlink", text = "查看操作文档", url = "https://example.com" })),
            ("示例", "本地图片 JSON", Json(new { type = "img", src = "ChatSnippet_assets/demo.png", width = 320, height = 160 })),
            ("示例", "图文链接混合 JSON", Json(new object[]
            {
                new { type = "text", content = "处理结果如下：" },
                new { type = "hyperlink", text = "查看完整说明", url = "https://example.com" },
                new { type = "img", src = "ChatSnippet_assets/demo.png" }
            })),
            ("复用指令", "给 AI 的任务句式", "请完整读取本工作簿的「填写说明」和「AI转换规范」，将我提供的文档转换为知识卡片，只填写「卡片数据」并保留模板结构。严格执行内容保真、JSON 解析、本地图片路径、稳定卡片ID和交付自检规则；完成后保存 Excel，并报告卡片数及所有跳过或无法确认的项。")
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var row = i + 5;
            ws.Cell(row, 1).Value = rows[i].Topic;
            ws.Cell(row, 2).Value = rows[i].Item;
            ws.Cell(row, 3).Value = rows[i].Requirement;
            ws.Row(row).Height = rows[i].Topic == "示例" ? 62 : rows[i].Topic == "复用指令" ? 82 : 46;
        }
        var lastRow = rows.Length + 4;
        var body = ws.Range(5, 1, lastRow, 3);
        SetFont(body.Style, 10, "#24262D");
        body.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        body.Style.Alignment.WrapText = true;
        body.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        body.Style.Border.BottomBorderColor = XLColor.FromHtml("#E4E7EC");
        for (var row = 5; row <= lastRow; row++)
        {
            ws.Cell(row, 1).Style.Font.Bold = true;
            ws.Cell(row, 1).Style.Font.FontColor = XLColor.FromHtml("#53389E");
            ws.Cell(row, 2).Style.Font.Bold = true;
        }
        ws.SheetView.FreezeRows(4);
        ws.SheetView.ZoomScale = 90;
    }

    private static void AddRow(IXLWorksheet ws, int row, string cat1, string cat2, string cat3,
        string title, string answer, string keywords, string language, string sourceId, string code = "")
    {
        var values = new[] { cat1, cat2, cat3, title, answer, keywords, language, sourceId, code };
        for (var col = 1; col <= values.Length; col++) ws.Cell(row, col).Value = values[col - 1];
    }

    private static string Json(object value) => JsonSerializer.Serialize(value, JsonOptions);

    private static void StyleNote(IXLRange range, string background, string foreground)
    {
        SetFont(range.Style, 10, foreground);
        range.Style.Fill.BackgroundColor = XLColor.FromHtml(background);
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Alignment.WrapText = true;
    }

    private static void SetFont(IXLStyle style, double size, string color, bool bold = false)
    {
        style.Font.FontName = "微软雅黑";
        style.Font.FontSize = size;
        style.Font.FontColor = XLColor.FromHtml(color);
        style.Font.Bold = bold;
    }

    private static byte[] CreateSampleImageBytes()
    {
        using var bitmap = new System.Drawing.Bitmap(320, 160);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.Clear(System.Drawing.Color.FromArgb(244, 243, 255));
            using var border = new System.Drawing.Pen(System.Drawing.Color.FromArgb(118, 87, 232), 5);
            graphics.DrawRectangle(border, 3, 3, 313, 153);
            using var titleFont = new System.Drawing.Font("Microsoft YaHei UI", 22, System.Drawing.FontStyle.Bold);
            using var bodyFont = new System.Drawing.Font("Microsoft YaHei UI", 11);
            using var titleBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(83, 56, 158));
            using var bodyBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(68, 74, 89));
            graphics.DrawString("ChatSnippet", titleFont, titleBrush, 48, 38);
            graphics.DrawString("Excel 内置示例图片 · 无需联网", bodyFont, bodyBrush, 48, 92);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }
}
