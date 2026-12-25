import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { FileEntry, FilesChangedEvent, SearchResult, Workspace } from '@/bridge/contracts'
import { dirname, stripExtension } from '@/utils/path'
import { useUiStore } from './ui'
import { useTabsStore } from './tabs'

interface WorkspaceState {
  tree: Record<string, FileEntry[]>
  expanded: Set<string>
  allFiles: string[]
  searchQuery: string
  searchCaseSensitive: boolean
  searchResult: SearchResult | null
  searching: boolean
  loaded: boolean
  searchSeq: number
}

function createState(): WorkspaceState {
  return {
    tree: {},
    expanded: new Set(['']),
    allFiles: [],
    searchQuery: '',
    searchCaseSensitive: false,
    searchResult: null,
    searching: false,
    loaded: false,
    searchSeq: 0,
  }
}

export const useWorkspaceStore = defineStore('workspace', () => {
  /** 已登记的全部工作区（按最近使用排序） */
  const workspaces = ref<Workspace[]>([])
  const activeId = ref<string | null>(null)
  const backendCurrentId = ref<string | null>(null)
  /** 每个工作区独立的文件树、展开状态、快速打开列表与搜索状态 */
  const states = ref<Record<string, WorkspaceState>>({})
  const loading = ref(false)
  const emptyExpanded = new Set<string>([''])

  const workspace = computed<Workspace | null>(
    () => workspaces.value.find((w) => w.id === activeId.value) ?? null,
  )
  const recent = computed<Workspace[]>(() => workspaces.value)
  const activeState = computed<WorkspaceState | null>(() =>
    activeId.value ? (states.value[activeId.value] ?? null) : null,
  )

  const tree = computed<Record<string, FileEntry[]>>(() => activeState.value?.tree ?? {})
  const expanded = computed<Set<string>>(() => activeState.value?.expanded ?? emptyExpanded)
  const allFiles = computed<string[]>(() => activeState.value?.allFiles ?? [])
  const searchQuery = computed(() => activeState.value?.searchQuery ?? '')
  const searchCaseSensitive = computed(() => activeState.value?.searchCaseSensitive ?? false)
  const searchResult = computed<SearchResult | null>(() => activeState.value?.searchResult ?? null)
  const searching = computed(() => activeState.value?.searching ?? false)
  const rootEntries = computed<FileEntry[]>(() => tree.value[''] ?? [])

  function ensureState(id: string): WorkspaceState {
    let state = states.value[id]
    if (!state) {
      state = createState()
      states.value[id] = state
    }
    return state
  }

  async function loadRecent(): Promise<void> {
    try {
      const result = await rpc.invoke('workspace.recent')
      workspaces.value = result.items
      backendCurrentId.value = result.currentId ?? null
      if (activeId.value && !result.items.some((w) => w.id === activeId.value)) {
        activeId.value = null
      }
    } catch {
      workspaces.value = []
      backendCurrentId.value = null
    }
  }

  async function refreshDir(dir: string, workspaceId: string | null = activeId.value): Promise<void> {
    if (!workspaceId) return
    const state = ensureState(workspaceId)
    try {
      const result = await rpc.invoke('files.tree', { workspaceId, dir })
      state.tree = { ...state.tree, [dir]: result.entries }
    } catch {
      // 目录可能刚被删除
      const next = { ...state.tree }
      delete next[dir]
      state.tree = next
    }
  }

  async function loadAllFiles(workspaceId: string | null = activeId.value): Promise<void> {
    if (!workspaceId) return
    const state = ensureState(workspaceId)
    try {
      const result = await rpc.invoke('files.listAll', { workspaceId })
      state.allFiles = result.files
    } catch {
      state.allFiles = []
    }
  }

  async function refreshAll(workspaceId: string | null = activeId.value): Promise<void> {
    if (!workspaceId) return
    const state = ensureState(workspaceId)
    const dirs = new Set<string>(['', ...state.expanded])
    await Promise.all([...dirs].map((dir) => refreshDir(dir, workspaceId)))
    await loadAllFiles(workspaceId)
  }

  /** 加载（或刷新）某工作区的文件树；后台工作区只保留状态，不切换当前工作区。 */
  async function ensureLoaded(workspaceId: string): Promise<void> {
    const state = ensureState(workspaceId)
    if (state.loaded) {
      await refreshAll(workspaceId)
      return
    }
    state.loaded = true
    await refreshAll(workspaceId)
  }

  async function openWorkspace(path: string): Promise<Workspace | null> {
    const ui = useUiStore()
    loading.value = true
    try {
      const ws = await rpc.invoke('workspace.open', { path })
      activeId.value = ws.id
      await loadRecent()
      await ensureLoaded(ws.id)
      return ws
    } catch (error) {
      ui.toast(`无法打开工作区：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    } finally {
      loading.value = false
    }
  }

  async function activateWorkspace(id: string): Promise<Workspace | null> {
    if (!id) return null
    if (activeId.value === id && states.value[id]?.loaded) return workspace.value
    const ui = useUiStore()
    loading.value = true
    try {
      const ws = await rpc.invoke('workspace.activate', { id })
      activeId.value = ws.id
      await loadRecent()
      await ensureLoaded(ws.id)
      return ws
    } catch (error) {
      ui.toast(`无法切换工作区：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    } finally {
      loading.value = false
    }
  }

  async function activateCreated(ws: Workspace): Promise<Workspace> {
    activeId.value = ws.id
    await loadRecent()
    await ensureLoaded(ws.id)
    return ws
  }

  async function createWorkspace(name: string): Promise<Workspace | null> {
    const ui = useUiStore()
    const trimmed = name.trim()
    if (!trimmed) {
      ui.toast('工作区名称不能为空', 'error')
      return null
    }
    loading.value = true
    try {
      const ws = await rpc.invoke('workspace.create', { name: trimmed })
      return await activateCreated(ws)
    } catch (error) {
      ui.toast(`新建工作区失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    } finally {
      loading.value = false
    }
  }

  async function createWorkspaceInteractive(): Promise<Workspace | null> {
    const ui = useUiStore()
    const name = await ui.prompt({
      title: '新建工作区',
      message: '工作区会创建在应用数据目录下，笔记自动参与云端备份，避免误删或移动。',
      value: '我的笔记',
      placeholder: '例如：Java、Python',
      confirmText: '创建',
    })
    if (name === null) return null
    return createWorkspace(name)
  }

  async function importFolderAsWorkspace(): Promise<Workspace | null> {
    const ui = useUiStore()
    const picked = await rpc.invoke(
      'workspace.pickFolder',
      { title: '选择要导入为工作区的文件夹' },
      { timeoutMs: 0 },
    )
    if (!picked.path) return null
    loading.value = true
    try {
      const ws = await rpc.invoke('workspace.importFolder', { path: picked.path }, { timeoutMs: 0 })
      const result = await activateCreated(ws)
      ui.toast(`已导入工作区「${ws.name}」`, 'success', 2400)
      return result
    } catch (error) {
      ui.toast(`导入文件夹失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    } finally {
      loading.value = false
    }
  }

  async function importFiles(paths: string[], parent = ''): Promise<string[]> {
    const ui = useUiStore()
    const wsId = activeId.value
    if (!wsId || paths.length === 0) return []
    try {
      const result = await rpc.invoke(
        'files.import',
        { workspaceId: wsId, parent, paths },
        { timeoutMs: 0 },
      )
      await ensureExpanded(parent)
      await refreshDir(parent, wsId)
      void loadAllFiles(wsId)
      return result.paths
    } catch (error) {
      ui.toast(`导入文件失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      return []
    }
  }

  /** 关闭当前工作区：保存并关闭其标签，保留工作区登记，可随时再切换回来。 */
  async function closeWorkspace(id: string | null = activeId.value): Promise<void> {
    if (!id) return
    const tabs = useTabsStore()
    await tabs.flushWorkspace(id)
    await tabs.closeWorkspaceTabs(id)
    if (activeId.value !== id) return
    activeId.value = null
    try {
      await rpc.invoke('workspace.close')
    } catch {
      // 忽略
    }
    await loadRecent()
    const next = workspaces.value.find((w) => w.id !== id)
    if (next) await activateWorkspace(next.id)
  }

  /** 从工作区列表移除（不删除数据目录中的笔记文件夹）。 */
  async function removeRecent(id: string): Promise<void> {
    const tabs = useTabsStore()
    const wasActive = activeId.value === id
    await tabs.flushWorkspace(id)
    await tabs.closeWorkspaceTabs(id)
    try {
      await rpc.invoke('workspace.removeRecent', { id })
    } catch {
      // 忽略
    }
    delete states.value[id]
    if (wasActive) activeId.value = null
    await loadRecent()
    if (wasActive) {
      const next = workspaces.value[0]
      if (next) {
        await activateWorkspace(next.id)
      } else {
        try {
          await rpc.invoke('workspace.close')
        } catch {
          // 忽略
        }
      }
    }
  }

  async function renameWorkspace(id: string, name: string): Promise<Workspace | null> {
    const ui = useUiStore()
    try {
      const ws = await rpc.invoke('workspace.rename', { id, name })
      await loadRecent()
      return ws
    } catch (error) {
      ui.toast(`重命名失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    }
  }

  async function setCover(id: string, cover: string | null): Promise<Workspace | null> {
    const ui = useUiStore()
    try {
      const ws = await rpc.invoke('workspace.setCover', { id, cover })
      await loadRecent()
      return ws
    } catch (error) {
      ui.toast(`设置封面失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    }
  }

  async function pickCover(id: string): Promise<Workspace | null> {
    const ui = useUiStore()
    try {
      const ws = await rpc.invoke('workspace.pickCover', { id }, { timeoutMs: 0 })
      if (!ws) return null
      await loadRecent()
      return ws
    } catch (error) {
      ui.toast(`选择封面失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    }
  }

  async function toggleDir(path: string): Promise<void> {
    const state = activeState.value
    if (!state) return
    const next = new Set(state.expanded)
    if (next.has(path)) {
      next.delete(path)
    } else {
      next.add(path)
      if (!state.tree[path]) await refreshDir(path)
    }
    state.expanded = next
  }

  async function ensureExpanded(path: string): Promise<void> {
    if (!path) return
    const state = activeState.value
    if (!state) return
    const next = new Set(state.expanded)
    let changed = false
    let current = path
    while (current) {
      if (!next.has(current)) {
        next.add(current)
        changed = true
      }
      current = dirname(current)
    }
    if (changed) state.expanded = next
    const missing = [...next].filter((dir) => !state.tree[dir])
    await Promise.all(missing.map((dir) => refreshDir(dir)))
  }

  /** 展开某文件的所有祖先目录，让它在文件树里可见。 */
  async function revealPath(path: string): Promise<void> {
    const parent = dirname(path)
    if (!parent) return
    await ensureExpanded(parent)
  }

  function uniqueDefaultName(parent: string): string {
    const siblings = new Set((activeState.value?.tree[parent] ?? []).map((e) => e.name.toLowerCase()))
    if (!siblings.has('未命名.md')) return '未命名'
    for (let i = 2; i < 1000; i++) {
      const candidate = `未命名 ${i}`
      if (!siblings.has(candidate.toLowerCase() + '.md')) return candidate
    }
    return `未命名 ${Date.now()}`
  }

  async function createNote(parent = ''): Promise<string | null> {
    const ui = useUiStore()
    const wsId = activeId.value
    if (!wsId) return null
    const name = await ui.prompt({
      title: '新建笔记',
      message: parent ? `位置：${parent}` : '位置：工作区根目录',
      value: uniqueDefaultName(parent),
      placeholder: '笔记名称',
      confirmText: '创建',
    })
    if (name === null) return null
    try {
      const result = await rpc.invoke('files.create', { workspaceId: wsId, parent, name: name.trim(), kind: 'file' })
      await ensureExpanded(parent)
      await refreshDir(parent, wsId)
      void loadAllFiles(wsId)
      return result.path
    } catch (error) {
      ui.toast(`新建失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    }
  }

  async function createFolder(parent = ''): Promise<string | null> {
    const ui = useUiStore()
    const wsId = activeId.value
    if (!wsId) return null
    const name = await ui.prompt({
      title: '新建文件夹',
      message: parent ? `位置：${parent}` : '位置：工作区根目录',
      value: '新建文件夹',
      placeholder: '文件夹名称',
      confirmText: '创建',
    })
    if (name === null) return null
    try {
      const result = await rpc.invoke('files.create', { workspaceId: wsId, parent, name: name.trim(), kind: 'dir' })
      await ensureExpanded(parent)
      await refreshDir(parent, wsId)
      return result.path
    } catch (error) {
      ui.toast(`新建失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    }
  }

  async function renameEntry(entry: FileEntry): Promise<void> {
    const ui = useUiStore()
    const tabs = useTabsStore()
    const wsId = activeId.value
    const state = activeState.value
    if (!wsId || !state) return
    const newName = await ui.prompt({
      title: entry.isDir ? '重命名文件夹' : '重命名笔记',
      value: entry.name,
      confirmText: '重命名',
    })
    if (newName === null || newName.trim() === entry.name) return
    try {
      const result = await rpc.invoke('files.rename', { workspaceId: wsId, path: entry.path, newName: newName.trim() })
      const parent = dirname(entry.path)
      if (entry.isDir) {
        // 迁移缓存：旧前缀 → 新前缀
        const nextTree: Record<string, FileEntry[]> = {}
        const nextExpanded = new Set<string>()
        for (const [dir, entries] of Object.entries(state.tree)) {
          if (dir === entry.path) {
            nextTree[result.path] = entries.map((e) => ({ ...e, path: result.path + e.path.slice(entry.path.length) }))
          } else if (dir.startsWith(entry.path + '/')) {
            nextTree[result.path + dir.slice(entry.path.length)] = entries
          } else {
            nextTree[dir] = entries
          }
        }
        for (const dir of state.expanded) {
          nextExpanded.add(dir === entry.path ? result.path : dir.startsWith(entry.path + '/') ? result.path + dir.slice(entry.path.length) : dir)
        }
        state.tree = nextTree
        state.expanded = nextExpanded
      }
      tabs.onRenamed(wsId, entry.path, result.path)
      await refreshDir(parent, wsId)
      if (entry.isDir) {
        await refreshDir(result.path, wsId)
        void loadAllFiles(wsId)
      }
    } catch (error) {
      ui.toast(`重命名失败：${error instanceof Error ? error.message : String(error)}`, 'error')
    }
  }

  async function deleteEntry(entry: FileEntry): Promise<void> {
    const ui = useUiStore()
    const tabs = useTabsStore()
    const wsId = activeId.value
    const state = activeState.value
    if (!wsId || !state) return
    const label = entry.isDir ? `文件夹「${entry.name}」及其中的全部内容` : `「${stripExtension(entry.name)}」`
    const ok = await ui.confirm({
      title: '移入回收站？',
      message: `将删除${label}，文件会被移入回收站，可在回收站中恢复。`,
      confirmText: '移入回收站',
      danger: true,
    })
    if (!ok) return
    try {
      await rpc.invoke('files.delete', { workspaceId: wsId, path: entry.path })
      const parent = dirname(entry.path)
      if (entry.isDir) {
        const nextTree: Record<string, FileEntry[]> = {}
        for (const [dir, entries] of Object.entries(state.tree)) {
          if (dir !== entry.path && !dir.startsWith(entry.path + '/')) nextTree[dir] = entries
        }
        state.tree = nextTree
        state.expanded = new Set([...state.expanded].filter((d) => d !== entry.path && !d.startsWith(entry.path + '/')))
      }
      tabs.onDeleted(wsId, entry.path)
      await refreshDir(parent, wsId)
      if (entry.isDir) void loadAllFiles(wsId)
      ui.toast('已移入回收站，可在「回收站」中恢复', 'success', 2600)
    } catch (error) {
      ui.toast(`删除失败：${error instanceof Error ? error.message : String(error)}`, 'error')
    }
  }

  async function revealInExplorer(path: string): Promise<void> {
    const wsId = activeId.value
    if (!wsId) return
    try {
      await rpc.invoke('files.reveal', { workspaceId: wsId, path })
    } catch (error) {
      useUiStore().toast(`无法打开资源管理器：${error instanceof Error ? error.message : String(error)}`, 'error')
    }
  }

  async function search(query: string, caseSensitive = false, workspaceId: string | null = activeId.value): Promise<void> {
    if (!workspaceId) return
    const state = ensureState(workspaceId)
    state.searchQuery = query
    state.searchCaseSensitive = caseSensitive
    const seq = ++state.searchSeq
    if (!query) {
      state.searchResult = null
      state.searching = false
      return
    }
    state.searching = true
    try {
      const result = await rpc.invoke('files.search', { workspaceId, query, caseSensitive })
      if (seq === state.searchSeq) state.searchResult = result
    } catch (error) {
      if (seq === state.searchSeq) {
        state.searchResult = null
        useUiStore().toast(`搜索失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      }
    } finally {
      if (seq === state.searchSeq) state.searching = false
    }
  }

  const refreshTimers = new Map<string, number>()
  function scheduleRefreshAll(workspaceId: string): void {
    window.clearTimeout(refreshTimers.get(workspaceId))
    refreshTimers.set(
      workspaceId,
      window.setTimeout(() => {
        refreshTimers.delete(workspaceId)
        void refreshAll(workspaceId)
      }, 180),
    )
  }

  async function handleFilesChanged(payload: FilesChangedEvent): Promise<void> {
    const wsId = payload.workspaceId
    if (!wsId) return
    const state = states.value[wsId]
    if (state?.loaded) {
      if (payload.full) {
        await refreshAll(wsId)
      } else {
        const targets = new Set<string>(['', ...payload.dirs.filter((d) => d === '' || state.expanded.has(d))])
        await Promise.all([...targets].map((dir) => refreshDir(dir, wsId)))
        scheduleRefreshAll(wsId) // 同时刷新快速打开文件列表与深层变化
      }
    }
    await useTabsStore().checkExternalChanges(wsId, payload.paths, payload.full)
  }

  return {
    workspaces,
    recent,
    activeId,
    backendCurrentId,
    workspace,
    tree,
    expanded,
    allFiles,
    loading,
    rootEntries,
    searchQuery,
    searchCaseSensitive,
    searchResult,
    searching,
    loadRecent,
    refreshDir,
    refreshAll,
    loadAllFiles,
    ensureLoaded,
    openWorkspace,
    activateWorkspace,
    createWorkspace,
    createWorkspaceInteractive,
    importFolderAsWorkspace,
    importFiles,
    closeWorkspace,
    removeRecent,
    renameWorkspace,
    setCover,
    pickCover,
    toggleDir,
    ensureExpanded,
    revealPath,
    createNote,
    createFolder,
    renameEntry,
    deleteEntry,
    revealInExplorer,
    search,
    handleFilesChanged,
  }
})
