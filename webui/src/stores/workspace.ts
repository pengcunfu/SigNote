import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { FileEntry, SearchResult, Workspace } from '@/bridge/contracts'
import { dirname, stripExtension } from '@/utils/path'
import { useUiStore } from './ui'
import { useTabsStore } from './tabs'

export const useWorkspaceStore = defineStore('workspace', () => {
  const workspace = ref<Workspace | null>(null)
  const recent = ref<Workspace[]>([])
  /** 目录相对路径（'' 为根）→ 该目录的子项 */
  const tree = ref<Record<string, FileEntry[]>>({})
  const expanded = ref<Set<string>>(new Set())
  const allFiles = ref<string[]>([])
  const loading = ref(false)

  const searchQuery = ref('')
  const searchCaseSensitive = ref(false)
  const searchResult = ref<SearchResult | null>(null)
  const searching = ref(false)
  let searchSeq = 0

  const rootEntries = computed<FileEntry[]>(() => tree.value[''] ?? [])

  async function loadRecent(): Promise<void> {
    try {
      const result = await rpc.invoke('workspace.recent')
      recent.value = result.items
    } catch {
      recent.value = []
    }
  }

  function resetTree(): void {
    tree.value = {}
    expanded.value = new Set([''])
    allFiles.value = []
    searchQuery.value = ''
    searchResult.value = null
  }

  async function refreshDir(dir: string): Promise<void> {
    if (!workspace.value) return
    try {
      const result = await rpc.invoke('files.tree', { dir })
      tree.value = { ...tree.value, [dir]: result.entries }
    } catch {
      // 目录可能刚被删除
      const next = { ...tree.value }
      delete next[dir]
      tree.value = next
    }
  }

  async function loadAllFiles(): Promise<void> {
    if (!workspace.value) return
    try {
      const result = await rpc.invoke('files.listAll')
      allFiles.value = result.files
    } catch {
      allFiles.value = []
    }
  }

  async function refreshAll(): Promise<void> {
    const dirs = new Set<string>(['', ...expanded.value])
    await Promise.all([...dirs].map((dir) => refreshDir(dir)))
    await loadAllFiles()
  }

  async function openWorkspace(path: string): Promise<Workspace | null> {
    const ui = useUiStore()
    const tabs = useTabsStore()
    loading.value = true
    try {
      const ws = await rpc.invoke('workspace.open', { path })
      if (workspace.value && workspace.value.id !== ws.id) {
        await tabs.closeAll()
      }
      workspace.value = ws
      resetTree()
      await Promise.all([refreshDir(''), loadAllFiles(), loadRecent()])
      return ws
    } catch (error) {
      ui.toast(`无法打开文件夹：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    } finally {
      loading.value = false
    }
  }

  async function pickAndOpenFolder(): Promise<Workspace | null> {
    const result = await rpc.invoke('workspace.pickFolder', { title: '选择笔记文件夹' }, { timeoutMs: 0 })
    if (!result.path) return null
    return openWorkspace(result.path)
  }

  async function closeWorkspace(): Promise<void> {
    const tabs = useTabsStore()
    await tabs.flushAll()
    await tabs.closeAll()
    try {
      await rpc.invoke('workspace.close')
    } catch {
      // 忽略
    }
    workspace.value = null
    resetTree()
    await loadRecent()
  }

  async function removeRecent(id: string): Promise<void> {
    await rpc.invoke('workspace.removeRecent', { id })
    await loadRecent()
  }

  async function toggleDir(path: string): Promise<void> {
    const next = new Set(expanded.value)
    if (next.has(path)) {
      next.delete(path)
    } else {
      next.add(path)
      if (!tree.value[path]) await refreshDir(path)
    }
    expanded.value = next
  }

  async function ensureExpanded(path: string): Promise<void> {
    if (!path) return
    const next = new Set(expanded.value)
    let changed = false
    let current = path
    while (current) {
      if (!next.has(current)) {
        next.add(current)
        changed = true
      }
      current = dirname(current)
    }
    if (changed) expanded.value = next
    const missing = [...next].filter((dir) => !tree.value[dir])
    await Promise.all(missing.map((dir) => refreshDir(dir)))
  }

  /** 展开某文件的所有祖先目录，让它在文件树里可见。 */
  async function revealPath(path: string): Promise<void> {
    const parent = dirname(path)
    if (!parent) return
    await ensureExpanded(parent)
  }

  function uniqueDefaultName(parent: string): string {
    const siblings = new Set((tree.value[parent] ?? []).map((e) => e.name.toLowerCase()))
    if (!siblings.has('未命名.md')) return '未命名'
    for (let i = 2; i < 1000; i++) {
      const candidate = `未命名 ${i}`
      if (!siblings.has(candidate.toLowerCase() + '.md')) return candidate
    }
    return `未命名 ${Date.now()}`
  }

  async function createNote(parent = ''): Promise<string | null> {
    const ui = useUiStore()
    const name = await ui.prompt({
      title: '新建笔记',
      message: parent ? `位置：${parent}` : '位置：工作区根目录',
      value: uniqueDefaultName(parent),
      placeholder: '笔记名称',
      confirmText: '创建',
    })
    if (name === null) return null
    try {
      const result = await rpc.invoke('files.create', { parent, name: name.trim(), kind: 'file' })
      await ensureExpanded(parent)
      await refreshDir(parent)
      void loadAllFiles()
      return result.path
    } catch (error) {
      ui.toast(`新建失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    }
  }

  async function createFolder(parent = ''): Promise<string | null> {
    const ui = useUiStore()
    const name = await ui.prompt({
      title: '新建文件夹',
      message: parent ? `位置：${parent}` : '位置：工作区根目录',
      value: '新建文件夹',
      placeholder: '文件夹名称',
      confirmText: '创建',
    })
    if (name === null) return null
    try {
      const result = await rpc.invoke('files.create', { parent, name: name.trim(), kind: 'dir' })
      await ensureExpanded(parent)
      await refreshDir(parent)
      return result.path
    } catch (error) {
      ui.toast(`新建失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      return null
    }
  }

  async function renameEntry(entry: FileEntry): Promise<void> {
    const ui = useUiStore()
    const tabs = useTabsStore()
    const newName = await ui.prompt({
      title: entry.isDir ? '重命名文件夹' : '重命名笔记',
      value: entry.name,
      confirmText: '重命名',
    })
    if (newName === null || newName.trim() === entry.name) return
    try {
      const result = await rpc.invoke('files.rename', { path: entry.path, newName: newName.trim() })
      const parent = dirname(entry.path)
      if (entry.isDir) {
        // 迁移缓存：旧前缀 → 新前缀
        const nextTree: Record<string, FileEntry[]> = {}
        const nextExpanded = new Set<string>()
        for (const [dir, entries] of Object.entries(tree.value)) {
          if (dir === entry.path) {
            nextTree[result.path] = entries.map((e) => ({ ...e, path: result.path + e.path.slice(entry.path.length) }))
          } else if (dir.startsWith(entry.path + '/')) {
            nextTree[result.path + dir.slice(entry.path.length)] = entries
          } else {
            nextTree[dir] = entries
          }
        }
        for (const dir of expanded.value) {
          nextExpanded.add(dir === entry.path ? result.path : dir.startsWith(entry.path + '/') ? result.path + dir.slice(entry.path.length) : dir)
        }
        tree.value = nextTree
        expanded.value = nextExpanded
      }
      tabs.onRenamed(entry.path, result.path)
      await refreshDir(parent)
      if (entry.isDir) {
        await refreshDir(result.path)
        void loadAllFiles()
      }
    } catch (error) {
      ui.toast(`重命名失败：${error instanceof Error ? error.message : String(error)}`, 'error')
    }
  }

  async function deleteEntry(entry: FileEntry): Promise<void> {
    const ui = useUiStore()
    const tabs = useTabsStore()
    const label = entry.isDir ? `文件夹「${entry.name}」及其中的全部内容` : `「${stripExtension(entry.name)}」`
    const ok = await ui.confirm({
      title: '移入回收站？',
      message: `将删除${label}，文件会被移入系统回收站。`,
      confirmText: '移入回收站',
      danger: true,
    })
    if (!ok) return
    try {
      await rpc.invoke('files.delete', { path: entry.path })
      const parent = dirname(entry.path)
      if (entry.isDir) {
        const nextTree: Record<string, FileEntry[]> = {}
        for (const [dir, entries] of Object.entries(tree.value)) {
          if (dir !== entry.path && !dir.startsWith(entry.path + '/')) nextTree[dir] = entries
        }
        tree.value = nextTree
        const nextExpanded = new Set([...expanded.value].filter((d) => d !== entry.path && !d.startsWith(entry.path + '/')))
        expanded.value = nextExpanded
      }
      tabs.onDeleted(entry.path)
      await refreshDir(parent)
      if (entry.isDir) void loadAllFiles()
    } catch (error) {
      ui.toast(`删除失败：${error instanceof Error ? error.message : String(error)}`, 'error')
    }
  }

  async function revealInExplorer(path: string): Promise<void> {
    try {
      await rpc.invoke('files.reveal', { path })
    } catch (error) {
      useUiStore().toast(`无法打开资源管理器：${error instanceof Error ? error.message : String(error)}`, 'error')
    }
  }

  async function search(query: string, caseSensitive = false): Promise<void> {
    searchQuery.value = query
    searchCaseSensitive.value = caseSensitive
    const seq = ++searchSeq
    if (!query) {
      searchResult.value = null
      searching.value = false
      return
    }
    searching.value = true
    try {
      const result = await rpc.invoke('files.search', { query, caseSensitive })
      if (seq === searchSeq) searchResult.value = result
    } catch (error) {
      if (seq === searchSeq) {
        searchResult.value = null
        useUiStore().toast(`搜索失败：${error instanceof Error ? error.message : String(error)}`, 'error')
      }
    } finally {
      if (seq === searchSeq) searching.value = false
    }
  }

  let refreshAllTimer = 0
  function scheduleRefreshAll(): void {
    window.clearTimeout(refreshAllTimer)
    refreshAllTimer = window.setTimeout(() => {
      void refreshAll()
    }, 180)
  }

  async function handleFilesChanged(dirs: string[], paths: string[], full: boolean): Promise<void> {
    if (!workspace.value) return
    if (full) {
      await refreshAll()
    } else {
      const targets = new Set<string>(['', ...dirs.filter((d) => d === '' || expanded.value.has(d))])
      await Promise.all([...targets].map((dir) => refreshDir(dir)))
      scheduleRefreshAll() // 同时刷新快速打开文件列表与深层变化
    }
    await useTabsStore().checkExternalChanges(paths, full)
  }

  return {
    workspace,
    recent,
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
    openWorkspace,
    pickAndOpenFolder,
    closeWorkspace,
    removeRecent,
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
