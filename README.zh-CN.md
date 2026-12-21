# Kumoa

> Vibe Coding而成（DeepSeek V4.1 Flash 1214 / OpenCode / HITL）

[English](README.md) | 简体中文

**收藏夹，井井有条**

Kumoa 是一个基于 **.NET 10 / C# 14 / Avalonia 12** 的本地优先桌面书签管理器：导入浏览器收藏夹，用无限层级文件夹与标签整理链接，并可按需通过 Microsoft Agent Framework 使用任意 OpenAI 兼容模型生成摘要、标签与分类。

![Kumoa](docs/screenshots/main-light.png)

## 特性概览

- 导入 Netscape HTML、Chromium / Firefox / 通用 JSON 与 CSV 导出文件，支持文件夹层级、导入追踪、差异对比与撤销导入。
- 「添加链接」支持导入前加载网页 / GitHub 信息或 AI 分析预览；添加 / 导入后默认自动聚焦新链接（可在设置中关闭）。
- 链接同步源：可按用户名同步任意用户的 Star 列表或用户 / 组织仓库列表，也可解析 HelloGitHub、科技爱好者周刊与学习周刊仓库各期内容中的链接（可选择只看 GitHub 仓库，并可选择平铺 / 按年 / 按月 / 按期分类，默认按期每期一个虚拟子文件夹）；同步链接合并进入虚拟文件夹，已收藏的同 URL 链接会共享引用而不重复创建；同步链接暂存在独立区域且默认不合并，可浏览筛选后选择性合并，并为每个源设置手动或按间隔自动同步。
- **虚拟文件夹**：独立且带特殊标识的文件夹树，使用引用计数共享链接。现有普通收藏夹与标签可转换为虚拟文件夹；同步源合并的链接始终进入虚拟文件夹。外部收藏夹被删除时共享链接仍会保留，只有引用计数归零（每个虚拟文件夹成员自身至少保留 1 个引用）才移入回收站。仅出现在虚拟文件夹中的链接默认不计入书签库总数与默认 AI 分析，可在虚拟文件夹右键菜单中按需开启。
- 无限层级收藏夹、带来源追踪的标签、收藏、归档、回收站与手动拖拽排序。
- 可选 AI 分析：基于 Microsoft Agent Framework（`AIAgent`），支持多个 OpenAI 兼容端点、按模型配置温度 / 上下文预算 / 并发数，并提供分析历史与离线网页快照。
- GitHub 仓库信息增强（Star、Fork、语言、许可证、Topics、最新 Release / Tag / 提交、README）；遇到 DMCA（HTTP 451）自动跳过 LLM、添加 `DMCA` 标签并保留全部已有标签。
- 失效链接检测、离线阅读、完整备份与恢复、HTML / CSV / Markdown 导出、每日与手动快照、批量清理。
- 跨平台书签库同步：支持本地 / 已挂载文件夹或直接 Samba（SMB）共享文件夹，使用版本标志文件（同步版本 + 校验和）、自动三方合并与同步前安全快照。
- 链接清理（仅手动执行）：可按侧边栏分类或逐个收藏夹（含子文件夹）选择范围清理，快速清理展示规则异常列表，深度清理支持规则分类 / 关键词筛选与预览后应用，含移除追踪参数、GitHub 仓库子页面归并到主目录等。
- 支持 HTTP / HTTPS / SOCKS5 代理，提供统一总开关、三种代理优先级路由（全部走代理 / 优先代理回退直连 / 优先直连回退代理）及本地 / 局域网绕过；API Key、GitHub Token 与代理凭据使用 AES-256-GCM 加密保存。
- 主锁加密配置备份：导出全部杂项配置（AI 模型与密钥、GitHub、代理、文件夹 / Samba 同步等），导出时必须设置主密码，使用 PBKDF2-HMAC-SHA256 + AES-256-GCM 加密；导入时需要输入相同主密码解锁。
- 应用内标题栏工具条整合常用操作并适配原生窗口控制（macOS 左侧红绿灯，Windows / Linux 右侧最小化、最大化 / 关闭），支持拖动、双击最大化与 Windows Snap 分屏，可在设置中切换回系统原生窗口栏。
- 简洁的中文 / English 界面，支持跟随系统 / 浅色 / 深色主题。

## 文档

| | English | 简体中文 |
| --- | --- | --- |
| 使用与开发指南（功能、用法、构建、架构） | [docs/en/guide.md](docs/en/guide.md) | [docs/zh-CN/guide.md](docs/zh-CN/guide.md) |
| 数据库与数据策略 | [docs/en/database.md](docs/en/database.md) | [docs/zh-CN/database.md](docs/zh-CN/database.md) |

## 快速开始

需要 .NET 10 SDK。

```bash
dotnet restore
dotnet run --project src/Kumoa
```

构建自包含 macOS 应用包：

```bash
scripts/build-macos-app.sh
open dist/Kumoa.app
```

运行测试：

```bash
dotnet test tests/Kumoa.Core.Tests/Kumoa.Core.Tests.csproj
```

## 开源协议

Kumoa 以 **GNU General Public License v3.0（GPL-3.0-only）** 开源，完整协议文本见 [`LICENSE`](LICENSE)。

你可以自由使用、研究、修改和再分发 Kumoa；分发修改版本或衍生作品时，须继续以 GPL v3 开源并提供对应的完整源代码，且本软件不提供任何担保。
