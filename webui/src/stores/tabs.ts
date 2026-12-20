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
  const tabs = ref<Tab[]>([])
  const activeId = ref<string | null>(null)
  const timers = new Map<string, number>()
  let nextTabId = 1
  let jumpSeq = 0

  const activeTab = computed<Tab | null>(() => tabs.value.find((t) => t.id === activeId.value) ?? null)
  const hasTabs = computed(() => tabs.value.length > 0)

  function findByPath(path: string): Tab | undefined {
    return tabs.value.find((t) => t.path === path)
  }

  function find(id: string): Tab | undefined {
    return tabs.value.find((t) => t.id === id)
  }

  function applyStats(tab: Tab, content: string): void {
    const stats = computeStats(content)
    tab.wordCount = stats.words
    tab.charCount = stats.chars
    tab.lineCount = stats.lines
  }

  function makeTab(path: string, read: DocumentReadResult): Tab {
    const name = basename(path)
    const tab: Tab = {
      id: `tab-${nextTabId++}`,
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
    activate?: boolean
    line?: number
    column?: number
    query?: string
    mode?: EditorMode
  }

  async function openFile(path: string, options: OpenOptions = {}): Promise<Tab | null> {
    const workspace = useWorkspaceStore()
    const ui = useUiStore()
    const existing = findByPath(path)
    if (existing) {
      if (options.activate !== false) activeId.value = existing.id
      if (options.line !== undefined || options.query) {
        existing.jump = { query: options.query, line: options.line, column: options.column, seq: ++jumpSeq }
      }
      void workspace.revealPath(path)
      return existing
    }

    let read: DocumentReadResult
    try {
      read = await rpc.invoke('document.read', { path })
    } catch (error) {
      ui.toast(`无法打开文件：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    }

    const tab = makeTab(path, read)
    if (options.mode) tab.mode = options.mode
    tabs.value.push(tab)
    if (options.activate !== false) activeId.value = tab.id
    if (options.line !== undefined || options.query) {
      tab.jump = { query: options.query, line: options.line, column: options.column, seq: ++jumpSeq }
    }
    void workspace.revealPath(path)
    return tab
  }

  function activate(id: string): void {
    if (find(id)) activeId.value = id
  }

  function cycle(direction: 1 | -1): void {
    if (tabs.value.length < 2) return
    const index = tabs.value.findIndex((t) => t.id === activeId.value)
    const next = (index + direction + tabs.value.length) % tabs.value.length
    activeId.value = tabs.value[next].id
  }

  function removeTab(id: string): void {
    clearTimer(id)
    const index = tabs.value.findIndex((t) => t.id === id)
    if (index < 0) return
    tabs.value.splice(index, 1)
    if (activeId.value === id) {
      const neighbor = tabs.value[index] ?? tabs.value[index - 1] ?? null
      activeId.value = neighbor?.id ?? null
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

  async function closeAll(): Promise<void> {
    for (const tab of [...tabs.value]) {
      clearTimer(tab.id)
      tabs.value = tabs.value.filter((t) => t.id !== tab.id)
    }
    activeId.value = null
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

  /** 退出前把所有未保存的标签写盘（已删除的文件不自动重建）。 */
  async function flushAll(): Promise<void> {
    for (const tab of tabs.value) {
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
      const read = await rpc.invoke('document.read', { path: tab.path })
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

  async function checkExternalChanges(paths: string[], full: boolean): Promise<void> {
    const targets = tabs.value.filter((t) => full || paths.includes(t.path))
    for (const tab of targets) {
      if (tab.saving) continue
      let stat: { exists: boolean; mtimeMs: number }
      try {
        stat = await rpc.invoke('document.stat', { path: tab.path })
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

  function onRenamed(oldPath: string, newPath: string): void {
    for (const tab of tabs.value) {
      if (tab.path === oldPath) {
        tab.path = newPath
        tab.name = basename(newPath)
        tab.external = null
      } else if (tab.path.startsWith(oldPath + '/')) {
        tab.path = newPath + tab.path.slice(oldPath.length)
      }
    }
  }

  function onDeleted(path: string): void {
    for (const tab of tabs.value) {
      if (tab.path === path || tab.path.startsWith(path + '/')) {
        clearTimer(tab.id)
        tab.external = { kind: 'deleted', mtimeMs: 0 }
      }
    }
  }

  async function createNote(parent = ''): Promise<Tab | null> {
    const workspace = useWorkspaceStore()
    const path = await workspace.createNote(parent)
    if (!path) return null
    return openFile(path)
  }

  return {
    tabs,
    activeId,
    activeTab,
    hasTabs,
    openFile,
    activate,
    cycle,
    closeTab,
    closeActive,
    closeAll,
    saveTab,
    saveActive,
    flushAll,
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
