# 速卡 · 聊天速查（ChatSnippet）

Windows 桌面本地知识卡片工具：全局快捷键呼出搜索面板，把常用文字、图片、链接和富文本组合一键复制或自动粘贴到 QQ、飞书等聊天窗口。

## 功能

- 默认 **Alt+S** 呼出鼠标旁搜索面板，快捷键可在托盘「设置」中自定义
- SQLite 本地卡片库：标题、正文、富文本、图片、三级分类、收藏、关键词搜索
- 左侧三级分类树（默认只显示一级，可展开折叠）、类型筛选、单列/双列卡片
- 卡片悬停缓慢滚动预览完整内容（含图片）
- 富文本编辑器：加粗、斜体、下划线、删除线、有序/无序列表、引用、代码块（独立代码编辑框，带语言与行号）、蓝色超链接、图片
- 一键复制：RTF + HTML + 纯文本 + 图片多格式写入剪贴板
- 一键自动粘贴：切回目标聊天窗口，文本/图片分段队列逐段模拟 Ctrl+V，适配飞书图片粘贴
- 锁定面板、未锁定使用后收缩为可拖动悬浮球，双击重新打开
- 单实例运行；每次呼出自动重载数据库，新卡片立即可见
- 卡片右键菜单：编辑、移动到分类（按卡片层级显示）、收藏、删除（二次确认）
- 开机自启：设置-通用页开关，写入 HKCU 的 Run 项，自启后只在托盘运行
- Excel 批量导入：飞书知识库模板、JSON 富文本答案、网络/本地/base64 图片内嵌、重复跳过或更新
- 图片文字搜索：截图里的单号、错误码用本地 PP-OCRv5 模型识别后参与搜索，模型按需下载，图片不外传

## 飞书多维表格同步（v1.2.58 起定时只检查、点一下才落地；v1.2.57 起只用一张正式表 + 预览勾选 + JSON 正文与图片，分支 `feature/clipboard`）

- 定位：把飞书多维表格当在线数据库，多人共用一份卡片库；同步全部由速卡发起（定时或手动），不依赖表格端事件推送
- 表结构（设置 → 连接器 → ① 表的位置，v1.2.57）：只有一张**正式表**，速卡**直接读写**——新建卡片上传就写一行（状态 `正常`），已进库的卡片改动后上传就覆盖同一行（`record_id` 与卡片码不变，`更新时间` 自动刷新），没有人工复核环节。v1.2.55 引入的「两表模式」（正式表只读 + 待校验表人工合并）已从界面与流程移除，代码里的分支保留为死代码；旧 `settings.json` 里的 `FeishuTableMode=two` 与待校验表 `table_id` 读出来一律按单表处理
- 卡片码：每张卡带 `uid`（`SK-` 开头），表里有「卡片码」字段；对账先按卡片码认人，找不到再退回 `record_id`（人工复制行会换 `record_id`，卡片码不变）
- 拉取：正式表记录按卡片码/记录号匹配本地，`更新时间` 较新才覆盖标题/分类/关键词/正文（富文本格式会被纯文本替换）
- 时间显示（v1.2.60）：卡片右上角是 `MM-dd HH:mm`（跨年补年份，窄了省略，悬停给到秒）；编辑页标题下与阅览框头部写「更新于 yyyy-MM-dd HH:mm」；飞书「更新时间」列只显示到日的老表，在测试连接/同步时按 `date_formatter` 自动补成 `yyyy/MM/dd HH:mm`（`FeishuBitable.AlignTimeFormatAsync`，没权限就跳过）。差量判定用的毫秒戳口径不变
- 同步方式（v1.2.58）：点「同步」永远先弹预览窗口，按 **序号 / 类型 / 标题 / 新增日期 / 勾选** 列出差量，只同步勾中的（全选·全不选·反选），没有变化的记录不进列表；勾了「开启定时检查」也只是到点去读一遍元信息算差量（不下图片、不写本地库），有更新就在面板同步图标上打红点，点一下才弹这份清单
- 同步快慢（v1.2.56）：判断「要不要同步」只看 `卡片码` / `状态` / `更新时间` / 标题与正文，这一步纯本地计算；图片下载与富文本重建只对判定为新增/更新的那几条做，并且 4 路并发。内容没变的行不会再跟着下一整套图，本地已经一致的库再点同步就只剩列表请求的时间（实测 38 行全景表：首次全量 3.3 秒，已一致后 0.99 秒、再点 0.84 秒）
- 上传：卡片编辑界面的「上传」按钮，先保存再把这一张卡直接写进正式表（新建写一行、已进库的覆盖同一行）；批量上传在首页搜索框右侧的「上传」图标（设置页的「全部写入正式表」是同一个动作，单轮 200 张，v1.2.59 起两处共用一份实现）
- 删除：`状态` 改成 `已删除`，下次同步会连带删掉本地对应卡（不做硬删除，因此不需要删除记录权限）
- 正文：`正文` 列直接存 JSON（`{v,uid,type,title,plain,blocks[],rich[]}`：纯文本在 `plain`，段落、链接、图片在 `blocks`，富文本文档的段落与加粗/斜体/下划线/删除线/链接/列表在 `rich`）；回读按 JSON 还原，字体字号颜色不跨端带，回读后是图文卡。老表的 `正文JSON` 列仍兼容读取，JSON 里不带本机图片路径
- 图片：富文本卡里内嵌的图也会被抽出来（`Image/Source` 与 `BitmapImage/UriSource` 两种写法都认），走附件字段「图片」，单张 ≤20 MB，按文件 SHA-256 缓存 file_token 不重复上传，上传前把 BMP/TIFF 与超过 1.2 MB 的大图压成 JPEG（长边上限 2400、质量 85，压完反而更大就用原图，实测 16.5 MB 的 2400×1800 BMP 传上去只有 95 KB）；回读用附件预签名地址直接下载到 `%APPDATA%\ChatSnippet\feishu-assets`，文件名按附件 `file_token` 定（`feishu-<token>.<ext>`），命中缓存不再发请求、不重复落盘；没有上传素材权限时自动降级：把图压成 JPEG data URL 内嵌进正文 JSON（单张预算 40,000 字符，正文单元格上限约 10 万字符），回读时解出来落成本地文件，所以没授权也能同步图片
- 图片缓存清理（v1.2.56）：同步收尾时按本地卡片实际引用的文件名清一遍 `feishu-assets`，只删以 `feishu-`/`inline` 开头且没人引用的文件（只认真正的卡片库，自测/临时库不触发），老版本按时间戳命名堆出来的重复副本就是这一步清掉的；本地图片文件被删掉时，下次同步会把对应的行当「要同步」重新拉一次图（正文没变也不会漏）
- 权限（v1.2.47 起只有应用身份）：`base:app:read`、`base:field:read/update`、`base:record:read/retrieve/create/update`、`docs:document.media:upload/download`；不申请 `base:record:delete`（正式表只读），不申请任何用户身份 scope（OAuth、回调地址、扫码、用户令牌全部移除）。权限变更后要发版才生效
- 字段自愈：连接测试时按标准顺序（`CanonicalFieldOrder`：标题、分类1、分类2、分类3、关键词、卡片码、正文、图片、更新时间、状态、本地ID）用建列接口把缺的列补齐，返回「字段已存在」当正常处理，因此不需要「读字段」权限。状态列只需「正常」「已删除」两个选项（旧表里残留别的值按 `正常` 处理，同步时提示不规范）
- 列顺序说明：飞书没有字段排序 API（`PATCH fields` 只能改 name/type/property），`GET fields` 要 `base:field:read`，`records/search` 返回的键顺序也不代表列顺序。要两张表列序完全一致，做法是按标准顺序**新建**表（建表时一次传字段数组，列序即数组顺序）再迁数据；老表不重排
- 配置：设置 → 连接器 → 「多维表格同步」，粘一次正式表链接即可自动拆出 `app_token` 与 `table_id`；可测试连接、立即同步、开定时检查（1 小时 / 12 小时 / 1 天 / 15 天 / 30 天，老配置里的 1/5/10/30/60 分钟读出来自动落到最近一档）
- 限制：富文本只搬结构不搬样式；表里被人工删掉的行，速卡下次同步跳过、不会重建

## 剪切板历史（v1.2.3，分支 `feature/clipboard`）

面板筛选行的「图片」入口换成「剪切板」：复制过的文字、富文本、截图自动留档，随时找回再复制或直接粘回聊天窗口。功能只在 `feature/clipboard` 分支，主线仍为 v1.1.18，不理想可直接回退。

- 采集：消息专用窗口收 `WM_CLIPBOARDUPDATE`，单线程 STA 读取，剪贴板被占用时重试 10 次（8ms 起、40ms 封顶）
- 去重：`GetClipboardSequenceNumber` 同一序列号只处理一次；内容按 SHA-256 去重，重复只把旧记录提到最前
- 合并：QQ/飞书一次复制会先发纯文本、几十毫秒后再补 HTML，按 50/100ms + 60ms 两轮补齐窗口合并为一条
- 反回环：自己写剪贴板前打 `ChatSnippet Internal` 私有格式并抑制 1.2 秒，不会把自己粘贴的内容再记一条；同一次复制的「纯文本 + 补 HTML」两次广播按同文本 2.5 秒内只留富文本，不会记成两条
- 存储：独立库 `%APPDATA%\ChatSnippet\clipboard.db`，附件在 `clip-assets`（富文本 `r-*.json`、图片 `i-*.png`、超长文本 `t-*.txt`）
- 上限：默认 300 条 / 50 张图 / 50 MB，置顶不占额度；图片超过 1600px 长边等比缩小，单图上限 5 MB
- 面板：双击历史 → 复制并自动粘贴；`Shift+Enter` 只粘纯文本；右键为复制 / 直接粘贴 / 置顶 / 删除 / 清空
- 设置 → 通用 → 「剪贴板」：记录开关、上限、忽略应用（v1.2.8 起点「选择进程…」弹窗勾选运行中的程序，每行一个开关；也可手填逗号分隔的进程名）、暂停 10 分钟、清空历史
- 与卡片模块零耦合：不动 `cards.db`、不加字段、不参与卡片备份，卡片列表与右键菜单逻辑未改
- 面板视觉（v1.2.5，v1.2.6 增补条目高度与类型判定）：按 Win11 / Fluent 规范重做——窗口 8px 圆角、控件 4px 圆角、中性底 `#F3F3F3`/`#FAFAFA`、白卡片 + 1px 黑 7% 细线；卡片顶部色带改成左上角「类型胶囊标签」；标签页为图标 + 文字 + 3px 短下划线；图标统一 Segoe Fluent Icons
- 两个视图分开：点「全部/收藏/富文本/文本」只搜卡片，点「剪切板」只搜剪切板（青色入口 + 青色调），互不混排、各搜各的
- 选中反馈：内层描边淡入淡出（140ms/120ms），不改边框粗细，避免抖动；卡片紫、剪切板青

- 面板顶部与分类导航（v1.2.61）：搜索行改成「搜索框 → 1px 淡竖线 → 同步 / 上传 / 锁定」三段，三枚图标按钮统一 34×34、圆角 6、浅灰底 `#F2F3F7`（悬停 `#E6E8EE`、按下 `#DCE0E8`、图标 13px `#4F5666`），锁定与同步红点配色同步；左侧分类导航可收起，入口有三个——标题行 `‹` 按钮、**Ctrl+B**、`…` 菜单，收起后搜索框最左侧露出导航图标点一下展开，`NavCollapsed` / `NavWidth` 记进 settings.json（拖分隔条改宽也记住，130–300）；卡片宽度不再写死 292，按列表可用宽度均分列（列间距 12、单列 240–460），宽度写进 `ListBox.Tag` 由模板绑定，卡片列表与剪切板列表都吃这套，收起导航后自动铺满不留空白
- 卡片分层（v1.2.7）：顶部栏中性淡灰 `#F7F7F9`，标题栏主题淡色（紫 `#EFEBFD` / 蓝 `#E8F1FA`）+ 1px 分隔线，预览与操作区纯白；剪切板头部为青色淡底 `#EAF7F4`
- 阅读模式（v1.2.13，设置 - 通用 - 面板行为）：开启后双击卡片 / 剪贴板记录改为打开只读阅览框看全文，复制粘贴要点按钮；阅览框底部是「复制 / 粘贴 / 编辑（仅卡片）」，卡片用 FlowDocumentScrollViewer 还原富文本与图片，剪贴板富文本从 RTF 还原、图片按原始比例显示
- 忽略应用选进程（v1.2.8 起，v1.2.12 改为图标版）：「选择进程…」弹出进程列表，每行显示程序图标 + 显示名（FileDescription）+ 进程名，开关控制是否忽略；按「最近复制过的应用（按 clipboard.db 来源计数排序）/ 其他正在运行的程序」分组，读不到图标用首字母色块占位；已保存但没运行的程序标「当前未运行」保留
- 悬浮球置顶与开关（v1.2.9）：迷你悬浮球带 `WS_EX_TOPMOST` 并每 1.2 秒复查一次 `SetWindowPos(HWND_TOPMOST)`，被其它置顶窗口盖住会自动回顶；设置 → 通用 → 面板行为新增「显示悬浮球」开关，关掉即销毁、打开即回到上次位置，`settings.json` 的 `ShowBalloon` 默认开
- 设置页 7 页重排 + 连接器卡片化 + 悬浮球跟随主题（v1.2.20）：导航为 通用 / 剪贴板 / 搜索与识别 / 快捷键 / 连接器 / 数据 / 关于；剪贴板独立成页（记录、上限与忽略、状态与清理），搜索与识别模型合并一页；连接器改「一个平台一张卡」，飞书卡片头显示图标、租户域名与 已连接 / 登录态已存 / 未登录 胶囊，体内是扫码登录 + 飞书图片认证 Cookie + 拿 Cookie 方法，自建应用 OAuth 收进「进阶」；桌面悬浮球改取 `AccentBrush` / `AccentHoverBrush`，切强调色即时变色（紫 `#6E58E2`、蓝 `#0F6CBD`），导航选中态与当前页在切主题后同步重建；飞书 Cookie 认证从「数据」页挪到「连接器 → 飞书」- 收藏星标即时变色与收藏免整库重载（v1.2.19：`Card` 只对 `Favorite` 发通知，`CardStore.SetFavorite` 只 UPDATE 一列，点星标不再 Reload 全库、列表不跳回第一页）、搜索分页与增量刷新（v1.2.17）、长结果窗口回收（v1.2.18，同时存在控件封顶 120 张，滚到底从顶部按整行回收并同步滚动位置，滚回顶部按整行补回）、扫码登录飞书（v1.2.16）：连接器页新增「扫码登录（不需要自建应用）」，弹窗内嵌 WebView2 打开飞书登录页，手机扫码后自动提取租户 Cookie 存进「飞书图片认证」，登录态持久化在 `%APPDATA%\ChatSnippet\webview2`；自建应用 OAuth 连接器保留为进阶路径
- 连接器（v1.2.15）：设置新增「连接器」页，飞书连接器填 App ID / App Secret / scope 后点「扫码连接」，弹窗二维码用飞书 App 扫一扫即完成 OAuth 授权；本地回调固定 `http://127.0.0.1:57321/callback`，换到的 user_access_token / refresh_token 经 DPAPI 加密存 settings.json，可一键断开
- 飞书私链图片导入（v1.2.14）：飞书知识库导出的图片是租户私链，未登录请求 401；设置 → 数据新增「飞书图片认证」，粘贴浏览器 Cookie 后导入时会带上（只发往 feishu.cn / larksuite.com / larkoffice.com），取图失败不再丢整行，图片位置写「［图片未能下载］原链接」，预览窗单列「图片待补」数量与补图建议
- 设置页去掉 GitHub 入口（v1.2.10）：关于页删掉「源码仓库 / 程序发布包」两行、数据页删掉「源码与程序备份」行，界面里不再出现仓库与 Release 链接（后续要加再说）
- 内置示例去掉 GitHub 链接（v1.2.11）：`CardStore.Seed()` 里「使用说明」卡片的 hyperlink 块已删除，新用户首次打开只有纯文字说明，不再出现仓库地址
- 条目高度（v1.2.6）：缩略图 84×60，摘要 13px / 行高 20 / 最多三行，正文区最小高 76，长内容在列表里就能看清
- 类型判定（v1.2.6）：编辑器保存时纯文字卡也会带 `XamlPackage`，所以「文本 / 富文本」不再看 `RichXaml` 是否存在，而是解包读内层 `Document.xaml`，只有真带加粗 / 斜体 / 下划线 / 删除线 / 超链接 / 列表 / 表格 / 图片 / 底色才算富文本

自测：`ChatSnippet.exe --clip-test` 输出 16 项结果到 `clip_test.txt`（入库、去重、附件、上限淘汰、清空、真实剪贴板读取、CF_DIB→PNG、三种形态复制回剪贴板、两次广播只入一条）。
截图：`ChatSnippet.exe --demo-clip` → `shot_clip_panel.png`；`--demo-settings-clip` → `shot_settings_clip.png`。

## 界面外观与强调色主题（v1.2.5）

面板视觉按微软 Win11 / Fluent 设计规范重做，强调色可在两套主题间切换，切换只改颜色，不动任何功能与数据。

- 圆角体系：顶层窗口 8px、页内控件（按钮/输入框/列表底板）4px
- 中性色：窗口底 `#F3F3F3`、内容面 `#FAFAFA`、卡片纯白 + 1px 黑 7% 细线，不用投影；正文 `#1B1B1B`、次要 `#5F5F5F`、辅助 `#8C8C8C`
- 卡片信息层级：左上角类型胶囊（富文本紫 / 图片沙 / 文本蓝）+ 标题 + 预览 + 分类与操作，删掉了原来的整条彩色色带
- 标签页：Win11 Pivot 式图标 + 文字 + 3px 短下划线；剪切板入口独立青色，和卡片模块区分
- 导航：Win11 NavigationView 式，选中为浅底 + 左侧 3px 强调条，「全部卡片」与分类树互斥选中
- 图标：Segoe Fluent Icons 字形（码位本机渲染核对过），不再用手绘 Path
- 强调色主题：设置 → 通用 → 外观，可选
  - 速卡紫 `#6E58E2`（原有品牌色，默认）
  - Windows 11 蓝 `#0F6CBD`（跟系统控件一致，最像原生应用）
- 选择存在 `settings.json` 的 `AccentTheme`（`purple` / `blue`），点一下立即生效，不用重启；设置窗口自身的开关、主按钮、导航选中色也跟随

截图核对：`ChatSnippet.exe --demo-panel`、`--demo-panel --accent-blue`、`--demo-clip --accent-blue`、`--demo-settings-clip 1400 --accent-blue`。
## 图片文字搜索（v1.1.18：两套模型可选）

截图里的单号、错误码、提示语可以被搜到。识别用 PP-OCRv5 的检测 + 识别两个 ONNX 模型，在本机 CPU 上跑（ONNX Runtime 1.22.1），图片不外传、不联网调用外部服务。

- 两套模型，设置 → 通用 → 「识别模型」里自己选：
  - 标准模型 PP-OCRv5 mobile：`det.onnx` 4.8 MB + `rec.onnx` 16.6 MB + `dict.txt` 72 KB，合计 20.5 MB，目录 `%APPDATA%\ChatSnippet\models\ppocrv5`，单图约 0.6 秒、多占约 50 MB 内存。默认。
  - 高精度模型 PP-OCRv5 server：`det.onnx` 88.1 MB + `rec.onnx` 84.6 MB + `dict.txt` 72 KB，合计 164.8 MB，目录 `%APPDATA%\ChatSnippet\models\ppocrv5-server`，单图约 3.5 秒、多占约 200 MB 内存、峰值可达 1.4 GB。
  - 每行按状态给按钮：未下载是「下载并使用（体积）」并显示进度，已下载未启用是「切换到此模型」，正在用是「使用中」+「删除」。两套模型各自独立目录，切换与删除互不影响。
- 下载：主源 ModelScope（`RapidAI/RapidOCR`），备源 HuggingFace（`pitapo/rapidocr`），单文件失败自动切换；每个文件固定 SHA-256，下完逐个校验。
- 识别流程：检测概率图按 0.3 二值化 → 八连通域聚成文本行 → 按 DB 的「面积/周长 × 1.6」外扩 → 逐行裁切缩放到 48 高 → CTC 贪心解码；字典 18,383 条。
- 长截图按 1600px 切片、重叠 48px；小图放大（长边至少 800，最多 2.5 倍）；过宽的行按 1440px 拆开识别再拼接。
- 识别结果存放在 `cards.ocr_text`，搜索加权 5 分（标题 10 / 关键词 8 / 图片文字 5 / 内容 4 / 分类 3），不进正文、不改更新时间。
- 后台单线程队列：卡片保存后自动排队，启动时补扫没识别过的图片卡；图片指纹 `ocr_key` 里带引擎与模型代号，换模型后自动整库重扫一次（标准模型沿用旧代号 `ppocrv5`，从 v1.1.17 升级不重扫），同一模型下不重复识别。
- 覆盖图片块卡（本地路径、data URI）与富文本卡内嵌截图（XamlPackage 内的图片）。
- 设置 → 通用 → 搜索 →「自动识别图片文字」开关，配置项 `AutoOcr`（默认开）；模型选择存 `settings.json` 的 `OcrModel`（`mobile` / `server`，默认 `mobile`）。
- 目标框架回到 `net8.0-windows`（Win10 1809+ 即可），单文件 178.6 MB；整库重扫后常驻内存约 364 MB。
- 核对入口：`--ocr-model-test [mobile|server]`（挪开模型→重新下载→校验→识别→恢复，输出 `ocr_model_test.txt`）、`--ocr-switch-test`（标准↔高精度切换后应重新识别、正文与更新时间不变，输出 `ocr_switch_test.txt`）、`--ocr-test`（识别 + 分片 + 搜索，输出 `ocr_test.txt`）、`--ocr-queue-test`（保存后自动入队，输出 `ocr_queue_test.txt`）、`--demo-ocr-search`（面板搜单号，输出 `shot_ocr_search.png` 与 `ocr_search_test.txt`）、`--demo-settings-ocr`（设置页截图 `shot_settings_ocr.png`）。

## 卡片右键菜单与开机自启（v1.1.15）

卡片右键菜单在任意卡片上呼出，四项：编辑卡片、移动到分类、收藏/取消收藏、删除卡片（v1.1.15 移除了「复制内容」「复制为新卡片」）。

- 移动到分类：按这张卡自身写到的层级显示，不强制三级。只写了一级就只列一级（例：未分类 / 财务 / ✓ 行政）；写到二级列到二级（例：未分类 / 财务 / ✓ 　└ 报销 / 行政）；写到三级才列到三级（再加 `　└ 差旅`）。二级/三级项用「└ 」前缀缩进平铺，点哪项就设到哪层，当前所在位置前打勾。只更新分类字段，不改正文、不改更新时间。
- 删除卡片：二次确认后删除数据库记录，不做备份（确认删除即视为无用卡片）。
- 空白处右键不弹菜单；菜单样式为白底圆角 + 细分隔线，与分类右键菜单同一套模板，超出屏幕自动翻转。

开机自启在「设置 → 通用 → 启动」：开关写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，值名 `ChatSnippet`，值为当前 exe 完整路径（带引号），关闭即删除。启动项指向的 exe 与当前程序不一致时会在开关下方提示，关掉再开启即可修复。

- 核对入口：`--card-menu-test`（数据行为，输出 `%APPDATA%\ChatSnippet\card_menu_test.txt`）、`--autostart-test`（注册表读写）、`--demo-settings-autostart`（真实点击开关，输出 `autostart_ui_test.txt` 与 `shot_settings_autostart_on.png`）、`--demo-card-menu --with-move`（整屏截图 `shot_card_menu_move.png`）、`--menu-seed` + `--demo-card-menu-depth`（1/2/3 级卡的菜单与移动选项，输出 `card_menu_depth_test.txt` 与菜单离屏渲染图）。


## Excel 批量导入

入口：托盘「设置」→「数据」→「Excel 批量导入」。点击「下载模板」可生成标准工作簿，内含「卡片数据」「填写说明」「AI转换规范」三个工作表、完整格式要求及 5 个可导入示例，并在同目录生成 `ChatSnippet_assets` 示例图片文件夹；移动模板时应一起移动该文件夹。AI 转换文档前必须完整阅读两个说明页，填写后点击「选择 Excel」。

沿用飞书知识库模板，表头需包含：`1 级分类`、`2 级分类`、`3 级分类`、`问题`、`答案`、`相似问题`、`语言`。表头可以位于前 10 行；第 8 列可选填 `卡片ID`（也识别 `source_id`），用于跨文件稳定匹配同一卡片。

“答案”既可直接填写纯文本，也可填写 JSON 对象或数组：

```json
[
  { "type": "text", "content": "第一段文字" },
  { "type": "hyperlink", "text": "查看文档", "url": "https://example.com" },
  { "type": "img", "src": "images/demo.png", "width": 480, "height": 270 }
]
```

- `text` 使用 `content`；`hyperlink` 使用 `text` 和 `url`；`img` 使用 `src`，宽高可选。
- 图片支持 HTTP/HTTPS、本地绝对路径、相对 Excel 的路径、`file://` 和 base64 data URI。
- 导入时图片即嵌入卡片库，之后原网址或本地图片失效不影响卡片。
- 未填写卡片ID时，按完整三级分类与问题标题生成稳定编号；重复导入默认跳过，也可切换为更新。
- 预览会列出新增、重复和逐行错误；错误行不会入库。正式导入前自动备份 `cards.db`，整批写入失败会回滚。
- 备份位于 `%APPDATA%\ChatSnippet\backups\`。

## 超链接与代码块（v1.1.6）

**超链接**

- 脚本改为在光标处切分当前文本 Run 后插入链接元素，不再用 `TextPointer` 偏移反推起点。
- 行内、行尾、行首、跨段落选区都可插入，不再出现「start 和 end TextPointer 不在同一 Paragraph 中」。
- 选中文字与「显示文字」一致时直接给选区套链接，不改动原文；否则按显示文字插入独立链接。

**代码块**

- 工具栏 `{ }` 打开独立代码编辑框（参考飞书）：语言下拉、行号、取消换行/自动换行、复制，Ctrl+Enter 插入、Esc 取消。
- 正文有选中文字时带入编辑框继续改；插入后是灰底描边的 Consolas 代码段落，内部用 `LineBreak` 换行。
- 语言选非 `Plain Text` 时，代码块上方插入一行 10px 灰色语言标签。
- 富文本（XamlPackage）、RTF、HTML 三路输出均按原样保留：代码段落仍是 `<pre>`，行号不会写进正文。

## 首次使用的说明卡（v1.1.13）

- 数据库为空时只放一张「使用说明 · 先看这张」（分类「使用说明」），写清呼出、复制/双击、粘贴、分类管理、搜索、Excel 导入与数据位置，末尾附仓库链接；可点「编辑」改或删掉。
- 环境变量 `CHATSNIPPET_DB` 可把数据库指到别的路径（验证时用副本库，不动真实卡片）。
- 核对入口：`--demo-panel` 截图 `shot_panel.png`。

## 主界面改版（v1.1.12）

- 全矢量图标：搜索、锁定、收藏星、分类、新建、清空，不再混用 emoji。
- 卡片统一白底，只有图片卡与纯文本卡显示类型角标；收藏星灰描边、点亮金色，收缩点击区避免误触。
- 「自动」改名「粘贴」；底部提示精简为「双击复制 · ↑↓ 选择 · Esc 关闭 · Alt+S 呼出」。
- 滚动条改为 6px 细圆角。
- 分类导航支持管理：右上「⋯」= 展开全部 / 折叠全部 / 刷新；分类右键 = 在此分类下新建卡片 / 重命名分类 / 清除该分类。重命名只改这一层名字（同名即合并），清除只清空这一级分类、卡片回上级，执行前自动备份；「未分类」两项禁用。
- 搜索框：占位提示、`Ctrl F` 聚焦、清空按钮、聚焦高亮；「全部卡片」显示总数。
- 诊断：`--demo-panel`（截 `shot_panel.png`）、`--cat-test`（数据库副本上验证分类重命名/合并/清除）、`--cat-menu-test`（验证右键菜单节点与启用状态）。

## 名称与图标（v1.1.11）

- 显示名改为「速卡」，全称「速卡 · 聊天速查」；exe 文件名、进程名、数据目录仍为 `ChatSnippet`，升级不影响已有快捷键、悬浮球位置与 `%APPDATA%\ChatSnippet` 数据。
- 图标为紫色圆角方块 + 白色卡片 + 右上白色聊天气泡内紫色闪电；`Assets\app.ico` 含 16/24/32/48/64/128/256 七种尺寸，`Assets\app.png` 供窗口图标使用。
- exe 通过 `<ApplicationIcon>` 内嵌图标；窗口统一在 `App.OnStartup` 里用 `Loaded` 类处理器补图标，托盘图标取 `app.ico` 的 32 寸（`App.LoadTrayIcon()`），不再运行时画字。
- 产品元数据：`AssemblyTitle=速卡`、`Product=速卡 · 聊天速查（ChatSnippet）`、`Company=langren34`。
- 核对入口：资源管理器看 exe 图标 / 设置窗口标题栏图标 / `--demo-about` 截图 `shot_about.png`（标题「速卡 · 聊天速查」、版本 v1.1.11）。

## 输入法组字期间不写格式（v1.1.10）

- 中文输入法组字时绝不修改文字属性：组字文字由 WPF 组字装饰层接管，此刻拆分 Run 会让装饰层的字符区间与文档不一致，WPF 会 `Environment.FailFast` 直接终止进程（表现为点开格式后一输入就卡死闪退）。
- 用 `TextCompositionManager` 的 `TextInputStart` / `TextInputUpdate` / `TextInput` 维护组字状态，组字中只记录区间，等该词上屏后再把格式补到最终文字上，仍排在 Normal 优先级（早于渲染）。
- 补写先按段落切开再写，跨段落区间的段落符不属于任何 Inline，不能写 Inline 属性。
- 日志超过 5MB 自动只保留尾部 1MB，避免日志无限膨胀拖慢界面。
- 诊断：`--fmt-composing-test`（组字期间挂起、上屏后补格式）、`--demo-fmt-stress`、`--demo-fmt-ime-stress`。

## 输入法打字也带格式（v1.1.9）

- 中文输入法（拼音组字上屏）打字时，点的加粗、斜体、下划线、删除线同样从第一个字就生效。
- 做法：`TextChanged` 里按变化区间先写一次（普通键盘当场生效），再排到 Background 优先级用同一份区间快照补写一次，等这一轮输入处理结束落最终格式。
- 变化区间优先用光标反推（原生插入后光标就在新文字后面），并用 `TextRange.Text` 长度校验；`TextChange.Offset` 只作兜底，且必须落在光标所在段落内，避免整段插入被误写格式。
- 待输入格式按「插入当时的快照」写，并绑定到当前段落：换段、点别处即结束跟手。
- 诊断：`--fmt-ime-test`（切中文输入法 + 虚拟键组字上屏，逐步打印 Run 的格式）。

## 版本号（v1.1.8）

- 「设置 → 关于」的版本文字从程序集 `InformationalVersion` 读取，不再写死；改版本只需改 `ChatSnippet.csproj` 的 `Version` / `AssemblyVersion` / `FileVersion`。
- 核对入口：`ChatSnippet.exe --demo-about` 会打开关于页并截图 `shot_about.png`。

## 格式首字即时生效（v1.1.7）

- 加粗、斜体、下划线、删除线点开后，第一个字符就带格式，不再要等连续输入几个字才生效。
- 文字改由 RichTextBox 原生插入，格式按 `TextChanged` 的变化区间（`TextChange.Offset` / `AddedLength`）补写，输入法上屏、粘贴、撤销都不受影响。
- 补写后立即清除待输入状态，后续字符按编辑器自身插入点属性自然继承；鼠标点到别处或选中文字即失效。
- 诊断：`--fmt-live-test`（模拟点击 + 逐字打印格式与文本顺序）、`--demo-fmt`（`SendInput` 真实按键并截图）。

## 编辑器格式即时切换（v1.1.5）

- 加粗、斜体、下划线、删除线点击后立即切换图标深浅，下一次点击立即恢复。
- 工具栏不再抢占编辑框焦点；空光标下记录待输入格式，开启或关闭后的第一个字符即按目标格式写入。
- 有选区时仍直接切换所选文字；下划线与删除线可独立共存，Ctrl+B/I/U 与按钮共用同一逻辑。

## 字体兼容（v1.1.4）

- Excel 新建富文本统一使用 **Microsoft YaHei UI**，避免 WPF 默认 Georgia 导致中文回退后笔画发虚、粗细不一。
- 卡片离屏预览与富文本读取会兜底规范化普通文字字体；代码上下文和 Consolas 保留。
- 已有导入卡片可批量纠正，保留标题、正文、链接、图片、富文本格式及 `updated_at`，写入前自动备份数据库。

```powershell
# 修复正式数据库；也可在命令后追加另一个数据库路径用于副本验证
ChatSnippet.exe --normalize-imported-fonts
```

修复报告：`%APPDATA%\ChatSnippet\font_fix_test.txt`。

## 技术

- C# / WPF，.NET 8（`net8.0-windows`）
- Microsoft.Data.Sqlite、System.Drawing.Common、ClosedXML
- 数据与设置：`%APPDATA%\ChatSnippet\`（cards.db、settings.json、log.txt）

## 构建发布

```powershell
$env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet"
$env:Path = "$env:DOTNET_ROOT;$env:Path"
dotnet publish ChatSnippet.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

产物：`publish\ChatSnippet.exe`（单文件免安装，约 166MB，内含 .NET 运行时）。

### 小体积包（v1.2.7 起）

同一份代码另出一版压缩单文件，功能一模一样，只是体积更小、启动略慢：

```powershell
dotnet publish ChatSnippet.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  "-p:SatelliteResourceLanguages=zh-Hans;zh-Hant;en" -o publish-slim
```

- 体积 187 MB → 71.5 MB（省下的是打包压缩 + 去掉 ru/ja/de/ko/fr 等十几套框架本地化资源）
- 启动：实测热启动 1.06 秒 → 1.34 秒（平均，5 次采样），开机后首次启动还会多花 1～2 秒解压
- 自测：`--clip-test` 16 项全 PASS、`--ocr-test` 识别正常、`--type-stat` 类型判定正常
- 注意：`SatelliteResourceLanguages` 带分号，PowerShell 里必须整体加引号，否则会被拆成多个参数导致 MSBuild 报错

## 可执行文件

在 Releases 中下载 `ChatSnippet.exe`，双击即用；首次运行自动创建本地数据库。

## 图片 OCR 搜索的实施记录（v1.1.16 已完成第一阶段）

记录日期：2026-12-26 调研，2026-12-27 落地。

参考对象是 vPaste 的「自动识别图片文字」：其「系统默认」用系统 OCR，「高精度本地模型」用 PP-OCRv5 Mobile（det 4.8 MB + rec 16.6 MB 的 `.onnx`）配 ONNX Runtime CPU。用途只是把图片里的文字提前提取出来参与搜索，不是大语言模型，也不是语义搜索。

第一阶段（已做，v1.1.16，v1.1.17 已被第二阶段替换）：

1. 接入 Windows 系统 OCR，`ocr_text` / `ocr_key` 两列入库，搜索加权 5 分。
2. 后台队列串行识别，卡片保存后入队、启动补扫，同一批图片按指纹去重；长图分片、小图放大。
3. 设置-通用-搜索提供开关（`AutoOcr`）。

第二阶段（已做，v1.1.17）：

- PP-OCRv5 Mobile 引擎：模型独立存放、按需下载、逐个 SHA-256 校验，不写进 `cards.db`，也不打进主 exe；设置里显示「识别模型」与下载 / 删除按钮。
- 覆盖系统 OCR 退出的空格、`1→I`、`-→一` 等问题；用真实库对比，旧结果里的乱码行消失。
- 内存与线程：识别串行执行、ONNX Runtime 关闭 CPU 内存池、批处理结束回收大对象；真实库整库重扫后常驻 364 MB。
- 许可证：PP-OCRv5（Mobile / Server）为 Apache-2.0、ONNX Runtime 为 MIT，可独立接入；vPaste 整体为 GPL-3.0，不照搬其源码。

已知取舍：长段落会被识别成一整行，不做强制断句；极小字、艺术字、形近字（账号↔长号）仍可能出错。v1.1.18 已把 server 模型（det 88 MB + rec 84 MB）做成可选第二档，但实测同一张封面截图上它并不更准（多出噪声、把出版集团拆乱），代价却是 5.7 倍耗时与 1.4 GB 峰值内存，所以默认仍用 mobile。

参考源码：

- https://github.com/Loxonl/vPaste-desktop/blob/main/src-tauri/src/image_ocr/models.rs
- https://github.com/Loxonl/vPaste-desktop/blob/main/src-tauri/src/image_ocr/ppocr.rs








