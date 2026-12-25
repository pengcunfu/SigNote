<script setup lang="ts">
import { ref } from 'vue'
import type { Workspace } from '@/bridge/contracts'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'

const props = withDefaults(defineProps<{ variant?: 'sidebar' | 'chip' }>(), {
  variant: 'sidebar',
})

const workspace = useWorkspaceStore()
const ui = useUiStore()
const open = ref(false)

function toggle(): void {
  open.value = !open.value
}

async function choose(item: Workspace): Promise<void> {
  open.value = false
  ui.workspaceHomeVisible = false
  ui.trashVisible = false
  if (item.id === workspace.activeId) return
  await workspace.activateWorkspace(item.id)
}

function openHome(): void {
  open.value = false
  ui.trashVisible = false
  ui.workspaceHomeVisible = true
}

async function createWorkspace(): Promise<void> {
  open.value = false
  await workspace.createWorkspaceInteractive()
}

async function importFolder(): Promise<void> {
  open.value = false
  await workspace.importFolderAsWorkspace()
}

async function closeCurrent(): Promise<void> {
  open.value = false
  await workspace.closeWorkspace()
}

async function rename(item: Workspace): Promise<void> {
  const name = await ui.prompt({
    title: '重命名工作区',
    message: item.path,
    value: item.name,
    placeholder: '工作区名称',
    confirmText: '保存',
  })
  if (name === null || !name.trim() || name.trim() === item.name) return
  await workspace.renameWorkspace(item.id, name.trim())
}

async function remove(item: Workspace): Promise<void> {
  const ok = await ui.confirm({
    title: '从列表移除工作区？',
    message: `将把「${item.name}」从工作区列表移除，笔记仍保留在应用数据目录中，不会被删除。`,
    confirmText: '移除',
    danger: true,
  })
  if (!ok) return
  if (item.id === workspace.activeId) {
    open.value = false
    await workspace.closeWorkspace(item.id)
  } else {
    await workspace.removeRecent(item.id)
  }
}
</script>

<template>
  <div class="ws-switcher" :class="props.variant" @contextmenu.stop>
    <button
      class="ws-trigger"
      :class="{ open }"
      :title="workspace.workspace ? `${workspace.workspace.name}\n${workspace.workspace.path}` : '选择或新建工作区'"
      @click="toggle"
    >
      <span class="ws-trigger-icon">
        <svg width="14" height="14" viewBox="0 0 16 16">
          <path
            d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3.1l1.5 1.6h6c.7 0 1.2.5 1.2 1.2v6c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2z"
            fill="none"
            stroke="currentColor"
            stroke-width="1.3"
            stroke-linejoin="round"
          />
        </svg>
      </span>
      <span class="ws-trigger-name ellipsis">{{ workspace.workspace?.name ?? '选择工作区' }}</span>
      <svg class="ws-chevron" width="10" height="10" viewBox="0 0 10 10">
        <path d="M2 3.5L5 6.5 8 3.5" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
      </svg>
    </button>

    <div v-if="open" class="ws-dismiss" @mousedown="open = false" @contextmenu.prevent="open = false" />
    <div v-if="open" class="ws-menu" @mousedown.stop>
      <div class="ws-menu-title">工作区（{{ workspace.recent.length }}）</div>
      <div class="ws-menu-list">
        <div
          v-for="item in workspace.recent"
          :key="item.id"
          class="ws-item"
          :class="{ active: item.id === workspace.activeId }"
          :title="item.path"
        >
          <button class="ws-item-main" @click="choose(item)">
            <span class="ws-check">{{ item.id === workspace.activeId ? '✓' : '' }}</span>
            <span class="ws-item-text">
              <span class="ws-item-name ellipsis">{{ item.name }}</span>
              <span class="ws-item-path ellipsis">{{ item.path }}</span>
            </span>
          </button>
          <button class="ws-item-btn" title="重命名工作区" @click.stop="rename(item)">
            <svg width="12" height="12" viewBox="0 0 16 16">
              <path d="M10.8 2.4l2.8 2.8-8 8H2.8v-2.8z" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" />
            </svg>
          </button>
          <button class="ws-item-btn danger" title="从列表移除" @click.stop="remove(item)">×</button>
        </div>
        <div v-if="workspace.recent.length === 0" class="ws-empty">还没有工作区</div>
      </div>
      <div class="ws-menu-footer">
        <button class="ws-action" @click="openHome">工作空间总览…</button>
        <button class="ws-action primary" @click="createWorkspace">新建工作区…</button>
        <button class="ws-action" @click="importFolder">导入文件夹为新工作区…</button>
        <button v-if="workspace.workspace" class="ws-action" @click="closeCurrent">关闭当前工作区</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.ws-switcher {
  position: relative;
  min-width: 0;
}
.ws-trigger {
  display: flex;
  align-items: center;
  gap: 6px;
  width: 100%;
  min-width: 0;
  color: var(--text-muted);
  border-radius: 6px;
}
.ws-trigger:hover,
.ws-trigger.open {
  background: var(--bg-hover);
  color: var(--text-strong);
}
.ws-trigger-icon {
  display: inline-flex;
  align-items: center;
  color: #d9a441;
  flex: none;
}
:root[data-theme='dark'] .ws-trigger-icon {
  color: #c79a45;
}
.ws-trigger-name {
  flex: 1;
  min-width: 0;
  text-align: left;
}
.ws-chevron {
  flex: none;
  color: var(--text-faint);
  transition: transform 0.12s ease;
}
.ws-trigger.open .ws-chevron {
  transform: rotate(180deg);
}

/* 侧边栏样式：整行显示在工作区文件树上方 */
.ws-switcher.sidebar {
  padding: 4px 8px 6px;
  flex: none;
}
.ws-switcher.sidebar .ws-trigger {
  height: 30px;
  padding: 0 8px;
  background: var(--bg-hover);
  font-size: 12.5px;
  font-weight: 600;
  color: var(--text-strong);
  letter-spacing: 0.01em;
}
.ws-switcher.sidebar .ws-menu {
  left: 8px;
  right: 8px;
  min-width: 260px;
  width: max-content;
  max-width: min(380px, 80vw);
}

/* 标题栏样式：紧凑胶囊 */
.ws-switcher.chip .ws-trigger {
  width: auto;
  height: 24px;
  max-width: 170px;
  padding: 0 8px 0 7px;
  border: 1px solid var(--border);
  border-radius: 12px;
  font-size: 12px;
}
.ws-switcher.chip .ws-trigger-name {
  flex: none;
  max-width: 110px;
}
.ws-switcher.chip .ws-menu {
  right: 0;
  min-width: 280px;
  max-width: min(400px, 80vw);
}

.ws-dismiss {
  position: fixed;
  inset: 0;
  z-index: 1000;
}
.ws-menu {
  position: absolute;
  top: calc(100% + 4px);
  z-index: 1001;
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 8px;
  box-shadow: var(--shadow);
  padding: 5px;
  cursor: default;
}
.ws-menu-title {
  padding: 4px 8px 6px;
  font-size: 11.5px;
  font-weight: 600;
  color: var(--text-faint);
}
.ws-menu-list {
  max-height: 300px;
  overflow-y: auto;
}
.ws-item {
  display: flex;
  align-items: center;
  gap: 2px;
  border-radius: 6px;
}
.ws-item:hover {
  background: var(--bg-hover);
}
.ws-item.active {
  background: var(--bg-selected);
}
.ws-item-main {
  flex: 1;
  min-width: 0;
  display: flex;
  align-items: center;
  gap: 4px;
  padding: 5px 4px 5px 4px;
  text-align: left;
}
.ws-check {
  width: 16px;
  flex: none;
  text-align: center;
  font-size: 12px;
  color: var(--accent);
}
.ws-item-text {
  flex: 1;
  min-width: 0;
  display: flex;
  flex-direction: column;
  gap: 1px;
}
.ws-item-name {
  font-size: 13px;
  color: var(--text-strong);
}
.ws-item-path {
  font-size: 11px;
  color: var(--text-faint);
}
.ws-item-btn {
  flex: none;
  width: 22px;
  height: 22px;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  border-radius: 4px;
  color: var(--text-faint);
  opacity: 0;
  font-size: 15px;
  line-height: 1;
}
.ws-item:hover .ws-item-btn {
  opacity: 1;
}
.ws-item-btn:hover {
  background: var(--bg-active);
  color: var(--text);
}
.ws-item-btn.danger:hover {
  color: var(--danger);
}
.ws-empty {
  padding: 14px 8px;
  text-align: center;
  font-size: 12px;
  color: var(--text-faint);
}
.ws-menu-footer {
  display: flex;
  flex-direction: column;
  gap: 2px;
  margin-top: 4px;
  padding-top: 4px;
  border-top: 1px solid var(--border);
}
.ws-action {
  width: 100%;
  padding: 6px 8px;
  border-radius: 5px;
  text-align: left;
  font-size: 12.5px;
  color: var(--text);
}
.ws-action:hover {
  background: var(--bg-hover);
}
.ws-action.primary {
  color: var(--accent);
  font-weight: 600;
}
</style>
