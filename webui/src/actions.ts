import { rpc } from './bridge/rpc'
import { getActiveController, type EditorCommand } from './editor/controller'
import { useAppStore } from './stores/app'
import { useSyncStore } from './stores/sync'
import { useTabsStore } from './stores/tabs'
import { useUiStore } from './stores/ui'
import { useUpdateStore } from './stores/update'
import { useWorkspaceStore } from './stores/workspace'
import { isMarkdownPath } from './utils/path'

/** 菜单与快捷键共用的界面动作。 */

/** 选择外部文件并导入到当前工作区（没有工作区时先引导新建一个）。 */
export async function importFilesDialog(): Promise<void> {
  const workspace = useWorkspaceStore()
  const tabs = useTabsStore()
  const ui = useUiStore()
  if (!workspace.activeId) {
    const created = await workspace.createWorkspaceInteractive()
    if (!created) return
  }
  const result = await rpc.invoke(
    'document.pickFiles',
    { title: '导入文件到当前工作区' },
    { timeoutMs: 0 },
  )
  if (!result.paths?.length) return
  const wsId = workspace.activeId
  if (!wsId) return
  const imported = await workspace.importFiles(result.paths)
  if (imported.length === 0) return
  for (const path of imported) {
    if (isMarkdownPath(path)) await tabs.openFile(path, { workspaceId: wsId })
  }
  ui.toast(
    imported.length > 1 ? `已导入 ${imported.length} 个文件` : '已导入文件',
    'success',
    2200,
  )
}

/**
 * 打开外部文件（文件关联 / 命令行启动）：
 * 如果文件已经在某个工作区内则直接打开；否则复制导入到当前工作区（没有则新建「我的笔记」）。
 */
export async function openFileByPath(fullPath: string): Promise<void> {
  const workspace = useWorkspaceStore()
  const tabs = useTabsStore()
  const normalized = fullPath.replace(/\\/g, '/')
  const lower = normalized.toLowerCase()

  let match: { id: string; path: string } | null = null
  for (const item of workspace.recent) {
    const prefix = item.path.replace(/\\/g, '/').replace(/\/+$/, '') + '/'
    if (lower.startsWith(prefix.toLowerCase()) && (!match || prefix.length > match.path.length)) {
      match = { id: item.id, path: prefix }
    }
  }
  if (match) {
    if (workspace.activeId !== match.id) {
      const ws = await workspace.activateWorkspace(match.id)
      if (!ws) return
    }
    await tabs.openFile(normalized.slice(match.path.length), { workspaceId: match.id })
    return
  }

  if (!workspace.activeId) {
    const existing = workspace.recent.find((w) => w.name === '我的笔记')
    if (existing) {
      const ws = await workspace.activateWorkspace(existing.id)
      if (!ws) return
    } else {
      const created = await workspace.createWorkspace('我的笔记')
      if (!created) return
    }
  }
  const wsId = workspace.activeId
  if (!wsId) return
  const imported = await workspace.importFiles([fullPath])
  if (imported.length > 0) await tabs.openFile(imported[0], { workspaceId: wsId })
}

export async function createWorkspaceDialog(): Promise<void> {
  await useWorkspaceStore().createWorkspaceInteractive()
}

export async function importFolderDialog(): Promise<void> {
  await useWorkspaceStore().importFolderAsWorkspace()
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

export function toggleAi(): void {
  useUiStore().toggleAi()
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
  useUiStore().shortcutsVisible = true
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
