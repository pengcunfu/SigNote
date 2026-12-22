import { rpc } from './bridge/rpc'
import { getActiveController, type EditorCommand } from './editor/controller'
import { useAppStore } from './stores/app'
import { useSyncStore } from './stores/sync'
import { useTabsStore } from './stores/tabs'
import { useUiStore } from './stores/ui'
import { useUpdateStore } from './stores/update'
import { useWorkspaceStore } from './stores/workspace'

/** 菜单与快捷键共用的界面动作。 */

export async function openFileDialog(): Promise<void> {
  const result = await rpc.invoke('document.pickFile', { title: '打开笔记' }, { timeoutMs: 0 })
  if (!result.path) return
  await openFileByPath(result.path)
}

/** 打开任意绝对路径的笔记：在当前工作区内直接打开，否则把所在文件夹打开为工作区。 */
export async function openFileByPath(fullPath: string): Promise<void> {
  const workspace = useWorkspaceStore()
  const tabs = useTabsStore()
  const normalized = fullPath.replace(/\\/g, '/')
  const current = workspace.workspace
  if (current) {
    const prefix = current.path.replace(/\\/g, '/').replace(/\/+$/, '') + '/'
    if (normalized.toLowerCase().startsWith(prefix.toLowerCase())) {
      await tabs.openFile(normalized.slice(prefix.length))
      return
    }
  }
  const slash = normalized.lastIndexOf('/')
  if (slash <= 0) return
  const ws = await workspace.openWorkspace(normalized.slice(0, slash))
  if (ws) await tabs.openFile(normalized.slice(slash + 1))
}

export async function openFolderDialog(): Promise<void> {
  await useWorkspaceStore().pickAndOpenFolder()
}

export function runEditorCommand(command: EditorCommand): void {
  getActiveController()?.run(command)
}

export function openFind(): void {
  getActiveController()?.openFind()
}

export function openSearchPanel(): void {
  const app = useAppStore()
  const ui = useUiStore()
  if (!app.settings.sidebarVisible) void app.updateSettings({ sidebarVisible: true })
  ui.searchFocusTick++
}

export function toggleSidebar(): void {
  const app = useAppStore()
  void app.updateSettings({ sidebarVisible: !app.settings.sidebarVisible })
}

export function adjustFontSize(delta: number): void {
  const app = useAppStore()
  const next = delta === 0 ? 16 : Math.min(32, Math.max(12, app.settings.fontSize + delta))
  if (next !== app.settings.fontSize) void app.updateSettings({ fontSize: next })
}

export async function insertLinkPrompt(): Promise<void> {
  const ui = useUiStore()
  const controller = getActiveController()
  if (!controller) return
  const href = await ui.prompt({
    title: '插入链接',
    message: '有选中文本时把选中内容变成链接，否则插入新链接。',
    placeholder: 'https://example.com 或 其他笔记.md',
    confirmText: '确定',
  })
  if (!href) return
  controller.insertLink(href.trim(), '链接文本')
  controller.focusEditor()
}

export async function insertImagePrompt(): Promise<void> {
  const ui = useUiStore()
  const controller = getActiveController()
  if (!controller) return
  const src = await ui.prompt({
    title: '插入图片',
    message: '支持相对当前笔记的路径（如 assets/pic.png）或网络地址。',
    placeholder: 'assets/pic.png',
    confirmText: '插入',
  })
  if (!src) return
  controller.insertImage(src.trim(), '图片')
  controller.focusEditor()
}

export async function requestCloseWindow(): Promise<void> {
  const tabs = useTabsStore()
  await tabs.flushAll()
  await rpc.invoke('window.close', { force: true })
}

export function showShortcuts(): void {
  void useUiStore().alert({
    title: '快捷键',
    message: [
      '文件    Ctrl+N 新建笔记 · Ctrl+O 打开文件 · Ctrl+Shift+O 打开文件夹 · Ctrl+S 保存',
      '        Ctrl+W 关闭标签 · Ctrl+Tab 切换标签 · Ctrl+P 快速打开',
      '编辑    Ctrl+Z 撤销 · Ctrl+Shift+Z 重做 · Ctrl+F 查找替换 · Ctrl+Shift+F 文件夹搜索',
      '格式    Ctrl+B 加粗 · Ctrl+I 斜体 · Ctrl+E 行内代码 · Ctrl+Shift+X 删除线 · Ctrl+K 链接',
      '段落    Ctrl+1~6 标题 · Ctrl+0 正文 · Ctrl+Shift+Q 引用 · Ctrl+Shift+K 代码块',
      '        Ctrl+Shift+8 无序列表 · Ctrl+Shift+9 有序列表 · Ctrl+T 表格',
      '视图    Ctrl+/ 源码模式 · Ctrl+Shift+L 侧边栏 · Ctrl+= / Ctrl+- 字号 · Ctrl+0 重置字号',
      '',
      '提示：按住 Ctrl 点击编辑器中的链接可打开外部链接或跳转到其他笔记。',
    ].join('\n'),
    confirmText: '知道了',
  })
}

export function showAbout(): void {
  const app = useAppStore()
  const info = app.info
  void useUiStore().alert({
    title: '关于 SigNote',
    message: [
      `SigNote v${info?.version ?? '0.0.0'}`,
      '所见即所得的 Markdown 笔记软件，参考 Typora 的写作体验。',
      '',
      `数据目录：${info?.dataDir ?? ''}`,
    ].join('\n'),
    confirmText: '关闭',
  })
}

function updateErrorText(error: unknown): string {
  return error instanceof Error ? error.message : String(error)
}

/** 启动时提示上次更新 / 回滚的结果（由更新器重启参数传入）。 */
export function showStartupNotice(): void {
  const app = useAppStore()
  const info = app.info
  const ui = useUiStore()
  if (!info) return
  if (info.rolledBackFrom) {
    ui.toast(
      `更新到 v${info.rolledBackFrom} 失败，已回滚到 v${info.rolledBackTo ?? info.version}`,
      'error',
      5000,
    )
  } else if (info.manualRollback) {
    ui.toast(`已回滚到上一版本 v${info.version}`, 'info', 4000)
  } else if (info.updatedTo) {
    ui.toast(`已更新到 v${info.updatedTo}`, 'success', 4000)
  }
}

async function promptAndInstall(version: string | null | undefined): Promise<void> {
  const update = useUpdateStore()
  const ui = useUiStore()
  try {
    await update.install(version ?? undefined)
  } catch (error) {
    await ui.alert({ title: '安装更新失败', message: updateErrorText(error), confirmText: '知道了' })
  }
}

/** 帮助菜单 / 设置里的「检查更新」：交互式检查，有更新则确认后安装。 */
export async function checkForUpdatesInteractive(): Promise<void> {
  const update = useUpdateStore()
  const ui = useUiStore()
  try {
    const result = await update.check()
    if (!result) return
    if (!result.available || !result.version) {
      ui.toast(`当前已是最新版本 v${result.currentVersion}`, 'success', 2600)
      return
    }
    const ok = await ui.confirm({
      title: '发现新版本',
      message: `当前版本 v${result.currentVersion}，最新版本 v${result.version}。\n是否立即下载并安装？更新完成后应用会自动重启。`,
      confirmText: '下载并安装',
    })
    if (ok) await promptAndInstall(result.version)
  } catch (error) {
    await ui.alert({ title: '检查更新失败', message: updateErrorText(error), confirmText: '知道了' })
  }
}

/** 启动时静默检查更新：出错或已最新都不打扰用户，有新版本才询问。 */
export async function autoCheckForUpdates(): Promise<void> {
  const update = useUpdateStore()
  const ui = useUiStore()
  try {
    const result = await update.check({ silent: true })
    if (!result?.available || !result.version) return
    const ok = await ui.confirm({
      title: '发现新版本',
      message: `当前版本 v${result.currentVersion}，最新版本 v${result.version}。\n是否立即下载并安装？更新完成后应用会自动重启。`,
      confirmText: '下载并安装',
    })
    if (ok) await promptAndInstall(result.version)
  } catch {
    // 启动静默检查失败不打扰用户
  }
}

/** 打开登录界面。 */
export function openAuthDialog(): void {
  const ui = useUiStore()
  ui.profileVisible = false
  ui.authVisible = true
}

/** 打开个人信息页面；未登录时改为打开登录界面。 */
export function openProfileDialog(): void {
  const ui = useUiStore()
  const sync = useSyncStore()
  if (!sync.status.loggedIn) {
    openAuthDialog()
    return
  }
  ui.authVisible = false
  ui.profileVisible = true
}

/** 确认后退出登录。 */
export async function logoutAccount(): Promise<void> {
  const ui = useUiStore()
  const sync = useSyncStore()
  const ok = await ui.confirm({
    title: '退出登录',
    message: '退出后云端备份将停止，本地笔记不受影响。确定要退出登录吗？',
    confirmText: '退出登录',
    danger: true,
  })
  if (!ok) return
  try {
    await sync.logout()
    ui.profileVisible = false
    ui.toast('已退出登录', 'success')
  } catch (error) {
    ui.toast(`退出登录失败：${error instanceof Error ? error.message : String(error)}`, 'error', 3200)
  }
}

/** 立即同步当前工作区并弹出结果提示；下载或删除了本地文件时刷新文件树。 */
export async function syncNowWithToast(): Promise<void> {
  const sync = useSyncStore()
  const ui = useUiStore()
  const workspace = useWorkspaceStore()
  if (!sync.status.loggedIn) {
    openAuthDialog()
    return
  }
  if (!sync.status.bound) {
    openProfileDialog()
    return
  }
  try {
    const summary = await sync.syncNow()
    const parts: string[] = []
    if (summary.uploaded) parts.push(`上传 ${summary.uploaded}`)
    if (summary.downloaded) parts.push(`下载 ${summary.downloaded}`)
    if (summary.deletedLocal) parts.push(`本地删除 ${summary.deletedLocal}`)
    if (summary.deletedRemote) parts.push(`远端删除 ${summary.deletedRemote}`)
    if (summary.conflicts) parts.push(`冲突 ${summary.conflicts}`)
    ui.toast(parts.length ? `备份完成：${parts.join('，')}` : '备份完成，已是最新', 'success', 2600)
    if (summary.downloaded || summary.deletedLocal || summary.conflicts) {
      await workspace.refreshAll()
    }
  } catch (error) {
    ui.toast(`备份失败：${error instanceof Error ? error.message : String(error)}`, 'error', 3200)
  }
}
