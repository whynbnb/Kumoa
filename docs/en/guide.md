# Kumoa Guide

[README](../../README.md) · English | [简体中文](../zh-CN/guide.md)

## Features

### Bookmarks and link management

- Import exports from browsers and bookmark services:
  - **Netscape HTML**: "Export bookmarks" files from Chrome, Edge, Brave, Chromium, Firefox and Safari, plus Pocket HTML exports (preserves folder hierarchy, `TAGS` and `ADD_DATE`).
  - **Chromium JSON**: Chrome / Edge `Bookmarks` backup files.
  - **Firefox JSON**: Firefox `bookmarks-*.json` backups.
  - **Generic JSON**: an array of bookmark objects, or an object containing a `bookmarks` / `items` / `links` array (supports `url`/`href`/`link`, `title`/`name`, `folder`/`path`, `tags`, `note`/`description`, `createdAt`/`added_at`, etc.).
  - **CSV**: generic tables with a `url` (or `link`/`href`) column, plus Raindrop.io and Pocket CSV exports (recognizes `title`, `folder`, `tags`, `note`/`excerpt`, `created`/`time_added`, etc.).
- **Unlimited folder depth**: each folder is stored with its original tree, sibling order and bookmark order; empty folders are imported too. Re-imports merge and reuse existing folders by path instead of creating duplicates.
- Pick files with a button or drag them onto the window; multiple files can be imported at once. Duplicate URLs are skipped and counted.
- **Import tracking**: every imported bookmark source (export file) is recorded as a recognizable source. Importing the same source again (same browser and matching filename, or high content overlap) is recognized and diffed against the previous import: **added / removed / moved / renamed** links and folders. Re-imports only add new links and folders; existing titles and positions are not overwritten by old exports, and links deleted locally are not added back by old exports.
- **Undo import**: in "Data manager → Import history" you can undo an import run. Links added by that run move to the trash and any import folders that remain empty are removed too. If it was the latest import of that source, the source manifest is rolled back so importing the same file again still detects those links as new.
- Manually add, edit and delete links; edit title, URL, folder, description/note and tags. Folder paths use `/` for any depth (e.g. `Dev / Tools / CLI`); missing folders are created on save.
- **Preview before importing**: the Add link dialog offers **Load page** (reads the page title / description / fetch method or GitHub repository metadata) and **Analyze with AI** (previews the summary, category and tags from the active model) before you decide whether to save; cancelling writes nothing to the library. Saving persists the previewed page snapshot, GitHub metadata, analysis result, AI tags and analysis history together with the link.
- **Focus after importing**: after adding a link or importing bookmark files, the newest added link is selected and focused automatically (clearing the current search and filters). Turn this off in **Settings → General → Focus new links after adding or importing** to only refresh the list while keeping the current filters and selection.
- **Link sync**: open "Data manager → Link sync" (or the sync button in the main toolbar) to add persistent sync sources for a **GitHub starred repositories list** (any public username, or leave empty for the current token account), a **GitHub repositories list** (a user / organization, or leave empty for repositories owned by the current token account, with an optional include-forks switch), or one of the three weekly repositories **HelloGitHub** (`521xueweihan/HelloGitHub`), **科技爱好者周刊 / Ruan Yifeng's Tech Weekly** (`ruanyf/weekly`) and **学习周刊 / Learning Weekly** (`eryajf/learning-weekly`):
  - Weekly sync downloads the repository archive and parses each issue's Markdown content compatibly with historical formats: HelloGitHub direct links and `statistics/click?target=` redirects, Tech Weekly numbered entries and historical image-based dates, and Learning Weekly legacy `项目地址 / 项目说明 / 相关文章` sections as well as the newer `## 项目：...` / `地址` / `简介` layout. Every link records its issue title, issue number, section and year / month for folder classification. It only extracts content links from content sections and filters out maintenance links such as email addresses, GitHub issues, contributor profiles, subscriptions, sponsors, links to the weekly repository itself and copyright watermarks. All content links are kept by default (articles, tools, resources, projects and more); enable **GitHub repositories only** on the source to keep only links pointing to GitHub repositories.
  - Synced links are stored only in a separate staging area and are **never merged into the library automatically**; in Browse & merge you can search, filter by status (all in source / pending / already in library / merged / removed) and merge checked links, or merge all unmerged links at once. Merging places links in the source's target **virtual folder**; weekly sources additionally offer a virtual folder layout: **by issue (default, one virtual subfolder per issue named after the issue title)**, **by year** (e.g. `2026`), **by month** (e.g. `2026-12`) or **flat** (directly in the target virtual folder); GitHub list sources always use flat. URLs already in the library are never duplicated or moved out of their original folder — they join the virtual folder as a shared reference (increasing the reference count). GitHub repository links get GitHub metadata and tags, while other web links are not mislabelled as GitHub repositories.
  - Each source can be **Manual** (fetch only when Sync now is clicked) or **Auto** (every 6 hours / 12 hours / daily / every 3 days / weekly, checked at startup and while running); automatic syncing only refreshes staging. A snapshot is created before merging.
- **Virtual folders and reference counting**: the sidebar has a separate **Virtual folders** group with a distinct icon and **Virtual** badge, clearly different from normal folders and tags; link cards and the details panel also show a Virtual badge, and the details metadata lists every virtual folder containing the link.
  - Virtual folders support unlimited nesting, context-menu create subfolder / rename / move to another virtual folder / delete, and adding selected links (context menu, batch bar, drag onto the sidebar or hover quick-add) without moving their original folder. They filter like normal folders (including descendants) and are searchable by path.
  - **Excluded from library totals and analysis by default**: links that only live in virtual folders (without a normal folder / unfiled base reference) are by default excluded from the sidebar "All links / Pending" library counts and the default AI batch analysis scope, and do not add their tags to the sidebar tag list; they remain browsable, filterable and analyzable inside their virtual folder view. Right-clicking a virtual folder offers **Include in totals and analysis**; when enabled, virtual-only links in that folder and its subfolders count toward totals and analysis again (unchecking excludes them, and subfolders can override individually). Normal folders do not have this option. Virtual folders converted from normal folders enable it by default so previous totals are preserved.
  - Every membership is **reference counted**: manually added / imported links own one base library reference, each virtual folder membership keeps its own reference of at least 1 (`RefCount = 1`), and a link can be shared by a normal folder and several virtual folders. Adding a link to a virtual folder never duplicates it, and repeated adds to the same virtual folder are idempotent.
  - Removing links in a folder view or deleting a normal folder only releases that folder's reference: links still held by a virtual folder stay alive in the virtual folder (becoming unfiled but active), and only links with no remaining references move to the trash. Deleting a virtual folder or removing a link from it likewise releases only those references; links still referenced by a normal folder or another virtual folder remain, and only a reference count reaching zero moves them to the trash. Restoring a trashed link gives it a base reference again.
  - **Conversion**: the normal folder context menu offers **Convert to virtual folder**, turning the folder subtree into virtual folders at the same paths and converting their links into reference-counted members (the old normal folder shell disappears from folders and the trash and is purged on compaction). Tag management (or the sidebar tag context menu) offers **Convert to virtual folder**, creating a root virtual folder with the tag's name, adding its tagged links to it and removing the original tag without deleting links. Conversion never loses links or references.
- **Soft delete (trash)**: deleting a link or folder only soft-deletes it into "Data manager → Trash" while preserving tags and analysis data; items can be restored individually or as a group. Only explicit "Delete permanently" or "Empty trash and compact database" removes them from the database.
- **Archive**: links can be archived (not deleted). Archived links are hidden from regular views and can be viewed or unarchived any time in the sidebar's "Archived" list.
- Instant keyword search across title, URL, summary, description, tags, folder and GitHub metadata.
- The sidebar has four groups: library views ("All / Pending / Favorites / GitHub repos / Broken links / Archived"), a collapsible folder tree (selecting a parent folder includes links in all its subfolders), a collapsible virtual folder tree and tags. Each folder's and virtual folder's expanded / collapsed state is saved in local settings and restored on restart.
- **Integrated header toolbar and title bar**: the top of the main window integrates an in-app title bar toolbar that combines the brand, current view title / count / progress and common actions (back / forward, add, import, sync, link check, export, AI analysis) in one row, saving vertical space above the list. The custom title bar keeps native traffic lights at the top-left on macOS and shows minimize, maximize / restore and close buttons on the right on Windows / Linux, with native dragging, double-click maximizing, Windows 11 Snap layouts and system menu support. Switch back to the system title bar in **Settings → General → Window → Use native window bar** (the toolbar stays below it); changes apply immediately.
- **Back / forward navigation**: the top toolbar provides Back and Forward buttons and supports mouse side buttons (side button 1 = back, side button 2 = forward), navigating history across folders, virtual folders, tags and library views so it is easy to return to a parent folder; active search and filter conditions are preserved while navigating.
- **Main-view subfolders**: when browsing a normal folder or virtual folder, its direct subfolders appear as multi-column cards at the top of the main view with full names, virtual badges and link counts; clicking a card enters that subfolder, and long names truncate on one line with a full-path tooltip. The **Subfolders · N** button in the filter row collapses / expands the card area without occupying a separate row when collapsed (the state is saved in local settings and restored on restart). Search, category / domain / status filters, the GitHub-enriched toggle and advanced folder filters all apply to the cards: with active filters only subfolders containing matching links are shown with their matching counts, and opening a card preserves the active filters so existing filtering behavior stays consistent. All groups are **mutually exclusive**: only one sidebar item is selected at a time (clicking the selected folder, virtual folder or tag again returns to "All links").
- **Fine-grained filters**: filter by **category / domain / analysis status (unanalyzed, analyzed, failed)** and optionally **only synced GitHub metadata**. Use **Advanced filters** to mark folders as **Only** or **Exclude** (multiple Only and Exclude folders can be combined; a selected folder automatically covers all of its subfolders). Active filters are shown as chips and can be cleared in one click.
- **Broken link check**: the check button at the top of the main view tests HTTP availability (HEAD first, falling back to GET) for the current list or checked links, saving status code, check time and failure reason. Single links can be checked from the details panel; the sidebar's "Broken links" list lets you select all and delete or archive in bulk.
- **List card details**: cards use a three-row layout: row 1 shows the **main title and subtitle side by side** (the subtitle comes from link metadata analysis: the author-written repository description for GitHub repositories, or the page description/notes for other links, falling back to the URL); row 2 shows the **AI summary** (or a status hint when not analyzed); row 3 has tags on the left and meta on the right (primary language share, update time and folder path; GitHub repositories use the default branch latest commit time, other links use the last analysis/import time). Row heights are fixed, so finishing an analysis only swaps text inside a card without changing its height and the list does not jump during batch analysis.
- **Tag management**: the gear beside the sidebar's "Tags" heading opens tag management, where you can **rename, merge (automatically merging into an existing target while keeping every source association), convert to a virtual folder, delete tags**, and clean up orphan tags with no associations. Each tag shows its link count and sources (manual / imported / GitHub / AI).
- Folder context menu and creation: create subfolders, rename, move to another folder or the root, convert to a virtual folder, delete a whole folder (moved to trash together with subfolders and their links, recoverable from the data manager). The `+` beside the Folders heading creates a top-level folder. You can also **drag link cards onto folders in the sidebar** to move them; dragging onto a virtual folder adds a shared reference instead.
- **Quick move from the sidebar**: with one link selected or several links checked, hover over any folder in the sidebar and click the arrow button that appears to move them into that folder. The folder context menu also offers "Move selected links to this folder". Moves can be undone from the toast.
- **Link context menu**: right-clicking any link card selects it and opens a menu with open, edit, analyze / re-analyze, favorite / unfavorite, archive / unarchive, move to…, add tags, remove tags, check link, capture page snapshot, copy URL and delete.
- Sort by recently imported, original import order, **manual order**, title A–Z and GitHub stars. In manual order mode you can **drag link cards to reorder** (stored in a separate `ManualOrder` without touching the original import order).
- Favorites (star), multi-select checkboxes, **select all / invert / clear selection**, and batch **analyze, move to folder, add tags, remove tags, delete**.
- **Undo toast**: after deleting links or folders, archiving / unarchiving, batch moves and manual reordering, the toast shows an "Undo" button to restore immediately.
- **Keyboard shortcuts**: `Ctrl/⌘+F` or `/` search, `Ctrl/⌘+N` add link, `Ctrl/⌘+I` import, `Ctrl/⌘+E` edit selected, `Ctrl/⌘+A` select all, `Ctrl/⌘+Shift+A` invert selection, `Enter` open selected, `Delete` delete, `Esc` clear all filters.
- **Export current list**: the export button at the top exports the current filtered result (or checked links) as **Markdown** or **CSV**.
- **DMCA handling**: when GitHub returns `451` with a DMCA takedown reason, the link is marked with a **DMCA** tag and badge, AI analysis is skipped (no LLM call, no AI status shown) while all existing tags are kept. After archiving, the DMCA badge and tag remain visible. Once the repository is restored, a successful "Sync repository info" clears the DMCA flag and returns the link to the pending analysis queue.
- The right-hand details panel shows the AI summary, category, tags, description, **virtual folder memberships and the Virtual badge**, **AI analysis status** (status badge, unanalyzed / analyzing / analyzed / failure details with progress animation; DMCA links show an informational card instead), link health, a GitHub repository card (stars, forks, primary language, **language breakdown** with colored language dots and percentages from GitHub `/languages` byte shares, license, **latest release / tag and publish time**, **default branch latest commit time and short SHA**, topics, sync time), provenance, plus **analysis history** and **page snapshot history**. Titles are clamped to two lines with the full title in a tooltip and long URLs are ellipsized; primary actions (open / analyze) are equal-width side by side. Page snapshots can be opened with **Read content** in the offline reader window, and **Capture page snapshot** saves the current page manually (no LLM call required).

### Link cleanup (manual)

Under "Data manager → Link cleanup" you can manually clean stored link URLs on demand; it **never runs automatically**. Bulk cleanup saves a snapshot first, single-link cleanup can be undone from the toast, and cleaned links keep their tags, AI summaries, folder locations and GitHub metadata. If a cleaned URL conflicts with an existing link, that link is skipped and counted in the result.

- **Scope**: pick a sidebar category (All links, Pending, Favorites, GitHub repositories, Broken links, Archived) or an individual folder before cleaning; selecting a folder includes all of its subfolders, and unfiled links can be targeted separately. Previews, quick cleanup and deep cleanup only modify links inside the selected scope and leave everything else untouched, while URL conflict checks still consider the whole library. The deep cleanup panel lets you change the scope there as well.
- **Quick cleanup**: inside the selected scope, one click removes common tracking parameters (`utm_*`, `spm_id_from`, `fbclid`, etc.), collapses GitHub repository subpages to the repository root and unifies non-customized GitHub repository titles to `owner/repo`. For example `https://github.com/wtdcode/CelesteExtractor/tree/master/CelesteExtractor` → `https://github.com/wtdcode/CelesteExtractor` (title becomes `wtdcode/CelesteExtractor`), and `https://www.bilibili.com/?spm_id_from=333.881.0.0` → `https://www.bilibili.com`. Below the summary card a **Rule anomalies** list shows every link that matched rules but was skipped — because the cleaned URL conflicts with an existing link, or the original URL cannot be parsed / is not HTTP(S) — with title, before/after URLs and a reason badge so you can review them before applying; quick cleanup never modifies them automatically. Conflicting items can be cleaned individually with the **Clean** button: after confirmation, the current link's tags are merged into the existing target link and the current link moves to the trash (restorable from Trash).
- **Single-link cleanup**: after selecting a link, click the cleanup icon at the top of the details panel, or right-click the card and choose "Quick clean this link" / "Deep clean this link…". Quick cleanup confirms the before/after URL, and deep cleanup opens the cleanup panel scoped to that link only. Cleaned links can be undone from the toast.
- **Deep cleanup**: opens a separate panel where you can pick a **Light / Standard / Aggressive** style or toggle individual rules. Rules are grouped as **Tracking & sharing / GitHub repositories / URL formatting** and can be filtered by category or by keyword (matching rule names and descriptions); filtering only affects what is visible and never changes whether a rule is enabled. A live preview shows every change before applying:
  - Remove tracking parameters (`utm_*`, `spm_id_from`, `fbclid`, etc.)
  - Remove referral / share parameters (`ref`, `from`, `si`, `feature`, etc.)
  - Collapse GitHub repository subpages to the repository root (`/tree/...`, `/blob/...`, `/issues/...`, etc.)
  - Unify GitHub repository titles to `owner/repo` (titles manually edited in the edit window are treated as custom and preserved)
  - Remove fragments (`#section`)
  - Upgrade `http://` to `https://`
  - Strip leading `www.` from hosts

### Backup, export, point-in-time snapshots and bulk cleanup

Click **Data manager** at the bottom of the sidebar (or launch with `--manage`):

- **Overview statistics**:
  - Totals for links, analyzed, unanalyzed, failed, favorites, GitHub repos, broken links, archived, folders, tags, categories and trashed links/folders.
  - Top categories, main domains and common tags (counted over non-archived links).
- **Backup and export**:
  - Export full backup (JSON): folder tree (including empty folders and order), all links with favorite/summary/category/tag sources/GitHub metadata/provenance, restorable via "Import backup".
  - Export bookmarks HTML: standard Netscape Bookmark format with hierarchy, empty folders, tags and order, ready to import into a browser.
  - Import backup: replaces the current library; a snapshot is created automatically before restoring.
- **Point-in-time snapshots**:
  - Create snapshots manually at any time.
  - Automatic snapshots are taken only at **key moments**: before importing bookmarks, before restoring a backup/snapshot, before bulk link cleanup and before merging synced links. Ordinary deletes (links/folders), bulk cleanup group deletes and undoing an import only move links to the trash (recoverable/undoable) and **no longer** create a snapshot each time; no daily snapshot is created on startup anymore (existing daily snapshots from older versions remain listed and usable).
  - Snapshots live in `snapshots/` inside the data directory (mode `0600`) and are stored as **gzip-compressed compact JSON** (`.json.gz`, same structure as full backups, with unchanged default fields omitted and redundant computed fields removed) plus a lightweight `.meta` sidecar; at most the latest 30 automatic snapshots are kept and manual snapshots are never auto-removed. Pruning no longer deserializes every snapshot. Legacy uncompressed `.json` snapshots from older versions are converted to `.json.gz` in the background after startup, while reading, restoring and exporting remain fully compatible; **exported snapshots and full backups are still plain readable `.json` files**.
  - Any snapshot can be **restored / exported / deleted**; exported snapshot files can be imported as regular full backups.
- **Bulk cleanup**:
  - Group link counts by **category / folder (including subfolders) / tag / domain** and move an entire group to the trash in one click.
  - Confirmation is required and the group is moved to the trash (recoverable); empty folders are kept after deleting links, and orphan tags are only cleaned when you explicitly "Empty trash and compact database".
- **Trash and compaction**:
  - Lists soft-deleted folders (restored as a whole delete batch) and links, with **Restore** and **Delete permanently** actions.
  - **Empty trash and compact database**: after confirmation, permanently removes trashed links and folders, cleans orphan tags and associations, and runs SQLite `VACUUM` to reclaim disk space.
- **Import history**:
  - View every import of each tracked source (time, browser, file, imported/skipped counts) and the diff against the previous import.
  - Any run can be undone with **Undo this import** (links moved to the trash can be restored from the trash).
- **Link sync**:
  - Each source card shows its name, kind, account (weekly sources show the repository, GitHub-repositories-only state and layout), target virtual folder (with a Virtual badge), sync mode (manual / auto and interval), last successful sync time, last added / removed counts, pending / merged / in-source counts and the last sync error.
  - Actions: **Add sync source / Browse & merge / Sync now / Edit / Delete / Sync all now**. Deleting a source soft-deletes its staged items but never removes links already merged into the library. The browse list shows weekly issue title, number and section, and is virtualized for large historical link sets.

### Cross-platform folder / Samba library sync

Open **Data manager → Folder sync** (or launch with `--manage foldersync`) to synchronize your bookmark library across devices through a shared folder:

- **Target types**: **Local / mounted folder** accepts any operating-system path, including a mounted Samba/NFS share, a cloud-synced directory or a Windows UNC path. The path only needs to exist when it is used (test / sync); Kumoa never auto-creates local or mount-point paths, so an unmounted `/Volumes/...` path is not recreated on the system disk. If the path is missing when used, mount or create it externally, click **Refresh** to re-check the target and then continue syncing. **Direct SMB / Samba share** connects from inside Kumoa without mounting, accepting `smb://server/share/folder` or `\\server\share\folder` on standard port 445; optional domain, username and password are stored locally with the password encrypted by AES-256-GCM; the full sync target and credentials are included only when you export a master-lock encrypted configuration backup and are never written to the shared version marker.
- **Version marker (`.kumoa-sync.json`)**: the flag used to coordinate version synchronization. It records the sync version (`syncVersion`), marker format version, library format version, checksum, size, updated time, writing device and link/folder/virtual-folder counts; the shared library itself is stored beside it as `kumoa-library.json.gz`. Every push advances the sync version. A folder containing a library without a marker, an unsupported format version or a checksum mismatch is rejected instead of overwritten.
- **Automatic decision & merge**: each device stores its own device id, last synced base and state in `sync/state.json` and `sync/base.json.gz` inside its local data directory. Sync now initializes the shared folder (version 1) or detects whether only local changes exist (**push**), only remote changes exist (**pull**), or both sides changed (**merge**). Three-way merges keep additions from both sides, propagate deletions only when the other side did not modify the item, combine independent field edits, union tag sets and virtual folder memberships (with reference counts), and fold duplicate URLs with different ids into one link. Conflicting edits to the same field prefer the side with newer activity and report a conflict count. Before a pull or merge replaces the local library, an automatic snapshot (`auto-sync`, "Before sync merge") is created.
- **Status & testing**: the status card shows the version badge (`Sync version vN`), marker/library file names, target, last sync time, devices, library counts and last action/error. **Test connection** probes the target without changing data, **Refresh** re-checks the target (for example after externally mounting it) and clears the previous failure when it is available again, **Save target** persists the settings and **Sync now** performs the synchronized operation.

### AI link analysis (Microsoft Agent Framework)

- Uses **Microsoft Agent Framework** (`Microsoft.Agents.AI` + `Microsoft.Agents.AI.OpenAI` 1.29.0) to create an `AIAgent` over OpenAI-compatible Chat Completions endpoints, returning strict JSON: `summary`, `tags`, `category`.
- Analysis flow:
  1. Clone the link record for background workers, throttled separately by **AI concurrency** (default 3) and **GitHub request concurrency** (default 1); each item can be cancelled individually.
  2. **GitHub links**: first call the GitHub REST API for repository metadata (description, stars, forks, language, `/languages` breakdown, topics, license, default branch). **If the repository lookup fails (deleted/private repository, invalid token, rate limit or network error), analysis is marked as failed with the reason and the LLM is not called**, preventing fabricated summaries from the URL alone. Only after the repository is fetched successfully does it best-effort fetch the latest release / tag, default branch latest commit and README excerpt (failures in these supplementary requests never block analysis); DMCA-blocked repositories get the DMCA tag and skip analysis.
     - GitHub requests are **serial per token by default** (Settings → GitHub offers **GitHub request concurrency**, 1–8), with request-start pacing (~300ms, slowed automatically after a secondary limit). **Redirects are followed manually** so same-origin redirects (renamed/transferred repositories redirect to `/repositories/{id}`) keep the `Authorization` header instead of silently falling back to the 60/hour anonymous IP limit. Secondary rate limits (403/429, where the hourly quota often still shows thousands remaining) trigger a shared cooldown (honoring `Retry-After`, otherwise 60s with exponential backoff up to 120s); all GitHub requests wait during the cooldown and retry up to 2 times, preventing cascaded failures. A genuinely exhausted hourly token quota (`x-ratelimit-remaining` = 0) is not retried and reports the reset time. A successfully verified token in Settings is saved automatically so analysis actually uses it.
  3. **Regular links**: optionally fetch page title, meta description, excerpt and readable content (8-second timeout, max 256 KB) to improve summaries and save content for offline reading; inaccessible sites degrade to bookmark metadata only. When a plain fetch fails, the page requires JavaScript rendering or returns an anti-bot challenge (Anubis, Cloudflare, etc.) and **browser render fallback** is enabled (on by default), Kumoa launches a local headless Chrome / Edge / Chromium and drives it over **CDP (Chrome DevTools Protocol)**, waiting for verification to finish before extracting the real page content; when no Chromium-based browser is installed the fallback is skipped, and challenge pages are never passed to the model as page content. Set `KUMOA_BROWSER_PATH` to use a browser executable at a non-standard path.
  4. Call MAF `AIAgent.RunAsync` for structured output; if the first response is not valid JSON, one automatic repair follow-up is sent; persistent failures record the reason.
  5. Write back to SQLite in a FreeSql transaction and refresh the UI live; cancellation or failure restores/marks state correctly.
- **Tunable analysis**: each model configuration can set **temperature (0–2)** and **context length (token limit, trimming input at ~3 characters per token)**. Settings → General → **AI analysis preferences** offers **AI concurrency (1–8, default 3)**, a **fixed category list** (the model must choose from it) and a **custom analysis prompt** appended to the system prompt; Settings → **GitHub** offers **GitHub request concurrency (1–8, default 1)**.
- Tags are stored per source (`manual` / `imported` / `github` / `llm`): re-analysis replaces only LLM-generated tags and never overwrites manual, imported or GitHub tags. Orphan tags are not hard-deleted automatically; they are cleaned when the database is compacted.
- **History**:
  - Every LLM analysis (success or failure) appends an analysis history entry (summary, category, tags, provider, model, time, error). The details panel lists history and lets you "Apply" a previous successful summary, category and LLM tags.
  - Page title, description, site name, excerpt and readable content fetched during analysis are stored as page snapshot history, browsable by time in the details panel; each snapshot records its fetch method and shows a **Direct HTTP / CDP render** badge in both the details panel and the offline reader (older snapshots without a stored method load as direct HTTP for compatibility, and future fetch method ids are preserved and shown verbatim); snapshots with content can be opened with "Read content" in the offline reader. You can also capture the current page manually with "Capture page snapshot".
- Summaries, tags and categories follow the current interface language (Chinese or English); the provider name and model of each analysis are recorded on the link.
- Automatic/manual analysis: the primary button analyzes pending links (unanalyzed or previously failed) in the **current directory** (the selected view, folder with its subfolders, or tag) by default; with links checked it becomes "Analyze selected" (including re-analysis). Single links can be re-analyzed from the details panel.
- Auto-analysis after import can be enabled in settings; progress and cancellation are supported. During batch analysis, click the progress indicator at the bottom-left of the status bar to show or hide the **floating analysis queue**, inspect each item's status, and **cancel items individually or cancel all**; cancelled links restore their pre-analysis state (previous results or failure reason are preserved). Clicking any queue item **jumps to and selects the matching link**: it scrolls to the link directly when visible under the current filters, otherwise filters are cleared first and then the link is shown.

### GitHub enrichment

- Configure a GitHub Personal Access Token (PAT) in settings and **test the token** (shows the account and API quota).
- Works without a token (60 unauthenticated requests/hour); a token raises this to 5,000/hour and allows access to private repositories you can access.
- Public repositories only need read-only access (fine-grained token with *Public Repositories read-only*).
- Analyzing GitHub repository links syncs repository metadata automatically; you can also refresh it from the details panel with **Sync repository info** without calling the LLM.
- The sidebar's "GitHub repos" list filters all GitHub links; cards show the star count and a GitHub icon.

### Multiple model providers

- Settings → **Models** lets you add any number of OpenAI-compatible endpoints, each with display name, Base URL, API key, model name, and optional temperature and context length.
- Supports **set as current model**, edit, delete and **test connection** (a real request through MAF showing latency and reply).
- Base URLs without a path automatically get `/v1` appended (e.g. `http://localhost:11434` → `http://localhost:11434/v1`); gateway URLs with an existing path are kept as-is (minus trailing `/`).
- The repository contains no API keys.

### Network proxy (HTTP / SOCKS5)

- Settings → **Network** configures an explicit proxy:
  - `http://host:port`
  - `https://host:port`
  - `socks5://host:port` (`socks5h://` and `socks://` are normalized to `socks5://`, with domain names resolved by the proxy)
  - Authentication can be embedded as `scheme://user:password@host:port` (URL-escaped credentials supported)
- Optional **bypass proxy for local and LAN addresses** (on by default): `localhost`, `127.0.0.1`, `::1`, `*.local`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `169.254.0.0/16`, `100.64.0.0/10` and IPv6 loopback / unique-local addresses bypass the explicit proxy. Useful for local or LAN LLM servers.
- **Enable proxy** is the single master switch: when off, every request connects directly and no proxy is used (system proxies and `HTTP_PROXY` / `HTTPS_PROXY` environment proxies are ignored as well). No priority needs to be chosen while it is off. Legacy `settings.json` files and config bundles that only contain a proxy URL without the switch field are treated as enabled automatically.
- When enabled, choose one of three **proxy priorities**:
  - **Always use proxy**: every request only uses the proxy; if it is unavailable the request fails without falling back to direct.
  - **Prefer proxy, fall back to direct** (default): try the proxy first and retry directly when the proxy connection fails.
  - **Prefer direct, fall back to proxy**: connect directly first and retry through the proxy when the direct connection fails.
  - Fallback covers connection failures and proxy-level error statuses (407 / 502 / 503 / 504); retried requests replay the original method and body. **Always use proxy** never falls back.
- The proxy applies to all outbound requests:
  - LLM requests (injected into the MAF/OpenAI client via `HttpClientPipelineTransport`)
  - GitHub REST API and token verification
  - Page metadata fetching
  - Browser render fallback (the explicit proxy server is passed to the headless browser; proxy authentication credentials are not forwarded yet)
- Changes take effect immediately without restart; in-flight requests are unaffected.

### Interface and personalization

- A calm interface: common actions are directly visible, advanced settings live in the sidebar and settings window, and explanatory text is tucked into **info icon** tooltips.
- The macOS application menu uses the **Kumoa** app name and includes **About Kumoa** (opens the standalone About page) and **Settings…** (`⌘,`, opens General settings), followed by standard system items (Services / Hide / Quit) labeled with Kumoa instead of Avalonia defaults.
- Restrained warm-grey and ink-green palette, flat buttons and minimal decoration; core actions stay clear and direct.
- Instant Simplified Chinese / English switching without restart; XAML uses `DynamicResource`, code uses `LocalizationService`.
- **System / Light / Dark** themes applied instantly, with custom control styles (buttons, cards, tags, sidebar, switches, settings rows).
- Three-column card layout, bottom status bar (left: ready / selected count / analysis, check, sync and snapshot progress; right: current model, proxy and version), empty states, drag-and-drop import, drag reordering and moving to folders, toasts with undo, and confirmation dialogs.
- The app icon is generated by a script (PNG / ICO / ICNS).

### Local-first and security

- All bookmarks, tags, analysis results and settings stay on this device in local SQLite and JSON files.
- Default data directories: `~/Library/Application Support/Kumoa` (macOS), `%LOCALAPPDATA%\Kumoa` (Windows), `~/.local/share/Kumoa` (Linux); override with the `KUMOA_DATA_DIR` environment variable, or view and open it from the standalone About Kumoa page (click the version in the bottom-left of Settings or use the macOS About Kumoa menu item).
- Files: `kumoa.db` (SQLite, WAL mode), `settings.json`, `providers.json`, `secret.key`; snapshots live in `snapshots/` (gzip-compressed full backup JSON `.json.gz` plus `.meta` cache, mode `0600`).
- Data policy: all business deletes become soft deletes through FreeSql AOP (`IsDeleted` / `DeletedAtUtc` / `DeletedBatchId`), and regular queries exclude trashed data through a global filter. Only "Delete permanently" or "Empty trash and compact database" perform physical deletes inside an explicit bypass scope.
- **Local encryption**: API keys, the GitHub token and the proxy URL (including credentials) are encrypted with **AES-256-GCM** before being written to `settings.json` / `providers.json` (`enc:v1:` prefix). The key is `secret.key` in the data directory (random 32 bytes, Unix mode `0600`). Legacy plaintext values are recognized on first load and encrypted on next save. If `secret.key` is lost, those secrets must be re-entered; this is local file-based encryption, not the system keychain.
- **Configuration backup (master-lock encrypted)**: Settings → Config backup exports a complete portable configuration containing language, theme, analysis preferences, AI model providers and API keys, GitHub token, proxy settings and credentials, folder/Samba sync target and credentials, and other miscellaneous settings (local-only sidebar/expansion UI state stays local). Every export requires setting a **master password (master lock)**; the file is encrypted and authenticated with **AES-256-GCM** using a 256-bit key derived by **PBKDF2-HMAC-SHA256** (600,000 iterations, random salt/nonce) and the master password is never stored. Importing prompts for the same master password to unlock the file; wrong passwords or tampered ciphertext are rejected. Legacy plaintext configuration files remain importable.
- API keys are only sent to the model endpoint you configure; the GitHub token is only sent to `api.github.com`; page metadata fetching and broken link checks only access the bookmarked URL itself.

## Tech stack

| Component | Version / notes |
| --- | --- |
| Runtime | .NET 10 (`net10.0`), C# 14 (`LangVersion=latest`) |
| UI framework | Avalonia 12.2.2 (Fluent2 theme, Inter font) |
| MVVM | CommunityToolkit.Mvvm 8.4.2 (partial properties / source generators) |
| LLM orchestration | Microsoft Agent Framework: `Microsoft.Agents.AI.OpenAI` 1.29.0 (`AIAgent.RunAsync`) |
| Storage / ORM | FreeSql 3.5.312 (CodeFirst schema, sync and index management; SQLite via FreeSql.Provider.SqliteCore + Microsoft.Data.Sqlite.Core 10.0.16) |
| Folder / Samba sync | Local OS file APIs + SMBLibrary 1.5.8.1 (cross-platform SMB2/3 client, LGPL-3.0-or-later) |
| Tests | xUnit 2.9.3, Microsoft.NET.Test.Sdk |

Package / app identifier: `me.whynbnb.Kumoa` (csproj `PackageId` and `ApplicationId`; macOS bundle `CFBundleIdentifier` is `me.whynbnb.Kumoa`).

## Build and run

### Prerequisites

- .NET 10 SDK (or a newer SDK with the .NET 10 runtime installed)
- macOS / Windows / Linux desktop environment

### Run from source

```bash
dotnet restore
dotnet run --project src/Kumoa
```

The first launch creates the local database and configuration. Add and test a model in **Settings → Models**, then start analyzing links.

### Build the macOS app bundle

```bash
chmod +x scripts/build-macos-app.sh
scripts/build-macos-app.sh            # current architecture by default: osx-arm64 or osx-x64
open dist/Kumoa.app
```

The script publishes a self-contained Release build, creates `dist/Kumoa.app` with `Info.plist`, icon and `me.whynbnb.Kumoa` bundle ID, ad-hoc signs it, and packages `dist/Kumoa-1.0-<rid>.zip` plus `dist/Kumoa-1.0-<rid>.dmg` with an Applications shortcut (both include `Contents/Resources/LICENSE`). Artifacts are ignored by `.gitignore` and can be regenerated at any time.

### Other platforms

```bash
dotnet publish src/Kumoa/Kumoa.csproj -c Release -r win-x64 --self-contained true
dotnet publish src/Kumoa/Kumoa.csproj -c Release -r linux-x64 --self-contained true
```

### Command-line arguments

```text
Kumoa [--settings [general|providers|network|github|about]] [--add-link] [--manage [overview|backup|cleanup|linkcleanup|trash|imports|sync]]
```

- `--settings`: open the settings window on launch, optionally on a specific tab (default `providers`).
- `--add-link`: open the "Add link" dialog on launch.
- `--manage`: open the "Data manager" window on launch, optionally on a specific tab (`overview`, `backup`, `cleanup`, `linkcleanup`, `trash`, `imports`, `sync`; default `overview`).

### Tests

```bash
dotnet test tests/Kumoa.Core.Tests/Kumoa.Core.Tests.csproj
```

Unit tests cover bookmark parsing (HTML / Chromium JSON / Firefox JSON / Safari / Pocket / generic JSON / CSV), URL normalization, GitHub URL detection, the FreeSql repository (CodeFirst schema and index sync, concurrent writes, tag-source semantics, folder add/rename/move/delete), FreeSql AOP soft delete with trash restore / purge / compaction, archive, batch move and tag editing, tag rename/merge/delete, manual ordering, broken link checks, analysis and page snapshot history, offline content snapshots, import tracking and diffs, undo import, full backup/restore and snapshot lifecycle, HTML export round-trip, CSV/Markdown export, statistics, LLM output parsing and repair, analysis orchestration (fixed categories, custom prompts and context budget), GitHub/page metadata services, GitHub list pagination parsing, HelloGitHub / Tech Weekly / Learning Weekly content parsing and maintenance-link filtering, weekly issue/date parsing, weekly repository archive sync, GitHub-repositories-only filtering and issue/year/month/flat virtual folder layouts, link sync staging and selective merging, virtual folder reference-counted sharing and sync collision merging, converting normal folders and tags to virtual folders, sync source soft delete and automatic scheduling, proxy normalization and bypass logic, settings storage, secret encryption and config bundle import/export, and localization dictionary/resource reference integrity.

Optional live integration tests (skipped automatically when environment variables are missing):

```bash
export KUMOA_TEST_LLM_BASEURL=http://your-host:port/v1
export KUMOA_TEST_LLM_KEY=your-key
export KUMOA_TEST_LLM_MODEL=your-model
# Optional: route tests through a proxy
export KUMOA_TEST_PROXY_URL=socks5://127.0.0.1:1080
dotnet test tests/Kumoa.Core.Tests/Kumoa.Core.Tests.csproj --filter FullyQualifiedName~LlmIntegrationTests
```

## Usage guide

### 1. Import bookmarks

- **Chrome / Edge / Brave**: browser menu → Bookmarks → Bookmark manager → Export bookmarks to get an HTML file, or use the `Bookmarks` JSON file directly.
- **Firefox**: Bookmark manager → Import and Backup → Export Bookmarks to HTML, or use the `bookmarks-*.json` backup from the profile directory.
- **Safari**: File → Export → Bookmarks to get an HTML file.
- **Pocket / Raindrop.io, etc.**: export HTML / CSV / JSON; any file with a recognizable URL column or field can be imported.
- Click the import button at the top right, the empty-state "Import bookmark file", or drop files onto the window (`.html` / `.htm` / `.json` / `.csv`). Sample files are in `samples/`.

### 2. Configure a model

Settings → **Models** → **Add model**:

| Field | Example |
| --- | --- |
| Display name | `Mac mini DeepSeek` / `OpenAI` / `Local Ollama` |
| Base URL | `http://192.168.1.50:3425/v1`, `https://api.openai.com/v1`, `http://localhost:11434` |
| API key | your key (any non-empty string for local Ollama, e.g. `ollama`) |
| Model name | `hub/deepseek-flash`, `gpt-4o-mini`, `qwen3`, etc. |
| Temperature (optional) | `0`–`2`, empty uses the model default |
| Context length (optional) | prompt token budget, empty means unlimited |

After saving, click **Test connection** to verify endpoint, key, model and proxy settings; **Set as current model** chooses the configuration used for batch analysis. All model calls go through the MAF `AIAgent`. Settings → General → **AI analysis preferences** configures AI concurrency, the fixed category list and the custom analysis prompt.

### 3. Configure a GitHub token

Settings → **GitHub** → paste a PAT → **Test** (optional; a successful test saves the token automatically) → **Save**, and adjust **GitHub request concurrency** (default 1 = serial) as needed.

- Read-only public access: a fine-grained token with *Public Repositories: Read-only* is enough.
- Private repositories additionally need *Contents: Read-only* for the specific repositories.
- Once saved, analyzing GitHub links fetches repository info and README automatically; the details page can also **Sync repository info** on its own.

### 4. Configure a proxy

Settings → **Network** → turn on the **Enable proxy** master switch → enter the address (e.g. `http://127.0.0.1:7890` or `socks5://127.0.0.1:1080`) → choose a proxy priority (always use proxy / prefer proxy, fall back to direct / prefer direct, fall back to proxy) → optionally bypass local/LAN addresses → **Save**. When the master switch is off, every request connects directly without any proxy; **Disable proxy** turns the switch off and clears the saved proxy URL.

- The proxy applies to LLM, GitHub and page metadata requests alike.
- If the proxy needs authentication: `socks5://user:password@127.0.0.1:1080`.
- `socks5h://` is normalized to `socks5://` with remote domain resolution.
- For LAN LLMs (e.g. `192.168.x.x`, `10.x.x.x`), keep "bypass local and LAN addresses" enabled so model requests connect directly while external GitHub / web requests go through the proxy.
- No restart is needed after changing the proxy; the test buttons on the Models and GitHub pages use it too.

### 5. Analyze links

- With nothing checked, the primary button **Analyze N pending** analyzes all unanalyzed or previously failed links in the current directory (the selected view, folder with its subfolders, or tag, with the advanced folder scope applied); the analyzed / pending counts under the header title use the same scope; if no model is configured, the Models settings page opens automatically.
- With one or more links checked, the batch bar appears and the primary button becomes **Analyze selected N** (re-analyzes completed links too); you can also batch move to a folder, add / remove tags or delete.
- **Analyze / Re-analyze** in the details panel applies to the current link.
- Analysis progress is shown in the bottom status bar; **click the bottom-left status** to show or hide the floating analysis queue with each link's queued / analyzing / done / failed / cancelled state, and **cancel items individually or cancel all**; completed results are kept and cancelled links restore their pre-analysis state.
- Settings offers **auto-analyze after import**, **fetch page metadata** and **browser render fallback** (renders pages through a local Chromium browser via CDP when plain fetching fails, the page requires JavaScript or an anti-bot challenge appears).

### 6. Language and theme

Settings → **General**:

- Interface language: Simplified Chinese / English, switched instantly; AI summaries, tags and categories follow the selected language.
- Appearance: System / Light / Dark, applied instantly.
- These settings save automatically.

## Project structure

```text
Kumoa.slnx
src/
  Kumoa.Core/                  # UI-independent core library (net10.0)
    Models/                    # LinkRecord, BookmarkEntry, config models, etc.
    Parsing/                   # Netscape HTML, Chromium/Firefox/generic JSON, CSV parsers
    Exporting/                 # HTML / CSV / Markdown export
    Storage/                   # FreeSql ORM: entities, CodeFirst sync and indexes, soft-delete AOP (SoftDeleteAop), import tracking and diffs (ImportTracking), repository operations
    Llm/                       # MAF AIAgent calls, prompt, JSON parsing/repair, analysis orchestration
    Services/                  # GitHub REST client, page metadata and content fetching, broken link checks, backup service
    Networking/                # HTTP/SOCKS5 proxy validation, bypass logic, HttpClient factory
    Configuration/             # Data paths, settings/provider JSON storage (0600), local encryption (SecretProtector), config bundles (ConfigBundleService)
  Kumoa/                       # Avalonia desktop app
    Views/                     # MainWindow, SettingsWindow, LinkEditorWindow, LibraryManagerWindow, TagManagerWindow, ReaderWindow, etc.
    ViewModels/                # MainViewModel, LinkItemViewModel, SettingsViewModel, etc.
    Services/                  # AppServices composition root, LocalizationService
    Resources/                 # Strings.zh-CN.axaml / Strings.en-US.axaml
    Styles/                    # Theme.axaml (design tokens), Controls.axaml, Icons.axaml
    Assets/                    # Generated PNG/ICO/ICNS icons
tests/
  Kumoa.Core.Tests/            # xUnit tests (including optional live integration tests)
samples/                       # Chromium / Firefox HTML and Chromium JSON samples
scripts/
  icon-artwork.png             # Cleaned pixel-art icon source (transparent background)
  generate_icons.py            # Generates multi-platform icons from the source with Pillow (macOS uses safe-area layout)
  build-macos-app.sh           # Builds the macOS .app, zip and dmg
```

## Architecture

```text
Avalonia Views (compiled bindings + DynamicResource)
        │ commands / bindings
ViewModels (CommunityToolkit.Mvvm)
        │
AppServices (composition root: config, repository, proxy-aware network services, localization)
        │
Kumoa.Core
  ├─ BookmarkParser ──► LinkRepository (FreeSql ORM, SQLite WAL)
  ├─ LinkAnalysisService
  │     ├─ GitHubService (api.github.com, PAT)
  │     ├─ PageMetadataService (bookmarked page metadata)
  │     └─ ILinkAnalyzer ──► MafLinkAnalyzer ──► MAF AIAgent
  │                                               └─ OpenAIClient(ChatClient).AsAIAgent(...)
  │                                                  + proxy-aware HttpClientPipelineTransport
  └─ ProxyHttpClientFactory (http/https/socks5, local/LAN bypass, priority failover)
```

- Background analysis runs on cloned `LinkRecord` instances while the UI thread only reads its own records; each completed link is re-read through FreeSql and refreshed in the UI to avoid cross-thread data races.
- Batch analysis uses dynamically adjustable concurrency gates for **AI requests** (Settings → General, default 3, max 8) and **GitHub requests** (Settings → GitHub, default 1); the outer worker pool is sized to the larger limit so GitHub metadata and AI calls can pipeline. Each item has its own cancellation token (linked to the batch token), enabling per-item or cancel-all; cancel-all uses `CancelAsync` to keep the UI responsive, and LLM, page metadata and GitHub HTTP calls are additionally wrapped with `WaitAsync(token)` so cancellation takes effect even if a transport ignores the token. Cancellation restores the link's pre-analysis status and error. Broken link checks use a separate concurrency of 4 and cancellation token. Analysis / check progress appears in the bottom status bar; clicking the bottom-left status expands the floating analysis queue panel.
- Tags are written per source to `LinkTags(LinkId, TagId, Source)` and merged distinctly on read, so one tag can come from GitHub and LLM at the same time while re-analysis only clears the `llm` source.
- Soft delete is intercepted by FreeSql `Aop.CommandBefore`: any `DELETE` on `kumoa_link` / `kumoa_folder` / `kumoa_virtual_folder` etc. is rewritten to an `UPDATE` with batch and timestamp; `GlobalFilter` excludes deleted rows from regular queries. Archiving (`IsArchived`) and deletion are independent states.
- Virtual folder memberships maintain reference counts in application logic: `LinkEntity.ReferenceCount` is the total active reference count, `HasBaseReference` indicates whether the link owns its normal folder / library root reference, and each `VirtualFolderLinkEntity.RefCount` is at least 1. Deleting a folder / virtual folder or removing a membership only releases those references; the link is soft-deleted only when the count reaches zero. Normal folder shells converted to virtual folders are soft-deleted under the `virtual-conversion` batch and hidden from trash, then purged on compaction.
- List updates sync in place and preserve the scroll anchor so analysis, archiving and similar actions do not make the list jump; switching lists, filters, search or sort resets the scroll position to the top. Filter switches use a bulk collection replace (single Reset) and only update sidebar selection flags instead of rebuilding thousands of tag/folder rows; archiving, favoriting, moving, adding/removing tags, deleting links and creating/renaming/moving/deleting folders all update records and counts in memory without reloading the whole library; category/domain/status dropdown choices are updated in place as well.

## Database and FreeSql ORM

All database access goes through **FreeSql** (`IFreeSql`); business reads and writes do not use raw SQL or ADO.NET:

- Entities live in `src/Kumoa.Core/Storage/Entities.cs`; full schema and data policy are in [`database.md`](database.md):
  - `LinkEntity` → `kumoa_link` (bookmark fields, `FolderId`, original `SortOrder`, `ManualOrder`, analysis status, GitHub metadata, archive `IsArchived`, link health `LinkHealth*`, import run `ImportRunId`, soft delete `IsDeleted` / `DeletedAtUtc` / `DeletedBatchId`, active unique key `ActiveUrlKey`)
  - `FolderEntity` → `kumoa_folder` (`ParentId` hierarchy, `PathKey`, active unique key `ActivePathKey`, `SortOrder`, soft-delete fields)
  - `VirtualFolderEntity` → `kumoa_virtual_folder` (separate virtual folder tree: `ParentId`, `PathKey`, `ActivePathKey`, `SortOrder`, soft-delete fields); `VirtualFolderLinkEntity` → `kumoa_virtual_folder_link` (reference-counted membership: composite key `VirtualFolderId` + `LinkId`, `RefCount` ≥ 1, added time)
  - `TagEntity` → `kumoa_tag` (tag dictionary, unique `NormalizedName`)
  - `LinkTagEntity` → `kumoa_link_tag` (link-tag many-to-many with source: `manual` / `imported` / `github` / `llm`)
  - `AnalysisHistoryEntity` → `kumoa_analysis_history` (LLM analysis history: summary, category, tags JSON, provider, model, success/failure and error)
  - `PageSnapshotEntity` → `kumoa_page_snapshot` (page metadata and readable content snapshot history; `FetchMethod` records `http` / `cdp` and future method ids in a nullable column for older databases)
  - `ImportSourceEntity` → `kumoa_import_source` (tracked bookmark sources and last import manifest)
  - `ImportRunEntity` → `kumoa_import_run` (each import's result, diff JSON, created folders, previous manifest and undo time)
- Tables and indexes are declared with FreeSql attributes and synchronized automatically by `Orm.CodeFirst.SyncStructure(...)` in `LinkRepository.InitializeAsync()`; no handwritten SQL scripts are needed.
- **Unique constraints apply only to active rows**: URL and folder-path unique indexes live on nullable `ActiveUrlKey` / `ActivePathKey`; soft delete clears them via AOP, so trashed rows never block recreating the same URL or folder.
- **Soft-delete AOP**: `SoftDeleteAop` subscribes to `Orm.Aop.CommandBefore` and rewrites `DELETE FROM kumoa_link` / `DELETE FROM kumoa_folder` into updates setting `IsDeleted`, `DeletedAtUtc` and `DeletedBatchId`; each repository write shares one batch ID so folders and their contents can be restored as a batch. `Orm.GlobalFilter` registers the `soft_delete` filter so regular queries/updates/deletes exclude trash; trash queries, restore, purge and compaction operate via `DisableGlobalFilter` or an explicit bypass scope.
- Archive, analysis history, page snapshots, import sources and import runs, sync sources and staged sync items are all managed by FreeSql entities and CodeFirst; all business reads/writes use FreeSql `Select` / `Insert` / `Update` / `Delete`, with multi-step writes wrapped in `Orm.Ado.Transaction(...)`.
- Writes are serialized through a repository `SemaphoreSlim` to avoid `database is locked` when concurrent analysis tasks write to SQLite.
- During development, compatibility with early handwritten SQLite schemas is not guaranteed; the database is created and evolved by FreeSql CodeFirst with no extra migration step, and `kumoa.db` can be deleted and recreated in development.
- `LinkRepository.Orm` exposes the underlying `IFreeSql` instance for new entities or indexes to reuse CodeFirst sync, transactions and queries.

## Known limitations

- Only OpenAI-compatible **Chat Completions** endpoints are supported (Anthropic native protocol and Responses-only endpoints are not).
- Bookmarks only support HTTP(S) URLs; `javascript:`, `place:`, `chrome://` and similar are skipped.
- Page metadata/content fetching and broken link checks are best-effort; anti-bot pages, login walls or timeouts degrade or are recorded as restricted / broken. **Browser render fallback** uses an isolated temporary headless profile (no logins, extensions or history), so login-required pages, strict Cloudflare Turnstile challenges or authenticated proxies may still fail. Offline content is extracted plain text (up to about 20,000 characters), not a full web archive.
- Browser profile bookmark databases are not read directly; use browser-exported HTML / JSON / CSV files.
- The system keychain is not used; secrets are AES-256-GCM encrypted with the local `secret.key` and stored in local JSON files with mode `0600`, with `secret.key` in the same directory as the config files.
- No cross-device sync; all data stays local.
- The macOS build script uses ad-hoc signing; if Gatekeeper blocks the first launch, allow it in System Settings → Privacy & Security, or run from source with `dotnet run`.
