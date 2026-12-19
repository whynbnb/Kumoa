# Kumoa 数据库与数据策略

Kumoa 的全部持久化都通过 **FreeSql**（`IFreeSql`）访问 SQLite：实体、表结构、索引、CRUD、事务和软删除都由 FreeSql 完成。当前处于开发阶段，表结构由 `CodeFirst.SyncStructure(...)` 直接同步，**不提供额外的手写迁移步骤**；开发环境删除 `kumoa.db` 即可重建。

## 表结构一览

| 表 | 实体 | 作用 | 删除策略 |
| --- | --- | --- | --- |
| `kumoa_link` | `LinkEntity` | 书签链接、摘要/分类/标签、分析状态、GitHub 元数据、归档状态 | 软删除 |
| `kumoa_folder` | `FolderEntity` | 无限层级收藏夹（`ParentId`、`PathKey`、`ActivePathKey`、`SortOrder`） | 软删除 |
| `kumoa_tag` | `TagEntity` | 标签字典（`NormalizedName` 唯一） | 仅在显式压缩时清理孤立标签 |
| `kumoa_link_tag` | `LinkTagEntity` | 链接-标签多对多与来源（`manual` / `imported` / `github` / `llm`） | 关联数据，随标签编辑/彻底删除而移除 |
| `kumoa_analysis_history` | `AnalysisHistoryEntity` | LLM 分析历史（成功/失败、摘要、分类、标签 JSON、提供商、模型、错误） | 追加日志，不删除 |
| `kumoa_page_snapshot` | `PageSnapshotEntity` | 网页元数据快照历史（标题、描述、站点名、正文摘录、抓取时间） | 追加日志，不删除 |
| `kumoa_import_source` | `ImportSourceEntity` | 被追踪的收藏夹来源（浏览器、文件名、导入次数、上次导入清单 JSON） | 保留 |
| `kumoa_import_run` | `ImportRunEntity` | 每次导入的结果与差异（新增/移除/移动/重命名，JSON） | 保留 |

### 关键字段

- `kumoa_link.IsArchived` / `ArchivedAtUtc`：归档状态。归档不等于删除，链接仍在库中，只是从常规视图隐藏，可随时取消归档。
- `kumoa_link.IsDeleted` / `DeletedAtUtc` / `DeletedBatchId`、`kumoa_folder` 同名字段：软删除状态。同一逻辑写操作（例如删除一个文件夹及其子树和链接）共享一个 `DeletedBatchId`，用于整批恢复。
- `kumoa_link.ActiveUrlKey`、`kumoa_folder.ActivePathKey`：仅在活跃行上等于 `NormalizedUrl` / `PathKey`，软删除时由 AOP 置为 `NULL`。唯一索引 `uk_kumoa_link_active_url`、`uk_kumoa_folder_active_path` 建在这两列上，SQLite 允许唯一索引包含多行 `NULL`，因此回收站中的旧记录不会阻止重新添加相同 URL 或文件夹。
- `kumoa_import_source.LastManifestJson`：上一次导入该收藏夹时的完整书签/文件夹清单，用于识别同一来源并计算下一次导入的差异。

## 软删除（FreeSql AOP）

`src/Kumoa.Core/Storage/SoftDeleteAop.cs` 订阅 `Orm.Aop.CommandBefore`：

1. 捕获所有 `DELETE FROM "kumoa_link"` / `DELETE FROM "kumoa_folder"` 语句（无论来自仓库还是直接使用 FreeSql 的 `Delete<T>()`）。
2. 将语句改写为 `UPDATE ... SET IsDeleted = 1, DeletedAtUtc = @ts, DeletedBatchId = @batch, Active*Key = NULL WHERE ...`，并保留原有 `WHERE` 条件与参数。
3. 仓库的每次写操作通过 `RunWriteAsync` 进入一个软删除批次（`AsyncLocal` 上下文），批次 ID 与时间戳对所有被删除的行一致。
4. `Orm.GlobalFilter.Apply<LinkEntity>("soft_delete", l => !l.IsDeleted)` 与 `FolderEntity` 的同名过滤器确保常规查询、更新、删除自动看不到回收站数据。
5. 回收站操作通过 `DisableGlobalFilter("soft_delete")` 读取/恢复已删除行；**彻底的物理删除**（`PurgeLinkAsync`、`PurgeFolderAsync`、`CompactAsync`、备份恢复替换）会在 `BeginBypass()` 作用域内执行，跳过 AOP 改写。

## 删除、归档与恢复

- **删除链接/文件夹**：软删除，进入回收站；标签关联保留，恢复后标签、摘要、分析结果等不丢失。
- **恢复链接**：`RestoreLinksAsync`；若同一 URL 已存在活跃链接，或所在文件夹仍在回收站，则跳过并在结果中计数。
- **恢复文件夹**：`RestoreFolderAsync`；按 `DeletedBatchId` 恢复该批次中该文件夹子树与其中的链接；若路径与活跃文件夹冲突则抛出 `DUPLICATE_FOLDER`。
- **彻底删除**：单项 `PurgeLinkAsync` / `PurgeFolderAsync`。
- **压缩数据库**：`CompactAsync` 永久清除回收站中的链接与文件夹、清理无主标签关联与孤立标签，并执行 `PRAGMA wal_checkpoint(TRUNCATE)` + `VACUUM` 回收空间。

## 历史记录

- **LLM 分析历史**：每次 `UpdateAnalysisSuccessAsync` 追加成功记录；`SetAnalysisStateAsync(..., Failed, error)` 追加失败记录。`GetAnalysisHistoryAsync(linkId)` 按时间倒序返回，`ApplyAnalysisHistoryAsync(historyId)` 可把某次成功结果重新应用到链接（只替换 LLM 来源标签，不影响手动/GitHub/导入标签）。
- **网页快照历史**：`LinkAnalysisService` 抓取到网页元数据后调用 `AddPageSnapshotAsync`，保存标题、描述、站点名与正文摘录；`GetPageSnapshotsAsync(linkId)` 按时间倒序返回。

## 导入追踪与差异

`LinkRepository.ImportFileAsync` 接收 `ImportSourceDescriptor`（浏览器、文件名、路径、格式）：

- 清单（manifest）包含规范化 URL、标题、文件夹路径与大小写不敏感的文件夹键，以及全部文件夹路径（含空文件夹）。
- 来源匹配：同浏览器下先按文件名匹配，否则按 URL 集合重合度（交集 / 较小集合大小 ≥ 0.5）匹配，因此改名后的导出文件仍能识别为同一收藏夹。
- 差异计算（`ImportTracking.BuildDiff`）：
  - 链接：新增 / 移除 / 移动（文件夹键变化）/ 重命名（标题变化）。
  - 文件夹：新增 / 移除 / 重命名 / 移动；根据文件夹内链接集合的相似度与父子关系匹配，已配对祖先下的未改名子文件夹不会重复报告。
- 重复导入只处理 **新增** 的链接与包含新文件夹的分支：已有链接的标题、位置等不会被旧导出覆盖，本地已删除的链接或文件夹也不会被旧导出重新创建。差异与导入结果写入 `kumoa_import_run`。

## 测试

`tests/Kumoa.Core.Tests/DatabasePolicyTests.cs` 与 `HistoryAndImportTests.cs` 覆盖：AOP 拦截直接 FreeSql 删除、回收站查询/恢复/冲突跳过/彻底删除/压缩、归档独立于删除、LLM 分析与失败历史及应用、网页快照历史、收藏夹来源识别与差异（新增/移除/移动/重命名/文件夹变化）以及仅处理新增内容的重复导入。
