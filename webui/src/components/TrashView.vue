<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { TrashEntry } from '@/bridge/contracts'
import { rpc } from '@/bridge/rpc'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'

const workspace = useWorkspaceStore()
const tabs = useTabsStore()
const ui = useUiStore()

const items = ref<TrashEntry[]>([])
const loading = ref(false)
const busyId = ref<string | null>(null)
const emptying = ref(false)

function workspaceIdParam(): { workspaceId?: string } {
  return workspace.activeId ? { workspaceId: workspace.activeId } : {}
}

function errorText(error: unknown): string {
  return error instanceof Error ? error.message : String(error)
}

async function load(): Promise<void> {
  if (!workspace.activeId) {
    items.value = []
    return
  }
  loading.value = true
  try {
    const result = await rpc.invoke('trash.list', workspaceIdParam())
    items.value = result.items ?? []
  } catch (error) {
    items.value = []
    ui.toast(`读取回收站失败：${errorText(error)}`, 'error')
  } finally {
    loading.value = false
  }
}

async function restore(item: TrashEntry): Promise<void> {
  if (busyId.value) return
  busyId.value = item.id
  try {
    const result = await rpc.invoke('trash.restore', { ...workspaceIdParam(), id: item.id })
    ui.toast(`已恢复「${result.path}」`, 'success', 2600)
    await load()
    await workspace.refreshAll()
  } catch (error) {
    ui.toast(`恢复失败：${errorText(error)}`, 'error', 3200)
  } finally {
    busyId.value = null
  }
}

async function deleteForever(item: TrashEntry): Promise<void> {
  if (busyId.value) return
  const ok = await ui.confirm({
    title: '永久删除？',
    message: `将永久删除${item.isDir ? '文件夹' : '笔记'}「${item.name}」，此操作无法撤销。`,
    confirmText: '永久删除',
    danger: true,
  })
  if (!ok) return
  busyId.value = item.id
  try {
    await rpc.invoke('trash.delete', { ...workspaceIdParam(), id: item.id })
    ui.toast('已永久删除', 'success', 2000)
    await load()
  } catch (error) {
    ui.toast(`永久删除失败：${errorText(error)}`, 'error', 3200)
  } finally {
    busyId.value = null
  }
}

async function emptyTrash(): Promise<void> {
  if (emptying.value || items.value.length === 0) return
  const ok = await ui.confirm({
    title: '清空回收站？',
    message: `将永久删除当前工作空间回收站中的 ${items.value.length} 个项目，此操作无法撤销。`,
    confirmText: '清空回收站',
    danger: true,
  })
  if (!ok) return
  emptying.value = true
  try {
    await rpc.invoke('trash.empty', workspaceIdParam())
    ui.toast('回收站已清空', 'success', 2000)
    await load()
  } catch (error) {
    ui.toast(`清空回收站失败：${errorText(error)}`, 'error', 3200)
  } finally {
    emptying.value = false
  }
}

function formatTime(value: string): string {
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return value
  return date.toLocaleString('zh-CN', {
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
  })
}

function formatSize(size: number): string {
  if (!Number.isFinite(size) || size <= 0) return '0 B'
  if (size < 1024) return `${size} B`
  if (size < 1024 * 1024) return `${(size / 1024).toFixed(1)} KB`
  if (size < 1024 * 1024 * 1024) return `${(size / 1024 / 1024).toFixed(1)} MB`
  return `${(size / 1024 / 1024 / 1024).toFixed(2)} GB`
}

function onKeyDown(event: KeyboardEvent): void {
  if (event.key !== 'Escape') return
  if (ui.dialog || ui.quickOpenVisible || ui.settingsVisible || ui.shortcutsVisible) return
  ui.trashVisible = false
}

watch(
  () => workspace.activeId,
  () => {
    void load()
  },
)

onMounted(() => {
  window.addEventListener('keydown', onKeyDown)
  void load()
})

onBeforeUnmount(() => {
  window.removeEventListener('keydown', onKeyDown)
})
</script>

<template>
  <div class="trash-view">
    <div class="trash-scroll">
      <div class="trash-inner">
        <header class="trash-header">
          <div class="trash-heading">
            <span class="trash-icon" aria-hidden="true">
              <svg width="22" height="22" viewBox="0 0 24 24">
                <path d="M4 7h16M9 7V4.8c0-.4.4-.8.8-.8h4.4c.4 0 .8.4.8.8V7M6.5 7l.8 11.4c0 .9.7 1.6 1.6 1.6h6.2c.9 0 1.6-.7 1.6-1.6L17.5 7M10 11v5M14 11v5" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" />
              </svg>
            </span>
            <div>
              <h1>回收站</h1>
              <p v-if="workspace.workspace">
                「{{ workspace.workspace.name }}」中删除的笔记和文件夹会保留在这里，可随时恢复
              </p>
              <p v-else>打开一个工作空间后，删除的笔记和文件夹会出现在这里</p>
            </div>
          </div>
          <div class="trash-actions">
            <button v-if="tabs.tabs.length > 0" class="btn" @click="ui.trashVisible = false">
              返回编辑
            </button>
            <button class="btn" :disabled="!workspace.activeId || loading" @click="load">刷新</button>
            <button
              class="btn danger-outline"
              :disabled="!workspace.activeId || loading || emptying || items.length === 0"
              @click="emptyTrash"
            >
              清空回收站
            </button>
          </div>
        </header>

        <div v-if="!workspace.workspace" class="trash-empty">
          <p>尚未打开工作空间</p>
          <button class="btn" @click="ui.trashVisible = false">返回工作空间</button>
        </div>

        <div v-else-if="loading && items.length === 0" class="trash-empty">
          <p>正在读取回收站…</p>
        </div>

        <div v-else-if="items.length === 0" class="trash-empty">
          <span class="empty-icon" aria-hidden="true">
            <svg width="44" height="44" viewBox="0 0 24 24">
              <path d="M4 7h16M9 7V4.8c0-.4.4-.8.8-.8h4.4c.4 0 .8.4.8.8V7M6.5 7l.8 11.4c0 .9.7 1.6 1.6 1.6h6.2c.9 0 1.6-.7 1.6-1.6L17.5 7" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round" />
              <path d="M9.5 11.5l5 5M14.5 11.5l-5 5" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" />
            </svg>
          </span>
          <h2>回收站是空的</h2>
          <p>在左侧文件树中删除的笔记或文件夹会先进入这里，你可以恢复它们或永久删除。</p>
        </div>

        <div v-else class="trash-list">
          <div v-for="item in items" :key="item.id" class="trash-item">
            <span class="item-icon" :class="{ dir: item.isDir }" aria-hidden="true">
              <svg v-if="item.isDir" width="20" height="20" viewBox="0 0 16 16">
                <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3.1l1.5 1.6h6c.7 0 1.2.5 1.2 1.2v6c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2z" fill="currentColor" opacity="0.85" />
              </svg>
              <svg v-else width="20" height="20" viewBox="0 0 16 16">
                <path d="M3.5 2h6l3 3v8.5c0 .6-.4 1-1 1h-8c-.6 0-1-.4-1-1V3c0-.6.4-1 1-1z" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" />
                <path d="M5.5 8h5M5.5 10.5h3.5" stroke="currentColor" stroke-width="1.2" stroke-linecap="round" />
              </svg>
            </span>
            <div class="item-main">
              <div class="item-name ellipsis" :title="item.name">{{ item.name }}</div>
              <div class="item-meta">
                <span class="item-origin ellipsis" :title="item.originalPath">原位置：{{ item.originalPath || item.name }}</span>
                <span class="meta-sep">·</span>
                <span class="item-time" :title="item.deletedAt">{{ formatTime(item.deletedAt) }} 删除</span>
                <span class="meta-sep">·</span>
                <span class="item-size">{{ formatSize(item.size) }}</span>
              </div>
            </div>
            <div class="item-actions">
              <button
                class="btn small primary-ghost"
                :disabled="busyId === item.id || emptying"
                @click="restore(item)"
              >
                恢复
              </button>
              <button
                class="btn small danger-text"
                :disabled="busyId === item.id || emptying"
                @click="deleteForever(item)"
              >
                永久删除
              </button>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.trash-view {
  position: absolute;
  inset: 0;
  overflow: hidden;
  background: var(--bg);
}
.trash-scroll {
  position: absolute;
  inset: 0;
  overflow-y: auto;
}
.trash-inner {
  max-width: 900px;
  margin: 0 auto;
  padding: 36px 32px 56px;
}
.trash-header {
  display: flex;
  align-items: flex-end;
  justify-content: space-between;
  gap: 20px;
  flex-wrap: wrap;
}
.trash-heading {
  display: flex;
  align-items: center;
  gap: 14px;
  min-width: 0;
}
.trash-icon {
  width: 42px;
  height: 42px;
  border-radius: 12px;
  background: var(--bg-sidebar);
  border: 1px solid var(--border);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  color: var(--text-muted);
  flex: none;
}
.trash-heading h1 {
  margin: 0;
  font-size: 22px;
  font-weight: 700;
  color: var(--text-strong);
  letter-spacing: 0.02em;
}
.trash-heading p {
  margin: 4px 0 0;
  font-size: 12.5px;
  color: var(--text-muted);
}
.trash-actions {
  display: flex;
  gap: 8px;
  flex: none;
  flex-wrap: wrap;
}
.btn.danger-outline {
  color: var(--danger);
  border-color: var(--danger);
  background: transparent;
}
.btn.danger-outline:hover:not(:disabled) {
  background: var(--danger);
  border-color: var(--danger);
  color: #fff;
}

.trash-empty {
  margin-top: 72px;
  display: flex;
  flex-direction: column;
  align-items: center;
  text-align: center;
  gap: 6px;
  color: var(--text-muted);
}
.trash-empty .empty-icon {
  color: var(--text-faint);
  opacity: 0.8;
}
.trash-empty h2 {
  margin: 12px 0 0;
  font-size: 17px;
  font-weight: 700;
  color: var(--text-strong);
}
.trash-empty p {
  margin: 0;
  font-size: 13px;
  max-width: 420px;
  line-height: 1.6;
}
.trash-empty .btn {
  margin-top: 12px;
}

.trash-list {
  margin-top: 24px;
  border: 1px solid var(--border);
  border-radius: 12px;
  background: var(--bg-elevated);
  overflow: hidden;
}
.trash-item {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 12px 16px;
  border-bottom: 1px solid var(--border);
  transition: background 0.12s ease;
}
.trash-item:last-child {
  border-bottom: none;
}
.trash-item:hover {
  background: var(--bg-hover);
}
.item-icon {
  width: 34px;
  height: 34px;
  border-radius: 8px;
  background: var(--bg-sidebar);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  color: var(--text-muted);
  flex: none;
}
.item-icon.dir {
  color: #d9a441;
}
.item-main {
  flex: 1;
  min-width: 0;
}
.item-name {
  font-size: 13.5px;
  font-weight: 600;
  color: var(--text-strong);
}
.item-meta {
  margin-top: 3px;
  display: flex;
  align-items: center;
  gap: 6px;
  min-width: 0;
  font-size: 11.5px;
  color: var(--text-faint);
}
.item-origin {
  min-width: 0;
  max-width: 340px;
}
.item-time,
.item-size {
  flex: none;
  white-space: nowrap;
}
.meta-sep {
  flex: none;
  color: var(--text-faint);
}
.item-actions {
  display: flex;
  gap: 6px;
  flex: none;
}
.btn.small {
  height: 28px;
  padding: 0 11px;
  font-size: 12px;
  border-radius: 6px;
}
.btn.primary-ghost {
  color: var(--accent);
  border-color: var(--accent);
  background: transparent;
}
.btn.primary-ghost:hover:not(:disabled) {
  background: var(--accent);
  border-color: var(--accent);
  color: #fff;
}
.btn.danger-text {
  color: var(--danger);
  border-color: var(--border-strong);
  background: transparent;
}
.btn.danger-text:hover:not(:disabled) {
  background: var(--danger);
  border-color: var(--danger);
  color: #fff;
}
</style>
