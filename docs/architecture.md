# 架构说明

## 总览

```
┌──────────────────────────── SuiLanNote.exe (WPF 薄宿主) ────────────────────────────┐
│  WebShellWindow（无边框窗口）                                                        │
│   ├─ WebView2 ──► https://suilannote.local/index.html（webui/dist 嵌入资源解压目录）  │
│   ├─ WebShellBridge：WebMessage JSON-RPC  { id, method, params } ↔ { id, result }   │
│   ├─ WebResourceServer：https://files.local/get?workspaceId=&path=（本地图片）        │
│   └─ CoreServices（SuiLanNote.Core 进程内服务）                                       │
│        Workspaces / Documents / Search / FileWatcher / Settings / Session            │
└──────────────────────────────────────────────────────────────────────────────────────┘
```

- 宿主不包含业务逻辑，只负责窗口、WebView2、原生对话框（选文件夹 / 选文件）、文件监听事件转发。
- 服务层全部为纯 .NET 类，可直接单元测试（`SuiLanNote.Tests`）。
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
| 其它 | `shell.openExternal` / `log.error` | 打开外部链接、前端错误日志 |

宿主 → 界面事件：`files.changed`（文件监听防抖后的目录与路径列表）、`window.stateChanged`、`window.closeRequested`（关闭前让前端把待保存内容落盘）。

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

## 数据目录

`文档\FNSoftware\SuiLanNote`（可用 `SUILANNOTE_DATA_DIR` 覆盖）：

- `settings.json`：主题、字号、行宽、侧边栏宽度、自动保存、默认模式
- `workspaces.json`：当前工作区与最近打开的文件夹（最多 12 个）
- `session.json`：上次工作区、打开的标签、激活文件、侧边栏页签、编辑模式
- `window.json`：主窗口位置与尺寸
- `AppData\logs\`：宿主与桥接日志
