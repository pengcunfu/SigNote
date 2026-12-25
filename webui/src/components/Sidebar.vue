<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import type { SearchMatch, SidebarTab } from '@/bridge/contracts'
import { createWorkspaceDialog, importFilesDialog, importFolderDialog } from '@/actions'
import { useAppStore } from '@/stores/app'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'
import { getActiveController } from '@/editor/controller'
import { basename, dirname, stripExtension } from '@/utils/path'
import FileTree from './FileTree.vue'
import WorkspaceSwitcher from './WorkspaceSwitcher.vue'

const app = useAppStore()
const ui = useUiStore()
const workspace = useWorkspaceStore()
const tabs = useTabsStore()

const searchInput = ref<HTMLInputElement | null>(null)
const searchText = ref('')
const caseSensitive = ref(false)
const dragWidth = ref<number | null>(null)
let searchTimer = 0
let dragging = false

const width = computed(() => dragWidth.value ?? app.settings.sidebarWidth)

const tabsList: { id: SidebarTab; label: string }[] = [
  { id: 'files', label: '文件' },
  { id: 'search', label: '搜索' },
  { id: 'outline', label: '大纲' },
]

const groupedMatches = computed(() => {
  const result = workspace.searchResult
  if (!result) return [] as { path: string; matches: SearchMatch[] }[]
  const groups = new Map<string, SearchMatch[]>()
  for (const match of result.matches) {
    const list = groups.get(match.path)
    if (list) list.push(match)
    else groups.set(match.path, [match])
  }
  return [...groups.entries()].map(([path, matches]) => ({ path, matches }))
})

const activeOutline = computed(() => tabs.activeTab?.outline ?? [])

const minLevel = computed(() => {
  const levels = activeOutline.value.map((o) => o.level)
  return levels.length ? Math.min(...levels) : 1
})

function setSidebarTab(tab: SidebarTab): void {
  ui.sidebarTab = tab
  if (tab === 'search') void nextTick(() => searchInput.value?.focus())
}

function onSearchInput(): void {
  window.clearTimeout(searchTimer)
  const value = searchText.value
  searchTimer = window.setTimeout(() => {
    void workspace.search(value.trim(), caseSensitive.value)
  }, 220)
}

function toggleCase(): void {
  caseSensitive.value = !caseSensitive.value
  if (searchText.value.trim()) void workspace.search(searchText.value.trim(), caseSensitive.value)
}

function openMatch(match: SearchMatch): void {
  void tabs.openFile(match.path, {
    query: workspace.searchQuery,
    line: match.line,
    column: match.column,
  })
}

function splitHighlight(text: string, query: string): { text: string; hit: boolean }[] {
  if (!query) return [{ text, hit: false }]
  const hay = text.toLowerCase()
  const needle = query.toLowerCase()
  const parts: { text: string; hit: boolean }[] = []
  let index = 0
  while (true) {
    const found = hay.indexOf(needle, index)
    if (found < 0) break
    if (found > index) parts.push({ text: text.slice(index, found), hit: false })
    parts.push({ text: text.slice(found, found + query.length), hit: true })
    index = found + query.length
  }
  if (index < text.length) parts.push({ text: text.slice(index), hit: false })
  return parts
}

function onTreeBackgroundContext(event: MouseEvent): void {
  if (!workspace.workspace) return
  event.preventDefault()
  ui.openContextMenu(event.clientX, event.clientY, [
    { label: '新建笔记', action: () => void newNote() },
    { label: '新建文件夹', action: () => void workspace.createFolder('') },
    { separator: true },
    { label: '刷新', action: () => void workspace.refreshAll() },
    { separator: true },
    { label: '新建工作区…', action: () => void createWorkspaceDialog() },
    { label: '导入文件夹为新工作区…', action: () => void importFolderDialog() },
    { label: '导入文件到当前工作区…', action: () => void importFilesDialog() },
    { separator: true },
    { label: '打开回收站', action: () => (ui.trashVisible = true) },
    { separator: true },
    { label: '关闭当前工作区', action: () => void workspace.closeWorkspace() },
  ])
}

async function newNote(): Promise<void> {
  const path = await workspace.createNote('')
  if (path) await tabs.openFile(path)
}

function startResize(event: PointerEvent): void {
  dragging = true
  dragWidth.value = width.value
  ;(event.target as HTMLElement).setPointerCapture(event.pointerId)
  window.addEventListener('pointermove', onResizeMove)
  window.addEventListener('pointerup', onResizeEnd)
}

function onResizeMove(event: PointerEvent): void {
  if (!dragging) return
  dragWidth.value = Math.min(520, Math.max(180, event.clientX))
}

function onResizeEnd(): void {
  if (!dragging) return
  dragging = false
  window.removeEventListener('pointermove', onResizeMove)
  window.removeEventListener('pointerup', onResizeEnd)
  const finalWidth = dragWidth.value
  dragWidth.value = null
  if (finalWidth !== null && Math.abs(finalWidth - app.settings.sidebarWidth) >= 1) {
    void app.updateSettings({ sidebarWidth: Math.round(finalWidth) })
  }
}

watch(
  () => ui.searchFocusTick,
  async () => {
    ui.sidebarTab = 'search'
    await nextTick()
    searchInput.value?.focus()
    searchInput.value?.select()
  },
)

watch(caseSensitive, () => {
  if (searchText.value.trim()) void workspace.search(searchText.value.trim(), caseSensitive.value)
})

watch(
  () => workspace.activeId,
  () => {
    searchText.value = workspace.searchQuery
    caseSensitive.value = workspace.searchCaseSensitive
  },
)

onBeforeUnmount(() => {
  window.clearTimeout(searchTimer)
  window.removeEventListener('pointermove', onResizeMove)
  window.removeEventListener('pointerup', onResizeEnd)
})
</script>

<template>
  <aside class="sidebar" :style="{ width: width + 'px' }">
    <div class="sidebar-header">
      <div class="sidebar-tabs">
        <button
          v-for="tab in tabsList"
          :key="tab.id"
          class="sidebar-tab"
          :class="{ active: ui.sidebarTab === tab.id }"
          @click="setSidebarTab(tab.id)"
        >
          {{ tab.label }}
        </button>
      </div>
      <div v-if="ui.sidebarTab === 'files'" class="sidebar-actions">
        <button class="icon-btn" title="新建工作区" @click="createWorkspaceDialog()">
          <svg width="15" height="15" viewBox="0 0 16 16">
            <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3.1l1.5 1.6h6c.7 0 1.2.5 1.2 1.2v6c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2z" fill="none" stroke="currentColor" stroke-width="1.3" />
            <path d="M8 7.2v3.2M6.4 8.8h3.2" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" />
          </svg>
        </button>
        <button v-if="workspace.workspace" class="icon-btn" title="新建笔记 (Ctrl+N)" @click="newNote">
          <svg width="15" height="15" viewBox="0 0 16 16">
            <path d="M3.5 2h6l3 3v8.5c0 .6-.4 1-1 1h-8c-.6 0-1-.4-1-1V3c0-.6.4-1 1-1z" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" />
            <path d="M8 7v4M6 9h4" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" />
          </svg>
        </button>
        <button v-if="workspace.workspace" class="icon-btn" title="新建文件夹" @click="workspace.createFolder('')">
          <svg width="15" height="15" viewBox="0 0 16 16">
            <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3.1l1.5 1.6h6c.7 0 1.2.5 1.2 1.2v6c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2z" fill="none" stroke="currentColor" stroke-width="1.3" />
            <path d="M8 7.2v3.2M6.4 8.8h3.2" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" />
          </svg>
        </button>
        <button v-if="workspace.workspace" class="icon-btn" title="刷新文件树" @click="workspace.refreshAll()">
          <svg width="14" height="14" viewBox="0 0 16 16">
            <path d="M13 8a5 5 0 1 1-1.5-3.5M13 2.5v2.8h-2.8" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
          </svg>
        </button>
        <button class="icon-btn" title="回收站" @click="ui.trashVisible = true">
          <svg width="14" height="14" viewBox="0 0 16 16">
            <path d="M2.5 4.5h11M6 4.5V3c0-.3.2-.5.5-.5h3c.3 0 .5.2.5.5v1.5M4.3 4.5l.5 7.8c0 .6.5 1 1 1h4.4c.5 0 1-.4 1-1l.5-7.8M6.7 7.2v3.8M9.3 7.2v3.8" fill="none" stroke="currentColor" stroke-width="1.25" stroke-linecap="round" stroke-linejoin="round" />
          </svg>
        </button>
      </div>
    </div>

    <!-- 文件 -->
    <div v-show="ui.sidebarTab === 'files'" class="sidebar-body file-panel" @contextmenu="onTreeBackgroundContext">
      <WorkspaceSwitcher variant="sidebar" />
      <template v-if="workspace.workspace">
        <div class="tree-scroll">
          <FileTree dir="" :depth="0" />
        </div>
      </template>
      <div v-else class="sidebar-empty">
        <p>尚未打开工作区</p>
        <button class="btn primary" @click="createWorkspaceDialog()">新建工作区</button>
        <button class="btn" @click="importFolderDialog()">导入文件夹…</button>
      </div>
    </div>

    <!-- 搜索 -->
    <div v-show="ui.sidebarTab === 'search'" class="sidebar-body search-panel">
      <div class="search-box">
        <input
          ref="searchInput"
          v-model="searchText"
          class="search-input"
          placeholder="在当前工作区中搜索"
          spellcheck="false"
          @input="onSearchInput"
          @keydown.enter="workspace.search(searchText.trim(), caseSensitive)"
        />
        <button class="icon-btn small" :class="{ active: caseSensitive }" title="区分大小写" @click="toggleCase">Aa</button>
      </div>
      <div v-if="!workspace.workspace" class="sidebar-empty">
        <p>打开工作区后可以搜索其中的全部笔记</p>
      </div>
      <div v-else class="search-results">
        <div v-if="workspace.searching" class="search-hint">正在搜索…</div>
        <template v-else-if="workspace.searchResult">
          <div v-if="workspace.searchResult.matches.length === 0" class="search-hint">
            没有找到「{{ workspace.searchResult.query }}」
          </div>
          <template v-else>
            <div class="search-summary">
              {{ workspace.searchResult.matches.length }} 处匹配 · {{ groupedMatches.length }} 个文件
              <span v-if="workspace.searchResult.truncated">（仅显示前 {{ workspace.searchResult.matches.length }} 处）</span>
            </div>
            <div v-for="group in groupedMatches" :key="group.path" class="search-group">
              <div class="search-file" :title="group.path">
                <span class="ellipsis">{{ stripExtension(basename(group.path)) }}</span>
                <span v-if="dirname(group.path)" class="search-file-dir ellipsis">{{ dirname(group.path) }}</span>
              </div>
              <button
                v-for="match in group.matches"
                :key="match.line + ':' + match.column"
                class="search-match"
                @click="openMatch(match)"
              >
                <span class="search-line">{{ match.line }}</span>
                <span class="search-text ellipsis">
                  <template v-for="(part, i) in splitHighlight(match.text, workspace.searchResult?.query ?? '')" :key="i">
                    <mark v-if="part.hit">{{ part.text }}</mark>
                    <template v-else>{{ part.text }}</template>
                  </template>
                </span>
              </button>
            </div>
          </template>
        </template>
        <div v-else class="search-hint">输入关键词后按回车搜索</div>
      </div>
    </div>

    <!-- 大纲 -->
    <div v-show="ui.sidebarTab === 'outline'" class="sidebar-body outline-panel">
      <template v-if="activeOutline.length > 0">
        <div class="outline-scroll">
          <button
            v-for="item in activeOutline"
            :key="item.index"
            class="outline-item"
            :class="'level-' + item.level"
            :style="{ paddingLeft: 12 + (item.level - minLevel) * 14 + 'px' }"
            :title="item.text"
            @click="getActiveController()?.scrollToHeading(item.index)"
          >
            {{ item.text }}
          </button>
        </div>
      </template>
      <div v-else class="sidebar-empty">
        <p>{{ tabs.activeTab ? '当前笔记没有标题' : '打开一篇笔记查看大纲' }}</p>
      </div>
    </div>

    <div class="sidebar-resizer" @pointerdown.prevent="startResize" />
  </aside>
</template>

<style scoped>
.sidebar {
  position: relative;
  flex: none;
  display: flex;
  flex-direction: column;
  min-width: 0;
  background: var(--bg-sidebar);
  border-right: 1px solid var(--border);
  user-select: none;
}
.sidebar-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  height: 36px;
  padding: 0 6px 0 8px;
  flex: none;
}
.sidebar-tabs {
  display: flex;
  gap: 2px;
  min-width: 0;
  overflow: hidden;
}
.sidebar-tab {
  height: 26px;
  padding: 0 8px;
  border-radius: 5px;
  font-size: 12.5px;
  white-space: nowrap;
  flex: none;
  color: var(--text-muted);
  transition: background 0.1s ease, color 0.1s ease;
}
.sidebar-tab:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.sidebar-tab.active {
  background: var(--bg-active);
  color: var(--text-strong);
  font-weight: 600;
}
.sidebar-actions {
  display: flex;
  gap: 1px;
  flex: none;
}
.sidebar-actions .icon-btn {
  width: 26px;
  height: 26px;
}
.sidebar-body {
  flex: 1;
  min-height: 0;
  display: flex;
  flex-direction: column;
}
.workspace-title {
  padding: 2px 14px 6px;
  font-size: 11.5px;
  font-weight: 600;
  letter-spacing: 0.02em;
  color: var(--text-faint);
  text-transform: uppercase;
  flex: none;
}
.tree-scroll {
  flex: 1;
  overflow-y: auto;
  overflow-x: hidden;
  padding-bottom: 16px;
}
.sidebar-empty {
  flex: 1;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 12px;
  padding: 24px;
  color: var(--text-muted);
  text-align: center;
  font-size: 13px;
}
.sidebar-empty p {
  margin: 0;
}

/* 搜索面板 */
.search-panel {
  padding: 2px 8px 0;
}
.search-box {
  display: flex;
  gap: 4px;
  align-items: center;
  flex: none;
}
.search-input {
  flex: 1;
  min-width: 0;
  height: 28px;
  padding: 0 8px;
  font-size: 13px;
}
.icon-btn.small {
  width: 26px;
  height: 26px;
  font-size: 11px;
  font-weight: 600;
}
.search-results {
  flex: 1;
  overflow-y: auto;
  margin-top: 8px;
  padding-bottom: 16px;
}
.search-hint {
  padding: 12px 6px;
  font-size: 12.5px;
  color: var(--text-faint);
}
.search-summary {
  padding: 2px 6px 8px;
  font-size: 11.5px;
  color: var(--text-faint);
}
.search-group {
  margin-bottom: 6px;
}
.search-file {
  display: flex;
  align-items: baseline;
  gap: 6px;
  padding: 4px 6px;
  font-size: 12.5px;
  font-weight: 600;
  color: var(--text-strong);
}
.search-file-dir {
  font-weight: 400;
  font-size: 11.5px;
  color: var(--text-faint);
}
.search-match {
  display: flex;
  align-items: center;
  gap: 8px;
  width: 100%;
  padding: 4px 6px;
  border-radius: 5px;
  text-align: left;
  font-size: 12.5px;
  color: var(--text-muted);
}
.search-match:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.search-line {
  flex: none;
  min-width: 22px;
  text-align: right;
  font-size: 11px;
  color: var(--text-faint);
  font-variant-numeric: tabular-nums;
}
.search-text {
  flex: 1;
  min-width: 0;
}
.search-text mark {
  background: var(--bg-mark);
  color: inherit;
  border-radius: 2px;
  padding: 0 1px;
}

/* 大纲面板 */
.outline-scroll {
  flex: 1;
  overflow-y: auto;
  padding: 4px 6px 16px;
}
.outline-item {
  display: block;
  width: 100%;
  padding: 5px 10px;
  border-radius: 5px;
  text-align: left;
  font-size: 12.5px;
  color: var(--text-muted);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.outline-item:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.outline-item.level-1 {
  color: var(--text);
  font-weight: 600;
}

.sidebar-resizer {
  position: absolute;
  top: 0;
  right: -3px;
  width: 6px;
  height: 100%;
  cursor: col-resize;
  z-index: 20;
}
.sidebar-resizer:hover {
  background: var(--accent-soft);
}
</style>
