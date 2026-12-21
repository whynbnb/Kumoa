# Kumoa 数据库与数据策略

[README](../../README.zh-CN.md) · [English](../en/database.md) | 简体中文

Kumoa 的全部持久化都通过 **FreeSql**（`IFreeSql`）访问 SQLite：实体、表结构、索引、CRUD、事务和软删除都由 FreeSql 完成。当前处于开发阶段，表结构由 `CodeFirst.SyncStructure(...)` 直接同步，**不提供额外的手写迁移步骤**；开发环境删除 `kumoa.db` 即可重建。

## 表结构一览

| 表 | 实体 | 作用 | 删除策略 |
| --- | --- | --- | --- |
| `kumoa_link` | `LinkEntity` | 书签链接、摘要/分类/标签、分析状态、GitHub 元数据、归档、失效链接检测结果、手动排序、导入批次 | 软删除 |
| `kumoa_folder` | `FolderEntity` | 无限层级收藏夹（`ParentId`、`PathKey`、`ActivePathKey`、`SortOrder`） | 软删除 |
| `kumoa_virtual_folder` | `VirtualFolderEntity` | 独立于普通收藏夹的无限层级虚拟文件夹（`ParentId`、`PathKey`、`ActivePathKey`、`SortOrder`、`IncludeInTotalsAndAnalysis`） | 软删除（压缩时物理清理） |
| `kumoa_virtual_folder_link` | `VirtualFolderLinkEntity` | 虚拟文件夹与链接的引用计数成员关系（复合主键 `VirtualFolderId` + `LinkId`、`RefCount` ≥ 1、加入时间） | 成员关系随移除/删除释放，压缩时清理孤立行 |
| `kumoa_tag` | `TagEntity` | 标签字典（`NormalizedName` 唯一） | 标签管理中删除或显式压缩时清理孤立标签 |
| `kumoa_link_tag` | `LinkTagEntity` | 链接-标签多对多与来源（`manual` / `imported` / `github` / `llm`） | 关联数据，随标签编辑/删除/彻底删除而移除 |
| `kumoa_analysis_history` | `AnalysisHistoryEntity` | LLM 分析历史（成功/失败、摘要、分类、标签 JSON、提供商、模型、错误） | 追加日志，不删除 |
| `kumoa_page_snapshot` | `PageSnapshotEntity` | 网页快照历史（标题、描述、站点名、正文摘录、可读正文 `Content`、抓取时间） | 追加日志，不删除 |
| `kumoa_import_source` | `ImportSourceEntity` | 被追踪的收藏夹来源（浏览器、文件名、导入次数、上次导入清单 JSON） | 保留 |
| `kumoa_import_run` | `ImportRunEntity` | 每次导入的结果与差异（新增/移除/移动/重命名，JSON）、新建文件夹、上次清单、撤销时间 | 保留（撤销只软删除其链接与空文件夹） |
| `kumoa_sync_source` | `SyncSourceEntity` | 链接同步源配置（GitHub 列表或周刊仓库类型、用户/组织、目标虚拟文件夹路径、手动/自动与间隔、只看 GitHub 仓库、周刊分类方式、上次同步状态与新增/移除计数） | 软删除（压缩时物理清理） |
| `kumoa_sync_item` | `SyncItemEntity` | 从同步源拉取的暂存链接与元数据（是否仍在源中、排序、周刊期数/栏目/年月、合并到的链接 `MergedLinkId`、首次/最近出现时间） | 软删除（压缩时物理清理） |

### 关键字段

- `kumoa_link.TitleCustomized`（可空布尔列）：用户在编辑窗口中手动改过标题时置为真；链接清理的 GitHub 标题统一规则只处理非自定义标题。旧库由 `SyncStructure` 自动补列，`NULL` 视为未自定义。
- `kumoa_link.IsArchived` / `ArchivedAtUtc`：归档状态。归档不等于删除，链接仍在库中，只是从常规视图隐藏，可随时取消归档。
- `kumoa_link.ManualOrder`：手动排序位置；为空时回退到 `SortOrder`（原始导入顺序）。`ReorderLinksAsync` 只重排选中的可见子集在全局顺序中的槽位，不会修改 `SortOrder`。
- `kumoa_link.LinkHealthStatus` / `LinkHealthHttpStatus` / `LinkHealthError` / `LinkHealthCheckedAtUtc`：最近一次失效链接检测结果（`Unknown` / `Ok` / `Broken` / `Restricted`，后者对应 401/403/429）。
- `kumoa_link.ImportRunId`：添加该链接的导入批次（`kumoa_import_run.Id`，手动添加或未追踪导入为空），用于撤销某次导入。
- `kumoa_link.GitHubDmca`（可空布尔列）：GitHub 返回 DMCA 投诉（HTTP 451，`block.reason = dmca`）时置为真，`AnalysisStatus` 设为 `Skipped(4)`，保留所有标签并通过 `kumoa_link_tag` 补充 `DMCA` 标签（来源 `github`）；成功同步仓库信息后清除该标记与 DMCA 标签并恢复为待分析。归档不影响该字段和标签。
- `kumoa_link.GitHubLatestReleaseTag` / `GitHubLatestReleaseAtUtc`、`GitHubLatestTag` / `GitHubLatestTagAtUtc`、`GitHubLatestCommitAtUtc` / `GitHubLatestCommitSha`：GitHub 仓库活动信息（最新 Release，或在无 Release 时的最新 Tag 及其提交时间；默认分支最新提交时间与 SHA）。活动接口为尽力而为，失败时保留为空且不影响仓库元数据同步；新增列均为可空列，旧库可通过 `SyncStructure` 自动补齐。
- `kumoa_link.GitHubLanguagesJson`（可空列）：GitHub `/languages` 接口返回的语言字节序列（`[{"Name":"C++","Bytes":...}, ...]`，按字节数降序保存）；接口失败时为空且不影响仓库信息同步。旧库由 `SyncStructure` 自动补列，`NULL` 视为没有语言分布（回退到 `GitHubLanguage` 主要语言显示）。
- `kumoa_virtual_folder.IncludeInTotalsAndAnalysis`（可空布尔）：是否将该虚拟文件夹（及其子文件夹）中仅由虚拟文件夹引用的链接计入书签库总数、标签统计与默认 AI 分析范围；旧库为空时按 `false` 处理。新建虚拟子文件夹会继承父级设置；切换开关会同步作用于整个子树；普通文件夹转换得到的虚拟文件夹默认设为 `true`。仅虚拟文件夹链接在没有开启该选项的文件夹中只会在对应虚拟文件夹视图展示与作用域分析。
- `kumoa_link.ReferenceCount`（可空整数）：链接当前活跃引用总数（普通收藏夹 / 未归类基础引用 + 所有虚拟文件夹成员引用）。`kumoa_link.HasBaseReference`（可空布尔）：链接是否拥有普通收藏夹 / 书签库根引用；仅有同步虚拟文件夹成员的链接为 `false`，加入普通收藏夹或从未归类编辑保存后变为 `true`。`kumoa_virtual_folder_link.RefCount` 为每个虚拟文件夹成员自身维护的引用计数，最小为 1；加入虚拟文件夹时递增链接总引用，移除/删除虚拟文件夹时释放对应引用，只有总引用归零才把链接移入回收站。
- `kumoa_link.IsDeleted` / `DeletedAtUtc` / `DeletedBatchId`、`kumoa_folder` / `kumoa_virtual_folder` 同名字段：软删除状态。同一逻辑写操作（例如删除一个文件夹及其子树和链接、撤销一次导入）共享一个 `DeletedBatchId`，用于整批恢复。由普通收藏夹转换得到的虚拟文件夹会把原普通收藏夹以 `virtual-conversion` 批次软删除并从回收站列表隐藏，避免重复显示。
- `kumoa_link.ActiveUrlKey`、`kumoa_folder.ActivePathKey`：仅在活跃行上等于 `NormalizedUrl` / `PathKey`，软删除时由 AOP 置为 `NULL`。唯一索引 `uk_kumoa_link_active_url`、`uk_kumoa_folder_active_path` 建在这两列上，SQLite 允许唯一索引包含多行 `NULL`，因此回收站中的旧记录不会阻止重新添加相同 URL 或文件夹。
- `kumoa_import_source.LastManifestJson`：上一次导入该收藏夹时的完整书签/文件夹清单，用于识别同一来源并计算下一次导入的差异。
- `kumoa_import_run.CreatedFolderIdsJson` / `PreviousManifestJson` / `ImportIndex` / `UndoneAtUtc`：该次导入新建的文件夹 id 列表、导入前的来源清单、来源内的单调导入序号与撤销时间。
- `kumoa_sync_source.Kind` / `Owner` / `TargetFolder` / `SyncMode` / `IntervalHours` / `IncludeForks` / `OnlyGitHubRepos` / `FolderLayout`：同步源类型（`github-stars` / `github-repos` / `hellogithub-weekly` / `ruanyf-weekly` / `eryajf-weekly`）、GitHub 用户名（空表示当前 Token 账号；周刊源固定为空）、合并目标虚拟文件夹路径、同步方式（`manual` / `auto`）与自动间隔。`OnlyGitHubRepos` 为可空布尔列（旧库自动补列，`NULL` 视为关闭），仅周刊源使用，勾选后只暂存 GitHub 仓库链接；`FolderLayout` 为可空文本列（旧库自动补列，`NULL` / 未知值按周刊默认 `issue` 处理），周刊源可选 `issue`（默认，按期标题每期一个虚拟子文件夹）/ `year`（`2026`）/ `month`（`2026-12`）/ `flat`（直接放入目标虚拟文件夹），GitHub 列表源始终按 `flat` 处理；`IncludeForks` 仅用于仓库列表。`LastAttemptAtUtc` 用于自动调度计时与失败退避，`LastSyncAtUtc` 只记录最近一次成功同步，`LastSyncError` 记录上次失败原因，`LastSyncNewCount` / `LastSyncRemovedCount` 记录上次同步的新增与移除数量。
- `kumoa_sync_item.SourceId` / `NormalizedUrl` / `IsInSource` / `SortOrder` / `IssueTitle` / `IssueNumber` / `Section` / `IssueYear` / `IssueMonth` / `MergedLinkId` / `MergedAtUtc`：暂存项所属同步源、规范化 URL、是否仍在远端列表中、远端顺序、周刊期标题 / 期号 / 栏目 / 发布年份与月份（均为可空列，旧库自动补列）、合并到的书签链接以及合并时间。同步刷新按 `(SourceId, NormalizedUrl)` 更新已有项并保留 `MergedLinkId`；远端已删除的项标记 `IsInSource = false` 而不物理删除。读取暂存项时会与活跃链接比对得到 `ExistingLinkId`，因此手动添加或导入的同 URL 链接会被识别为“书签库已有”且不会重复创建。
- 周刊同步从 `codeload.github.com` 下载默认分支压缩包并仅在内存中解析匹配的 Markdown 期文件，不写入额外表。解析规则兼容旧期直链、跨行 Markdown 链接、括号内含括号的 URL、HelloGitHub 的 `target` 跳转与学习周刊的新旧两种排版，过滤周刊维护相关链接；期日期分别来自 HelloGitHub 的月度期号推算、科技爱好者周刊封面图片路径中的日期、学习周刊 front matter 的 `date`。合并周刊链接时按 `FolderLayout` 在目标虚拟文件夹下解析对应的年份 / 年月 / 期标题子虚拟文件夹（期标题会清理文件名非法字符并按 96 字符截断）。合并同步项时：新链接只加入目标虚拟文件夹（无普通收藏夹基础引用）；与书签库已有 URL 冲突时不复制、不移动，而是为已有链接添加目标虚拟文件夹成员并递增引用计数，`SyncMergeResult.Shared` 记录共享合并数量。

## 软删除（FreeSql AOP）

`src/Kumoa.Core/Storage/SoftDeleteAop.cs` 订阅 `Orm.Aop.CommandBefore`：

1. 捕获所有针对 `kumoa_link` / `kumoa_folder` / `kumoa_virtual_folder` / `kumoa_sync_source` / `kumoa_sync_item` 的 `DELETE FROM` 语句（无论来自仓库还是直接使用 FreeSql 的 `Delete<T>()`）。
2. 将语句改写为 `UPDATE ... SET IsDeleted = 1, DeletedAtUtc = @ts, DeletedBatchId = @batch, Active*Key = NULL WHERE ...`，并保留原有 `WHERE` 条件与参数。
3. 仓库的每次写操作通过 `RunWriteAsync` 进入一个软删除批次（`AsyncLocal` 上下文），批次 ID 与时间戳对所有被删除的行一致。
4. `Orm.GlobalFilter.Apply<LinkEntity>("soft_delete", l => !l.IsDeleted)`，以及 `FolderEntity`、`VirtualFolderEntity`、`SyncSourceEntity`、`SyncItemEntity` 的同名过滤器确保常规查询、更新、删除自动看不到回收站数据。
5. 回收站操作通过 `DisableGlobalFilter("soft_delete")` 读取/恢复已删除行；**彻底的物理删除**（`PurgeLinkAsync`、`PurgeFolderAsync`、`CompactAsync`、备份恢复替换）会在 `BeginBypass()` 作用域内执行，跳过 AOP 改写。

## 删除、归档与恢复

- **删除链接/文件夹**：普通链接与未共享链接软删除进入回收站；与虚拟文件夹共享的链接在删除普通收藏夹或从收藏夹移除时只失去该收藏夹引用并保持活跃（未归类），直到引用计数归零才进入回收站。标签关联保留，恢复后标签、摘要、分析结果等不丢失，并重新获得基础引用。
- **虚拟文件夹与转换**：`DeleteVirtualFolderAsync` 删除虚拟文件夹子树、释放所有成员引用并只把引用归零的链接移入回收站；`DeleteLinksFromFolderAsync` / `RemoveLinksFromVirtualFolderAsync` 支持按当前范围移除链接引用。`ConvertFolderToVirtualFolderAsync` 保留目录层级地把普通收藏夹转为虚拟文件夹并把链接转为成员；`ConvertTagToVirtualFolderAsync` 以标签名创建根虚拟文件夹、加入所有带该标签的活跃链接并删除标签。`SyncMergeItemsAsync` 新链接仅写入虚拟文件夹，撞车已有链接时加入虚拟文件夹共享引用。
- **恢复链接**：`RestoreLinksAsync`；若同一 URL 已存在活跃链接，或所在文件夹仍在回收站，则跳过并在结果中计数。
- **恢复文件夹**：`RestoreFolderAsync`；按 `DeletedBatchId` 恢复该批次中该文件夹子树与其中的链接；若路径与活跃文件夹冲突则抛出 `DUPLICATE_FOLDER`。
- **彻底删除**：单项 `PurgeLinkAsync` / `PurgeFolderAsync`。
- **压缩数据库**：`CompactAsync` 永久清除回收站中的链接、文件夹与虚拟文件夹、清理孤立虚拟文件夹成员关系、无主标签关联与孤立标签、清理软删除的同步源与暂存项，并执行 `PRAGMA wal_checkpoint(TRUNCATE)` + `VACUUM` 回收空间。完整备份 / 快照的 `VirtualFolders` 与 `VirtualFolderLinks` 字段保存虚拟文件夹树（含 `IncludeInTotalsAndAnalysis` 计入设置）与成员引用计数，恢复时一并还原。

## 标签管理

- `GetTagSummariesAsync` 按活跃链接统计每个标签的使用数量与来源。
- `RenameTagAsync(oldName, newName)`：新名称不存在时直接改名；已存在时合并——把旧标签的所有 `kumoa_link_tag` 关联迁移到目标标签（同一链接同一来源只保留一条），保留 `manual` / `imported` / `github` / `llm` 来源，然后删除旧标签行。
- `DeleteTagAsync` 删除标签及其所有关联（包括回收站中的链接）；`DeleteOrphanTagsAsync` 清理没有任何关联的标签行。

## 历史记录与离线正文

- **LLM 分析历史**：每次 `UpdateAnalysisSuccessAsync` 追加成功记录；`SetAnalysisStateAsync(..., Failed, error)` 追加失败记录。`GetAnalysisHistoryAsync(linkId)` 按时间倒序返回，`ApplyAnalysisHistoryAsync(historyId)` 可把某次成功结果重新应用到链接（只替换 LLM 来源标签，不影响手动/GitHub/导入标签）。
- **网页快照历史**：`PageMetadataService.FetchAsync` 在抓取时同时提取可读正文（优先 `<article>` / `<main>`，去除脚本、样式和注释，最多约 20000 字符）；`LinkAnalysisService` 或详情面板手动“抓取网页快照”会调用 `AddPageSnapshotAsync` 保存标题、描述、站点名、正文摘录与 `Content`。`GetPageSnapshotsAsync(linkId)` 按时间倒序返回，离线阅读窗口展示 `Content`（旧快照为空时回退到 `Excerpt`）。

## 导入追踪、差异与撤销

`LinkRepository.ImportFileAsync` 接收 `ImportSourceDescriptor`（浏览器、文件名、路径、格式）：

- 清单（manifest）包含规范化 URL、标题、文件夹路径与大小写不敏感的文件夹键，以及全部文件夹路径（含空文件夹）。
- 来源匹配：同浏览器下先按文件名匹配，否则按 URL 集合重合度（交集 / 较小集合大小 ≥ 0.5）匹配，因此改名后的导出文件仍能识别为同一收藏夹。
- 差异计算（`ImportTracking.BuildDiff`）：
  - 链接：新增 / 移除 / 移动（文件夹键变化）/ 重命名（标题变化）。
  - 文件夹：新增 / 移除 / 重命名 / 移动；根据文件夹内链接集合的相似度与父子关系匹配，已配对祖先下的未改名子文件夹不会重复报告。
- 重复导入只处理 **新增** 的链接与包含新文件夹的分支：已有链接的标题、位置等不会被旧导出覆盖，本地已删除的链接或文件夹也不会被旧导出重新创建。差异与导入结果写入 `kumoa_import_run`。
- 每条由追踪导入添加的链接记录 `ImportRunId`；`UndoImportRunAsync(runId)` 会：
  1. 软删除该批次添加的链接（进入回收站，可在回收站恢复）。
  2. 软删除该批次创建的、当前既没有链接也没有活跃子文件夹的空文件夹（自底向上判断）。
  3. 如果该批次是来源当前最新的未撤销导入，把 `kumoa_import_source.LastManifestJson` 与计数恢复为导入前的清单，使同一文件可再次导入这些链接。
  4. 在 `kumoa_import_run.UndoneAtUtc` 记录撤销时间；重复撤销返回 `AlreadyUndone`。

## 手动排序

`ReorderLinksAsync(newVisibleOrder)` 取当前所有活跃链接按 `(ManualOrder ?? SortOrder, SortOrder, ImportedAtUtc, Id)` 排成全局序列，把给定子集占据的槽位按新顺序重新填入，然后将全表写成连续 `ManualOrder`，其他链接的相对位置保持不变。

## 配置文件与本地加密

- `settings.json` / `providers.json` 写入时由 `SecretProtector` 加密敏感字段：`GitHubToken`、`ProxyUrl`、`LibrarySyncSmbPassword` 与每个模型配置的 `ApiKey`，格式为 `enc:v1:<base64(nonce|tag|ciphertext)>`（AES-256-GCM）。
- 密钥保存在数据目录的 `secret.key`（随机 32 字节 Base64，Unix 权限 `0600`）。内存中的 `SettingsModel` / `ProviderStore` 始终保存明文，只有序列化副本被加密。
- 读取时兼容旧版明文值（无 `enc:v1:` 前缀直接使用），下次保存自动加密。密钥文件缺失或错误时，已加密字段解密为空字符串而不会阻止应用启动。
- `ConfigBundleService` 负责便携配置包的导出、解析与合并。界面导出始终使用 `ExportEncrypted`：完整配置包（设置、AI 模型服务与 API Key、GitHub Token、代理、文件夹 / Samba 同步目标与 SMB 凭据）会加密为信封 `{format:"kumoa-config-encrypted",formatVersion:1,cipher:"AES-256-GCM",kdf:"PBKDF2-HMAC-SHA256",kdfIterations:600000,salt,nonce,tag,ciphertext}`；使用 PBKDF2-HMAC-SHA256 从主密码和随机 16 字节盐派生 256 位密钥，AES-256-GCM 绑定固定信封 AAD 并认证密文。主密码不会保存。`Parse` 对加密信封要求输入主密码，认证失败会抛出专用“主密码错误”异常，同时仍兼容旧版明文配置包（旧版不含密钥导出会清空 API Key / GitHub Token / SMB 密码并去掉代理 URL 中的 `user:password@`；`includesSecrets` 为 false 时导入会保留匹配的本机密钥）。
- `LibrarySyncSmbPassword` 以及同步目标路径 / 用户名 / 域保存在本机 `settings.json` 中（密码使用 AES-256-GCM 加密），并会包含在使用主锁加密的配置导出中；旧版明文 / 不含密钥导出会省略 SMB 密码。文件夹 / Samba 同步在本机数据目录保留 `sync/state.json`（设备 ID、最近同步版本、目标指纹、上次同步基线指纹）与 `sync/base.json.gz`（用于三方合并的压缩基线书签库）；共享文件夹中只包含 `.kumoa-sync.json`（版本标志）与 `kumoa-library.json.gz`。

## 测试

`tests/Kumoa.Core.Tests/` 覆盖：AOP 拦截直接 FreeSql 删除、回收站查询/恢复/冲突跳过/彻底删除/压缩、归档独立于删除、批量移动与标签编辑、标签重命名/合并/删除/孤立清理、手动排序、失效链接检测与持久化、LLM 分析与失败历史及应用、网页快照与离线正文、收藏夹来源识别与差异（新增/移除/移动/重命名/文件夹变化）、重复导入仅处理新增内容、撤销导入（含清单回滚与文件夹保留）、统计聚合、书签解析（HTML / JSON / CSV / Safari / Pocket）、导出格式、密钥加密与配置包合并。
