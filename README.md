# Kumoa

**收藏夹，井井有条 · A calm home for your bookmarks**

Kumoa 是一个基于 **.NET 10 / C# 14 / Avalonia 12** 的本地优先桌面书签管理器：导入 Chromium / Firefox 导出的收藏夹，用 **Microsoft Agent Framework (MAF)** 驱动 LLM 自动生成摘要、标签与分类，对 GitHub 仓库链接提供额外增强，并支持配置多个 OpenAI 兼容模型端点以及 HTTP / SOCKS5 代理。

![Kumoa 主界面](docs/screenshots/main-light.png)

| 深色主题 | 通用设置（中文 / English、主题） |
| --- | --- |
| ![深色主题](docs/screenshots/main-dark.png) | ![通用设置](docs/screenshots/settings-general.png) |
| **多模型配置** | **HTTP / SOCKS5 代理** |
| ![多模型配置](docs/screenshots/settings-models.png) | ![网络代理](docs/screenshots/settings-network.png) |

## 功能特性

### 收藏夹与链接管理

- 导入 Chromium / Firefox 书签导出文件，支持：
  - **Netscape HTML**：Chrome、Edge、Brave、Chromium 与 Firefox 的“导出书签”文件（保留文件夹层级、`TAGS`、`ADD_DATE`）。
  - **Chromium JSON**：Chrome / Edge 的 `Bookmarks` 备份文件。
  - **Firefox JSON**：Firefox 的 `bookmarks-*.json` 备份。
- **无限层级文件夹**：导入时按原始目录树保存每个文件夹，保留同级顺序与书签原始顺序，空文件夹也会导入；重复导入会按路径合并复用已有文件夹，不会重复创建。
- 支持按钮选择文件或直接把文件拖到窗口中，可一次导入多个文件；重复 URL 自动跳过并汇报数量。
- **导入追踪**：每次导入的收藏夹（导出文件）都会被记录为可识别的来源；再次导入同一收藏夹（同浏览器且文件名一致或内容重合度高）时，会识别为同一个并记录与上次导入相比的 **新增 / 移除 / 移动 / 重命名** 链接与文件夹差异。重复导入只处理新增的链接与文件夹，已有链接的标题、位置等不会被旧导出内容覆盖，本地已删除的链接也不会被旧导出重新加回。
- 手动添加、编辑、删除链接；编辑标题、网址、收藏夹、描述/笔记和标签。收藏夹路径用 `/` 分隔任意层级（如 `开发 / 工具 / 命令行`），保存时自动创建缺失目录。
- **软删除（回收站）**：删除链接或文件夹只是软删除，会进入数据管理的“回收站”并保留标签与分析信息，可单个或整组恢复；只有主动“彻底删除”或“清空回收站并压缩数据库”才会真正移出数据库。
- **归档**：可归档链接（不等同于删除），归档链接从常规视图隐藏，可在侧边栏“归档”中查看并随时取消归档。
- 关键字即时搜索（标题、URL、摘要、描述、标签、文件夹、GitHub 信息）。
- 侧边栏按“全部 / 待分析 / 收藏 / GitHub 仓库 / 归档”筛选，并以可折叠树展示收藏夹（点击父文件夹会包含其所有子文件夹中的链接），也可按标签进一步钻取。
- 收藏夹支持右键菜单与新建：新建子文件夹、重命名、移动到其他文件夹或根目录、删除整个文件夹（移入回收站，含子文件夹及其中的链接，删除前自动保存快照）；收藏夹标题旁的 `+` 可创建顶层文件夹。
- 按最近导入、原始导入顺序、标题 A–Z、GitHub 星标排序。
- 收藏（星标）、多选复选框、批量删除；选中复选框后可批量分析或重新分析。
- 右侧详情面板展示 AI 摘要、分类、标签、描述、GitHub 仓库卡片（Star、Fork、语言、许可证、Topics、同步时间）、来源信息，以及 **分析历史** 与 **网页快照历史**。

### 备份、导出、时间切片快照与批量清理

侧边栏底部点击 **数据管理**（或启动参数 `--manage`）打开管理窗口：

- **备份与导出**：
  - 导出完整备份（JSON）：包含目录树（含空文件夹与顺序）、全部链接及其收藏/摘要/分类/标签来源/GitHub 元数据/来源信息，可通过“导入备份恢复”完整还原。
  - 导出书签 HTML：标准 Netscape Bookmark 格式，保留目录层级、空文件夹、标签与顺序，可直接导入浏览器。
  - 导入备份恢复：覆盖当前书签库，恢复前会自动创建快照。
- **时间切片快照**：
  - 手动创建随时保存当前状态。
  - 每天首次启动自动创建每日快照；导入、删除、恢复之前也会自动创建安全快照。
  - 快照保存在数据目录的 `snapshots/` 中（与完整备份相同的 JSON 格式，权限 `0600`），自动快照最多保留最近 30 个，手动快照不会被自动清理。
  - 支持对任意快照 **恢复 / 导出 / 删除**；导出的快照文件可当作普通完整备份导入恢复。
- **批量清理**：
  - 可按 **分类 / 收藏夹（含子文件夹）/ 标签 / 域名** 分组查看链接数量，并一键把整组链接移到回收站。
  - 删除前先要求确认并自动保存快照；删除链接后空文件夹仍会保留，孤立标签只在主动“清空回收站并压缩数据库”时清理。
- **回收站与压缩**：
  - 列出软删除的文件夹（按删除批次整体恢复）和链接，可 **恢复** 或 **彻底删除**。
  - **清空回收站并压缩数据库**：在确认后永久清除回收站中的链接与文件夹、清理孤立标签与关联，并执行 SQLite `VACUUM` 回收磁盘空间。
- **导入记录**：
  - 查看每个被追踪收藏夹的每次导入（时间、浏览器、文件、导入/跳过数量）及与上次导入相比的差异明细。

### AI 链接分析（Microsoft Agent Framework）

- 使用 **Microsoft Agent Framework**（`Microsoft.Agents.AI` + `Microsoft.Agents.AI.OpenAI` 1.29.0）创建 `AIAgent`，通过 OpenAI 兼容的 Chat Completions 接口分析链接，返回严格 JSON：`summary`、`tags`、`category`。
- 分析流程：
  1. 克隆链接记录交给后台工作线程（默认并发 3，可取消）。
  2. **GitHub 链接**：调用 GitHub REST API 获取仓库描述、Star、Fork、语言、Topics、许可证、默认分支，并抓取 README 摘要；即使仓库不存在或无权限，也会继续使用书签信息完成 LLM 摘要并给出提示。
  3. **普通链接**：可选抓取网页标题、Meta 描述与正文摘录（8 秒超时、最多 256 KB），提升摘要准确度；站点无法访问时自动降级为仅用书签信息。
  4. 调用 MAF `AIAgent.RunAsync` 生成结构化结果；若首次输出不是合法 JSON，会自动追问修复一次；仍失败则记录失败原因。
  5. 以 FreeSql 事务写回 SQLite 并实时刷新界面；取消或失败会正确恢复/标记状态。
- 标签按来源分层保存（`manual` / `imported` / `github` / `llm`）：重新分析只替换 LLM 生成的标签，不会覆盖手动标签、书签自带标签或 GitHub 标签；孤立标签不会自动真删除，而是在主动压缩数据库时清理。
- **历史记录**：
  - 每次 LLM 分析（成功或失败）都会追加一条分析历史（摘要、分类、标签、提供商、模型、时间、错误信息）；在详情面板可查看历史并点击“应用”恢复之前某次成功的摘要、分类与 LLM 标签。
  - 分析普通链接时抓取的网页标题、描述、站点名与正文摘录会保存为网页快照历史，可在详情面板按时间查看。
- 摘要、标签与分类语言跟随当前界面语言（中文或英文）；每次分析的提供商名称与模型记录在链接上。
- 自动/手动分析：主按钮默认分析全部待处理（未分析或上次失败）的链接；勾选链接后按钮变为分析所选（包含重新分析）；详情面板可对单个链接重新分析。
- 导入后自动分析可在设置中开启；支持分析进度与取消。

### GitHub 增强

- 设置中可配置 GitHub Personal Access Token（PAT）并 **测试 Token**（显示登录账号与 API 配额）。
- 未配置 Token 也可使用（未认证请求 60 次/小时）；配置后提升到 5,000 次/小时，并可访问有权限的私有仓库。
- 公开仓库只需只读权限（Fine-grained token 勾选 *Public Repositories read-only* 即可）。
- 分析 GitHub 仓库链接时自动同步仓库信息；也可以在详情面板点击 **同步仓库信息** 单独刷新（不调用 LLM）。
- 侧边栏“GitHub 仓库”可筛选全部 GitHub 链接；卡片展示星标数并以 GitHub 图标标识。

### 多模型配置

- 设置 → **模型服务** 中可添加任意数量的 OpenAI 兼容端点，每个配置包含：显示名称、Base URL、API Key、模型名称。
- 支持 **设为当前模型**、编辑、删除、**测试连接**（通过 MAF 真实请求一次模型并显示耗时与回复）。
- Base URL 留空路径时会自动补全 `/v1`（例如 `http://localhost:11434` → `http://localhost:11434/v1`）；已有路径的网关地址原样保留（去掉末尾 `/`）。
- 使用你的测试端点（`.../v1`、模型 `hub/deepseek-flash`）完成了真实分析验证；仓库内不包含任何 API Key。

### 网络代理（HTTP / SOCKS5）

- 设置 → **网络** 中可配置显式代理，支持：
  - `http://host:port`
  - `https://host:port`
  - `socks5://host:port`（`socks5h://` 与 `socks://` 会规范化为 `socks5://`，域名由代理解析）
  - 需要认证时可写入 `scheme://user:password@host:port`（用户名/密码支持 URL 转义）
- 可选 **本地与局域网地址绕过代理**（默认开启）：`localhost`、`127.0.0.1`、`::1`、`*.local`、`10.0.0.0/8`、`172.16.0.0/12`、`192.168.0.0/16`、`169.254.0.0/16`、`100.64.0.0/10` 以及 IPv6 本地/唯一本地地址不经过显式代理。适合本机或局域网上的 LLM 服务。
- 代理对所有出站请求生效：
  - LLM 请求（通过 `HttpClientPipelineTransport` 注入 MAF/OpenAI 客户端）
  - GitHub REST API 与 Token 验证
  - 网页元数据抓取
- 代理地址留空时使用 .NET 默认代理设置（读取 `HTTP_PROXY` / `HTTPS_PROXY` / `ALL_PROXY` / `NO_PROXY` 环境变量）。在 macOS 上若需使用系统设置中的代理，建议直接在这里填写显式代理地址。
- 保存后立即生效，无需重启；后续请求使用新代理，正在进行的请求不受影响。
- 已使用本地 HTTP CONNECT 与 SOCKS5 测试代理验证：页面抓取、GitHub API 与 MAF/LLM 调用均可经由代理完成；开启绕过时局域网 LLM 端点可直连。

### 界面与个性化

- 界面保持简洁：常用操作直接可见，高级设置归入侧边栏与设置页；说明性文字默认收进 **info 图标** 的悬浮提示，不占用版面。
- 克制的暖灰与墨绿配色、扁平按钮与更少的装饰元素，弱化“AI 感”；核心操作仍然清晰直接。
- 中文（简体）/ English 即时切换，无需重启；XAML 使用 `DynamicResource`，代码使用 `LocalizationService`。
- 主题支持 **跟随系统 / 浅色 / 深色**，即时生效；自绘控件样式（按钮、卡片、标签、侧边栏、开关、设置项）。
- 卡片式三栏布局、空状态引导、拖拽导入、Toast 提示与确认对话框。
- 应用图标由脚本生成（PNG / ICO / ICNS）。

### 本地优先与安全

- 所有书签、标签、分析结果与配置只保存在本机 SQLite 与 JSON 文件中。
- 默认数据目录：`~/Library/Application Support/Kumoa`（macOS）、`%LOCALAPPDATA%\Kumoa`（Windows）、`~/.local/share/Kumoa`（Linux）；可用环境变量 `KUMOA_DATA_DIR` 覆盖，也可在“设置 → 关于”查看并打开。
- 文件：`kumoa.db`（SQLite，WAL 模式）、`settings.json`、`providers.json`；快照位于 `snapshots/` 目录（完整备份 JSON，权限 `0600`）。
- 数据策略：所有业务删除均通过 FreeSql AOP 转为软删除（`IsDeleted` / `DeletedAtUtc` / `DeletedBatchId`），常规查询由全局过滤器自动排除回收站数据；只有回收站中的“彻底删除”或“清空回收站并压缩数据库”会在显式 bypass 作用域内执行物理删除。
- 配置文件保存为仅当前用户可读写（Unix 权限 `0600`）；API Key、GitHub Token、可能包含认证信息的代理地址以明文存储在这两个本地文件中（未加密）。请不要将这些文件提交到版本库或共享给他人。
- API Key 只发送到你配置的模型端点；GitHub Token 只发送给 `api.github.com`；页面元数据抓取只访问书签 URL 本身。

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

脚本会发布自包含的 Release 版本，生成带 `Info.plist`、图标和 `me.whynbnb.Kumoa` Bundle ID 的 `dist/Kumoa.app`，进行 ad-hoc 签名并打包 `dist/Kumoa-1.4.0-<rid>.zip`。产物位于 `.gitignore` 中，可随时重新生成。

### 其他平台

```bash
dotnet publish src/Kumoa/Kumoa.csproj -c Release -r win-x64 --self-contained true
dotnet publish src/Kumoa/Kumoa.csproj -c Release -r linux-x64 --self-contained true
```

### 命令行参数

```text
Kumoa [--settings [general|providers|network|github|about]] [--add-link] [--manage]
```

- `--settings`：启动后直接打开设置窗口，可指定标签页（默认 `providers`）。
- `--add-link`：启动后直接打开“添加链接”对话框。
- `--manage`：启动后直接打开“数据管理”（备份、快照、批量清理、回收站与导入记录）窗口。

### 测试

```bash
dotnet test tests/Kumoa.Core.Tests/Kumoa.Core.Tests.csproj
```

单元测试覆盖书签解析（HTML / Chromium JSON / Firefox JSON）、URL 规范化、GitHub URL 识别、FreeSql 仓库（CodeFirst 建表与索引同步、并发写入、标签来源语义、文件夹增删改名与移动）、FreeSql AOP 软删除与回收站恢复/彻底删除/压缩、归档、分析历史与网页快照历史、收藏夹导入追踪与差异识别、完整备份/恢复与快照生命周期、HTML 导出回读、LLM 输出解析与修复、分析编排、GitHub/页面元数据服务、代理地址规范化与绕过逻辑、设置存储、本地化字典与资源引用完整性。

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
- 点击主界面右上角导入按钮、空状态“导入书签文件”，或把文件拖进窗口。示例文件在 `samples/`。

### 2. 配置模型

设置 → **模型服务** → **添加模型**：

| 字段 | 示例 |
| --- | --- |
| 显示名称 | `Mac mini DeepSeek` / `OpenAI` / `本地 Ollama` |
| Base URL | `http://192.168.1.50:3425/v1`、`https://api.openai.com/v1`、`http://localhost:11434` |
| API Key | 你的密钥（本地 Ollama 可填任意非空字符串，如 `ollama`） |
| 模型名称 | `hub/deepseek-flash`、`gpt-4o-mini`、`qwen3` 等 |

保存后可点击 **测试连接** 验证端点、Key、模型与代理设置；**设为当前模型** 切换批量分析使用的配置。所有模型调用统一走 MAF `AIAgent`。

### 3. 配置 GitHub Token

设置 → **GitHub** → 粘贴 PAT → **测试**（可选）→ **保存**。

- 公开仓库只读：fine-grained token 的 *Public Repositories: Read-only* 即可。
- 私有仓库需要额外授予对应仓库的 *Contents: Read-only* 权限。
- Token 保存后，分析 GitHub 链接时会自动请求仓库信息与 README；详情页也可单独 **同步仓库信息**。

### 4. 配置代理

设置 → **网络** → 输入地址（如 `http://127.0.0.1:7890` 或 `socks5://127.0.0.1:1080`）→ 按需选择是否绕过本地/局域网地址 → **保存**。**关闭代理** 会清除显式代理并回退到系统默认网络设置。

- 代理对 LLM、GitHub 与网页元数据抓取同时生效。
- 若代理需要认证：`socks5://user:password@127.0.0.1:1080`。
- `socks5h://` 会被规范化为 `socks5://`，由代理解析目标域名。
- 指向局域网 LLM（如 `192.168.x.x`、`10.x.x.x`）时，保持“本地与局域网地址绕过代理”开启即可让模型请求直连、同时让外部 GitHub / 网页请求走代理。
- 修改代理后无需重启；在“模型服务”和“GitHub”页的测试按钮中同样生效。

### 5. 分析链接

- 未勾选任何链接时，点击主按钮 **分析 N 个待处理**：分析所有未分析或上次失败的链接；未配置模型时会自动打开“模型服务”设置页。
- 勾选一个或多个链接后，批量操作条出现，主按钮变为 **分析所选 N 个**（可用于重新分析已完成的链接）；也可批量删除。
- 详情面板中的 **分析 / 重新分析** 针对当前链接。
- 分析进度条显示已完成数量，可随时 **取消**；已完成的结果会保留，被取消或尚未开始的链接恢复到待分析状态。
- 设置中可开启 **导入后自动分析** 与 **抓取网页元数据**。

### 6. 语言与主题

设置 → **通用**：

- 界面语言：简体中文 / English，即时切换；AI 摘要、标签与分类使用切换后的语言。
- 外观主题：跟随系统 / 浅色 / 深色，即时生效。
- 上述设置自动保存。

## 项目结构

```text
Kumoa.sln
src/
  Kumoa.Core/                  # 与 UI 无关的核心库（net10.0）
    Models/                    # LinkRecord、BookmarkEntry、配置模型等
    Parsing/                   # Netscape HTML、Chromium JSON、Firefox JSON 解析
    Storage/                   # FreeSql ORM：实体、CodeFirst 同步与索引、AOP 软删除（SoftDeleteAop）、导入追踪与差异（ImportTracking）、仓库操作
    Llm/                       # MAF AIAgent 调用、Prompt、JSON 解析/修复、分析编排
    Services/                  # GitHub REST 客户端、网页元数据抓取
    Networking/                # HTTP/SOCKS5 代理校验、绕过逻辑、HttpClient 工厂
    Configuration/             # 数据路径、设置/提供商 JSON 存储（0600）
  Kumoa/                       # Avalonia 桌面应用
    Views/                     # MainWindow、SettingsWindow、LinkEditorWindow、ConfirmWindow
    ViewModels/                # MainViewModel、LinkItemViewModel、SettingsViewModel 等
    Services/                  # AppServices 组合根、LocalizationService
    Resources/                 # Strings.zh-CN.axaml / Strings.en-US.axaml
    Styles/                    # Theme.axaml（设计令牌）、Controls.axaml、Icons.axaml
    Assets/                    # 生成的 PNG/ICO/ICNS 图标
tests/
  Kumoa.Core.Tests/            # xUnit 测试（含可选在线集成测试）
samples/                       # Chromium / Firefox HTML 与 Chromium JSON 示例
scripts/
  generate_icons.py            # 使用 Pillow 生成图标
  build-macos-app.sh           # 构建 macOS .app 与 zip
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
  └─ ProxyHttpClientFactory（http/https/socks5，本地/局域网绕过）
```

- 后台分析在克隆的 `LinkRecord` 上执行，UI 线程只读取自身记录；每完成一个链接即通过 FreeSql 重新读取并刷新界面，避免跨线程数据竞争。
- 批量分析使用 `SemaphoreSlim(3, 3)` 限制并发，共用 `CancellationTokenSource` 取消。
- 标签按来源写入 `LinkTags(LinkId, TagId, Source)`，查询时去重合并，因此同一标签可同时来自 GitHub 与 LLM，而重新分析只清理 `llm` 来源。
- 软删除由 FreeSql `Aop.CommandBefore` 拦截：任何针对 `kumoa_link` / `kumoa_folder` 的 `DELETE` 都会被改写为带批次与时间戳的 `UPDATE`；`GlobalFilter` 使常规查询自动排除已删除行。归档（`IsArchived`）与删除是两套独立状态。

## 数据库与 FreeSql ORM

数据库访问全部通过 **FreeSql**（`IFreeSql`）完成，不再直接拼接 SQL 或使用 ADO.NET 进行业务读写：

- 实体位于 `src/Kumoa.Core/Storage/Entities.cs`，完整表结构与数据策略见 [`docs/DATABASE.md`](docs/DATABASE.md)：
  - `LinkEntity` → `kumoa_link`（书签字段、所属文件夹 `FolderId`、原始顺序 `SortOrder`、分析状态、GitHub 元数据、归档 `IsArchived`、软删除 `IsDeleted` / `DeletedAtUtc` / `DeletedBatchId`、活跃唯一键 `ActiveUrlKey`）
  - `FolderEntity` → `kumoa_folder`（`ParentId` 父子关系、`PathKey` 路径键、`ActivePathKey` 活跃唯一键、`SortOrder`、软删除字段）
  - `TagEntity` → `kumoa_tag`（标签字典，`NormalizedName` 唯一）
  - `LinkTagEntity` → `kumoa_link_tag`（链接-标签多对多及来源：`manual` / `imported` / `github` / `llm`）
  - `AnalysisHistoryEntity` → `kumoa_analysis_history`（LLM 分析历史：摘要、分类、标签 JSON、提供商、模型、成功/失败与错误）
  - `PageSnapshotEntity` → `kumoa_page_snapshot`（网页元数据快照历史）
  - `ImportSourceEntity` → `kumoa_import_source`（被追踪的收藏夹来源与上次导入清单）
  - `ImportRunEntity` → `kumoa_import_run`（每次导入的结果与差异 JSON）
- 表结构与索引由 FreeSql 特性声明，并在 `LinkRepository.InitializeAsync()` 中通过 `Orm.CodeFirst.SyncStructure(...)` 自动同步，无需手写 SQL 脚本。
- **唯一约束只在活跃数据上生效**：URL 与文件夹路径的唯一索引位于可空的 `ActiveUrlKey` / `ActivePathKey` 上；软删除时由 AOP 将其置空，因此回收站中的旧数据不会阻止重新创建相同 URL 或文件夹。
- **软删除 AOP**：`SoftDeleteAop` 订阅 `Orm.Aop.CommandBefore`，把 `DELETE FROM kumoa_link` / `DELETE FROM kumoa_folder` 改写为设置 `IsDeleted`、`DeletedAtUtc`、`DeletedBatchId` 的 `UPDATE`；仓库的每次写操作共享一个批次 ID，以便按批次整体恢复文件夹及其内容。`Orm.GlobalFilter` 注册 `soft_delete` 过滤器，常规查询/更新/删除自动排除回收站数据；回收站查询、恢复、彻底删除与压缩通过 `DisableGlobalFilter` 或显式 bypass 作用域操作。
- 归档、分析历史、网页快照、导入来源与导入记录均由 FreeSql 实体与 CodeFirst 管理；所有业务读写都通过 FreeSql 的 `Select` / `Insert` / `Update` / `Delete` API 完成，多步写入使用 `Orm.Ado.Transaction(...)` 事务。
- 写操作通过仓库内的 `SemaphoreSlim` 串行化，避免多个并发分析任务同时写入 SQLite 时出现 `database is locked`。
- 当前仍处于开发阶段，不保证与早期手写 SQLite 表结构的兼容性；数据库由 FreeSql CodeFirst 直接创建和演进，暂不提供额外迁移步骤，开发环境可随时删除 `kumoa.db` 重建。
- `LinkRepository.Orm` 暴露底层 `IFreeSql` 实例，后续新增实体或索引时可以直接复用其 CodeFirst 同步、事务与查询能力。

## 已知限制

- 仅支持 OpenAI 兼容的 **Chat Completions** 接口（不支持 Anthropic 原生协议或 Responses-only 端点）。
- 书签仅支持 HTTP(S) URL；`javascript:`、`place:`、`chrome://` 等会被跳过。
- 网页元数据抓取为尽力而为，遇到反爬、登录墙或超时会降级为只使用书签标题/描述/文件夹信息。
- 不直接读取浏览器正在使用的书签数据库文件，请使用浏览器导出的 HTML / JSON 备份。
- 应用未接入系统钥匙串；密钥保存在权限为 `0600` 的本地 JSON 文件中。
- 未实现跨设备同步；数据完全本地化。
- macOS 发布脚本使用 ad-hoc 签名，首次打开若被 Gatekeeper 拦截，可在“系统设置 → 隐私与安全性”中允许，或从源码 `dotnet run`。

## English summary

Kumoa is a local-first, AI-assisted bookmark manager built with .NET 10, C# 14 and Avalonia 12. It imports Chromium/Firefox bookmark exports (Netscape HTML plus Chromium/Firefox JSON backups), stores links and tag-source metadata in SQLite, summarises and tags links with Microsoft Agent Framework (`AIAgent` over configurable OpenAI-compatible Chat Completions endpoints), enriches GitHub repositories via the GitHub REST API (optional PAT), supports multiple model providers, and routes LLM, GitHub and page-fetch traffic through an optional HTTP/HTTPS/SOCKS5 proxy with a local/LAN bypass option. Settings, summaries and themes support live Chinese/English switching and System/Light/Dark appearance modes. See the Chinese sections above for configuration details, build commands and security notes.
