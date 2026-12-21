import { rpc } from './bridge/rpc'
import { getActiveController, type EditorCommand } from './editor/controller'
import { useAppStore } from './stores/app'
import { useSyncStore } from './stores/sync'
import { useTabsStore } from './stores/tabs'
import { useUiStore } from './stores/ui'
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
    title: '关于燧岚笔记',
    message: [
      `燧岚笔记（SuiLanNote）v${info?.version ?? '0.1.0'}`,
      '所见即所得的 Markdown 笔记软件，参考 Typora 的写作体验。',
      '',
      `数据目录：${info?.dataDir ?? ''}`,
    ].join('\n'),
    confirmText: '关闭',
  })
}

/** 立即同步当前工作区并弹出结果提示；下载或删除了本地文件时刷新文件树。 */
export async function syncNowWithToast(): Promise<void> {
  const sync = useSyncStore()
  const ui = useUiStore()
  const workspace = useWorkspaceStore()
  if (!sync.status.loggedIn || !sync.status.bound) {
    ui.settingsVisible = true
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
    ui.toast(parts.length ? `同步完成：${parts.join('，')}` : '同步完成，已是最新', 'success', 2600)
    if (summary.downloaded || summary.deletedLocal || summary.conflicts) {
      await workspace.refreshAll()
    }
  } catch (error) {
    ui.toast(`同步失败：${error instanceof Error ? error.message : String(error)}`, 'error', 3200)
  }
}
