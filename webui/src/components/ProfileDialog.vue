<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { logoutAccount, syncNowWithToast } from '@/actions'
import { useSyncStore } from '@/stores/sync'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'

const ui = useUiStore()
const sync = useSyncStore()
const workspace = useWorkspaceStore()

const error = ref('')
const syncingNow = ref(false)

const initial = computed(() => {
  const name = sync.status.username.trim()
  return name ? name[0].toUpperCase() : '?'
})

const lastSyncText = computed(() => {
  if (!sync.status.lastSyncAt) return '尚未备份'
  const date = new Date(sync.status.lastSyncAt)
  return Number.isNaN(date.getTime()) ? sync.status.lastSyncAt : date.toLocaleString()
})

const summaryText = computed(() => {
  const summary = sync.status.lastSummary
  if (!summary) return ''
  const parts: string[] = []
  if (summary.uploaded) parts.push(`上传 ${summary.uploaded}`)
  if (summary.downloaded) parts.push(`下载 ${summary.downloaded}`)
  if (summary.deletedLocal) parts.push(`本地删除 ${summary.deletedLocal}`)
  if (summary.deletedRemote) parts.push(`远端删除 ${summary.deletedRemote}`)
  if (summary.conflicts) parts.push(`冲突 ${summary.conflicts}`)
  return parts.length ? parts.join('，') : '已是最新'
})

async function refreshProfile(): Promise<void> {
  error.value = ''
  await sync.refresh()
  if (!sync.status.loggedIn) return
  try {
    await sync.loadSpaces()
  } catch (err) {
    error.value = `获取备份空间失败：${err instanceof Error ? err.message : String(err)}`
  }
}

watch(
  () => ui.profileVisible,
  (open) => {
    if (open) void refreshProfile()
  },
)

watch(
  () => sync.status.loggedIn,
  (loggedIn) => {
    if (!loggedIn) ui.profileVisible = false
  },
)

function close(): void {
  ui.profileVisible = false
}

function openBackupSettings(): void {
  ui.profileVisible = false
  ui.settingsVisible = true
}

async function handleSyncNow(): Promise<void> {
  if (syncingNow.value || sync.status.syncing) return
  syncingNow.value = true
  try {
    await syncNowWithToast()
  } finally {
    syncingNow.value = false
  }
}

async function handleAutoSync(event: Event): Promise<void> {
  try {
    await sync.setAutoSync((event.target as HTMLInputElement).checked)
  } catch (err) {
    error.value = err instanceof Error ? err.message : String(err)
  }
}

function handleLogout(): void {
  void logoutAccount()
}
</script>

<template>
  <div v-if="ui.profileVisible && sync.status.loggedIn" class="profile-overlay" @mousedown.self="close">
    <div class="profile-card" role="dialog" aria-label="个人信息" @keydown.esc.stop="close">
      <div class="profile-header">
        <span class="profile-title">个人信息</span>
        <button class="icon-btn" title="关闭 (Esc)" @click="close">
          <svg width="11" height="11" viewBox="0 0 10 10"><path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.4" /></svg>
        </button>
      </div>

      <div class="profile-body">
        <div class="profile-account">
          <div class="avatar">{{ initial }}</div>
          <div class="account-text">
            <div class="account-name ellipsis" :title="sync.status.username">{{ sync.status.username }}</div>
            <div class="account-server ellipsis" :title="sync.status.serverUrl">{{ sync.status.serverUrl }}</div>
          </div>
          <span class="status-pill">已登录</span>
        </div>

        <div class="profile-section-title">账号信息</div>
        <div class="info-row">
          <span class="info-label">用户名</span>
          <span class="info-value ellipsis" :title="sync.status.username">{{ sync.status.username }}</span>
        </div>
        <div class="info-row">
          <span class="info-label">服务器地址</span>
          <span class="info-value ellipsis" :title="sync.status.serverUrl">{{ sync.status.serverUrl }}</span>
        </div>
        <div class="info-row">
          <span class="info-label">自动备份（实时）</span>
          <label class="switch">
            <input type="checkbox" :checked="sync.status.autoSync" @change="handleAutoSync" />
            <span class="switch-track" />
          </label>
        </div>

        <div class="profile-section-title">云端备份</div>
        <div class="info-row">
          <span class="info-label">当前文件夹</span>
          <span v-if="workspace.workspace" class="info-value ellipsis" :title="workspace.workspace.path">
            {{ workspace.workspace.name }}
          </span>
          <span v-else class="info-value muted">未打开文件夹</span>
        </div>
        <div class="info-row">
          <span class="info-label">备份空间</span>
          <span v-if="sync.status.bound" class="info-value ellipsis">
            {{ sync.status.spaceName || sync.status.spaceId }}
          </span>
          <span v-else class="info-value muted">未绑定</span>
        </div>
        <div class="info-row">
          <span class="info-label">上次备份</span>
          <span class="info-value" :class="{ muted: !sync.status.lastSyncAt }">{{ lastSyncText }}</span>
        </div>
        <div v-if="summaryText" class="info-row">
          <span class="info-label">上次结果</span>
          <span class="info-value">{{ summaryText }}</span>
        </div>
        <div v-if="sync.status.lastError" class="profile-error">上次备份失败：{{ sync.status.lastError }}</div>

        <div class="profile-section-title">云端备份空间（{{ sync.spaces.length }}）</div>
        <div v-if="sync.spaces.length > 0" class="space-list">
          <div
            v-for="space in sync.spaces"
            :key="space.id"
            class="space-item"
            :class="{ current: sync.status.bound && space.id === sync.status.spaceId }"
          >
            <span class="space-name ellipsis">{{ space.name }}</span>
            <span class="space-meta">{{ space.fileCount }} 个文件</span>
            <span v-if="sync.status.bound && space.id === sync.status.spaceId" class="space-current">当前</span>
          </div>
        </div>
        <div v-else class="profile-empty">还没有备份空间，可在「备份设置」中创建并绑定当前文件夹。</div>

        <div v-if="error" class="profile-error">{{ error }}</div>
      </div>

      <div class="profile-footer">
        <button class="btn small danger" @click="handleLogout">退出登录</button>
        <div class="footer-spacer" />
        <button class="btn small" @click="openBackupSettings">备份设置…</button>
        <button
          v-if="sync.status.bound"
          class="btn small primary"
          :disabled="syncingNow || sync.status.syncing"
          @click="handleSyncNow"
        >
          {{ syncingNow || sync.status.syncing ? '备份中…' : '立即备份' }}
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.profile-overlay {
  position: fixed;
  inset: 0;
  background: var(--bg-overlay);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 1460;
}
.profile-card {
  width: 460px;
  max-width: calc(100vw - 48px);
  max-height: calc(100vh - 80px);
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 12px;
  box-shadow: var(--shadow);
  display: flex;
  flex-direction: column;
  overflow: hidden;
}
.profile-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 14px 14px 10px 20px;
}
.profile-title {
  font-size: 15px;
  font-weight: 600;
  color: var(--text-strong);
}
.profile-body {
  padding: 4px 20px 14px;
  overflow-y: auto;
}
.profile-account {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 8px 0 14px;
}
.avatar {
  width: 46px;
  height: 46px;
  border-radius: 50%;
  background: var(--accent);
  color: #fff;
  display: flex;
  align-items: center;
  justify-content: center;
  font-size: 20px;
  font-weight: 700;
  flex: none;
}
.account-text {
  flex: 1;
  min-width: 0;
}
.account-name {
  font-size: 15px;
  font-weight: 600;
  color: var(--text-strong);
}
.account-server {
  margin-top: 3px;
  font-size: 12px;
  color: var(--text-faint);
}
.status-pill {
  flex: none;
  padding: 2px 8px;
  border-radius: 10px;
  font-size: 11.5px;
  color: var(--success);
  background: color-mix(in srgb, var(--success) 14%, transparent);
}
.profile-section-title {
  margin: 12px 0 2px;
  font-size: 12px;
  font-weight: 600;
  color: var(--text-faint);
}
.info-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  min-height: 36px;
  border-bottom: 1px solid var(--border);
}
.info-row:last-of-type {
  border-bottom: none;
}
.info-label {
  flex: none;
  font-size: 12.5px;
  color: var(--text-muted);
}
.info-value {
  min-width: 0;
  font-size: 12.5px;
  color: var(--text);
  text-align: right;
}
.info-value.muted {
  color: var(--text-faint);
}
.switch {
  position: relative;
  display: inline-flex;
  flex: none;
  cursor: pointer;
}
.switch input {
  position: absolute;
  opacity: 0;
  width: 0;
  height: 0;
}
.switch-track {
  width: 36px;
  height: 20px;
  border-radius: 10px;
  background: var(--border-strong);
  position: relative;
  transition: background 0.15s ease;
}
.switch-track::after {
  content: '';
  position: absolute;
  left: 2px;
  top: 2px;
  width: 16px;
  height: 16px;
  border-radius: 50%;
  background: #fff;
  transition: transform 0.15s ease;
  box-shadow: 0 1px 2px rgba(0, 0, 0, 0.25);
}
.switch input:checked + .switch-track {
  background: var(--accent);
}
.switch input:checked + .switch-track::after {
  transform: translateX(16px);
}
.space-list {
  margin-top: 6px;
  border: 1px solid var(--border);
  border-radius: 8px;
  overflow: hidden;
}
.space-item {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 8px 10px;
  font-size: 12.5px;
  border-bottom: 1px solid var(--border);
}
.space-item:last-child {
  border-bottom: none;
}
.space-item.current {
  background: var(--accent-soft);
}
.space-name {
  flex: 1;
  min-width: 0;
  color: var(--text-strong);
}
.space-meta {
  flex: none;
  color: var(--text-faint);
  font-size: 12px;
}
.space-current {
  flex: none;
  color: var(--accent);
  font-size: 11.5px;
  font-weight: 600;
}
.profile-empty {
  padding: 10px 0 2px;
  font-size: 12px;
  color: var(--text-faint);
  line-height: 1.6;
}
.profile-error {
  padding: 8px 0 0;
  font-size: 12px;
  color: var(--danger);
  word-break: break-word;
}
.profile-footer {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 12px 20px;
  border-top: 1px solid var(--border);
}
.footer-spacer {
  flex: 1;
}
.btn.small {
  padding: 3px 10px;
  font-size: 12px;
  flex: none;
}
</style>
