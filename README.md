# SigNote

[![License](https://img.shields.io/github/license/pengcunfu/SigNote?color=2f81f7)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%20x64-0078d4)](https://github.com/pengcunfu/SigNote/releases/latest)
[![.NET](https://img.shields.io/badge/.NET-10-512bd4)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Vue](https://img.shields.io/badge/Vue-3-42b883)](https://vuejs.org/)

参考 Typora 的 Windows 所见即所得 Markdown 笔记软件：把本地文件夹当作工作区，打开笔记即可直接排版写作，纯 `.md` 文件存储、不绑定私有格式。

[更新日志](CHANGELOG.md) · [架构说明](docs/architecture.md)

## 功能特性

### 所见即所得编辑器

- **实时渲染**：基于 Milkdown（ProseMirror）的 Markdown 编辑器，标题、强调、删除线、行内代码、引用、列表、任务列表、表格、分割线、链接、图片即写即渲染
- **代码块高亮**：highlight.js 按语言高亮代码块，右上角显示语言标识
- **源码模式**：`Ctrl+/` 在所见即所得与源码模式（CodeMirror 6）之间切换，内容互通
- **Typora 风格快捷键**：`Ctrl+1~6` 标题、`Ctrl+B/I/E`、`Ctrl+Shift+K` 代码块、`Ctrl+T` 表格等，完整列表见「帮助 → 快捷键一览」
- **查找替换**：`Ctrl+F` 高亮全部命中项，支持区分大小写、单条替换与全部替换
- **链接跳转**：`Ctrl + 点击` 打开外部链接，或跳转到工作区内的其他笔记

### 文件与工作区

- **本地文件夹即工作区**：打开任意文件夹，文件树展示其中的文件夹与 `.md / .markdown / .txt` 笔记（自动忽略 `.git`、`node_modules` 等隐藏目录）
- **文件管理**：新建笔记 / 文件夹、重命名、删除（移入应用内回收站，可恢复或永久删除）、在资源管理器中显示
- **多标签页**：同时打开多篇笔记，未保存 / 外部修改状态圆点提示，标签右键菜单
- **快速打开**：`Ctrl+P` 按文件名模糊匹配并打开笔记
- **文档大纲**：侧边栏按标题层级列出当前笔记大纲，点击跳转
- **全文搜索**：`Ctrl+Shift+F` 搜索工作区内全部笔记，结果按文件分组、点击定位
- **外部变更感知**：文件监听实时刷新文件树；正在编辑的文件被外部修改或删除时给出横幅提示，可选择重新加载、保留本地修改或重新创建
- **自动保存**：停止输入约 1 秒后写入磁盘，保留原编码与换行风格；保存前校验磁盘修改时间，发现冲突由用户决定覆盖或重新加载
- **会话恢复**：重启后恢复上次的工作区、标签页、激活笔记、侧边栏页签与主题
- **关联 `.md` 文件**：安装版默认勾选「关联 .md 文件」，双击 `.md` / `.markdown` 直接用 SigNote 打开，并出现在「打开方式」列表中

### 云端备份（可选，自托管服务端）

- **自带服务端**：`SigNote.Server/` 使用 ASP.NET Core + SQLite 开发，账号注册 / 登录（PBKDF2 密码哈希、Bearer 令牌），文件内容按 SHA-256 去重存储
- **管理后台**：服务端内置 `/admin` 管理页面，仅管理员可登录，可查看用户、备份空间、文件数与存储占用，新建用户、禁用 / 启用、重置密码、设置管理员、删除用户或空间，并实时开关注册；管理员账号由 `.env` 中的 `SIGNOTE_SERVER_ADMIN_USER` / `SIGNOTE_SERVER_ADMIN_PASSWORD` 预设（启动时自动创建或提升，密码同步为配置值），不再把首个注册账号自动设为管理员
- **一键云端备份**：服务器地址在 `.env` 中配置（`SIGNOTE_SYNC_SERVER_URL`，未设置时回退 `SIGNOTE_SERVER_URL`，均未设置时默认在线版服务 `https://notes.sigxor.cn`），客户端启动时自动读取；标题栏账号入口或状态栏可打开独立的登录 / 注册界面，登录后在「账号 → 个人信息」查看账号、备份空间与上次备份结果并退出登录；客户端在「设置 → 云端备份」中登录，点击「备份当前文件夹」即可自动创建并绑定备份空间；多台设备绑定同一空间即可互相同步工作区内的笔记与附件（忽略隐藏 / 忽略目录与超过 8 MB 的文件）
- **增量同步**：客户端按文件哈希对比，只上传变化的文件；服务端按空间版本号记录变更，客户端凭游标拉取新增 / 修改 / 删除
- **冲突保护**：同一文件在多台设备都被修改时，保留服务端版本，本地版本另存为「文件名 (冲突副本 时间).md」并在下一轮同步上传，不丢数据
- **自动 / 手动备份**：保存文档、新建 / 重命名 / 删除文件后自动备份（可在设置中关闭）；状态栏显示备份状态，点击即可立即备份

### 外观

- 浅色 / 深色主题（Typora 风格排版）
- 正文字号（`Ctrl+=` / `Ctrl+-` / `Ctrl+0`）、正文最大宽度、侧边栏宽度可调
- 状态栏实时显示字数、字符数、行数与保存状态

### AI 助手（自研 Agent）

- **内置 Agent**：窗口右侧集成 SigNote 自研 AI 助手，不依赖外部 `claude` 命令；在「设置 → AI 助手」中选择 DeepSeek、通义千问、智谱 GLM、Kimi、OpenAI、硅基流动或自定义 OpenAI 兼容接口，填写 Base URL、API Key、模型与温度即可使用，API Key 只保存在本机的 `ai.json`（也支持 `SIGNOTE_AI_API_KEY` / `SIGNOTE_AI_BASE_URL` / `SIGNOTE_AI_MODEL` 环境变量覆盖）
- **笔记工具**：Agent 可列出、读取、搜索、新建、追加、重命名工作区内的笔记，删除移入应用内回收站；所有路径都限制在当前工作区，修改已有笔记保留原编码与换行风格；自动携带当前打开的笔记作为上下文
- **对话体验**：流式回复与 Markdown 渲染（代码高亮、表格、链接点击外部打开）、工具调用过程可展开查看、随时停止回复、开始新对话、按工作区保存历史对话
- **开关与交互**：标题栏「AI 助手」按钮、状态栏 AI 按钮、「视图 → AI 助手」或 ``Ctrl+` `` 打开 / 收起；可拖动左边缘调整宽度并自动记忆；支持把左侧文件树中的文件拖进面板引用相对路径

### 自动更新

- **检查更新**：正式版启动约 3 秒后静默检查（可在「设置 → 更新」关闭），也可从「帮助 → 检查更新…」或设置中手动检查
- **安全下载**：更新清单 `latest.json` 托管在 GitHub Releases，下载独立 exe 后校验 SHA256 再安装
- **原地替换与回滚**：内嵌更新器备份旧 exe 后替换并重启；新版本 30 秒内未就绪或启动失败会自动回滚，设置中也可手动回滚到上一版本
- **本地联调**：设置环境变量 `SIGNOTE_UPDATE_MANIFEST` 指向本地 `latest.json` 即可测试更新流程

## 技术架构

| 层 | 技术 | 职责 |
|----|------|------|
| 宿主 `SigNote/` | .NET 10 + WPF 薄宿主 + WebView2 | 无边框窗口、WebView2 初始化、WebMessage JSON-RPC、`files.local` 本地图片服务 |
| 服务层 `SigNote.Core/` | .NET 10 类库 | 工作区登记、文件树与文件操作、文档读写（编码 / 换行 / 冲突检测）、全文搜索、AI 助手（模型客户端与笔记工具）、设置与会话持久化 |
| 界面 `webui/` | Vue 3 + Vite + TypeScript + Pinia | 所见即所得编辑器（Milkdown）、源码编辑器（CodeMirror 6）、文件树、标签页、搜索、大纲等 |
| 同步服务端 `SigNote.Server/` | ASP.NET Core + SQLite（`Microsoft.Data.Sqlite`） | 账号与令牌、同步空间、文件版本与冲突检测、按 SHA-256 存储文件内容 |
| 测试 `SigNote.Tests/` | xunit | 路径安全、编码、文档冲突、搜索、设置、同步协议与服务端等纯逻辑测试 |

宿主把 `webui/dist` 作为嵌入资源打进 exe，运行时解压到本地缓存并由 WebView2 虚拟主机加载；界面与服务层通过进程内 JSON-RPC 通信，无本地 HTTP 端口。

数据目录：`文档\FNSoftware\SigNote`（`settings.json` / `workspaces.json` / `session.json` / `window.json` / `sync.json` / `ai.json`），可用环境变量 `SIGNOTE_DATA_DIR` 覆盖。

## 同步服务端

同步功能需要自行部署 `SigNote.Server`（.NET 10 ASP.NET Core，单进程 + SQLite，无其它外部依赖），可发布为 Linux 单文件（约 1.8 MB，依赖服务器已安装的 ASP.NET Core Runtime 10.0）：

```bash
make publish-server                           # -> publish/server/linux-x64/SigNote.Server（单个可执行文件，约 1.8 MB）
make publish-server SERVER_RID=linux-arm64    # ARM64 服务器
make publish-server SERVER_RID=linux-musl-x64 # Alpine 等 musl 发行版
make publish-server ARGS="-SelfContained"     # 可选：内置运行时（约 50 MB，服务器无需安装 .NET）
```

服务器前置条件（框架依赖版）：安装 ASP.NET Core Runtime 10.0（包含 .NET 运行时），例如 Debian / Ubuntu：

```bash
sudo apt install aspnetcore-runtime-10.0
# 或者用官方脚本：
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --runtime aspnetcore --channel 10.0
```

部署到 Linux：

```bash
scp publish/server/linux-x64/SigNote.Server user@server:/opt/signote/
ssh user@server
chmod +x /opt/signote/SigNote.Server
/opt/signote/SigNote.Server --urls http://0.0.0.0:5180 --data /var/lib/signote
```

本地开发时也可直接 `make server`（默认 `http://localhost:5180`，数据目录 `./server-data`）。

服务端配置（`.env` 文件、环境变量或命令行参数；真实环境变量优先于 `.env`，启动时自动加载当前目录及向上若干级目录的 `.env`，也可用 `SIGNOTE_SERVER_ENV_FILE` 指定路径；示例见 `.env.example`）：

| 配置 | 说明 | 默认值 |
|------|------|--------|
| `--urls` / `ASPNETCORE_URLS` / `SIGNOTE_SERVER_URL` | 监听地址 | `http://localhost:5180` |
| `--data` / `SIGNOTE_SERVER_DATA` | 数据目录（`signote-server.db` 与 `blobs/`） | `./server-data` |
| `SIGNOTE_SERVER_ALLOW_REGISTRATION` | 是否开放注册（`0` / `false` 关闭；开启时仍可在管理后台实时开关） | 开启 |
| `SIGNOTE_SERVER_TOKEN_DAYS` | 登录令牌有效天数 | `30` |
| `SIGNOTE_SERVER_ADMIN_USER` / `SIGNOTE_SERVER_ADMIN_PASSWORD` | 预设管理员账号：启动时自动创建或提升为管理员并同步密码（密码变化会吊销该账号已有令牌） | 无 |
| `SIGNOTE_SERVER_ENV_FILE` | 指定 `.env` 文件路径 | 自动查找 `.env` |

部署后浏览器访问 `http://<服务器地址>:5180/admin` 进入管理后台，使用 `.env` 中预设的管理员账号登录（管理后台只允许管理员账号登录），即可管理多用户。注册的普通账号默认不是管理员，可在后台创建或提升；客户端在「设置 → 云端备份」中填写服务器地址、用户名与密码，登录后点击「备份当前文件夹」即可把文件夹备份到云端。对外部署时建议放在 HTTPS 反向代理之后。

## 开发

需要 .NET 10 SDK、Node.js 20+（推荐 24）。

```bash
make webui        # 构建 Vue 单页（webui/dist）
make build        # 构建前端与整个解决方案（Release）
make run          # 构建前端并以 Debug 启动宿主
make server       # 启动同步服务端（SigNote.Server）
make publish-server # 发布 Linux 单文件服务端 -> publish/server/linux-x64/（约 1.8 MB，需服务器装 ASP.NET Core Runtime 10）
make test         # 运行 xunit 单元测试
make verify       # 校验 VERSION / csproj / CHANGELOG 一致
make publish      # 单文件发布（框架依赖）
make package      # 便携 zip + 独立 exe + latest.json + NSIS 安装程序 -> publish/release/
make release      # verify 后打 v<VER> 标签并推送，触发 GitHub Actions 发布
```

调试环境变量：`SIGNOTE_DATA_DIR`（数据目录）、`SIGNOTE_WEBUI_URL`（指向 Vite dev server 加载界面）、`SIGNOTE_WEBUI_DEVTOOLS=1`（打开 DevTools）。

浏览器预览：在 `webui/` 执行 `npm run dev` 可在普通浏览器中查看界面（使用内置 Mock 后端）。

## 许可

[Apache-2.0](LICENSE)
