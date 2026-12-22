# 架构说明

## 总览

```
┌────────────────────────────── SigNote.exe (WPF 薄宿主) ──────────────────────────────┐
│  WebShellWindow（无边框窗口）                                                        │
│   ├─ WebView2 ──► https://signote.local/index.html（webui/dist 嵌入资源解压目录）    │
│   ├─ WebShellBridge：WebMessage JSON-RPC  { id, method, params } ↔ { id, result }    │
│   ├─ WebResourceServer：https://files.local/get?workspaceId=&path=（本地图片）       │
│   └─ CoreServices（SigNote.Core 进程内服务）                                         │
│        Workspaces / Documents / Search / FileWatcher / Settings / Session            │
└──────────────────────────────────────────────────────────────────────────────────────┘
```

- 宿主不包含业务逻辑，只负责窗口、WebView2、原生对话框（选文件夹 / 选文件）、文件监听事件转发。
- 服务层全部为纯 .NET 类，可直接单元测试（`SigNote.Tests`）。
- 界面是单页 Vue 应用，通过 `src/bridge/rpc.ts` 调用宿主方法，通过 `rpc.on(...)` 接收事件。

## RPC 方法

| 分类 | 方法 | 说明 |
|------|------|------|
| app | `app.ready` / `app.info` | 版本、数据目录、开发模式、启动文件参数 |
| window | `window.minimize` / `toggleMaximize` / `close` / `drag` / `resize` | 无边框窗口控制 |
| workspace | `workspace.open` / `close` / `recent` / `removeRecent` / `pickFolder` | 工作区登记（`workspaces.json`） |
| files | `files.tree` / `listAll` / `create` / `rename` / `delete` / `reveal` / `search` | 文件树与文件管理 |
| document | `document.read` / `save` / `stat` / `pickFile` | 文档读写与冲突检测 |
| settings | `settings.get` / `settings.update` | 用户设置（`settings.json`） |
| session | `session.load` / `session.save` | 上次会话（`session.json`） |
| sync | `sync.status` / `login` / `register` / `logout` / `spaces` / `createSpace` / `bind` / `unbind` / `setAutoSync` / `now` | 云端备份账号、空间绑定与立即备份（`sync.json`） |
| update | `update.info` / `update.check` / `update.install` / `update.rollback` | 自动更新：当前版本 / 备份状态、检查清单、下载并替换重启、回滚 |
| 其它 | `shell.openExternal` / `log.error` | 打开外部链接、前端错误日志 |

宿主 → 界面事件：`files.changed`（文件监听防抖后的目录与路径列表）、`sync.status`（同步开始 / 完成 / 失败状态）、`update.progress`（更新下载进度）、`window.stateChanged`、`window.closeRequested`（关闭前让前端把待保存内容落盘）。

## 文档读写与冲突

- 读取：`DocumentService.Read` 检测编码（UTF-8 / UTF-8 BOM / UTF-16 LE·BE / GB18030）与换行（LF / CRLF / CR），对外统一返回 LF 内容，并带回原始编码、换行与修改时间 `mtimeMs`。
- 保存：`DocumentService.Save` 按原编码与换行写回（同目录临时文件 + 原子替换）。若磁盘文件 `mtime` 与界面持有的 `baseMtimeMs` 不一致（且内容不同）返回 `conflict=true`，界面弹出「保存冲突」横幅由用户选择覆盖或重新加载。
- 自动保存：界面在内容变化后防抖 900ms 调用 `document.save`（可在设置中关闭）。
- 外部变更：`FileWatcherService` 防抖 350ms 后抛出 `files.changed`；界面刷新文件树，并对打开的标签调用 `document.stat` 比对 `mtime`：未修改的标签静默重新加载，有未保存修改的标签显示「文件已在外部被修改」横幅。

## 编辑器

`src/editor/controller.ts` 定义统一的 `EditorController` 接口（读写 Markdown、格式命令、大纲、查找替换、销毁），两种模式分别实现：

### 所见即所得（`milkdown.ts`）

- 插件：`commonmark`、`gfm`（表格 / 任务列表 / 删除线）、`history`、`listener`、`clipboard`、`cursor`、`trailing`。
- 自定义插件：
  - `typoraKeymap`：`Mod-1~6` 标题、`Mod-0` 正文、`Mod-Shift-K` 代码块、`Mod-Shift-Q` 引用、`Mod-Shift-8/9` 列表、`Mod-Shift-X` 删除线、`Mod-T` 表格。
  - `imageNodeViewPlugin`：把 `image` 节点的相对路径经 `makeImageResolver` 解析为 `https://files.local/get?...`，Markdown 原文保持相对路径不变。
  - `linkClickPlugin`：`Ctrl + 点击` 链接回调到 `EditorPane.handleLinkClick`（外部链接走宿主打开，工作区内 `.md` 相对路径直接打开为标签）。
  - `codeHighlightPlugin`：对 `code_block` 节点用 highlight.js 计算令牌区间并打 `Decoration.inline`（`hljs-*` 类名），同时给 `pre` 加 `data-language` 用于显示语言标签。
  - `findPlugin`：按文本节点计算命中区间并渲染 `sl-find-match` / `sl-find-current` 装饰，支持下一个 / 上一个 / 跳转 / 替换当前 / 全部替换。
- 内容回写：`listenerCtx.markdownUpdated`（防抖 90ms）→ `tabs.updateContent` → 触发自动保存。外部灌入内容用 `setMarkdown` 宏并同步 `lastMarkdown`，避免刚重载就被标脏。

### 源码模式（`source.ts`）

- CodeMirror 6：行号、当前行高亮、历史、括号匹配、`markdown()` 语言（Markdown 语法高亮）、自定义查找装饰 StateField。
- `Mod-/` 必须被本编辑器 keymap 提前吞掉（返回 `true`），否则 `defaultKeymap` 的 `toggleComment` 会把行包成 HTML 注释；模式切换由全局快捷键完成。
- 大纲用逐行正则提取（跳过围栏代码块），格式命令以选区包裹 / 行前缀变换实现。

## 界面状态（Pinia）

- `stores/app.ts`：`AppInfo`、设置（主题 / 字号 / 行宽 / 侧边栏 / 自动保存 / 默认模式）与窗口最大化状态。
- `stores/workspace.ts`：当前工作区、最近列表、按目录缓存的文件树、展开集合、全部笔记列表（快速打开）、全文搜索状态、文件操作（新建 / 重命名 / 删除 / 刷新）。
- `stores/tabs.ts`：标签页（内容 / 已保存内容 / mtime / 编码 / 换行 / 模式 / 大纲 / 统计 / 外部变更 / 冲突）、打开 / 关闭 / 激活 / 保存 / 自动保存 / 重新加载 / 冲突解决 / 重命名与删除同步。
- `stores/ui.ts`：Toast、确认 / 输入对话框、右键菜单、快速打开与设置面板显隐、侧边栏页签。

## 本地图片服务

`WebResourceServer` 拦截 `https://files.local/*` 请求，仅响应 `/get?workspaceId=&path=`，按工作区根目录做路径越界校验（`WorkspaceFileService.ResolvePath`），支持 Range 与常见图片 / 媒体类型。界面中 Markdown 的图片地址保持原样（相对路径 / 网络地址），只在渲染层替换为 `files.local` 地址。

## 同步

```
SigNote.Core/Sync（SyncService / SyncClient / SyncScanner / SyncConfigStore）
        │  HTTP JSON + Bearer 令牌
        ▼
SigNote.Server（ASP.NET Core Minimal API + SQLite + blobs/ 内容寻址存储）
```

- **数据模型**：`users`（PBKDF2-SHA256 密码哈希，`is_admin` / `disabled` / `last_login_at`，注册账号一律为普通用户）、`tokens`（只存令牌 SHA-256，带过期时间，禁用或重置密码时吊销）、`spaces`（每个用户多个同步空间，`rev` 为空间版本号）、`files`（`space_id + path` 主键，记录 `hash / size / mtime_ms / rev / deleted` 墓碑）、`settings`（`allowRegistration` 等运行时设置）。文件内容按 SHA-256 内容寻址并按类型分开存储：文本（`.md` / `.txt` 等）同时写入 SQLite 的 `text_contents` 表与 `blobs/text/<前两位>/<hash>` 镜像目录（两份独立副本，读取时校验哈希并互相自愈），图片存 `blobs/images/`，其他附件存 `blobs/attachments/`；旧版混放在 `blobs/<前两位>/<hash>` 的内容在启动时按引用路径自动迁移到分类目录。删除用户 / 空间后回收未被引用的 blob 与文本副本。
- **管理后台**：服务端内嵌管理页面（`/admin`，`Admin/admin.html` 为嵌入资源），仅管理员可登录（`POST /api/admin/login` 对非管理员返回 403），登录后通过 `/api/admin/*` 管理多用户：总览统计（`overview`）、用户列表 / 搜索 / 创建 / 更新（禁用、管理员、重置密码）/ 删除、查看用户空间与空间文件、删除空间、注册开关（`settings`）。非管理员访问返回 403；不能禁用 / 删除自己，且至少保留一个可用管理员。管理员账号由 `.env` 预设（`DotEnv` 启动时加载 `.env`，真实环境变量优先）：`SIGNOTE_SERVER_ADMIN_USER` / `SIGNOTE_SERVER_ADMIN_PASSWORD` 会在启动时创建或提升管理员并同步密码。
- **自动实时同步**：登录后或打开文件夹时若未绑定空间，`SyncService.EnsureAutoBackupAsync` 优先复用云端已有空间（同名空间、唯一空间，或本地为空时文件最多的空间，新设备登录即可自动拉取云端数据），云端没有任何空间时才新建；保存 / 新建 / 重命名 / 删除后约 0.8 秒防抖自动同步，同时后台每 5 秒轮询一次拉取云端变更（`AutoSync` 可在设置中关闭）。
- **同步协议**：`POST /api/spaces/{id}/sync`，请求 `{ cursor, changes: [{ path, hash, mtimeMs, deleted, contentBase64? }] }`，响应 `{ cursor, files: [游标之后的全部变更（含内容）], conflicts, acceptedUploads, acceptedDeletes }`。
  - 服务端接受规则：新文件直接写入；服务端该文件的 `rev <= cursor`（客户端基于最新版本修改）时覆盖；`rev > cursor` 且内容不同视为并发修改，保留服务端版本并把服务端内容放进 `conflicts` 返回。
  - 删除：`rev <= cursor` 时写入墓碑并推进版本；服务端已有更新时忽略删除，客户端会在拉取阶段拿回服务端版本。服务端已删除但客户端仍上传该文件时以客户端为准恢复。
  - 客户端冲突处理：本地版本另存为同目录 `原名 (冲突副本 yyyyMMdd-HHmmss).md`，原路径写入服务端版本；随后再跑一轮把冲突副本上传，确保两台设备都能看到两份内容。
- **本地状态**：`sync.json` 保存服务器地址、账号、令牌、自动同步开关，以及每个工作区（`WorkspaceService` 的稳定 Id）对应的 `spaceId / cursor / files` 清单（相对路径 → SHA-256）。
- **扫描范围**：工作区内所有文件，跳过 `WorkspaceFileService.IsHiddenName` 命中的隐藏 / 忽略目录与文件、符号链接、临时文件及超过 8 MB 的文件。
- **自动同步（云端备份）**：`WebShellBridge` 在 `document.save` 成功以及 `files.create / rename / delete` 之后调用 `SyncService.ScheduleSync`（2.5 秒防抖）；打开工作区时也会触发。状态通过 `sync.status` 事件推送给界面；界面中统一称为「云端备份」，设置面板支持登录后一键创建并绑定备份空间。

## 自动更新

```
SigNote.Core/Updates/UpdateService
  GET https://github.com/pengcunfu/SigNote/releases/latest/download/latest.json
  → 比较版本 → 下载 SigNote-<ver>-win-x64.exe → SHA256 校验
SigNote/Infrastructure/UpdateManager
  → 启动 SigNote.exe --updater apply --newExe ... --pid ... --to <ver>
SigNote/Infrastructure/Updater
  → 等待主进程退出 → 备份 SigNote.exe.bak → 替换 exe → 启动新版 --updated-to <ver>
  → 看门狗 30s 等新版写入 .update_ok（WebShellWindow 初始化成功后 MarkReady）
  → 失败 / 超时自动回滚 .bak 并重启旧版；成功时更新卸载注册表 DisplayVersion
```

- 版本号单一来源：`SigNote/Infrastructure/VersionInfo.cs` 读取程序集 `FileVersion`（由 csproj 注入）。
- 更新清单地址可用 `SIGNOTE_UPDATE_MANIFEST` 覆盖（本地联调）；默认走 `github.com/.../releases/latest/download/` 静态地址，不调用 GitHub API。
- 发布产物由 `scripts/package-release.ps1` 生成独立 exe、`.exe.sha256` 与 `latest.json`，`release.yml` 校验后一并上传到 GitHub Release。

## 数据目录

`文档\FNSoftware\SigNote`（可用 `SIGNOTE_DATA_DIR` 覆盖）：

- `settings.json`：主题、字号、行宽、侧边栏宽度、自动保存、默认模式
- `workspaces.json`：当前工作区与最近打开的文件夹（最多 12 个）
- `session.json`：上次工作区、打开的标签、激活文件、侧边栏页签、编辑模式
- `window.json`：主窗口位置与尺寸
- `sync.json`：同步账号、令牌与各工作区的同步游标 / 文件清单
- `AppData\logs\`：宿主与桥接日志
