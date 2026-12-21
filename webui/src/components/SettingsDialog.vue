<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { syncNowWithToast } from '@/actions'
import { useAppStore } from '@/stores/app'
import { useSyncStore } from '@/stores/sync'
import { useUiStore } from '@/stores/ui'
import { useUpdateStore } from '@/stores/update'
import { useWorkspaceStore } from '@/stores/workspace'

const app = useAppStore()
const ui = useUiStore()
const sync = useSyncStore()
const update = useUpdateStore()
const workspace = useWorkspaceStore()

const serverUrl = ref('')
const username = ref('')
const password = ref('')
const spaceName = ref('')
const selectedSpaceId = ref('')
const authBusy = ref(false)
const syncBusy = ref(false)
const message = ref('')
const messageKind = ref<'error' | 'info'>('error')

function setFontSize(event: Event): void {
  const value = Number((event.target as HTMLInputElement).value)
  void app.updateSettings({ fontSize: value })
}

function setLineWidth(event: Event): void {
  const value = Number((event.target as HTMLInputElement).value)
  void app.updateSettings({ lineWidth: value })
}

function errorText(error: unknown): string {
  return error instanceof Error ? error.message : String(error)
}

function setMessage(text: string, kind: 'error' | 'info'): void {
  message.value = text
  messageKind.value = kind
}

async function loadSpacesSafe(): Promise<void> {
  try {
    await sync.loadSpaces()
    if (sync.status.bound && sync.status.spaceId && sync.spaces.some((s) => s.id === sync.status.spaceId)) {
      selectedSpaceId.value = sync.status.spaceId
    } else if (!sync.spaces.some((s) => s.id === selectedSpaceId.value)) {
      selectedSpaceId.value = sync.spaces[0]?.id ?? ''
    }
  } catch (error) {
    setMessage(`获取同步空间失败：${errorText(error)}`, 'error')
  }
}

watch(
  () => ui.settingsVisible,
  (open) => {
    if (!open) return
    message.value = ''
    void update.refreshInfo()
    void sync.refresh().then(() => {
      if (!serverUrl.value) serverUrl.value = sync.status.serverUrl
      if (!username.value) username.value = sync.status.username
      if (sync.status.loggedIn) void loadSpacesSafe()
    })
  },
)

watch(
  () => sync.status.loggedIn,
  (loggedIn) => {
    if (!loggedIn) return
    if (sync.status.serverUrl) serverUrl.value = sync.status.serverUrl
    if (sync.status.username) username.value = sync.status.username
    void loadSpacesSafe()
  },
)

watch(
  () => sync.status.bound,
  (bound) => {
    if (bound && sync.status.spaceId) selectedSpaceId.value = sync.status.spaceId
  },
)

async function submitAuth(register: boolean): Promise<void> {
  if (authBusy.value) return
  authBusy.value = true
  message.value = ''
  try {
    await sync.login(serverUrl.value.trim(), username.value.trim(), password.value, register)
    password.value = ''
    setMessage(register ? '注册成功，已登录' : '登录成功', 'info')
  } catch (error) {
    setMessage(errorText(error), 'error')
  } finally {
    authBusy.value = false
  }
}

async function handleLogout(): Promise<void> {
  try {
    await sync.logout()
    selectedSpaceId.value = ''
    spaceName.value = ''
    message.value = ''
  } catch (error) {
    setMessage(errorText(error), 'error')
  }
}

async function handleCreateSpace(): Promise<void> {
  const name = spaceName.value.trim()
  if (!name) return
  message.value = ''
  try {
    const space = await sync.createSpace(name)
    selectedSpaceId.value = space.id
    spaceName.value = ''
    setMessage(`已创建同步空间「${space.name}」`, 'info')
  } catch (error) {
    setMessage(errorText(error), 'error')
  }
}

async function handleBind(): Promise<void> {
  const space = sync.spaces.find((s) => s.id === selectedSpaceId.value)
  if (!space) return
  message.value = ''
  try {
    await sync.bindSpace(space)
    await syncNowWithToast()
  } catch (error) {
    setMessage(errorText(error), 'error')
  }
}

async function handleUnbind(): Promise<void> {
  try {
    await sync.unbind()
  } catch (error) {
    setMessage(errorText(error), 'error')
  }
}

async function handleAutoSync(event: Event): Promise<void> {
  try {
    await sync.setAutoSync((event.target as HTMLInputElement).checked)
  } catch (error) {
    setMessage(errorText(error), 'error')
  }
}

async function handleSyncNow(): Promise<void> {
  if (syncBusy.value || sync.status.syncing) return
  syncBusy.value = true
  message.value = ''
  try {
    await syncNowWithToast()
  } finally {
    syncBusy.value = false
  }
}

async function handleCheckUpdates(): Promise<void> {
  try {
    await update.check()
  } catch {
    // 错误信息显示在更新区域
  }
}

async function handleInstallUpdate(): Promise<void> {
  const version = update.availableVersion
  const ok = await ui.confirm({
    title: '发现新版本',
    message: `是否立即下载并安装${version ? ` v${version}` : ''}？更新完成后应用会自动重启。`,
    confirmText: '下载并安装',
  })
  if (!ok) return
  try {
    await update.install(version ?? undefined)
  } catch {
    // 错误信息显示在更新区域
  }
}

async function handleRollback(): Promise<void> {
  const ok = await ui.confirm({
    title: '回滚版本',
    message: '将恢复到更新前的上一版本并重启应用，是否继续？',
    confirmText: '回滚',
    danger: true,
  })
  if (!ok) return
  try {
    await update.rollback()
  } catch {
    // 错误信息显示在更新区域
  }
}

const syncStatusText = computed(() => {
  if (sync.status.syncing) return '正在同步…'
  if (sync.status.lastError) return `上次同步失败：${sync.status.lastError}`
  if (sync.status.lastSyncAt) {
    const summary = sync.status.lastSummary
    const time = new Date(sync.status.lastSyncAt).toLocaleString()
    const parts: string[] = []
    if (summary?.uploaded) parts.push(`上传 ${summary.uploaded}`)
    if (summary?.downloaded) parts.push(`下载 ${summary.downloaded}`)
    if (summary?.deletedLocal) parts.push(`本地删除 ${summary.deletedLocal}`)
    if (summary?.deletedRemote) parts.push(`远端删除 ${summary.deletedRemote}`)
    if (summary?.conflicts) parts.push(`冲突 ${summary.conflicts}`)
    return parts.length ? `上次同步：${time}（${parts.join('，')}）` : `上次同步：${time}`
  }
  return '尚未同步'
})
</script>

<template>
  <div v-if="ui.settingsVisible" class="settings-overlay" @mousedown.self="ui.settingsVisible = false">
    <div class="settings-panel" @keydown.esc.stop="ui.settingsVisible = false">
      <div class="settings-header">
        <span class="settings-title">设置</span>
        <button class="icon-btn" title="关闭 (Esc)" @click="ui.settingsVisible = false">
          <svg width="11" height="11" viewBox="0 0 10 10"><path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.4" /></svg>
        </button>
      </div>

      <div class="settings-body">
        <div class="setting-group-title">外观</div>
        <div class="setting-row">
          <span class="setting-label">主题</span>
          <div class="segmented">
            <button :class="{ active: app.settings.theme === 'light' }" @click="app.updateSettings({ theme: 'light' })">浅色</button>
            <button :class="{ active: app.settings.theme === 'dark' }" @click="app.updateSettings({ theme: 'dark' })">深色</button>
          </div>
        </div>

        <div class="setting-group-title">编辑器</div>
        <div class="setting-row">
          <span class="setting-label">正文字号 <em>{{ app.settings.fontSize }} px</em></span>
          <input
            class="slider"
            type="range"
            min="12"
            max="28"
            step="1"
            :value="app.settings.fontSize"
            @input="setFontSize"
          />
        </div>
        <div class="setting-row">
          <span class="setting-label">正文最大宽度 <em>{{ app.settings.lineWidth }} px</em></span>
          <input
            class="slider"
            type="range"
            min="560"
            max="1200"
            step="20"
            :value="app.settings.lineWidth"
            @input="setLineWidth"
          />
        </div>
        <div class="setting-row">
          <span class="setting-label">自动保存 <em>停止输入约 1 秒后写入磁盘</em></span>
          <label class="switch">
            <input
              type="checkbox"
              :checked="app.settings.autoSave"
              @change="app.updateSettings({ autoSave: ($event.target as HTMLInputElement).checked })"
            />
            <span class="switch-track" />
          </label>
        </div>
        <div class="setting-row">
          <span class="setting-label">新打开笔记的默认模式</span>
          <div class="segmented">
            <button :class="{ active: app.settings.defaultMode === 'wysiwyg' }" @click="app.updateSettings({ defaultMode: 'wysiwyg' })">实时预览</button>
            <button :class="{ active: app.settings.defaultMode === 'source' }" @click="app.updateSettings({ defaultMode: 'source' })">源码模式</button>
          </div>
        </div>

        <div class="setting-group-title">同步</div>

        <template v-if="!sync.status.loggedIn">
          <div class="sync-form">
            <div class="sync-field">
              <label for="sync-server">服务器地址</label>
              <input id="sync-server" v-model="serverUrl" class="sync-input" placeholder="http://localhost:5180" @keydown.enter="submitAuth(false)" />
            </div>
            <div class="sync-field">
              <label for="sync-user">用户名</label>
              <input id="sync-user" v-model="username" class="sync-input" placeholder="3-32 位字母、数字、下划线、短横线或点" @keydown.enter="submitAuth(false)" />
            </div>
            <div class="sync-field">
              <label for="sync-pass">密码</label>
              <input id="sync-pass" v-model="password" class="sync-input" type="password" placeholder="至少 6 位" @keydown.enter="submitAuth(false)" />
            </div>
            <div class="sync-actions">
              <button class="btn primary small" :disabled="authBusy" @click="submitAuth(false)">登录</button>
              <button class="btn small" :disabled="authBusy" @click="submitAuth(true)">注册并登录</button>
            </div>
          </div>
        </template>

        <template v-else>
          <div class="setting-row">
            <span class="setting-label">账号 <em>{{ sync.status.username }} @ {{ sync.status.serverUrl }}</em></span>
            <button class="btn small" @click="handleLogout">退出登录</button>
          </div>

          <template v-if="workspace.workspace">
            <div class="setting-row">
              <span class="setting-label">同步空间</span>
              <div class="sync-inline">
                <select v-model="selectedSpaceId" class="sync-select" :disabled="sync.loadingSpaces">
                  <option value="" disabled>选择同步空间</option>
                  <option v-for="space in sync.spaces" :key="space.id" :value="space.id">
                    {{ space.name }}（{{ space.fileCount }} 个文件）
                  </option>
                </select>
                <button class="btn small" :disabled="!selectedSpaceId || sync.status.bound" @click="handleBind">绑定</button>
              </div>
            </div>
            <div class="setting-row">
              <span class="setting-label">新建同步空间</span>
              <div class="sync-inline">
                <input v-model="spaceName" class="sync-input compact" placeholder="空间名称" @keydown.enter="handleCreateSpace" />
                <button class="btn small" :disabled="!spaceName.trim()" @click="handleCreateSpace">创建</button>
              </div>
            </div>
            <div class="setting-row">
              <span class="setting-label">当前文件夹</span>
              <span v-if="sync.status.bound" class="sync-state">
                已绑定「{{ sync.status.spaceName || sync.status.spaceId }}」
                <button class="link-btn" @click="handleUnbind">解绑</button>
              </span>
              <span v-else class="sync-state muted">未绑定</span>
            </div>
            <div class="setting-row">
              <span class="setting-label">自动同步 <em>保存后自动上传，打开文件夹时自动拉取</em></span>
              <label class="switch">
                <input type="checkbox" :checked="sync.status.autoSync" @change="handleAutoSync" />
                <span class="switch-track" />
              </label>
            </div>
            <div class="setting-row">
              <span class="setting-label">立即同步</span>
              <button class="btn small primary" :disabled="!sync.status.bound || sync.status.syncing" @click="handleSyncNow">
                {{ sync.status.syncing ? '同步中…' : '立即同步' }}
              </button>
            </div>
          </template>
          <div v-else class="sync-hint">打开文件夹后可为当前文件夹绑定同步空间。</div>

          <div class="sync-status-line" :class="{ error: !!sync.status.lastError }">{{ syncStatusText }}</div>
        </template>

        <div class="setting-group-title">更新</div>
        <div class="setting-row">
          <span class="setting-label">当前版本 <em>v{{ update.currentVersion || app.info?.version || '' }}</em></span>
          <button class="btn small" :disabled="update.checking || update.installing" @click="handleCheckUpdates">
            {{ update.checking ? '检查中…' : '检查更新' }}
          </button>
        </div>
        <div class="setting-row">
          <span class="setting-label">启动时自动检查更新 <em>仅正式版生效</em></span>
          <label class="switch">
            <input
              type="checkbox"
              :checked="app.settings.autoCheckUpdates"
              @change="app.updateSettings({ autoCheckUpdates: ($event.target as HTMLInputElement).checked })"
            />
            <span class="switch-track" />
          </label>
        </div>
        <div v-if="update.availableVersion" class="setting-row">
          <span class="setting-label">新版本 <em>v{{ update.availableVersion }}</em></span>
          <button class="btn small primary" :disabled="update.installing" @click="handleInstallUpdate">下载并安装</button>
        </div>
        <div v-if="update.hasBackup" class="setting-row">
          <span class="setting-label">上一版本备份 <em>可回滚到更新前的版本</em></span>
          <button class="btn small" :disabled="update.installing" @click="handleRollback">回滚</button>
        </div>
        <div v-if="update.statusText || update.error" class="sync-status-line" :class="{ error: !!update.error }">
          {{ update.error || update.statusText }}
        </div>

        <div v-if="message" class="sync-message" :class="messageKind">{{ message }}</div>
      </div>

      <div class="settings-footer">
        <span v-if="app.info" class="settings-version">{{ app.info.name }} v{{ app.info.version }}</span>
        <button class="btn primary" @click="ui.settingsVisible = false">完成</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.settings-overlay {
  position: fixed;
  inset: 0;
  background: var(--bg-overlay);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 1450;
}
.settings-panel {
  width: 520px;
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
.settings-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 14px 16px 10px 20px;
}
.settings-title {
  font-size: 15px;
  font-weight: 600;
  color: var(--text-strong);
}
.settings-body {
  padding: 4px 20px 16px;
  overflow-y: auto;
}
.setting-group-title {
  margin: 12px 0 4px;
  font-size: 12px;
  font-weight: 600;
  color: var(--text-faint);
}
.setting-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  min-height: 40px;
  border-bottom: 1px solid var(--border);
}
.setting-row:last-child {
  border-bottom: none;
}
.setting-label {
  font-size: 13px;
  color: var(--text);
  display: flex;
  align-items: baseline;
  gap: 8px;
  min-width: 0;
}
.setting-label em {
  font-style: normal;
  font-size: 11.5px;
  color: var(--text-faint);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  max-width: 240px;
}
.slider {
  width: 160px;
  accent-color: var(--accent);
}
.segmented {
  display: inline-flex;
  padding: 2px;
  border-radius: 7px;
  background: var(--bg-hover);
  flex: none;
}
.segmented button {
  padding: 4px 12px;
  border-radius: 5px;
  font-size: 12.5px;
  color: var(--text-muted);
}
.segmented button.active {
  background: var(--bg-elevated);
  color: var(--text-strong);
  box-shadow: var(--shadow-sm);
  font-weight: 600;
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
.btn.small {
  padding: 3px 10px;
  font-size: 12px;
  flex: none;
}
.sync-form {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 6px 0 4px;
}
.sync-field {
  display: flex;
  align-items: center;
  gap: 10px;
}
.sync-field label {
  width: 72px;
  flex: none;
  font-size: 12.5px;
  color: var(--text-muted);
}
.sync-input,
.sync-select {
  flex: 1;
  min-width: 0;
  height: 28px;
  padding: 0 8px;
  border: 1px solid var(--border-strong);
  border-radius: var(--radius-sm);
  background: var(--bg-input);
  color: var(--text);
  font-size: 12.5px;
}
.sync-input:focus,
.sync-select:focus {
  border-color: var(--accent);
  outline: none;
}
.sync-input.compact {
  width: 130px;
  flex: none;
}
.sync-select {
  width: 190px;
  flex: none;
}
.sync-inline {
  display: flex;
  align-items: center;
  gap: 6px;
}
.sync-actions {
  display: flex;
  gap: 8px;
  padding-left: 82px;
}
.sync-state {
  font-size: 12.5px;
  color: var(--text);
  display: inline-flex;
  align-items: center;
  gap: 6px;
}
.sync-state.muted {
  color: var(--text-faint);
}
.link-btn {
  color: var(--accent);
  font-size: 12px;
  padding: 0 2px;
}
.link-btn:hover {
  text-decoration: underline;
}
.sync-hint,
.sync-status-line {
  padding: 8px 0 2px;
  font-size: 12px;
  color: var(--text-faint);
}
.sync-status-line.error {
  color: var(--danger);
}
.sync-message {
  margin-top: 6px;
  font-size: 12px;
}
.sync-message.error {
  color: var(--danger);
}
.sync-message.info {
  color: var(--success);
}
.settings-footer {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 12px 20px;
  border-top: 1px solid var(--border);
}
.settings-version {
  font-size: 12px;
  color: var(--text-faint);
}
</style>
