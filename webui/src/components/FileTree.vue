<script setup lang="ts">
import { computed } from 'vue'
import type { FileEntry } from '@/bridge/contracts'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'
import { FILE_TREE_DRAG_MIME, type FileTreeDragPayload } from '@/utils/drag'

const props = defineProps<{ dir: string; depth: number }>()

const workspace = useWorkspaceStore()
const tabs = useTabsStore()
const ui = useUiStore()

const entries = computed<FileEntry[]>(() => workspace.tree[props.dir] ?? [])
const activePath = computed(() => tabs.activeTab?.path ?? '')

function isExpanded(path: string): boolean {
  return workspace.expanded.has(path)
}

function onEntryClick(entry: FileEntry): void {
  if (entry.isDir) void workspace.toggleDir(entry.path)
  else void tabs.openFile(entry.path)
}

function onContextMenu(event: MouseEvent, entry: FileEntry): void {
  event.stopPropagation()
  if (entry.isDir) {
    ui.openContextMenu(event.clientX, event.clientY, [
      { label: '新建笔记', action: () => void newNoteIn(entry.path) },
      { label: '新建文件夹', action: () => void workspace.createFolder(entry.path) },
      { separator: true },
      { label: '重命名', action: () => void workspace.renameEntry(entry) },
      { label: '在资源管理器中显示', action: () => void workspace.revealInExplorer(entry.path) },
      { separator: true },
      { label: '删除', danger: true, action: () => void workspace.deleteEntry(entry) },
    ])
  } else {
    ui.openContextMenu(event.clientX, event.clientY, [
      { label: '打开', action: () => void tabs.openFile(entry.path) },
      { separator: true },
      { label: '重命名', action: () => void workspace.renameEntry(entry) },
      { label: '在资源管理器中显示', action: () => void workspace.revealInExplorer(entry.path) },
      { separator: true },
      { label: '删除', danger: true, action: () => void workspace.deleteEntry(entry) },
    ])
  }
}

async function newNoteIn(dir: string): Promise<void> {
  const path = await workspace.createNote(dir)
  if (path) await tabs.openFile(path)
}

function onDragStart(event: DragEvent, entry: FileEntry): void {
  const dataTransfer = event.dataTransfer
  if (!dataTransfer) return
  const payload: FileTreeDragPayload = {
    workspaceId: workspace.activeId ?? '',
    path: entry.path,
    name: entry.name,
    isDir: entry.isDir,
  }
  dataTransfer.effectAllowed = 'copy'
  dataTransfer.setData(FILE_TREE_DRAG_MIME, JSON.stringify(payload))
  dataTransfer.setData('text/plain', entry.path)
}
</script>

<template>
  <div class="ft-children">
    <template v-for="entry in entries" :key="entry.path">
      <div
        class="ft-row"
        :class="{ active: !entry.isDir && entry.path === activePath }"
        :style="{ paddingLeft: 8 + depth * 14 + 'px' }"
        :title="entry.path"
        draggable="true"
        @click="onEntryClick(entry)"
        @contextmenu.prevent="onContextMenu($event, entry)"
        @dragstart="onDragStart($event, entry)"
      >
        <span class="ft-chevron" :class="{ open: entry.isDir && isExpanded(entry.path), hidden: !entry.isDir }">
          <svg width="10" height="10" viewBox="0 0 10 10">
            <path d="M3 1.5L7 5 3 8.5" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
          </svg>
        </span>
        <span class="ft-icon" :class="{ folder: entry.isDir }">
          <svg v-if="entry.isDir" width="15" height="15" viewBox="0 0 16 16">
            <path
              d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3.1l1.5 1.6h6c.7 0 1.2.5 1.2 1.2v6c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2z"
              fill="currentColor"
              opacity="0.85"
            />
          </svg>
          <svg v-else width="14" height="14" viewBox="0 0 16 16">
            <path d="M3.5 1.8h5.6l3.4 3.4v8.2c0 .5-.4.8-.8.8H3.5c-.5 0-.8-.4-.8-.8V2.6c0-.5.4-.8.8-.8z" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linejoin="round" />
            <path d="M9 1.8v3.6h3.5" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linejoin="round" />
            <path d="M5.4 8.6h5.2M5.4 11h3.6" stroke="currentColor" stroke-width="1.1" stroke-linecap="round" />
          </svg>
        </span>
        <span class="ft-name ellipsis">{{ entry.name }}</span>
      </div>
      <FileTree
        v-if="entry.isDir && isExpanded(entry.path)"
        :dir="entry.path"
        :depth="depth + 1"
      />
    </template>
    <div
      v-if="entries.length === 0"
      class="ft-empty"
      :style="{ paddingLeft: 14 + depth * 14 + 'px' }"
    >
      {{ dir ? '空文件夹' : '没有笔记' }}
    </div>
  </div>
</template>

<style scoped>
.ft-row {
  display: flex;
  align-items: center;
  gap: 3px;
  height: 28px;
  padding-right: 8px;
  border-radius: 5px;
  margin: 1px 6px;
  color: var(--text);
  font-size: 13px;
  white-space: nowrap;
}
.ft-row:hover {
  background: var(--bg-hover);
}
.ft-row.active {
  background: var(--bg-selected);
  color: var(--text-strong);
}
.ft-chevron {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 14px;
  height: 14px;
  color: var(--text-faint);
  transition: transform 0.12s ease;
  flex: none;
}
.ft-chevron.open {
  transform: rotate(90deg);
}
.ft-chevron.hidden {
  visibility: hidden;
}
.ft-icon {
  display: inline-flex;
  align-items: center;
  color: var(--text-muted);
  flex: none;
  margin-right: 2px;
}
.ft-icon.folder {
  color: #d9a441;
}
:root[data-theme='dark'] .ft-icon.folder {
  color: #c79a45;
}
.ft-name {
  flex: 1;
  min-width: 0;
}
.ft-empty {
  height: 26px;
  line-height: 26px;
  font-size: 12px;
  color: var(--text-faint);
}
</style>
