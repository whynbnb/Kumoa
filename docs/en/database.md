# Kumoa Database and Data Policy

[README](../../README.md) · English | [简体中文](../zh-CN/database.md)

All persistence in Kumoa accesses SQLite through **FreeSql** (`IFreeSql`): entities, schema, indexes, CRUD, transactions and soft delete are all handled by FreeSql. The project is in active development, so the schema is synchronized directly by `CodeFirst.SyncStructure(...)` with **no separate handwritten migration step**; in development you can simply delete `kumoa.db` and recreate it.

## Table overview

| Table | Entity | Purpose | Delete policy |
| --- | --- | --- | --- |
| `kumoa_link` | `LinkEntity` | Bookmark link, summary/category/tags, analysis status, GitHub metadata, archive, broken link check result, manual order, import run | Soft delete |
| `kumoa_folder` | `FolderEntity` | Unlimited-depth folders (`ParentId`, `PathKey`, `ActivePathKey`, `SortOrder`) | Soft delete |
| `kumoa_virtual_folder` | `VirtualFolderEntity` | Unlimited-depth virtual folders separate from normal folders (`ParentId`, `PathKey`, `ActivePathKey`, `SortOrder`, `IncludeInTotalsAndAnalysis`) | Soft delete (purged by compaction) |
| `kumoa_virtual_folder_link` | `VirtualFolderLinkEntity` | Reference-counted link membership in a virtual folder (composite key `VirtualFolderId` + `LinkId`, `RefCount` ≥ 1, added time) | Released on removal/deletion; orphan rows cleaned by compaction |
| `kumoa_tag` | `TagEntity` | Tag dictionary (unique `NormalizedName`) | Removed in tag management or when orphan tags are cleaned during explicit compaction |
| `kumoa_link_tag` | `LinkTagEntity` | Link-tag many-to-many with source (`manual` / `imported` / `github` / `llm`) | Association data, removed with tag edits/deletes/purges |
| `kumoa_analysis_history` | `AnalysisHistoryEntity` | LLM analysis history (success/failure, summary, category, tags JSON, provider, model, error) | Append-only log, never deleted |
| `kumoa_page_snapshot` | `PageSnapshotEntity` | Page snapshot history (title, description, site name, excerpt, readable `Content`, fetch time) | Append-only log, never deleted |
| `kumoa_import_source` | `ImportSourceEntity` | Tracked bookmark source (browser, filename, import count, previous import manifest JSON) | Retained |
| `kumoa_import_run` | `ImportRunEntity` | Each import's result and diff (added/removed/moved/renamed JSON), created folders, previous manifest, undo time | Retained (undo only soft-deletes its links and empty folders) |
| `kumoa_sync_source` | `SyncSourceEntity` | Link sync source config (GitHub list or weekly repository kind, user/org, target virtual folder path, manual/auto mode and interval, GitHub-repositories-only option, weekly layout, last sync status and added/removed counts) | Soft delete (purged by compaction) |
| `kumoa_sync_item` | `SyncItemEntity` | Staged links and metadata fetched from a sync source (still in source, order, weekly issue/section/year/month, merged link `MergedLinkId`, first/last seen) | Soft delete (purged by compaction) |

### Key fields

- `kumoa_link.TitleCustomized` (nullable boolean column): set to true when the user manually edits the title in the edit window; the GitHub title unification cleanup rule only touches non-customized titles. Old databases get the column automatically via `SyncStructure`, and `NULL` is treated as not customized.
- `kumoa_link.IsArchived` / `ArchivedAtUtc`: archive state. Archiving is not deletion; the link stays in the database, hidden from regular views, and can be unarchived at any time.
- `kumoa_link.ManualOrder`: manual sort position; when null, falls back to `SortOrder` (original import order). `ReorderLinksAsync` only rearranges the slots occupied by the selected visible subset within the global order and does not modify `SortOrder`.
- `kumoa_link.LinkHealthStatus` / `LinkHealthHttpStatus` / `LinkHealthError` / `LinkHealthCheckedAtUtc`: latest broken link check result (`Unknown` / `Ok` / `Broken` / `Restricted`, the last for 401/403/429).
- `kumoa_link.ImportRunId`: the import run that added this link (`kumoa_import_run.Id`; null for manual adds or untracked imports), used to undo an import.
- `kumoa_link.GitHubDmca` (nullable boolean column): set to true when GitHub reports a DMCA takedown (HTTP 451, `block.reason = dmca`); `AnalysisStatus` becomes `Skipped(4)`, all tags are kept and a `DMCA` tag (source `github`) is added through `kumoa_link_tag`. A successful repository metadata sync clears the flag and the DMCA tag and returns the link to pending analysis. Archiving does not affect this field or the tags.
- `kumoa_link.GitHubLatestReleaseTag` / `GitHubLatestReleaseAtUtc`, `GitHubLatestTag` / `GitHubLatestTagAtUtc`, `GitHubLatestCommitAtUtc` / `GitHubLatestCommitSha`: GitHub repository activity (latest release, or latest tag and its commit time when there is no release; default branch latest commit time and SHA). Activity endpoints are best-effort; failures leave these fields empty without affecting repository metadata sync. All added columns are nullable so old databases are upgraded automatically by `SyncStructure`.
- `kumoa_link.GitHubLanguagesJson` (nullable column): language byte shares from GitHub `/languages` (`[{"Name":"C++","Bytes":...}, ...]`, sorted by bytes descending); a failing endpoint leaves it empty without affecting repository metadata sync. Old databases get the column via `SyncStructure`, and `NULL` is treated as no breakdown (falling back to the `GitHubLanguage` primary language).
- `kumoa_virtual_folder.IncludeInTotalsAndAnalysis` (nullable boolean): whether virtual-only links in this virtual folder (and its descendants) count toward library totals, tag counts and the default AI analysis scope; null in older databases is treated as `false`. New virtual subfolders inherit their parent setting, toggling applies to the whole subtree, and virtual folders converted from normal folders default to `true`. Virtual-only links in folders without this option are only shown and analyzed within that virtual folder view.
- `kumoa_link.ReferenceCount` (nullable integer): total active references (normal folder / unfiled base reference plus all virtual folder membership references). `kumoa_link.HasBaseReference` (nullable boolean): whether the link owns its normal folder / library root reference; synced links that only live in virtual folders are `false`, and joining a normal folder (or saving an edit into a folder) flips it to `true`. `kumoa_virtual_folder_link.RefCount` is each membership's own reference count, minimum 1; adding a virtual membership increments the link's total, removing/deleting a virtual folder releases those references, and only a total reaching zero moves the link to the trash.
- `kumoa_link.IsDeleted` / `DeletedAtUtc` / `DeletedBatchId`, and the same fields on `kumoa_folder` / `kumoa_virtual_folder`: soft delete state. A single logical write operation (e.g. deleting a folder with its subtree and links, or undoing an import) shares one `DeletedBatchId` so it can be restored as a batch. Normal folder shells converted to virtual folders are soft-deleted under the `virtual-conversion` batch and hidden from the trash list to avoid duplicates.
- `kumoa_link.ActiveUrlKey`, `kumoa_folder.ActivePathKey`: equal to `NormalizedUrl` / `PathKey` only on active rows; soft delete clears them to `NULL` via AOP. The unique indexes `uk_kumoa_link_active_url` and `uk_kumoa_folder_active_path` are built on these columns. SQLite allows multiple `NULL`s in a unique index, so trashed rows never block re-adding the same URL or folder.
- `kumoa_import_source.LastManifestJson`: the full bookmark/folder manifest from the last import of this source, used to recognize the source and compute the diff for the next import.
- `kumoa_import_run.CreatedFolderIdsJson` / `PreviousManifestJson` / `ImportIndex` / `UndoneAtUtc`: IDs of folders created by that import, the source manifest before the import, the monotonic import sequence within the source, and the undo timestamp.
- `kumoa_sync_source.Kind` / `Owner` / `TargetFolder` / `SyncMode` / `IntervalHours` / `IncludeForks` / `OnlyGitHubRepos` / `FolderLayout`: source kind (`github-stars` / `github-repos` / `hellogithub-weekly` / `ruanyf-weekly` / `eryajf-weekly`), GitHub login (empty means the current token account; weekly sources always keep it empty), merge target virtual folder path, sync mode (`manual` / `auto`) and automatic interval. `OnlyGitHubRepos` is a nullable boolean column (added automatically to old databases; `NULL` means off) used only by weekly sources to stage only GitHub repository links. `FolderLayout` is a nullable text column (added automatically to old databases; `NULL` / unknown values default to `issue` for weekly sources) choosing `issue` (default, one virtual subfolder per issue named after the issue title), `year` (`2026`), `month` (`2026-12`) or `flat` (directly in the target virtual folder); GitHub list sources always use `flat`. `IncludeForks` applies to repository lists only. `LastAttemptAtUtc` drives automatic scheduling and failure backoff, `LastSyncAtUtc` records only the last successful sync, `LastSyncError` stores the last failure, and `LastSyncNewCount` / `LastSyncRemovedCount` record the last run's additions and removals.
- `kumoa_sync_item.SourceId` / `NormalizedUrl` / `IsInSource` / `SortOrder` / `IssueTitle` / `IssueNumber` / `Section` / `IssueYear` / `IssueMonth` / `MergedLinkId` / `MergedAtUtc`: owning source, normalized URL, whether the item is still present remotely, remote order, weekly issue title / number / section / publication year and month (nullable columns added automatically to old databases), merged library link and merge time. Refreshes upsert by `(SourceId, NormalizedUrl)` while preserving `MergedLinkId`; items removed remotely are marked `IsInSource = false` instead of being physically deleted. When reading items they are compared with active library links to fill `ExistingLinkId`, so links added or imported manually with the same URL show as "Already in library" and are never created twice.
- Weekly sync downloads the default-branch archive from `codeload.github.com` and parses matching Markdown issue files in memory without extra tables. The parser is compatible with historical direct links, multi-line Markdown links, URLs containing parentheses, HelloGitHub's `target` redirect wrapper and both the legacy and newer Learning Weekly layouts, and filters out weekly maintenance links. Issue dates come from HelloGitHub's monthly issue-number inference, dates embedded in Tech Weekly cover image paths, and the Learning Weekly front matter `date`. Merging weekly links resolves the year / year-month / issue-title virtual subfolder under the target virtual folder according to `FolderLayout` (issue titles are sanitized for invalid filename characters and truncated to 96 characters). When merging sync items, new links only join the target virtual folder (no normal folder base reference); collisions with an existing library URL are not duplicated or moved, but add a target virtual folder membership to the existing link and increment its reference count; `SyncMergeResult.Shared` reports shared merges.

## Soft delete (FreeSql AOP)

`src/Kumoa.Core/Storage/SoftDeleteAop.cs` subscribes to `Orm.Aop.CommandBefore`:

1. Intercepts every `DELETE FROM` statement targeting `kumoa_link` / `kumoa_folder` / `kumoa_virtual_folder` / `kumoa_sync_source` / `kumoa_sync_item` (whether from the repository or a direct FreeSql `Delete<T>()`).
2. Rewrites the statement into `UPDATE ... SET IsDeleted = 1, DeletedAtUtc = @ts, DeletedBatchId = @batch, Active*Key = NULL WHERE ...`, preserving the original `WHERE` clause and parameters.
3. Each repository write enters a soft-delete batch through `RunWriteAsync` (`AsyncLocal` context) so the batch ID and timestamp are identical for all deleted rows.
4. `Orm.GlobalFilter.Apply<LinkEntity>("soft_delete", l => !l.IsDeleted)` and the matching filters on `FolderEntity`, `VirtualFolderEntity`, `SyncSourceEntity` and `SyncItemEntity` make regular queries, updates and deletes exclude trashed rows automatically.
5. Trash operations read and restore deleted rows via `DisableGlobalFilter("soft_delete")`; **permanent physical deletion** (`PurgeLinkAsync`, `PurgeFolderAsync`, `CompactAsync`, backup restore replacement) runs inside a `BeginBypass()` scope that skips the AOP rewrite.

## Delete, archive and restore

- **Delete link/folder**: ordinary and unshared links are soft-deleted into the trash; links shared with a virtual folder only lose the normal folder reference when that folder is deleted or they are removed from it, staying active (unfiled) until their reference count reaches zero. Tag associations are preserved, so tags, summaries and analysis results survive restore and the link regains a base reference.
- **Virtual folders and conversion**: `DeleteVirtualFolderAsync` removes the virtual folder subtree, releases all membership references and trashes only links whose count reaches zero; `DeleteLinksFromFolderAsync` / `RemoveLinksFromVirtualFolderAsync` remove links from the current scope. `ConvertFolderToVirtualFolderAsync` converts a normal folder subtree into virtual folders while preserving hierarchy and turns its links into members; `ConvertTagToVirtualFolderAsync` creates a root virtual folder named after the tag, adds all active tagged links and deletes the tag. `SyncMergeItemsAsync` puts new links only into virtual folders and adds shared virtual folder references when colliding with existing links.
- **Restore links**: `RestoreLinksAsync`; if an active link with the same URL already exists, or the containing folder is still in the trash, the link is skipped and counted in the result.
- **Restore folder**: `RestoreFolderAsync`; restores that folder's subtree and its links from the same `DeletedBatchId`; throws `DUPLICATE_FOLDER` if the path conflicts with an active folder.
- **Delete permanently**: `PurgeLinkAsync` / `PurgeFolderAsync` for a single item.
- **Compact database**: `CompactAsync` permanently deletes trashed links, folders and virtual folders, cleans orphan virtual folder memberships, orphan tag associations and tags, purges soft-deleted sync sources/items, and runs `PRAGMA wal_checkpoint(TRUNCATE)` + `VACUUM` to reclaim space. Full backups/snapshots store the virtual folder tree (including `IncludeInTotalsAndAnalysis`) and membership reference counts in `VirtualFolders` / `VirtualFolderLinks`, which are restored together.

## Tag management

- `GetTagSummariesAsync` counts usage and sources per tag over active links.
- `RenameTagAsync(oldName, newName)`: renames directly when the new name does not exist; otherwise merges—moves all `kumoa_link_tag` associations from the old tag to the target tag (keeping one row per link and source), preserves `manual` / `imported` / `github` / `llm` sources, then deletes the old tag row.
- `DeleteTagAsync` deletes a tag and all its associations (including links in the trash); `DeleteOrphanTagsAsync` removes tag rows with no associations.

## History and offline content

- **LLM analysis history**: each `UpdateAnalysisSuccessAsync` appends a success entry; `SetAnalysisStateAsync(..., Failed, error)` appends a failure entry. `GetAnalysisHistoryAsync(linkId)` returns entries newest first; `ApplyAnalysisHistoryAsync(historyId)` re-applies a successful result to the link (replacing only `llm` source tags, leaving manual/GitHub/imported tags untouched).
- **Page snapshot history**: while fetching, `PageMetadataService.FetchAsync` also extracts readable content (prefers `<article>` / `<main>`, strips scripts, styles and comments, up to about 20,000 characters). `LinkAnalysisService` or the manual "Capture page snapshot" action in the details panel calls `AddPageSnapshotAsync` to save title, description, site name, excerpt and `Content`. `GetPageSnapshotsAsync(linkId)` returns snapshots newest first; the offline reader shows `Content` (falling back to `Excerpt` for older empty snapshots).

## Import tracking, diffs and undo

`LinkRepository.ImportFileAsync` accepts an `ImportSourceDescriptor` (browser, filename, path, format):

- The manifest contains normalized URLs, titles, folder paths with case-insensitive folder keys, and all folder paths (including empty folders).
- Source matching: for the same browser, match by filename first, otherwise by URL set overlap (intersection / size of smaller set ≥ 0.5), so renamed export files are still recognized as the same source.
- Diff computation (`ImportTracking.BuildDiff`):
  - Links: added / removed / moved (folder key changed) / renamed (title changed).
  - Folders: added / removed / renamed / moved; matched by similarity of contained link sets and parent/child relations, so unchanged subfolders under a matched ancestor are not reported repeatedly.
- Re-imports only handle **new** links and branches containing new folders: existing titles and positions are not overwritten by old exports, and locally deleted links or folders are not recreated by old exports. Diffs and import results are written to `kumoa_import_run`.
- Every link added by a tracked import records `ImportRunId`; `UndoImportRunAsync(runId)` will:
  1. Soft-delete links added by that run (into the trash, restorable from the trash).
  2. Soft-delete folders created by that run that currently have neither links nor active subfolders (checked bottom-up).
  3. If the run is the latest non-undone import of the source, restore `kumoa_import_source.LastManifestJson` and counters to the pre-import manifest so the same file can import those links again.
  4. Record the undo time in `kumoa_import_run.UndoneAtUtc`; repeating the undo returns `AlreadyUndone`.

## Manual ordering

`ReorderLinksAsync(newVisibleOrder)` sorts all active links by `(ManualOrder ?? SortOrder, SortOrder, ImportedAtUtc, Id)` into a global sequence, refills the slots occupied by the given subset in the new order, then writes consecutive `ManualOrder` values for the whole table while other links keep their relative positions.

## Configuration files and local encryption

- When writing `settings.json` / `providers.json`, `SecretProtector` encrypts sensitive fields—`GitHubToken`, `ProxyUrl` and each provider's `ApiKey`—as `enc:v1:<base64(nonce|tag|ciphertext)>` (AES-256-GCM).
- The key lives in `secret.key` in the data directory (random 32 bytes, Base64, Unix mode `0600`). In-memory `SettingsModel` / `ProviderStore` always hold plaintext; only serialized copies are encrypted.
- Reading remains compatible with legacy plaintext values (no `enc:v1:` prefix is used as-is) and re-saves them encrypted on next save. If the key file is missing or wrong, encrypted fields decrypt to empty strings and do not prevent the app from starting.
- `ConfigBundleService` exports, parses and merges portable configuration bundles: exports without secrets clear API keys / GitHub token and strip `user:password@` from the proxy URL; imports preserve local secrets for empty secret fields by matching the same ID, the same (trailing-`/`-insensitive) BaseUrl + Model, or the same name.
- `LibrarySyncSmbPassword` (and the sync target path/username/domain) is stored only in the local `settings.json`; the SMB password uses the same AES-256-GCM encryption and none of the library sync target fields are exported in configuration bundles. Folder/Samba sync keeps `sync/state.json` (device id, last sync version, target fingerprint, last synced base fingerprint) and `sync/base.json.gz` (the compressed last-synced base library used for three-way merges) inside the local data directory; the shared folder contains only `.kumoa-sync.json` (version marker) and `kumoa-library.json.gz`.

## Tests

`tests/Kumoa.Core.Tests/` covers: AOP interception of direct FreeSql deletes, trash query/restore/conflict skipping/permanent delete/compaction, archiving independent of deletion, batch moves and tag edits, tag rename/merge/delete/orphan cleanup, manual ordering, broken link checks and persistence, LLM analysis and failure history with apply, page snapshots and offline content, bookmark source recognition and diffs (added/removed/moved/renamed/folder changes), re-imports adding only new content, undo import (manifest rollback and folder retention), statistics aggregation, bookmark parsing (HTML / JSON / CSV / Safari / Pocket), export formats, secret encryption and config bundle merging.
