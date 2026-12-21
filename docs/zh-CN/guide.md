# Kumoa 使用与开发指南

[README](../../README.zh-CN.md) · [English](../en/guide.md) | 简体中文

## 功能特性

### 收藏夹与链接管理

- 导入浏览器与书签服务导出的文件，支持：
  - **Netscape HTML**：Chrome、Edge、Brave、Chromium、Firefox 与 Safari 的“导出书签”文件，以及 Pocket HTML 导出（保留文件夹层级、`TAGS`、`ADD_DATE`）。
  - **Chromium JSON**：Chrome / Edge 的 `Bookmarks` 备份文件。
  - **Firefox JSON**：Firefox 的 `bookmarks-*.json` 备份。
  - **通用 JSON**：书签对象数组，或包含 `bookmarks` / `items` / `links` 数组的对象（支持 `url`/`href`/`link`、`title`/`name`、`folder`/`path`、`tags`、`note`/`description`、`createdAt`/`added_at` 等字段）。
  - **CSV**：包含 `url`（或 `link`/`href`）列的通用表格，以及 Raindrop.io、Pocket 的 CSV 导出（识别 `title`、`folder`、`tags`、`note`/`excerpt`、`created`/`time_added` 等列）。
- **无限层级文件夹**：导入时按原始目录树保存每个文件夹，保留同级顺序与书签原始顺序，空文件夹也会导入；重复导入会按路径合并复用已有文件夹，不会重复创建。
- 支持按钮选择文件或直接把文件拖到窗口中，可一次导入多个文件；重复 URL 自动跳过并汇报数量。
- **导入追踪**：每次导入的收藏夹（导出文件）都会被记录为可识别的来源；再次导入同一收藏夹（同浏览器且文件名一致或内容重合度高）时，会识别为同一个并记录与上次导入相比的 **新增 / 移除 / 移动 / 重命名** 链接与文件夹差异。重复导入只处理新增的链接与文件夹，已有链接的标题、位置等不会被旧导出内容覆盖，本地已删除的链接也不会被旧导出重新加回。
- **撤销导入**：在“数据管理 → 导入记录”中可撤销某次导入：该次导入新增的链接会移入回收站，仍为空的导入文件夹会一起移除；如果这是该收藏夹最近一次导入，会回滚来源清单，之后重新导入同一文件仍会识别出这些链接为新增。
- 手动添加、编辑、删除链接；编辑标题、网址、收藏夹、描述/笔记和标签。收藏夹路径用 `/` 分隔任意层级（如 `开发 / 工具 / 命令行`），保存时自动创建缺失目录。
- **添加前预览**：「添加链接」对话框可选择 **加载网页**（读取网页标题 / 描述 / 抓取方式，或 GitHub 仓库信息）与 **AI 分析**（通过当前模型生成摘要、分类与标签预览），确认预览后再决定是否保存导入；取消不会写入书签库。保存时会把预览中的网页快照、GitHub 信息、分析结果、AI 标签与分析历史一并写入（仅删除/冲突仍按原规则跳过）。
- **导入后聚焦**：添加链接或导入书签文件后默认自动选中并定位到最新加入的链接（会清除当前搜索与筛选）；可在 **设置 → 通用 → 添加 / 导入后聚焦新链接** 中关闭，关闭后只刷新列表并保留当前筛选与选中项。
- **链接同步**：在“数据管理 → 链接同步”（或主界面顶部同步按钮）添加持续追踪的同步源，支持 **GitHub Star 列表**（可填写任意公开用户名，留空则使用当前 Token 账号）、**GitHub 仓库列表**（指定用户 / 组织，或留空使用当前 Token 账号拥有的仓库，可选是否包含 Fork），以及 **HelloGitHub 周刊**（`521xueweihan/HelloGitHub`）、**科技爱好者周刊**（`ruanyf/weekly`）与 **学习周刊**（`eryajf/learning-weekly`）三个周刊仓库：
  - 周刊同步会下载仓库压缩包，兼容解析各期 Markdown 内容中的内容链接：支持 HelloGitHub 的旧期直链与 `statistics/click?target=` 跳转包装、科技爱好者周刊的编号条目与旧期图片日期、学习周刊的旧版 `项目地址 / 项目说明 / 相关文章` 栏目与新版 `## 项目：...` / `地址` / `简介` 结构。每条链接记录期数标题、期号、所属栏目以及用于分类的年份 / 月份；只提取内容栏目中的正文链接，并过滤邮箱、GitHub issue、投稿 / 贡献者主页、订阅与赞助、周刊自身仓库链接、版权水印等维护信息。默认保留所有内容链接（文章、工具、资源、项目等），可在同步源中勾选 **只看 GitHub 仓库**，仅保留指向 GitHub 仓库的链接。
  - 同步到的链接默认只保存在独立暂存区，**不会自动合并到书签库**；在“浏览与合并”中可搜索、按状态（源中全部 / 待合并 / 书签库已有 / 已合并 / 源中已移除）筛选并勾选合并，或一次性合并全部未合并。合并时会进入同步源设置的目标**虚拟文件夹**；周刊类同步源还可选择虚拟文件夹分类方式：**按期分类（默认，每期一个虚拟子文件夹，按期标题命名）**、**按年分类**（如 `2026`）、**按月分类**（如 `2026-12`）或 **平铺**（直接放入目标虚拟文件夹）；GitHub 列表源始终使用平铺。已在书签库中的同 URL 链接不会重复创建，也不会移动原收藏夹，而是作为共享引用加入虚拟文件夹（增加引用计数）。GitHub 仓库链接会写入 GitHub 元数据与标签，其他普通网址不会误标为 GitHub 仓库。
  - 每个源可设为 **手动同步**（仅点击“立即同步”时拉取）或 **自动同步**（可选每 6 小时 / 12 小时 / 每天 / 每 3 天 / 每周，在应用启动及运行时按间隔检查），自动同步只刷新暂存区；合并前会自动创建快照。
- **虚拟文件夹与引用计数**：侧边栏新增独立的 **虚拟文件夹** 分组，使用特殊图标与“虚拟”徽标区别于普通收藏夹和标签；链接卡片与详情面板也会显示“虚拟”标志，并在详情“元数据”中列出所属虚拟文件夹。
  - 虚拟文件夹支持无限层级、右键新建子文件夹 / 重命名 / 移动到其他虚拟文件夹 / 删除、将所选链接加入（右键菜单、批量操作栏、拖拽到侧边栏或悬停快捷按钮，均不会移动原收藏夹）；可像普通文件夹一样点击筛选（含子文件夹），并按虚拟文件夹名称搜索。
  - **默认不计入书签库总数与分析**：仅出现在虚拟文件夹中的链接（没有普通收藏夹 / 未归类基础引用）默认不计入侧边栏“全部链接 / 待分析”等书签库总数与默认 AI 批量分析范围，也不会把标签计入侧边栏标签；它们仍可在对应虚拟文件夹视图中正常浏览、筛选、勾选分析。右键虚拟文件夹可勾选 **计入总数与分析**，开启后该虚拟文件夹及其子文件夹中的独占链接会重新计入总数与分析（再次取消可排除，子文件夹可单独覆盖）；普通文件夹没有该设置项。由普通文件夹转换而来的虚拟文件夹会默认开启该选项以保持原有统计行为。
  - 每条所属关系采用 **引用计数**：普通添加 / 导入的链接拥有 1 个基础引用；虚拟文件夹成员自身维护至少 1 个引用（`RefCount = 1`），同一链接可被普通收藏夹和多个虚拟文件夹共享。向虚拟文件夹加入链接不会复制链接，同一虚拟文件夹重复加入保持幂等。
  - 在收藏夹视图中移除链接或删除整个收藏夹时，只释放该收藏夹的引用：仍被虚拟文件夹引用的链接保留在虚拟文件夹中（变为未归类但仍活跃），只有没有任何引用的链接才移入回收站。删除虚拟文件夹或从虚拟文件夹移除链接也只释放对应引用；普通收藏夹或其他虚拟文件夹仍引用时链接保留，引用计数归零才移入回收站；从回收站恢复后链接获得基础引用。
  - **转换**：普通收藏夹右键菜单提供 **转换为虚拟文件夹**，会把该收藏夹及子文件夹树转换为同层级虚拟文件夹并把其中链接转为引用计数成员（原普通文件夹不再出现在收藏夹列表和回收站中，压缩数据库时清理）；标签管理（或侧边栏标签右键菜单）提供 **转为虚拟文件夹**，会创建同名根虚拟文件夹、把带该标签的链接加入其中并移除原标签（链接不删除）。转换不会丢失链接或引用计数。
- **软删除（回收站）**：删除链接或文件夹只是软删除，会进入数据管理的“回收站”并保留标签与分析信息，可单个或整组恢复；只有主动“彻底删除”或“清空回收站并压缩数据库”才会真正移出数据库。
- **归档**：可归档链接（不等同于删除），归档链接从常规视图隐藏，可在侧边栏“归档”中查看并随时取消归档。
- 关键字即时搜索（标题、URL、摘要、描述、标签、文件夹、GitHub 信息）。
- 侧边栏分为“书签库”（全部 / 待分析 / 收藏 / GitHub 仓库 / 失效链接 / 归档）、“收藏夹”可折叠树（点击父文件夹会包含其所有子文件夹中的链接）、“虚拟文件夹”可折叠树与“标签”四组；每个文件夹与虚拟文件夹的展开 / 收缩状态会自动保存在本地设置中，重启后恢复；
- **主视图子文件夹**：选中普通收藏夹或虚拟文件夹后，主视图顶部会以多列卡片展示其直接子文件夹的完整名称、虚拟标志与链接数量，点击卡片即可进入该子文件夹；名称过长会在卡片内换行并可用悬浮提示查看完整路径。搜索、分类 / 域名 / 状态筛选、仅已同步 GitHub 信息与高级收藏夹筛选都会作用于子文件夹卡片：存在筛选条件时只显示包含匹配链接的子文件夹并显示匹配数量，点击卡片会保留当前筛选条件，避免与原有筛选逻辑冲突。各组之间**全部互斥**，同一时间只会选中一项（再次点击已选中的收藏夹、虚拟文件夹或标签会回到“全部链接”）。
- **细粒度筛选**：主界面可按 **分类 / 域名 / 分析状态（未分析、已分析、分析失败）** 下拉筛选，并可勾选 **仅已同步 GitHub 信息**；点击 **高级筛选** 可为文件夹分别选择 **只看** 或 **不看**（可同时组合多个只看与多个不看的文件夹，所选文件夹自动包含其全部子文件夹）；所有筛选条件会以标签形式展示并可一键清除。
- **失效链接检测**：点击主界面顶部的链接检测按钮可检测当前列表（或已勾选的链接）的 HTTP 可用性（优先 HEAD，必要时回退 GET），结果保存状态码、检测时间与失败原因；详情面板可对单个链接检测；侧边栏“失效链接”列出标记为失效的链接，可配合全选后批量删除或归档。
- **列表卡片信息**：卡片采用三行结构：第一行并排显示**主标题与副标题**（副标题基于链接信息分析：GitHub 仓库为作者填写的仓库描述，其余链接为网页描述或备注，没有描述时回退为网址）；第二行显示 **AI 摘要**（未分析时显示提示）；第三行左侧为标签，右侧为元信息（主要语言占比、更新时间与收藏夹路径，GitHub 仓库取默认分支最新提交时间，其余取最近分析/导入时间）。卡片行高固定，分析完成只替换文字、不改变卡片高度，因此批量分析时列表不会跳动。
- **标签管理**：侧边栏“标签”标题旁的齿轮打开标签管理，可 **重命名、合并（目标名称已存在时自动合并并保留每个来源的关联）、删除标签**，以及清理没有任何关联的孤立标签；列表展示每个标签的链接数量与来源（手动 / 导入 / GitHub / AI）。
- 收藏夹支持右键菜单与新建：新建子文件夹、重命名、移动到其他文件夹或根目录、转换为虚拟文件夹、删除整个文件夹（移入回收站，含子文件夹及其中的链接，可在数据管理中恢复）；收藏夹标题旁的 `+` 可创建顶层文件夹。也可以 **把链接卡片拖到侧边栏文件夹上** 完成移动。虚拟文件夹侧边栏支持加入所选链接（不移动原收藏夹）。
- **侧边栏快速移动**：选中一个链接或勾选多个链接后，鼠标悬停到侧边栏的任意文件夹上，点击右侧出现的箭头按钮即可直接移入该收藏夹；文件夹右键菜单也提供“将所选链接移动到此收藏夹”。移动后可通过 Toast 撤销。
- **列表项右键菜单**：在任意链接卡片上点击右键会选中该链接并弹出操作菜单：打开链接、编辑、分析 / 重新分析、收藏 / 取消收藏、归档 / 取消归档、移动到…、添加标签、移除标签、检测链接、抓取网页快照、复制网址与删除。
- 按最近导入、原始导入顺序、**手动排序**、标题 A–Z、GitHub 星标排序；在手动排序模式下可以 **拖动链接卡片调整顺序**（保存到独立的 `ManualOrder`，不会破坏原始导入顺序）。
- 收藏（星标）、多选复选框；支持 **全选 / 反选 / 取消选择**，以及批量 **分析、移动到收藏夹、添加标签、移除标签、删除**。
- **撤销 Toast**：删除链接、删除文件夹、归档 / 取消归档、批量移动、手动排序后，Toast 上会出现“撤销”按钮可立即恢复。
- **快捷键**：`Ctrl/⌘+F` 或 `/` 搜索、`Ctrl/⌘+N` 添加链接、`Ctrl/⌘+I` 导入、`Ctrl/⌘+E` 编辑所选、`Ctrl/⌘+A` 全选、`Ctrl/⌘+Shift+A` 反选、`Enter` 打开所选、`Delete` 删除、`Esc` 清除全部筛选。
- **导出当前列表**：主界面顶部导出按钮可将当前筛选结果（或已勾选的链接）导出为 **Markdown** 或 **CSV**。
- **DMCA 处理**：GitHub 返回 `451` 且原因为 DMCA 投诉时，链接会自动标记 **DMCA** 标签与徽标、跳过 AI 分析（不调用 LLM、不显示 AI 分析状态），并保留原有所有标签；归档后 DMCA 徽标与标签仍会显示。仓库恢复后点击“同步仓库信息”成功即可清除 DMCA 标记并重新进入待分析队列。
- 右侧详情面板展示 AI 摘要、分类、标签、描述、**虚拟文件夹归属与“虚拟”标志**、**AI 分析状态**（状态徽标、未分析 / 分析中 / 已分析 / 失败说明与进度动画；DMCA 链接改为显示提示卡）、链接状态、GitHub 仓库卡片（Star、Fork、主要语言、**语言分布**（按 GitHub `/languages` 字节占比显示带色点的语言与百分比）、许可证、**最新 Release / Tag 与发布时间**、**默认分支最新提交时间与短 SHA**、Topics、同步时间）、来源信息，以及 **分析历史** 与 **网页快照历史**。标题最多显示两行并在悬停时显示完整标题，过长的网址自动省略；主要操作按钮（打开链接 / 分析）等宽并排。网页快照可点击 **阅读正文** 在离线阅读窗口中查看，也可点击 **抓取网页快照** 手动抓取当前网页（无需调用 LLM）。

### 链接清理（手动执行）

在“数据管理 → 链接清理”中可按需手动清理已保存的链接网址，**不会自动执行**。批量清理前会自动保存快照，单个链接清理可通过 Toast 撤销；清理后的链接会保留标签、AI 摘要、文件夹位置与 GitHub 信息。若清理后的网址与现有链接冲突，会自动跳过并在结果中计数。

- **处理范围**：可先按左侧书签库的分类（全部链接、待分析、收藏、GitHub 仓库、失效链接、归档）或逐个收藏夹选择清理范围；选择收藏夹时会包含其所有子文件夹，未归类链接也可单独选择。预览、快速清理与深度清理都只修改所选范围内的链接，范围外的链接保持不变；冲突检测仍会考虑全库已有链接。深度清理面板中也可以直接切换处理范围。
- **快速清理**：在所选处理范围内一键移除常见追踪参数（`utm_*`、`spm_id_from`、`fbclid` 等），把 GitHub 仓库子页面归并到仓库主目录，并将未自定义的 GitHub 仓库标题统一为 `owner/repo`。例如 `https://github.com/wtdcode/CelesteExtractor/tree/master/CelesteExtractor` → `https://github.com/wtdcode/CelesteExtractor`（标题统一为 `wtdcode/CelesteExtractor`），`https://www.bilibili.com/?spm_id_from=333.881.0.0` → `https://www.bilibili.com`。汇总卡片下方会显示 **规则异常** 列表：命中规则但因清理后网址与现有链接冲突、或原网址无法解析 / 不是 HTTP(S) 而被跳过的链接会逐条列出（标题、清理前后网址与原因标记），便于在应用前先人工确认；快速清理不会自动修改这些链接。对于冲突项，可直接点击右侧 **清理** 逐项处理：确认后会把当前链接的标签合并到已有目标链接，并把当前链接移入回收站（可在回收站恢复）。
- **单个链接清理**：选中一个链接后，可点击右侧详情面板顶部的清理图标，或右键卡片选择“快速清理此链接” / “深度清理此链接…”；快速清理会确认前后网址，深度清理会只针对该链接打开清理面板。清理后可通过 Toast 撤销。
- **深度清理**：打开独立面板，可选择 **轻度 / 标准 / 深度** 风格或单独勾选规则；规则按 **追踪与分享参数 / GitHub 仓库 / 链接格式规范化** 分类显示，并可通过分类下拉框或关键词搜索（匹配规则名称与说明）筛选显示，筛选只影响可见规则、不会改变启用状态。面板会实时预览每一项修改后再应用：
  - 移除追踪参数（`utm_*`、`spm_id_from`、`fbclid` 等）
  - 移除来源 / 分享参数（`ref`、`from`、`si`、`feature` 等）
  - GitHub 仓库子页面归并到主目录（`/tree/...`、`/blob/...`、`/issues/...` 等）
  - 将 GitHub 仓库标题统一为 `owner/repo`（通过编辑窗口手动改过标题的链接视为自定义标题，会被保留）
  - 移除锚点（`#section`）
  - 将 `http://` 升级为 `https://`
  - 移除域名开头的 `www.`

### 备份、导出、时间切片快照与批量清理

侧边栏底部点击 **数据管理**（或启动参数 `--manage`）打开管理窗口：

- **统计概览**：
  - 展示总链接、已分析、未分析、分析失败、收藏、GitHub 仓库、失效链接、已归档、收藏夹、标签、分类以及回收站链接/文件夹数量。
  - 列出热门分类、主要域名与常用标签（按未归档链接统计）。
- **备份与导出**：
  - 导出完整备份（JSON）：包含目录树（含空文件夹与顺序）、全部链接及其收藏/摘要/分类/标签来源/GitHub 元数据/来源信息，可通过“导入备份恢复”完整还原。
  - 导出书签 HTML：标准 Netscape Bookmark 格式，保留目录层级、空文件夹、标签与顺序，可直接导入浏览器。
  - 导入备份恢复：覆盖当前书签库，恢复前会自动创建快照。
- **时间切片快照**：
  - 手动创建随时保存当前状态。
  - 自动快照仅在 **关键操作前** 创建：导入书签、恢复备份/快照、批量清理链接、合并同步链接。普通删除链接/文件夹、批量清理分组删除、撤销导入只是移入回收站（可恢复或撤销），**不再** 每次生成快照；也不再在每日启动时自动创建每日快照（旧版本已有的每日快照仍会保留并正常显示）。
  - 快照保存在数据目录的 `snapshots/` 中（权限 `0600`），采用 **gzip 压缩的紧凑 JSON**（`.json.gz`，与完整备份结构相同，省略未修改的默认字段并移除冗余计算字段）存储，并附带轻量的 `.meta` 元数据缓存；自动快照最多保留最近 30 个，手动快照不会被自动清理。自动快照清理不再反序列化全部快照内容。旧版本生成的未压缩 `.json` 快照会在启动后于后台自动转换为 `.json.gz`，读取、恢复与导出完全兼容；**导出的快照与完整备份仍是可直接查看的普通 `.json` 文件**。
  - 支持对任意快照 **恢复 / 导出 / 删除**；导出的快照文件可当作普通完整备份导入恢复。
- **批量清理**：
  - 可按 **分类 / 收藏夹（含子文件夹）/ 标签 / 域名** 分组查看链接数量，并一键把整组链接移到回收站。
  - 删除前先要求确认（整组链接移入回收站，可恢复）；删除链接后空文件夹仍会保留，孤立标签只在主动“清空回收站并压缩数据库”时清理。
- **回收站与压缩**：
  - 列出软删除的文件夹（按删除批次整体恢复）和链接，可 **恢复** 或 **彻底删除**。
  - **清空回收站并压缩数据库**：在确认后永久清除回收站中的链接与文件夹、清理孤立标签与关联，并执行 SQLite `VACUUM` 回收磁盘空间。
- **导入记录**：
  - 查看每个被追踪收藏夹的每次导入（时间、浏览器、文件、导入/跳过数量）及与上次导入相比的差异明细。
  - 对某次导入可点击 **撤销此次导入**（移入回收站的链接可在回收站恢复）。
- **链接同步**：
  - 显示每个同步源的显示名称、类型、账号（周刊仓库显示仓库名、是否只看 GitHub 仓库与分类方式）、目标虚拟文件夹（卡片带“虚拟”标志）、同步方式（手动 / 自动与间隔）、最近成功同步时间、上次新增 / 移除数量与待合并 / 已合并 / 源中数量，并展示上次同步失败原因。
  - 支持 **添加同步源 / 浏览与合并 / 立即同步 / 编辑 / 删除 / 全部立即同步**；删除同步源会软删除暂存内容，但不会移除已经合并到书签库的链接。浏览与合并列表会显示周刊期数标题、期号与栏目，支持搜索筛选并虚拟化显示大量历史链接。

### AI 链接分析（Microsoft Agent Framework）

- 使用 **Microsoft Agent Framework**（`Microsoft.Agents.AI` + `Microsoft.Agents.AI.OpenAI` 1.29.0）创建 `AIAgent`，通过 OpenAI 兼容的 Chat Completions 接口分析链接，返回严格 JSON：`summary`、`tags`、`category`。
- 分析流程：
  1. 克隆链接记录交给后台工作线程，按 **AI 并发数**（默认 3）与 **GitHub 请求并发数**（默认 1）分别限流；每个任务可单独取消。
  2. **GitHub 链接**：先调用 GitHub REST API 获取仓库信息（描述、Star、Fork、语言、`/languages` 语言分布、Topics、许可证、默认分支）；**仓库获取失败（如仓库已删除/私有、Token 无效、速率限制或网络错误）会直接标记分析失败并记录原因，不调用 LLM**，避免仅凭网址生成虚构摘要。只有仓库获取成功后才会继续尽力抓取最新 Release / Tag、默认分支最新提交与 README 摘要（这些补充信息失败不会阻止分析），并写入 LLM 提示词；DMCA 受限仓库则自动打 DMCA 标签并跳过分析。
     - GitHub 请求默认按 Token **串行发送**（设置 → GitHub 可调整 **GitHub 请求并发数**，1–8），并带有请求间隔节流（约 300ms，触发次级限流后自动放慢）；**重定向手动跟随**，同域重定向（如仓库改名/转移后跳转到 `/repositories/{id}`）会保留 `Authorization` 头，避免 HttpClient 自动重定向丢弃 Token 后误用未认证的 60 次/小时 IP 配额。遇到次级速率限制（403/429，通常此时每小时配额仍显示大量剩余）会进入全局冷却（优先 `Retry-After`，否则默认 60 秒并指数递增，最长 120 秒），冷却期间所有 GitHub 请求统一等待，重试最多 2 次，避免连续失败雪崩。若 Token 每小时 5000 次配额真正耗尽（`x-ratelimit-remaining` 为 0）则不会徒劳重试，并提示配额重置时间。在设置中点击“测试”验证成功的新 Token 会自动保存，确保后续分析实际使用该 Token。
  3. **普通链接**：可选抓取网页标题、Meta 描述、正文摘录与可读正文（8 秒超时、最多 256 KB），提升摘要准确度并为离线阅读保存正文；站点无法访问时自动降级为仅用书签信息。若普通抓取失败、页面需要 JavaScript 渲染或返回 Anubis / Cloudflare 等人机验证页，且设置中开启 **浏览器渲染兜底**（默认开启），会自动调用本机 Chrome / Edge / Chromium 的无头模式，通过 **CDP（Chrome DevTools Protocol）** 打开页面并等待验证完成后提取真实内容；未安装 Chromium 系浏览器时自动跳过，验证页不会被当作正文交给模型。可用环境变量 `KUMOA_BROWSER_PATH` 指定浏览器可执行文件（例如非标准安装路径）。
  4. 调用 MAF `AIAgent.RunAsync` 生成结构化结果；若首次输出不是合法 JSON，会自动追问修复一次；仍失败则记录失败原因。
  5. 以 FreeSql 事务写回 SQLite 并实时刷新界面；取消或失败会正确恢复/标记状态。
- **分析可控**：每个模型配置可设置 **温度（0–2）** 与 **上下文长度（Token 上限，按 3 字符/Token 估算裁剪输入）**；设置 → 通用 → **AI 分析偏好** 可配置 **AI 并发数（1–8，默认 3）**、**固定分类列表**（模型只能从这些标签中选择）与 **自定义分析提示词**（追加到系统提示词）；设置 → **GitHub** 可配置 **GitHub 请求并发数（1–8，默认 1）**。
- 标签按来源分层保存（`manual` / `imported` / `github` / `llm`）：重新分析只替换 LLM 生成的标签，不会覆盖手动标签、书签自带标签或 GitHub 标签；孤立标签不会自动真删除，而是在主动压缩数据库时清理。
- **历史记录**：
  - 每次 LLM 分析（成功或失败）都会追加一条分析历史（摘要、分类、标签、提供商、模型、时间、错误信息）；在详情面板可查看历史并点击“应用”恢复之前某次成功的摘要、分类与 LLM 标签。
  - 分析普通链接时抓取的网页标题、描述、站点名、正文摘录与可读正文会保存为网页快照历史，可在详情面板按时间查看；每条快照会记录抓取方式并在详情面板与离线阅读窗口显示 **直接抓取 / CDP 渲染** 徽标（旧快照没有记录时按直接抓取兼容显示，未来新增的抓取方式会保留原始标识并原样显示）；有正文的快照可点击“阅读正文”在离线阅读窗口中查看。也可以手动点击“抓取网页快照”保存当前页面内容。
- 摘要、标签与分类语言跟随当前界面语言（中文或英文）；每次分析的提供商名称与模型记录在链接上。
- 自动/手动分析：主按钮默认分析**当前目录**（当前视图、收藏夹及其子文件夹或标签）下待处理（未分析或上次失败）的链接；勾选链接后按钮变为分析所选（包含重新分析）；详情面板可对单个链接重新分析。
- 导入后自动分析可在设置中开启；支持分析进度与取消。批量分析时点击底部状态栏左下角的进度可显示或隐藏 **悬浮分析队列**，可查看每一项的状态并 **逐个取消** 或 **全部取消**；取消后链接会恢复到分析前的状态（之前的结果或失败原因不会丢失）。点击队列中的任意一项会 **跳转并选中对应链接**：当前筛选条件下可见时直接滚动到该链接，否则清除筛选后再跳转。

### GitHub 增强

- 设置中可配置 GitHub Personal Access Token（PAT）并 **测试 Token**（显示登录账号与 API 配额）。
- 未配置 Token 也可使用（未认证请求 60 次/小时）；配置后提升到 5,000 次/小时，并可访问有权限的私有仓库。
- 公开仓库只需只读权限（Fine-grained token 勾选 *Public Repositories read-only* 即可）。
- 分析 GitHub 仓库链接时自动同步仓库信息；也可以在详情面板点击 **同步仓库信息** 单独刷新（不调用 LLM）。
- 侧边栏“GitHub 仓库”可筛选全部 GitHub 链接；卡片展示星标数并以 GitHub 图标标识。

### 多模型配置

- 设置 → **模型服务** 中可添加任意数量的 OpenAI 兼容端点，每个配置包含：显示名称、Base URL、API Key、模型名称，以及可选的温度与上下文长度。
- 支持 **设为当前模型**、编辑、删除、**测试连接**（通过 MAF 真实请求一次模型并显示耗时与回复）。
- Base URL 留空路径时会自动补全 `/v1`（例如 `http://localhost:11434` → `http://localhost:11434/v1`）；已有路径的网关地址原样保留（去掉末尾 `/`）。
- 仓库内不包含任何 API Key。

### 网络代理（HTTP / SOCKS5）

- 设置 → **网络** 中可配置显式代理，支持：
  - `http://host:port`
  - `https://host:port`
  - `socks5://host:port`（`socks5h://` 与 `socks://` 会规范化为 `socks5://`，域名由代理解析）
  - 需要认证时可写入 `scheme://user:password@host:port`（用户名/密码支持 URL 转义）
- 可选 **本地与局域网地址绕过代理**（默认开启）：`localhost`、`127.0.0.1`、`::1`、`*.local`、`10.0.0.0/8`、`172.16.0.0/12`、`192.168.0.0/16`、`169.254.0.0/16`、`100.64.0.0/10` 以及 IPv6 本地/唯一本地地址不经过显式代理。适合本机或局域网上的 LLM 服务。
- **启用代理** 是统一的代理总开关：关闭后所有请求都直接连接，不再使用代理（也不会读取系统或 `HTTP_PROXY` / `HTTPS_PROXY` 等环境变量代理）；关闭时无需选择代理优先级。旧版 `settings.json` / 配置包中只有代理地址而没有开关字段时，会自动视为已启用代理。
- 开启后可选三种 **代理优先级**：
  - **全部走代理**：所有请求只经过代理，代理不可用时直接失败，不回退直连。
  - **优先走代理，失败回退直连**（默认）：先通过代理连接，连接失败时自动改用直连重试。
  - **优先不走代理，失败回退代理**：先直连，直连失败时自动改用代理重试。
  - 回退同时覆盖连接失败与代理级错误状态（407 / 502 / 503 / 504）；重试会完整重放请求方法与请求体。`全部走代理` 不进行任何回退。
- 代理对所有出站请求生效：
  - LLM 请求（通过 `HttpClientPipelineTransport` 注入 MAF/OpenAI 客户端）
  - GitHub REST API 与 Token 验证
  - 网页元数据抓取
  - 浏览器渲染兜底（会把显式代理地址传给无头浏览器；暂不传递代理认证凭据）
- 保存后立即生效，无需重启；后续请求使用新代理设置，正在进行的请求不受影响。

### 界面与个性化

- 界面保持简洁：常用操作直接可见，高级设置归入侧边栏与设置页；说明性文字默认收进 **info 图标** 的悬浮提示，不占用版面。
- macOS 顶部应用菜单显示应用名称 **Kumoa**，并将 **关于 Kumoa**（打开独立的关于页面）与 **设置…**（`⌘,`，打开通用设置）整合在应用菜单中；标准系统菜单项（Services / 隐藏 / 退出）使用 Kumoa 名称，不再显示 Avalonia 默认菜单内容。
- 克制的暖灰与墨绿配色、扁平按钮与更少的装饰元素，弱化“AI 感”；核心操作仍然清晰直接。
- 中文（简体）/ English 即时切换，无需重启；XAML 使用 `DynamicResource`，代码使用 `LocalizationService`。
- 主题支持 **跟随系统 / 浅色 / 深色**，即时生效；自绘控件样式（按钮、卡片、标签、侧边栏、开关、设置项）。
- 卡片式三栏布局、底部状态栏（左侧显示就绪 / 已选数量 / 分析、检测、同步、快照进度，右侧显示当前模型、代理与版本）、空状态引导、拖拽导入、拖拽排序与移动到收藏夹、Toast 提示（支持撤销）与确认对话框。
- 应用图标由脚本生成（PNG / ICO / ICNS）。

### 本地优先与安全

- 所有书签、标签、分析结果与配置只保存在本机 SQLite 与 JSON 文件中。
- 默认数据目录：`~/Library/Application Support/Kumoa`（macOS）、`%LOCALAPPDATA%\Kumoa`（Windows）、`~/.local/share/Kumoa`（Linux）；可用环境变量 `KUMOA_DATA_DIR` 覆盖，也可在独立的「关于 Kumoa」页面（设置左下角版本号或 macOS 应用菜单「关于 Kumoa」）查看并打开。
- 文件：`kumoa.db`（SQLite，WAL 模式）、`settings.json`、`providers.json`、`secret.key`；快照位于 `snapshots/` 目录（gzip 压缩的完整备份 JSON `.json.gz` 与 `.meta` 缓存，权限 `0600`）。
- 数据策略：所有业务删除均通过 FreeSql AOP 转为软删除（`IsDeleted` / `DeletedAtUtc` / `DeletedBatchId`），常规查询由全局过滤器自动排除回收站数据；只有回收站中的“彻底删除”或“清空回收站并压缩数据库”会在显式 bypass 作用域内执行物理删除。
- **本地加密**：API Key、GitHub Token 与代理地址（含认证信息）使用 **AES-256-GCM** 加密后写入 `settings.json` / `providers.json`（`enc:v1:` 前缀）；加密密钥为数据目录下的 `secret.key`（随机 32 字节，Unix 权限 `0600`）。旧版明文配置会在首次加载时被识别，并在下次保存时自动加密。`secret.key` 丢失后需要重新填写这些密钥；它不是系统钥匙串，只是本机文件级加密。
- **配置备份**：设置 → 配置备份可导出 / 导入包含语言、主题、分析偏好、模型服务、代理与 GitHub 设置的便携配置文件；默认不包含密钥（导入时会保留本机已有的匹配密钥），也可以选择同时导出明文密钥。
- API Key 只发送到你配置的模型端点；GitHub Token 只发送给 `api.github.com`；页面元数据抓取与失效链接检测只访问书签 URL 本身。

## 技术栈

| 组件 | 版本 / 说明 |
| --- | --- |
| 运行时 | .NET 10 (`net10.0`)，C# 14（`LangVersion=latest`） |
| UI 框架 | Avalonia 12.2.2（Fluent2 主题、Inter 字体） |
| MVVM | CommunityToolkit.Mvvm 8.4.2（partial properties / source generators） |
| LLM 编排 | Microsoft Agent Framework：`Microsoft.Agents.AI.OpenAI` 1.29.0（`AIAgent.RunAsync`） |
| 存储 / ORM | FreeSql 3.5.312（CodeFirst 建表、结构同步与索引管理；SQLite 驱动：FreeSql.Provider.SqliteCore + Microsoft.Data.Sqlite.Core 10.0.16） |
| 测试 | xUnit 2.9.3、Microsoft.NET.Test.Sdk |

包 / 应用标识：`me.whynbnb.Kumoa`（csproj 的 `PackageId` 与 `ApplicationId`，macOS 应用包 `CFBundleIdentifier` 为 `me.whynbnb.Kumoa`）。

## 运行与构建

### 前置条件

- .NET 10 SDK（或更高版本 SDK 并安装 .NET 10 运行时）
- macOS / Windows / Linux 桌面环境

### 从源码运行

```bash
dotnet restore
dotnet run --project src/Kumoa
```

首次启动会创建本地数据库与配置。进入 **设置 → 模型服务** 添加并测试一个模型后，即可开始分析链接。

### 构建 macOS 应用包

```bash
chmod +x scripts/build-macos-app.sh
scripts/build-macos-app.sh            # 默认当前架构：osx-arm64 或 osx-x64
open dist/Kumoa.app
```

脚本会发布自包含的 Release 版本，生成带 `Info.plist`、图标和 `me.whynbnb.Kumoa` Bundle ID 的 `dist/Kumoa.app`，进行 ad-hoc 签名，并打包 `dist/Kumoa-1.0-<rid>.zip` 与带“应用程序”快捷方式的 `dist/Kumoa-1.0-<rid>.dmg`。产物位于 `.gitignore` 中，可随时重新生成。

### 其他平台

```bash
dotnet publish src/Kumoa/Kumoa.csproj -c Release -r win-x64 --self-contained true
dotnet publish src/Kumoa/Kumoa.csproj -c Release -r linux-x64 --self-contained true
```

### 命令行参数

```text
Kumoa [--settings [general|providers|network|github|about]] [--add-link] [--manage [overview|backup|cleanup|linkcleanup|trash|imports|sync]]
```

- `--settings`：启动后直接打开设置窗口，可指定标签页（默认 `providers`）。
- `--add-link`：启动后直接打开“添加链接”对话框。
- `--manage`：启动后直接打开“数据管理”窗口，可附带标签页（`overview`、`backup`、`cleanup`、`linkcleanup`、`trash`、`imports`、`sync`，默认 `overview`）。

### 测试

```bash
dotnet test tests/Kumoa.Core.Tests/Kumoa.Core.Tests.csproj
```

单元测试覆盖书签解析（HTML / Chromium JSON / Firefox JSON / Safari / Pocket / 通用 JSON / CSV）、URL 规范化、GitHub URL 识别、FreeSql 仓库（CodeFirst 建表与索引同步、并发写入、标签来源语义、文件夹增删改名与移动）、FreeSql AOP 软删除与回收站恢复/彻底删除/压缩、归档、批量移动与标签编辑、标签重命名/合并/删除、手动排序、失效链接检测、分析历史与网页快照历史、离线正文快照、收藏夹导入追踪与差异识别、撤销导入、完整备份/恢复与快照生命周期、HTML 导出回读、CSV/Markdown 导出、统计分析、LLM 输出解析与修复、分析编排（含固定分类、自定义提示词与上下文预算）、GitHub/页面元数据服务、GitHub 列表分页解析、HelloGitHub / 科技爱好者周刊 / 学习周刊内容解析与维护链接过滤、周刊期数与日期解析、周刊仓库压缩包同步、只看 GitHub 仓库筛选与按期 / 按年 / 按月 / 平铺虚拟文件夹分类、链接同步暂存与选择性合并、虚拟文件夹引用计数共享与同步冲突合并、普通收藏夹与标签转换为虚拟文件夹、同步源软删除与自动调度、代理地址规范化与绕过逻辑、设置存储、密钥加密与配置包导入导出、本地化字典与资源引用完整性。

可选的在线集成测试（默认在缺少环境变量时自动跳过）：

```bash
export KUMOA_TEST_LLM_BASEURL=http://your-host:port/v1
export KUMOA_TEST_LLM_KEY=your-key
export KUMOA_TEST_LLM_MODEL=your-model
# 可选：让测试也走代理
export KUMOA_TEST_PROXY_URL=socks5://127.0.0.1:1080
dotnet test tests/Kumoa.Core.Tests/Kumoa.Core.Tests.csproj --filter FullyQualifiedName~LlmIntegrationTests
```

## 使用指南

### 1. 导入收藏夹

- **Chrome / Edge / Brave**：浏览器菜单 → 书签 → 书签管理器 → 导出书签，得到 HTML 文件；或直接使用 `Bookmarks` JSON 文件。
- **Firefox**：书签管理器 → 导入和备份 → 导出书签为 HTML；或使用配置目录中的 `bookmarks-*.json` 备份。
- **Safari**：文件 → 导出 → 书签，得到 HTML 文件。
- **Pocket / Raindrop.io 等**：导出 HTML / CSV / JSON，只要文件包含可识别的 URL 列或字段即可导入。
- 点击主界面右上角导入按钮、空状态“导入书签文件”，或把文件拖进窗口（支持 `.html` / `.htm` / `.json` / `.csv`）。示例文件在 `samples/`。

### 2. 配置模型

设置 → **模型服务** → **添加模型**：

| 字段 | 示例 |
| --- | --- |
| 显示名称 | `Mac mini DeepSeek` / `OpenAI` / `本地 Ollama` |
| Base URL | `http://192.168.1.50:3425/v1`、`https://api.openai.com/v1`、`http://localhost:11434` |
| API Key | 你的密钥（本地 Ollama 可填任意非空字符串，如 `ollama`） |
| 模型名称 | `hub/deepseek-flash`、`gpt-4o-mini`、`qwen3` 等 |
| 温度（可选） | `0`–`2`，留空使用模型默认值 |
| 上下文长度（可选） | 提示词 Token 预算，留空不限制 |

保存后可点击 **测试连接** 验证端点、Key、模型与代理设置；**设为当前模型** 切换批量分析使用的配置。所有模型调用统一走 MAF `AIAgent`。设置 → 通用 → **AI 分析偏好** 中可设置 AI 并发数、固定分类列表与自定义分析提示词。

### 3. 配置 GitHub Token

设置 → **GitHub** → 粘贴 PAT → **测试**（可选，测试成功会自动保存）→ **保存**，并可按需调整 **GitHub 请求并发数**（默认 1，即串行）。

- 公开仓库只读：fine-grained token 的 *Public Repositories: Read-only* 即可。
- 私有仓库需要额外授予对应仓库的 *Contents: Read-only* 权限。
- Token 保存后，分析 GitHub 链接时会自动请求仓库信息与 README；详情页也可单独 **同步仓库信息**。

### 4. 配置代理

设置 → **网络** → 打开 **启用代理** 总开关 → 输入地址（如 `http://127.0.0.1:7890` 或 `socks5://127.0.0.1:1080`）→ 选择代理优先级（全部走代理 / 优先走代理失败回退直连 / 优先不走代理失败回退代理）→ 按需选择是否绕过本地/局域网地址 → **保存**。关闭总开关后所有请求直接连接，不再使用任何代理；**关闭代理** 会关闭总开关并清除已保存的代理地址。

- 代理对 LLM、GitHub 与网页元数据抓取同时生效。
- 若代理需要认证：`socks5://user:password@127.0.0.1:1080`。
- `socks5h://` 会被规范化为 `socks5://`，由代理解析目标域名。
- 指向局域网 LLM（如 `192.168.x.x`、`10.x.x.x`）时，保持“本地与局域网地址绕过代理”开启即可让模型请求直连、同时让外部 GitHub / 网页请求走代理。
- 修改代理后无需重启；在“模型服务”和“GitHub”页的测试按钮中同样生效。

### 5. 分析链接

- 未勾选任何链接时，点击主按钮 **分析 N 个待处理**：分析当前目录（当前视图、收藏夹及其子文件夹或标签，并应用高级筛选中的文件夹范围）下所有未分析或上次失败的链接；标题下方的“已分析 / 待处理”数量同样只统计当前目录；未配置模型时会自动打开“模型服务”设置页。
- 勾选一个或多个链接后，批量操作条出现，主按钮变为 **分析所选 N 个**（可用于重新分析已完成的链接）；也可以批量移动到收藏夹、添加 / 移除标签或删除。
- 详情面板中的 **分析 / 重新分析** 针对当前链接。
- 分析进度显示在底部状态栏；**点击左下角状态** 可显示或隐藏悬浮分析队列，查看每条链接的等待中 / 分析中 / 已完成 / 失败 / 已取消状态，并可 **逐个取消** 或 **全部取消**；已完成的结果会保留，被取消的链接恢复到分析前的状态。
- 设置中可开启 **导入后自动分析**、**抓取网页元数据** 与 **浏览器渲染兜底**（普通抓取失败、JS 页面或人机验证时通过本机 Chromium 系浏览器的 CDP 渲染）。

### 6. 语言与主题

设置 → **通用**：

- 界面语言：简体中文 / English，即时切换；AI 摘要、标签与分类使用切换后的语言。
- 外观主题：跟随系统 / 浅色 / 深色，即时生效。
- 上述设置自动保存。

## 项目结构

```text
Kumoa.slnx
src/
  Kumoa.Core/                  # 与 UI 无关的核心库（net10.0）
    Models/                    # LinkRecord、BookmarkEntry、配置模型等
    Parsing/                   # Netscape HTML、Chromium/Firefox/通用 JSON、CSV 解析
    Exporting/                 # HTML / CSV / Markdown 导出
    Storage/                   # FreeSql ORM：实体、CodeFirst 同步与索引、AOP 软删除（SoftDeleteAop）、导入追踪与差异（ImportTracking）、仓库操作
    Llm/                       # MAF AIAgent 调用、Prompt、JSON 解析/修复、分析编排
    Services/                  # GitHub REST 客户端、网页元数据与正文抓取、失效链接检测、备份服务
    Networking/                # HTTP/SOCKS5 代理校验、绕过逻辑、HttpClient 工厂
    Configuration/             # 数据路径、设置/提供商 JSON 存储（0600）、本地加密（SecretProtector）、配置包（ConfigBundleService）
  Kumoa/                       # Avalonia 桌面应用
    Views/                     # MainWindow、SettingsWindow、LinkEditorWindow、LibraryManagerWindow、TagManagerWindow、ReaderWindow 等
    ViewModels/                # MainViewModel、LinkItemViewModel、SettingsViewModel 等
    Services/                  # AppServices 组合根、LocalizationService
    Resources/                 # Strings.zh-CN.axaml / Strings.en-US.axaml
    Styles/                    # Theme.axaml（设计令牌）、Controls.axaml、Icons.axaml
    Assets/                    # 生成的 PNG/ICO/ICNS 图标
tests/
  Kumoa.Core.Tests/            # xUnit 测试（含可选在线集成测试）
samples/                       # Chromium / Firefox HTML 与 Chromium JSON 示例
scripts/
  icon-artwork.png             # 清理后的像素画图标源图（透明背景）
  generate_icons.py            # 使用 Pillow 从源图生成多平台图标（macOS 使用安全区构图）
  build-macos-app.sh           # 构建 macOS .app、zip 与 dmg
```

## 架构说明

```text
Avalonia Views (compiled bindings + DynamicResource)
        │ commands / bindings
ViewModels (CommunityToolkit.Mvvm)
        │
AppServices (组合根：配置、仓库、代理感知网络服务、本地化)
        │
Kumoa.Core
  ├─ BookmarkParser ──► LinkRepository（FreeSql ORM, SQLite WAL）
  ├─ LinkAnalysisService
  │     ├─ GitHubService (api.github.com, PAT)
  │     ├─ PageMetadataService (书签网页元数据)
  │     └─ ILinkAnalyzer ──► MafLinkAnalyzer ──► MAF AIAgent
  │                                               └─ OpenAIClient(ChatClient).AsAIAgent(...)
  │                                                  + 代理感知 HttpClientPipelineTransport
  └─ ProxyHttpClientFactory（http/https/socks5，本地/局域网绕过，优先级失败回退）
```

- 后台分析在克隆的 `LinkRecord` 上执行，UI 线程只读取自身记录；每完成一个链接即通过 FreeSql 重新读取并刷新界面，避免跨线程数据竞争。
- 批量分析分别通过可动态调整的并发闸门限制 **AI 请求并发数**（设置 → 通用，默认 3，最高 8）与 **GitHub 请求并发数**（设置 → GitHub，默认 1）；外层工作池上限为两者较大值，使 GitHub 元数据与 AI 分析可流水线重叠。每个任务拥有独立的取消令牌（链接到批次令牌），可逐个取消或全部取消；取消使用 `CancelAsync` 避免阻塞 UI，并对 LLM、网页抓取与 GitHub HTTP 调用额外使用 `WaitAsync(token)`，即使底层传输忽略取消令牌也能立即中断；取消后恢复链接分析前的状态与错误信息。失效链接检测使用独立的 4 并发与取消令牌。分析 / 检测进度显示在底部状态栏，点击左下角状态可展开悬浮分析队列面板。
- 标签按来源写入 `LinkTags(LinkId, TagId, Source)`，查询时去重合并，因此同一标签可同时来自 GitHub 与 LLM，而重新分析只清理 `llm` 来源。
- 软删除由 FreeSql `Aop.CommandBefore` 拦截：任何针对 `kumoa_link` / `kumoa_folder` / `kumoa_virtual_folder` 等的 `DELETE` 都会被改写为带批次与时间戳的 `UPDATE`；`GlobalFilter` 使常规查询自动排除已删除行。归档（`IsArchived`）与删除是两套独立状态。
- 虚拟文件夹成员关系由应用层显式维护引用计数：`LinkEntity.ReferenceCount` 为活跃引用总数、`HasBaseReference` 表示是否拥有普通收藏夹 / 书签库根引用，每个 `VirtualFolderLinkEntity.RefCount` 至少为 1；删除收藏夹 / 虚拟文件夹或移除成员只释放对应引用，引用归零才软删除链接。普通收藏夹转换得到的虚拟文件夹原始壳会以 `virtual-conversion` 批次软删除并从回收站隐藏，压缩时物理清理。
- 列表更新采用原地增量同步并保持滚动锚点，分析、归档等操作不会让列表跳动；切换列表、筛选、搜索或排序时滚动条回到顶部。筛选切换使用批量集合替换（单次 Reset）并仅更新侧边栏选中标记，不再重建数千个标签/文件夹选项；归档、收藏、移动、添加/移除标签、删除链接，以及文件夹新建/重命名/移动/删除都直接在内存中同步记录与计数，无需整库重新加载；分类/域名/状态下拉筛选项也改为原地复用更新。

## 数据库与 FreeSql ORM

数据库访问全部通过 **FreeSql**（`IFreeSql`）完成，不再直接拼接 SQL 或使用 ADO.NET 进行业务读写：

- 实体位于 `src/Kumoa.Core/Storage/Entities.cs`，完整表结构与数据策略见 [`database.md`](database.md)：
  - `LinkEntity` → `kumoa_link`（书签字段、所属文件夹 `FolderId`、原始顺序 `SortOrder`、手动顺序 `ManualOrder`、分析状态、GitHub 元数据、归档 `IsArchived`、失效链接状态 `LinkHealth*`、导入批次 `ImportRunId`、软删除 `IsDeleted` / `DeletedAtUtc` / `DeletedBatchId`、活跃唯一键 `ActiveUrlKey`）
  - `FolderEntity` → `kumoa_folder`（`ParentId` 父子关系、`PathKey` 路径键、`ActivePathKey` 活跃唯一键、`SortOrder`、软删除字段）
  - `VirtualFolderEntity` → `kumoa_virtual_folder`（独立虚拟文件夹树：`ParentId`、`PathKey`、`ActivePathKey`、`SortOrder`、软删除字段）；`VirtualFolderLinkEntity` → `kumoa_virtual_folder_link`（引用计数成员：`VirtualFolderId` + `LinkId` 复合主键、`RefCount` ≥ 1、加入时间）
  - `TagEntity` → `kumoa_tag`（标签字典，`NormalizedName` 唯一）
  - `LinkTagEntity` → `kumoa_link_tag`（链接-标签多对多及来源：`manual` / `imported` / `github` / `llm`）
  - `AnalysisHistoryEntity` → `kumoa_analysis_history`（LLM 分析历史：摘要、分类、标签 JSON、提供商、模型、成功/失败与错误）
  - `PageSnapshotEntity` → `kumoa_page_snapshot`（网页元数据与可读正文快照历史，`FetchMethod` 记录抓取方式 `http` / `cdp` 等，可空列兼容旧库）
  - `ImportSourceEntity` → `kumoa_import_source`（被追踪的收藏夹来源与上次导入清单）
  - `ImportRunEntity` → `kumoa_import_run`（每次导入的结果、差异 JSON、新建文件夹列表、上次导入清单与撤销时间）
- 表结构与索引由 FreeSql 特性声明，并在 `LinkRepository.InitializeAsync()` 中通过 `Orm.CodeFirst.SyncStructure(...)` 自动同步，无需手写 SQL 脚本。
- **唯一约束只在活跃数据上生效**：URL 与文件夹路径的唯一索引位于可空的 `ActiveUrlKey` / `ActivePathKey` 上；软删除时由 AOP 将其置空，因此回收站中的旧数据不会阻止重新创建相同 URL 或文件夹。
- **软删除 AOP**：`SoftDeleteAop` 订阅 `Orm.Aop.CommandBefore`，把 `DELETE FROM kumoa_link` / `DELETE FROM kumoa_folder` 改写为设置 `IsDeleted`、`DeletedAtUtc`、`DeletedBatchId` 的 `UPDATE`；仓库的每次写操作共享一个批次 ID，以便按批次整体恢复文件夹及其内容。`Orm.GlobalFilter` 注册 `soft_delete` 过滤器，常规查询/更新/删除自动排除回收站数据；回收站查询、恢复、彻底删除与压缩通过 `DisableGlobalFilter` 或显式 bypass 作用域操作。
- 归档、分析历史、网页快照、导入来源与导入记录、链接同步源与暂存项均由 FreeSql 实体与 CodeFirst 管理；所有业务读写都通过 FreeSql 的 `Select` / `Insert` / `Update` / `Delete` API 完成，多步写入使用 `Orm.Ado.Transaction(...)` 事务。
- 写操作通过仓库内的 `SemaphoreSlim` 串行化，避免多个并发分析任务同时写入 SQLite 时出现 `database is locked`。
- 当前仍处于开发阶段，不保证与早期手写 SQLite 表结构的兼容性；数据库由 FreeSql CodeFirst 直接创建和演进，暂不提供额外迁移步骤，开发环境可随时删除 `kumoa.db` 重建。
- `LinkRepository.Orm` 暴露底层 `IFreeSql` 实例，后续新增实体或索引时可以直接复用其 CodeFirst 同步、事务与查询能力。

## 已知限制

- 仅支持 OpenAI 兼容的 **Chat Completions** 接口（不支持 Anthropic 原生协议或 Responses-only 端点）。
- 书签仅支持 HTTP(S) URL；`javascript:`、`place:`、`chrome://` 等会被跳过。
- 网页元数据与正文抓取、失效链接检测均为尽力而为，遇到反爬、登录墙或超时会降级或记为受限 / 失效；**浏览器渲染兜底**仅使用临时无头浏览器配置（无登录态、扩展与历史），对要求登录、强 Cloudflare Turnstile 验证或需要认证代理的页面仍可能失败。离线正文为提取后的纯文本（最多约 20000 字符），不是完整网页归档。
- 不直接读取浏览器正在使用的书签数据库文件，请使用浏览器导出的 HTML / JSON / CSV 文件。
- 应用未接入系统钥匙串；密钥使用本机 `secret.key` 进行 AES-256-GCM 加密后保存在权限为 `0600` 的本地 JSON 文件中，`secret.key` 与配置文件同目录。
- 未实现跨设备同步；数据完全本地化。
- macOS 发布脚本使用 ad-hoc 签名，首次打开若被 Gatekeeper 拦截，可在“系统设置 → 隐私与安全性”中允许，或从源码 `dotnet run`。
