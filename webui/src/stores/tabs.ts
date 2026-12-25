import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { DocumentReadResult, EditorMode } from '@/bridge/contracts'
import type { OutlineItem } from '@/editor/controller'
import { basename, stripExtension } from '@/utils/path'
import { computeStats } from '@/utils/text'
import { useAppStore } from './app'
import { useUiStore } from './ui'
import { useWorkspaceStore } from './workspace'

export interface ExternalChange {
  kind: 'changed' | 'deleted'
  mtimeMs: number
}

export interface JumpRequest {
  query?: string
  line?: number
  column?: number
  seq: number
}

export interface Tab {
  id: string
  /** 所属工作区 Id：不同工作区可以存在同名相对路径的文件 */
  workspaceId: string
  path: string
  name: string
  content: string
  savedContent: string
  mtimeMs: number
  size: number
  encoding: string
  eol: string
  loading: boolean
  loadError: string | null
  saving: boolean
  saveError: string | null
  mode: EditorMode
  external: ExternalChange | null
  conflict: boolean
  /** 自增后 EditorPane 把 content 重新灌进编辑器（重新加载 / 冲突解决后） */
  reloadToken: number
  outline: OutlineItem[]
  wordCount: number
  charCount: number
  lineCount: number
  jump: JumpRequest | null
  createdAt: number
}

const MTIME_TOLERANCE_MS = 5

export const useTabsStore = defineStore('tabs', () => {
  /** 全部工作区的标签页；界面只显示当前激活工作区的标签 */
  const allTabList = ref<Tab[]>([])
  /** workspaceId → 该工作区当前激活的标签 Id */
  const activeByWorkspace = ref<Record<string, string | null>>({})
  const timers = new Map<string, number>()
  let nextTabId = 1
  let jumpSeq = 0

  const allTabs = computed<Tab[]>(() => allTabList.value)
  const tabs = computed<Tab[]>(() => {
    const wsId = useWorkspaceStore().activeId
    return wsId ? allTabList.value.filter((t) => t.workspaceId === wsId) : []
  })
  const activeId = computed<string | null>(() => {
    const wsId = useWorkspaceStore().activeId
    return wsId ? (activeByWorkspace.value[wsId] ?? null) : null
  })
  const activeTab = computed<Tab | null>(
    () => tabs.value.find((t) => t.id === activeId.value) ?? null,
  )
  const hasTabs = computed(() => tabs.value.length > 0)

  function setActiveId(workspaceId: string, id: string | null): void {
    activeByWorkspace.value = { ...activeByWorkspace.value, [workspaceId]: id }
  }

  function activeIdFor(workspaceId: string): string | null {
    return activeByWorkspace.value[workspaceId] ?? null
  }

  function tabsOf(workspaceId: string): Tab[] {
    return allTabList.value.filter((t) => t.workspaceId === workspaceId)
  }

  function findByPath(path: string, workspaceId?: string): Tab | undefined {
    const wsId = workspaceId ?? useWorkspaceStore().activeId
    if (!wsId) return undefined
    return allTabList.value.find((t) => t.workspaceId === wsId && t.path === path)
  }

  function find(id: string): Tab | undefined {
    return allTabList.value.find((t) => t.id === id)
  }

  function applyStats(tab: Tab, content: string): void {
    const stats = computeStats(content)
    tab.wordCount = stats.words
    tab.charCount = stats.chars
    tab.lineCount = stats.lines
  }

  function makeTab(workspaceId: string, path: string, read: DocumentReadResult): Tab {
    const name = basename(path)
    const tab: Tab = {
      id: `tab-${nextTabId++}`,
      workspaceId,
      path,
      name,
      content: read.content,
      savedContent: read.content,
      mtimeMs: read.mtimeMs,
      size: read.size,
      encoding: read.encoding,
      eol: read.eol,
      loading: false,
      loadError: null,
      saving: false,
      saveError: null,
      mode: useAppStore().settings.defaultMode,
      external: null,
      conflict: false,
      reloadToken: 0,
      outline: [],
      wordCount: 0,
      charCount: 0,
      lineCount: 0,
      jump: null,
      createdAt: Date.now(),
    }
    applyStats(tab, tab.content)
    return tab
  }

  function clearTimer(id: string): void {
    const timer = timers.get(id)
    if (timer !== undefined) {
      window.clearTimeout(timer)
      timers.delete(id)
    }
  }

  interface OpenOptions {
    workspaceId?: string
    activate?: boolean
    line?: number
    column?: number
    query?: string
    mode?: EditorMode
  }

  async function openFile(path: string, options: OpenOptions = {}): Promise<Tab | null> {
    const workspace = useWorkspaceStore()
    const ui = useUiStore()
    const wsId = options.workspaceId ?? workspace.activeId
    if (!wsId) return null
    const existing = findByPath(path, wsId)
    if (existing) {
      if (options.activate !== false) setActiveId(wsId, existing.id)
      if (options.line !== undefined || options.query) {
        existing.jump = { query: options.query, line: options.line, column: options.column, seq: ++jumpSeq }
      }
      if (wsId === workspace.activeId) void workspace.revealPath(path)
      return existing
    }

    let read: DocumentReadResult
    try {
      read = await rpc.invoke('document.read', { workspaceId: wsId, path })
    } catch (error) {
      ui.toast(`无法打开文件：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    }

    const tab = makeTab(wsId, path, read)
    if (options.mode) tab.mode = options.mode
    allTabList.value.push(tab)
    if (options.activate !== false) setActiveId(wsId, tab.id)
    if (options.line !== undefined || options.query) {
      tab.jump = { query: options.query, line: options.line, column: options.column, seq: ++jumpSeq }
    }
    if (wsId === workspace.activeId) void workspace.revealPath(path)
    return tab
  }

  /** 激活某标签（自动切换到它所属工作区的激活标签，但不改变当前工作区）。 */
  function activate(id: string): void {
    const tab = find(id)
    if (tab) setActiveId(tab.workspaceId, id)
  }

  function cycle(direction: 1 | -1): void {
    const visible = tabs.value
    if (visible.length < 2) return
    const index = visible.findIndex((t) => t.id === activeId.value)
    const next = (index + direction + visible.length) % visible.length
    const target = visible[next]
    setActiveId(target.workspaceId, target.id)
  }

  function removeTab(id: string): void {
    clearTimer(id)
    const tab = find(id)
    if (!tab) return
    const wsId = tab.workspaceId
    const wsTabsBefore = tabsOf(wsId)
    const indexInWs = wsTabsBefore.findIndex((t) => t.id === id)
    const index = allTabList.value.findIndex((t) => t.id === id)
    if (index < 0) return
    allTabList.value.splice(index, 1)
    if (activeIdFor(wsId) === id) {
      const remaining = tabsOf(wsId)
      const neighbor = remaining[indexInWs] ?? remaining[indexInWs - 1] ?? null
      setActiveId(wsId, neighbor?.id ?? null)
    }
  }

  async function closeTab(id: string): Promise<boolean> {
    const tab = find(id)
    if (!tab) return true
    const app = useAppStore()
    const ui = useUiStore()
    clearTimer(id)
    if (tab.content !== tab.savedContent) {
      if (app.settings.autoSave && tab.external?.kind !== 'deleted') {
        const saved = await saveTab(id)
        if (!saved && tab.content !== tab.savedContent) {
          const ok = await ui.confirm({
            title: '关闭未保存的笔记？',
            message: `「${stripExtension(tab.name)}」的修改尚未保存，关闭后将丢失。`,
            confirmText: '放弃修改并关闭',
            danger: true,
          })
          if (!ok) return false
        }
      } else {
        const ok = await ui.confirm({
          title: '关闭未保存的笔记？',
          message: `「${stripExtension(tab.name)}」的修改尚未保存，关闭后将丢失。`,
          confirmText: '放弃修改并关闭',
          danger: true,
        })
        if (!ok) return false
      }
    }
    removeTab(id)
    return true
  }

  async function closeActive(): Promise<void> {
    if (activeId.value) await closeTab(activeId.value)
  }

  /** 关闭某工作区的全部标签（不弹确认；调用方负责先 flush）。 */
  async function closeAll(workspaceId?: string): Promise<void> {
    const wsId = workspaceId ?? useWorkspaceStore().activeId
    if (!wsId) return
    for (const tab of tabsOf(wsId)) clearTimer(tab.id)
    allTabList.value = allTabList.value.filter((t) => t.workspaceId !== wsId)
    setActiveId(wsId, null)
  }

  async function closeWorkspaceTabs(workspaceId: string): Promise<void> {
    await closeAll(workspaceId)
  }

  async function saveTab(id: string, force = false): Promise<boolean> {
    const tab = find(id)
    if (!tab || tab.loading) return false
    if (tab.saving) return false
    if (tab.content === tab.savedContent && !force && !tab.conflict) return true
    if (tab.external?.kind === 'deleted' && !force) return false

    const content = tab.content
    tab.saving = true
    tab.saveError = null
    try {
      const result = await rpc.invoke('document.save', {
        workspaceId: tab.workspaceId,
        path: tab.path,
        content,
        baseMtimeMs: tab.mtimeMs,
        eol: tab.eol,
        encoding: tab.encoding,
        force,
      })
      tab.saving = false
      if (result.conflict) {
        tab.conflict = true
        return false
      }
      tab.mtimeMs = result.mtimeMs
      tab.savedContent = content
      tab.size = content.length
      tab.conflict = false
      tab.external = null
      // 保存期间又有新输入：再排一次自动保存
      if (tab.content !== content) scheduleAutoSave(tab)
      return true
    } catch (error) {
      tab.saving = false
      tab.saveError = error instanceof Error ? error.message : String(error)
      return false
    }
  }

  async function saveActive(force = false): Promise<void> {
    if (activeId.value) await saveTab(activeId.value, force)
  }

  /** 退出前把所有工作区未保存的标签写盘（已删除的文件不自动重建）。 */
  async function flushAll(): Promise<void> {
    for (const tab of [...allTabList.value]) {
      clearTimer(tab.id)
      if (tab.content !== tab.savedContent && tab.external?.kind !== 'deleted') {
        await saveTab(tab.id, tab.conflict)
      }
    }
  }

  /** 关闭某工作区前把其中未保存的标签写盘。 */
  async function flushWorkspace(workspaceId: string): Promise<void> {
    for (const tab of tabsOf(workspaceId)) {
      clearTimer(tab.id)
      if (tab.content !== tab.savedContent && tab.external?.kind !== 'deleted') {
        await saveTab(tab.id, tab.conflict)
      }
    }
  }

  function scheduleAutoSave(tab: Tab): void {
    clearTimer(tab.id)
    const app = useAppStore()
    if (!app.settings.autoSave) return
    if (tab.external?.kind === 'deleted') return
    timers.set(
      tab.id,
      window.setTimeout(() => {
        timers.delete(tab.id)
        const current = find(tab.id)
        if (current && current.content !== current.savedContent && !current.conflict) {
          void saveTab(current.id)
        }
      }, 900),
    )
  }

  function updateContent(id: string, content: string): void {
    const tab = find(id)
    if (!tab) return
    if (tab.content === content) return
    tab.content = content
    applyStats(tab, content)
    if (tab.external?.kind === 'changed') {
      // 用户开始编辑后仍保留外部变更提示，由用户决定是否覆盖
    }
    scheduleAutoSave(tab)
  }

  function updateOutline(id: string, outline: OutlineItem[]): void {
    const tab = find(id)
    if (tab) tab.outline = outline
  }

  /** 把编辑器规范化后的内容同时记为「当前内容」与「已保存内容」，避免重载后立刻被标脏。 */
  function markClean(id: string, markdown: string): void {
    const tab = find(id)
    if (!tab) return
    clearTimer(id)
    tab.content = markdown
    tab.savedContent = markdown
    applyStats(tab, markdown)
  }

  function setMode(id: string, mode: EditorMode): void {
    const tab = find(id)
    if (tab) tab.mode = mode
  }

  function toggleMode(id?: string): void {
    const target = id ?? activeId.value
    if (!target) return
    const tab = find(target)
    if (tab) tab.mode = tab.mode === 'wysiwyg' ? 'source' : 'wysiwyg'
  }

  async function reloadTab(id: string): Promise<void> {
    const tab = find(id)
    if (!tab) return
    clearTimer(tab.id)
    try {
      const read = await rpc.invoke('document.read', { workspaceId: tab.workspaceId, path: tab.path })
      tab.content = read.content
      tab.savedContent = read.content
      tab.mtimeMs = read.mtimeMs
      tab.size = read.size
      tab.encoding = read.encoding
      tab.eol = read.eol
      tab.external = null
      tab.conflict = false
      tab.saveError = null
      tab.reloadToken++
      applyStats(tab, tab.content)
    } catch (error) {
      const message = error instanceof Error ? error.message : String(error)
      if (/不存在/.test(message)) {
        tab.external = { kind: 'deleted', mtimeMs: 0 }
      } else {
        tab.loadError = message
      }
    }
  }

  async function resolveConflict(id: string, choice: 'overwrite' | 'reload'): Promise<void> {
    const tab = find(id)
    if (!tab) return
    if (choice === 'reload') {
      await reloadTab(id)
      return
    }
    tab.conflict = false
    await saveTab(id, true)
  }

  async function resolveExternal(id: string, choice: 'reload' | 'keep' | 'recreate'): Promise<void> {
    const tab = find(id)
    if (!tab) return
    if (choice === 'reload') {
      await reloadTab(id)
    } else if (choice === 'keep') {
      // 以当前编辑器内容为准，强制覆盖磁盘
      tab.external = null
      await saveTab(id, true)
    } else if (choice === 'recreate') {
      tab.external = null
      await saveTab(id, true)
    }
  }

  async function checkExternalChanges(workspaceId: string, paths: string[], full: boolean): Promise<void> {
    const targets = tabsOf(workspaceId).filter((t) => full || paths.includes(t.path))
    for (const tab of targets) {
      if (tab.saving) continue
      let stat: { exists: boolean; mtimeMs: number }
      try {
        stat = await rpc.invoke('document.stat', { workspaceId: tab.workspaceId, path: tab.path })
      } catch {
        continue
      }
      if (!stat.exists) {
        if (tab.external?.kind !== 'deleted') {
          clearTimer(tab.id)
          tab.external = { kind: 'deleted', mtimeMs: 0 }
        }
        continue
      }
      if (Math.abs(stat.mtimeMs - tab.mtimeMs) <= MTIME_TOLERANCE_MS) continue
      if (tab.external?.kind === 'deleted') tab.external = null
      if (tab.content === tab.savedContent) {
        await reloadTab(tab.id)
      } else if (tab.external?.kind !== 'changed' || tab.external.mtimeMs !== stat.mtimeMs) {
        clearTimer(tab.id)
        tab.external = { kind: 'changed', mtimeMs: stat.mtimeMs }
      }
    }
  }

  function onRenamed(workspaceId: string, oldPath: string, newPath: string): void {
    for (const tab of tabsOf(workspaceId)) {
      if (tab.path === oldPath) {
        tab.path = newPath
        tab.name = basename(newPath)
        tab.external = null
      } else if (tab.path.startsWith(oldPath + '/')) {
        tab.path = newPath + tab.path.slice(oldPath.length)
      }
    }
  }

  function onDeleted(workspaceId: string, path: string): void {
    for (const tab of tabsOf(workspaceId)) {
      if (tab.path === path || tab.path.startsWith(path + '/')) {
        clearTimer(tab.id)
        tab.external = { kind: 'deleted', mtimeMs: 0 }
      }
    }
  }

  async function createNote(parent = ''): Promise<Tab | null> {
    const workspace = useWorkspaceStore()
    const wsId = workspace.activeId
    const path = await workspace.createNote(parent)
    if (!path || !wsId) return null
    return openFile(path, { workspaceId: wsId })
  }

  return {
    tabs,
    allTabs,
    activeId,
    activeByWorkspace,
    activeTab,
    hasTabs,
    openFile,
    activate,
    activeIdFor,
    tabsOf,
    cycle,
    closeTab,
    closeActive,
    closeAll,
    closeWorkspaceTabs,
    saveTab,
    saveActive,
    flushAll,
    flushWorkspace,
    updateContent,
    updateOutline,
    markClean,
    setMode,
    toggleMode,
    reloadTab,
    resolveConflict,
    resolveExternal,
    checkExternalChanges,
    onRenamed,
    onDeleted,
    createNote,
    findByPath,
  }
})
