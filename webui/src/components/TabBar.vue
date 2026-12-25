<script setup lang="ts">
import { nextTick, ref, watch } from 'vue'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'
import { stripExtension } from '@/utils/path'

const tabs = useTabsStore()
const ui = useUiStore()
const workspace = useWorkspaceStore()
const stripEl = ref<HTMLDivElement | null>(null)

function isDirty(tabId: string): boolean {
  const tab = tabs.tabs.find((t) => t.id === tabId)
  return !!tab && tab.content !== tab.savedContent
}

function tabStatus(tabId: string): 'deleted' | 'external' | 'saving' | 'dirty' | 'clean' {
  const tab = tabs.tabs.find((t) => t.id === tabId)
  if (!tab) return 'clean'
  if (tab.external?.kind === 'deleted') return 'deleted'
  if (tab.external?.kind === 'changed' || tab.conflict) return 'external'
  if (tab.saving) return 'saving'
  if (tab.content !== tab.savedContent) return 'dirty'
  return 'clean'
}

function tabTitle(tabId: string): string {
  const tab = tabs.tabs.find((t) => t.id === tabId)
  return tab ? stripExtension(tab.name) : ''
}

function onWheel(event: WheelEvent): void {
  const el = stripEl.value
  if (!el) return
  if (event.deltaY !== 0 && Math.abs(event.deltaY) > Math.abs(event.deltaX)) {
    el.scrollLeft += event.deltaY
    event.preventDefault()
  }
}

function onAuxClick(event: MouseEvent, tabId: string): void {
  if (event.button === 1) {
    event.preventDefault()
    void tabs.closeTab(tabId)
  }
}

function onContextMenu(event: MouseEvent, tabId: string): void {
  const tab = tabs.tabs.find((t) => t.id === tabId)
  if (!tab) return
  ui.openContextMenu(event.clientX, event.clientY, [
    { label: '关闭', shortcut: 'Ctrl+W', action: () => void tabs.closeTab(tabId) },
    {
      label: '关闭其他标签',
      action: async () => {
        for (const other of [...tabs.tabs]) {
          if (other.id !== tabId) await tabs.closeTab(other.id)
        }
      },
    },
    { label: '关闭全部标签', action: () => void closeAll() },
    { separator: true },
    { label: '在资源管理器中显示', action: () => void workspace.revealInExplorer(tab.path) },
  ])
}

function selectTab(tabId: string): void {
  ui.workspaceHomeVisible = false
  ui.trashVisible = false
  tabs.activate(tabId)
}

async function closeAll(): Promise<void> {
  for (const tab of [...tabs.tabs]) {
    await tabs.closeTab(tab.id)
  }
}

// 激活标签滚动到可见区域
watch(
  () => tabs.activeId,
  async (id) => {
    if (!id) return
    await nextTick()
    const el = stripEl.value?.querySelector<HTMLElement>(`[data-tab-id="${id}"]`)
    el?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
  },
)
</script>

<template>
  <div class="tabbar">
    <div ref="stripEl" class="tab-strip" @wheel="onWheel">
      <div
        v-for="tab in tabs.tabs"
        :key="tab.id"
        class="tab"
        :class="{ active: tab.id === tabs.activeId }"
        :data-tab-id="tab.id"
        :title="tab.path"
        @click="selectTab(tab.id)"
        @auxclick="onAuxClick($event, tab.id)"
        @contextmenu.prevent="onContextMenu($event, tab.id)"
      >
        <span class="tab-dot" :class="tabStatus(tab.id)" />
        <span class="tab-title ellipsis">{{ tabTitle(tab.id) }}</span>
        <button class="tab-close" title="关闭 (Ctrl+W)" @click.stop="tabs.closeTab(tab.id)">
          <svg width="9" height="9" viewBox="0 0 10 10"><path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.4" /></svg>
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.tabbar {
  height: var(--tabbar-height);
  flex: none;
  background: var(--bg-chrome);
  border-bottom: 1px solid var(--border);
  display: flex;
  align-items: stretch;
}
.tab-strip {
  display: flex;
  align-items: stretch;
  overflow-x: auto;
  overflow-y: hidden;
  scrollbar-width: none;
  flex: 1;
  padding: 0 4px;
}
.tab-strip::-webkit-scrollbar {
  display: none;
}
.tab {
  display: flex;
  align-items: center;
  gap: 6px;
  min-width: 112px;
  max-width: 200px;
  padding: 0 6px 0 12px;
  margin: 4px 2px 0;
  border-radius: 7px 7px 0 0;
  color: var(--text-muted);
  position: relative;
  border: 1px solid transparent;
  border-bottom: none;
  transition: background 0.1s ease, color 0.1s ease;
}
.tab:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.tab.active {
  background: var(--bg);
  color: var(--text-strong);
  border-color: var(--border);
  margin-bottom: -1px;
  padding-bottom: 1px;
}
.tab-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  flex: none;
  background: transparent;
  transition: background 0.12s ease;
}
.tab-dot.dirty,
.tab-dot.saving {
  background: var(--text-muted);
}
.tab-dot.external {
  background: var(--warning-text);
}
.tab-dot.deleted {
  background: var(--danger);
}
.tab-title {
  flex: 1;
  min-width: 0;
  font-size: 12.5px;
}
.tab-close {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 20px;
  height: 20px;
  border-radius: 4px;
  color: var(--text-faint);
  flex: none;
  opacity: 0;
}
.tab:hover .tab-close,
.tab.active .tab-close {
  opacity: 1;
}
.tab-close:hover {
  background: var(--bg-active);
  color: var(--text);
}
</style>
