# AGENTS.md

给在本仓库工作的 AI 编码助手（Claude Code / Cursor / Codex 等）的说明。写代码前先读本页。

## 项目

**SigNote**：Windows 所见即所得 Markdown 笔记软件，参考 Typora。.NET 10 + WPF 薄宿主 + Vue 3 单页界面，主窗口由一个 WebView2 承载 SPA；进程内 WebMessage JSON-RPC 调用服务层，无本地 HTTP。解决方案是 `SigNote.slnx`。

- `SigNote/`：WPF 薄宿主（无边框窗口、WebView2 初始化、bridge、`files.local` 本地图片服务）。程序集 / 进程 / 产物名是 `SigNote`
- `SigNote.Core/`：服务层，可单测。模块按目录组织：`Workspaces`（工作区登记与最近列表）、`Files`（路径安全、文件树、新建 / 重命名 / 删除进回收站、编码检测、文件监听）、`Documents`（文档读写、换行 / 编码保留、外部修改冲突检测）、`Search`（全文搜索）、`Settings`（settings.json）、`Session`（会话与窗口状态）、`Sync`（同步客户端、同步配置 sync.json、冲突副本处理）、`Ai`（自研 AI 助手：ai.json 配置、OpenAI 兼容流式客户端、笔记工具执行器与 Agent 循环）、`Services/CoreServices`（静态服务定位器）
- `SigNote.Server/`：同步服务端，ASP.NET Core Minimal API + SQLite（`Microsoft.Data.Sqlite`），`Storage/ServerStore.cs` 负责账号、令牌、空间与同步逻辑，`Sync/` 放协议模型与路径校验
- `SigNote.Tests/`：xunit，引用 Core 与 Server；路径越界、名称校验、编码、EOL、保存冲突、搜索、设置归一化、同步协议与服务端等都有测试
- `webui/`：Vue 3 + Vite + TS + Pinia。`src/bridge/` 为 RPC 契约与传输；`src/editor/` 为编辑器内核（`milkdown.ts` 所见即所得、`source.ts` CodeMirror 6 源码模式、`controller.ts` 统一接口、`highlight.ts` 代码块高亮、`image.ts` 图片地址解析）；`src/stores/` 为 app / workspace / tabs / ui 状态；`src/components/` 为界面组件
- `scripts/`：`publish` / `package-release` / `upgrade` / `bump-version` / `installer.nsi` / `verify-version` / `generate-icon.py`

## 硬性约定

1. 前后端契约改动必须两处同步：`webui/src/bridge/contracts.ts` 与 `SigNote/WebShell/WebShellBridge.cs` 的 `DispatchAsync` switch（方法名、参数名、返回字段均按 camelCase 对应）。
2. Makefile 保持纯 ASCII（`LC_ALL=C grep -c '[^ -~	]' Makefile` 必须为 0）。
3. 版本与变更记录分开维护：`make bump-version` 只改根 `VERSION` 和 `SigNote/SigNote.csproj` 的版本字段，**不会动 `CHANGELOG.md`**。`CHANGELOG.md` 顶部条目由 AI 在提交前补写，写明本次用户可见的「新增 / 修复 / 变更」，禁止占位。`make verify` 校验三处一致，提交前必须通过。
4. 中文提交信息，不附加任何 AI 署名（不加 `Co-Authored-By` 等）。
5. 前端对后端的所有调用走 `@/bridge/rpc`，不要直接 `window.chrome.webview`。
6. 编辑器内核约定：
   - 所见即所得用 Milkdown 7（`@milkdown/kit`）。外部灌入 Markdown（重新加载 / 模式切换）必须用 `setMarkdown` 宏（`src/editor/milkdown.ts`），它会同步刷新基线；不要改回 `replaceAll`。
   - 源码模式（CodeMirror）的 keymap 必须保留 `{ key: 'Mod-/', run: () => true }` 排在 `defaultKeymap` 之前：Ctrl+/ 是全局「切换模式」快捷键，CodeMirror 自带的 `toggleComment` 会先把行包成 `<!-- -->`。
   - 编辑器控制器统一实现 `src/editor/controller.ts` 的 `EditorController` 接口，新增命令 / 查找能力时两种模式同步实现。
7. 文档读写走 `CoreServices.Documents`（编码 / 换行保留、原子写、基于 mtime 的冲突检测），不要绕过它直接 `File.WriteAllText` 写笔记。所有相对路径经 `WorkspaceFileService.ResolvePath` 做越界校验。
8. 删除文件 / 文件夹默认移入应用内回收站（`WorkspaceFileService.Delete` 的 `recycle=true`，实际存放在工作区 `.trash` 目录，可在界面中恢复或永久删除）；测试里传 `recycle=false` 直接删除。
9. 不要结束用户正在运行的 SigNote 进程：需要启动验证时用独立的 `SIGNOTE_DATA_DIR`（以及 `SIGNOTE_WEBVIEW2_USER_DATA_FOLDER`）另起实例，测完只关闭自己启动的那个。
10. 同步协议改动必须同时更新两端：`SigNote.Core/Sync/Models/SyncModels.cs`（客户端 DTO）与 `SigNote.Server/Sync/SyncModels.cs`（服务端 DTO），字段按 camelCase 对应；服务端路径必须过 `SyncPath.Validate`。同步写入工作区文件后由文件监听通知界面刷新。
11. 发版走 GitHub Releases：推送 `v*.*.*` 标签触发 `.github/workflows/release.yml`（校验 `VERSION` / csproj / `CHANGELOG.md`、构建 webui、跑测试、打包并 `gh release create`）。先提交版本与变更记录，再 `make release`。
12. 自动更新链路必须保持闭环：`scripts/package-release.ps1` 生成独立 exe、`.exe.sha256` 与 `latest.json`，`release.yml` 校验并上传 `latest.json`；客户端 `UpdateService` 从 `releases/latest/download/latest.json` 读取清单、校验 SHA256 后交给 `SigNote/Infrastructure/Updater.cs` 替换 exe 并看门狗回滚。`WebShellWindow` 启动成功后必须调用 `Updater.MarkReady()` 写 `.update_ok`，否则更新会被回滚。本地联调可用 `SIGNOTE_UPDATE_MANIFEST` 覆盖清单地址。
13. AI 助手为自研 Agent，不依赖外部 `claude` 命令：配置在本地 `ai.json`（`SIGNOTE_AI_API_KEY` / `SIGNOTE_AI_BASE_URL` / `SIGNOTE_AI_MODEL` 环境变量优先），对话历史按工作区存于 `AppData/ai-chats`；模型客户端走 OpenAI 兼容 `/chat/completions`（支持流式输出与 `tool_calls`）。Agent 工具只能操作当前工作区：路径必须过 `WorkspaceFileService.ResolvePath`，写笔记走 `DocumentService.Save`（保留编码 / 换行），删除走系统回收站；新增工具时同步更新 `AiToolExecutor` 的定义与实现，并补充 `AiTests` 的越界校验测试。

## 常用命令

```bash
make run         # 日常开发：启动 Vite dev server（npm run dev）+ Debug 启动宿主（开发模式，带 DEV 标记）
make server      # 启动同步服务端（默认 http://localhost:5180，数据目录 ./server-data）
make publish-server # 发布 Linux 单文件服务端 -> publish/server/<rid>/SigNote.Server（框架依赖，默认约 1.8 MB；ARGS="-SelfContained" 可内置运行时）
make test        # 单元测试（Release）
make verify      # 版本一致性校验
make publish     # 单文件发布（框架依赖）
make package     # 便携 zip + NSIS 安装程序 -> publish/release/
make release     # verify 后打 v<VER> 标签并推送，触发 GitHub Actions 发布
```

调试环境变量：`SIGNOTE_DATA_DIR`（数据目录）、`SIGNOTE_WEBUI_URL`（Vite dev server）、`SIGNOTE_WEBUI_DEVTOOLS=1`（DevTools）、`SIGNOTE_WEBVIEW2_USER_DATA_FOLDER`（WebView2 用户数据目录）、`SIGNOTE_AI_API_KEY` / `SIGNOTE_AI_BASE_URL` / `SIGNOTE_AI_MODEL`（覆盖 AI 助手模型配置，联调排障用）。

服务端环境变量：`SIGNOTE_SERVER_DATA`（数据目录，默认 `./server-data`）、`SIGNOTE_SERVER_URL`（监听地址，默认 `http://localhost:5180`）、`SIGNOTE_SERVER_ALLOW_REGISTRATION`（`0` 关闭注册）、`SIGNOTE_SERVER_TOKEN_DAYS`（令牌有效天数，默认 30）。
