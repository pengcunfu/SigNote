<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { logoutAccount, openAuthDialog, openProfileDialog, syncNowWithToast } from '@/actions'
import { useAiStore } from '@/stores/ai'
import { useAppStore } from '@/stores/app'
import { useSyncStore } from '@/stores/sync'
import { useUiStore, type SettingsTab } from '@/stores/ui'
import { useUpdateStore } from '@/stores/update'
import { useWorkspaceStore } from '@/stores/workspace'

const app = useAppStore()
const ui = useUiStore()
const sync = useSyncStore()
const update = useUpdateStore()
const workspace = useWorkspaceStore()
const ai = useAiStore()

const activeTab = ref<SettingsTab>('appearance')

const tabs: { id: SettingsTab; label: string }[] = [
  { id: 'appearance', label: '外观' },
  { id: 'editor', label: '编辑器' },
  { id: 'ai', label: 'AI 助手' },
  { id: 'sync', label: '云端备份' },
  { id: 'update', label: '更新' },
]

interface AiProviderPreset {
  id: string
  label: string
  baseUrl: string
  model: string
}

const aiPresets: AiProviderPreset[] = [
  { id: 'deepseek', label: 'DeepSeek', baseUrl: 'https://api.deepseek.com', model: 'deepseek-chat' },
  {
    id: 'qwen',
    label: '通义千问（DashScope）',
    baseUrl: 'https://dashscope.aliyuncs.com/compatible-mode/v1',
    model: 'qwen-plus',
  },
  { id: 'zhipu', label: '智谱 GLM', baseUrl: 'https://open.bigmodel.cn/api/paas/v4', model: 'glm-4-flash' },
  { id: 'moonshot', label: 'Kimi（Moonshot）', baseUrl: 'https://api.moonshot.cn/v1', model: 'moonshot-v1-8k' },
  { id: 'openai', label: 'OpenAI', baseUrl: 'https://api.openai.com/v1', model: 'gpt-4o-mini' },
  {
    id: 'siliconflow',
    label: '硅基流动',
    baseUrl: 'https://api.siliconflow.cn/v1',
    model: 'deepseek-ai/DeepSeek-V3',
  },
  { id: 'custom', label: '自定义（OpenAI 兼容）', baseUrl: '', model: '' },
]

const aiProvider = ref('deepseek')
const aiBaseUrl = ref('')
const aiModel = ref('')
const aiTemperature = ref(0.3)
const aiApiKey = ref('')
const aiMessage = ref('')
const aiMessageKind = ref<'error' | 'info'>('error')
const aiBusy = ref(false)

function loadAiDraft(): void {
  const config = ai.config
  aiProvider.value = aiPresets.some((item) => item.id === config.provider) ? config.provider : 'custom'
  aiBaseUrl.value = config.baseUrl
  aiModel.value = config.model
  aiTemperature.value = Number.isFinite(config.temperature) ? config.temperature : 0.3
  aiApiKey.value = ''
}

function selectTab(tab: SettingsTab): void {
  activeTab.value = tab
  ui.settingsTab = tab
}

function onAiProviderChange(event: Event): void {
  const value = (event.target as HTMLSelectElement).value
  aiProvider.value = value
  const preset = aiPresets.find((item) => item.id === value)
  if (preset && preset.id !== 'custom') {
    aiBaseUrl.value = preset.baseUrl
    aiModel.value = preset.model
  }
  aiMessage.value = ''
}

async function handleSaveAi(): Promise<boolean> {
  aiMessage.value = ''
  try {
    const apiKey = aiApiKey.value.trim()
    await ai.saveConfig({
      provider: aiProvider.value,
      baseUrl: aiBaseUrl.value.trim(),
      model: aiModel.value.trim(),
      temperature: aiTemperature.value,
      ...(apiKey ? { apiKey } : {}),
    })
    aiApiKey.value = ''
    loadAiDraft()
    aiMessageKind.value = 'info'
    aiMessage.value = '已保存 AI 助手配置'
    return true
  } catch (error) {
    aiMessageKind.value = 'error'
    aiMessage.value = `保存失败：${errorText(error)}`
    return false
  }
}

async function handleTestAi(): Promise<void> {
  if (aiBusy.value) return
  aiBusy.value = true
  try {
    const saved = await handleSaveAi()
    if (!saved) return
    const result = await ai.testConnection()
    aiMessageKind.value = result.ok ? 'info' : 'error'
    aiMessage.value = result.message
  } catch (error) {
    aiMessageKind.value = 'error'
    aiMessage.value = `测试失败：${errorText(error)}`
  } finally {
    aiBusy.value = false
  }
}

async function handleClearAiKey(): Promise<void> {
  try {
    await ai.saveConfig({ clearApiKey: true })
    aiApiKey.value = ''
    aiMessageKind.value = 'info'
    aiMessage.value = '已清除保存的 API Key'
  } catch (error) {
    aiMessageKind.value = 'error'
    aiMessage.value = `清除失败：${errorText(error)}`
  }
}

const spaceName = ref('')
const selectedSpaceId = ref('')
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
    activeTab.value = ui.settingsTab || 'appearance'
    aiMessage.value = ''
    void ai.loadConfig().then(() => loadAiDraft())
    void update.refreshInfo()
    void sync.refresh().then(() => {
      if (sync.status.loggedIn) void loadSpacesSafe()
    })
  },
)

watch(
  () => sync.status.loggedIn,
  (loggedIn) => {
    if (!loggedIn) return
    void loadSpacesSafe()
  },
)

watch(
  () => sync.status.bound,
  (bound) => {
    if (bound && sync.status.spaceId) selectedSpaceId.value = sync.status.spaceId
  },
)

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

async function handleQuickBackup(): Promise<void> {
  const ws = workspace.workspace
  if (!ws) return
  message.value = ''
  try {
    const space = await sync.createSpace(ws.name?.trim() || '我的笔记')
    selectedSpaceId.value = space.id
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
  if (sync.status.syncing) return '正在备份…'
  if (sync.status.lastError) return `上次备份失败：${sync.status.lastError}`
  if (sync.status.lastSyncAt) {
    const summary = sync.status.lastSummary
    const time = new Date(sync.status.lastSyncAt).toLocaleString()
    const parts: string[] = []
    if (summary?.uploaded) parts.push(`上传 ${summary.uploaded}`)
    if (summary?.downloaded) parts.push(`下载 ${summary.downloaded}`)
    if (summary?.deletedLocal) parts.push(`本地删除 ${summary.deletedLocal}`)
    if (summary?.deletedRemote) parts.push(`远端删除 ${summary.deletedRemote}`)
    if (summary?.conflicts) parts.push(`冲突 ${summary.conflicts}`)
    return parts.length ? `上次备份：${time}（${parts.join('，')}）` : `上次备份：${time}`
  }
  return '尚未备份'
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

      <div class="settings-main">
        <nav class="settings-nav" role="tablist" aria-label="设置分类">
          <button
            v-for="tab in tabs"
            :key="tab.id"
            class="nav-item"
            :class="{ active: activeTab === tab.id }"
            role="tab"
            :aria-selected="activeTab === tab.id"
            @click="selectTab(tab.id)"
          >
            <svg
              v-if="tab.id === 'appearance'"
              class="nav-icon"
              viewBox="0 0 16 16"
              fill="none"
              stroke="currentColor"
              stroke-width="1.3"
              stroke-linecap="round"
            >
              <circle cx="8" cy="8" r="3.1" />
              <path d="M8 1.2v1.8M8 13v1.8M1.2 8H3M13 8h1.8M3.2 3.2l1.3 1.3M11.5 11.5l1.3 1.3M12.8 3.2l-1.3 1.3M4.5 11.5l-1.3 1.3" />
            </svg>
            <svg
              v-else-if="tab.id === 'editor'"
              class="nav-icon"
              viewBox="0 0 16 16"
              fill="none"
              stroke="currentColor"
              stroke-width="1.3"
              stroke-linecap="round"
              stroke-linejoin="round"
            >
              <path d="M10.8 2.4l2.8 2.8-8 8H2.8v-2.8z" />
              <path d="M9.3 3.9l2.8 2.8" />
            </svg>
            <svg
              v-else-if="tab.id === 'ai'"
              class="nav-icon"
              viewBox="0 0 16 16"
              fill="none"
              stroke="currentColor"
              stroke-width="1.3"
              stroke-linecap="round"
              stroke-linejoin="round"
            >
              <path d="M7.4 2.2l1.3 3.7 3.7 1.3-3.7 1.3-1.3 3.7-1.3-3.7-3.7-1.3 3.7-1.3z" />
              <path d="M12.6 1.8v2.4M11.4 3h2.4" />
            </svg>
            <svg
              v-else-if="tab.id === 'sync'"
              class="nav-icon"
              viewBox="0 0 16 16"
              fill="none"
              stroke="currentColor"
              stroke-width="1.3"
              stroke-linecap="round"
              stroke-linejoin="round"
            >
              <path d="M4.6 12.4h7a2.9 2.9 0 0 0 .4-5.77A4.4 4.4 0 0 0 3.7 7.6a2.5 2.5 0 0 0 .9 4.8z" />
            </svg>
            <svg
              v-else
              class="nav-icon"
              viewBox="0 0 16 16"
              fill="none"
              stroke="currentColor"
              stroke-width="1.3"
              stroke-linecap="round"
              stroke-linejoin="round"
            >
              <path d="M8 2.2v8M4.8 7.2L8 10.4l3.2-3.2" />
              <path d="M3 13.4h10" />
            </svg>
            <span>{{ tab.label }}</span>
          </button>
        </nav>

        <div class="settings-content">
          <section v-if="activeTab === 'appearance'" class="tab-pane">
            <div class="pane-head">
              <div class="pane-title">外观</div>
              <div class="pane-desc">界面主题与显示风格</div>
            </div>
            <div class="setting-row">
              <span class="setting-label">主题</span>
              <div class="segmented">
                <button :class="{ active: app.settings.theme === 'light' }" @click="app.updateSettings({ theme: 'light' })">浅色</button>
                <button :class="{ active: app.settings.theme === 'dark' }" @click="app.updateSettings({ theme: 'dark' })">深色</button>
              </div>
            </div>
          </section>

          <section v-else-if="activeTab === 'editor'" class="tab-pane">
            <div class="pane-head">
              <div class="pane-title">编辑器</div>
              <div class="pane-desc">字号、行宽与写作行为</div>
            </div>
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
          </section>

          <section v-else-if="activeTab === 'ai'" class="tab-pane">
            <div class="pane-head">
              <div class="pane-title">AI 助手</div>
              <div class="pane-desc">配置 OpenAI 兼容的大模型接口，API Key 只保存在本机</div>
            </div>
            <div class="setting-row">
              <span class="setting-label">服务商</span>
              <select class="sync-select" :value="aiProvider" @change="onAiProviderChange">
                <option v-for="preset in aiPresets" :key="preset.id" :value="preset.id">{{ preset.label }}</option>
              </select>
            </div>
            <div class="setting-row">
              <span class="setting-label">接口地址 <em>Base URL</em></span>
              <input
                v-model="aiBaseUrl"
                class="sync-input ai-field"
                placeholder="https://api.deepseek.com"
                spellcheck="false"
              />
            </div>
            <div class="setting-row">
              <span class="setting-label">
                API Key
                <em v-if="ai.config.hasApiKey">
                  已配置 {{ ai.config.apiKeyMasked }}<template v-if="ai.config.apiKeyFromEnv">（环境变量优先）</template>
                </em>
                <em v-else>未配置</em>
              </span>
              <div class="sync-inline">
                <input
                  v-model="aiApiKey"
                  class="sync-input ai-field"
                  type="password"
                  autocomplete="off"
                  :placeholder="ai.config.hasApiKey ? '留空保持不变' : 'sk-...'"
                />
                <button
                  v-if="ai.config.hasApiKey && !ai.config.apiKeyFromEnv"
                  class="btn small"
                  @click="handleClearAiKey"
                >
                  清除
                </button>
              </div>
            </div>
            <div class="setting-row">
              <span class="setting-label">模型</span>
              <input v-model="aiModel" class="sync-input ai-field" placeholder="deepseek-chat" spellcheck="false" />
            </div>
            <div class="setting-row">
              <span class="setting-label">
                温度 <em>{{ aiTemperature.toFixed(1) }}：越低越稳定，越高越有创造性</em>
              </span>
              <input
                v-model.number="aiTemperature"
                class="slider"
                type="range"
                min="0"
                max="1.2"
                step="0.1"
              />
            </div>
            <div class="ai-settings-actions">
              <button class="btn primary small" :disabled="aiBusy" @click="handleSaveAi">保存</button>
              <button class="btn small" :disabled="aiBusy" @click="handleTestAi">
                {{ aiBusy ? '测试中…' : '保存并测试连接' }}
              </button>
              <span class="ai-env-hint">也可通过环境变量 SIGNOTE_AI_API_KEY / SIGNOTE_AI_BASE_URL / SIGNOTE_AI_MODEL 覆盖</span>
            </div>
            <div v-if="aiMessage" class="sync-message" :class="aiMessageKind">{{ aiMessage }}</div>
          </section>

          <section v-else-if="activeTab === 'sync'" class="tab-pane">
            <div class="pane-head">
              <div class="pane-title">云端备份</div>
              <div class="pane-desc">账号登录、备份空间与自动同步</div>
            </div>

            <template v-if="!sync.status.loggedIn">
              <div class="sync-hint">登录账号后即可把当前工作区备份到云端，多台设备绑定同一备份空间即可互相同步。</div>
              <div class="sync-actions">
                <button class="btn primary small" @click="openAuthDialog()">登录 / 注册账号…</button>
              </div>
            </template>

            <template v-else>
              <div class="setting-row">
                <span class="setting-label">账号 <em>{{ sync.status.username }} @ {{ sync.status.serverUrl }}</em></span>
                <div class="sync-inline">
                  <button class="btn small" @click="openProfileDialog()">个人信息</button>
                  <button class="btn small" @click="logoutAccount()">退出登录</button>
                </div>
              </div>

              <template v-if="workspace.workspace">
                <div class="setting-row">
                  <span class="setting-label">备份空间</span>
                  <div class="sync-inline">
                    <select v-model="selectedSpaceId" class="sync-select" :disabled="sync.loadingSpaces">
                      <option value="" disabled>选择备份空间</option>
                      <option v-for="space in sync.spaces" :key="space.id" :value="space.id">
                        {{ space.name }}（{{ space.fileCount }} 个文件）
                      </option>
                    </select>
                    <button class="btn small" :disabled="!selectedSpaceId || sync.status.bound" @click="handleBind">绑定并备份</button>
                  </div>
                </div>
                <div class="setting-row">
                  <span class="setting-label">新建备份空间</span>
                  <div class="sync-inline">
                    <input v-model="spaceName" class="sync-input compact" placeholder="空间名称" @keydown.enter="handleCreateSpace" />
                    <button class="btn small" :disabled="!spaceName.trim()" @click="handleCreateSpace">创建</button>
                  </div>
                </div>
                <div class="setting-row">
                  <span class="setting-label">当前工作区</span>
                  <span v-if="sync.status.bound" class="sync-state">
                    已绑定「{{ sync.status.spaceName || sync.status.spaceId }}」
                    <button class="link-btn" @click="handleUnbind">解绑</button>
                  </span>
                  <span v-else class="sync-state muted">未绑定</span>
                </div>
                <div v-if="!sync.status.bound && sync.spaces.length === 0" class="setting-row">
                  <span class="setting-label">一键开启 <em>自动创建备份空间并绑定当前工作区</em></span>
                  <button class="btn small primary" :disabled="sync.status.syncing" @click="handleQuickBackup">备份当前工作区</button>
                </div>
                <div class="setting-row">
                  <span class="setting-label">自动备份 <em>实时自动备份：保存后自动上传，定时拉取云端变更</em></span>
                  <label class="switch">
                    <input type="checkbox" :checked="sync.status.autoSync" @change="handleAutoSync" />
                    <span class="switch-track" />
                  </label>
                </div>
                <div class="setting-row">
                  <span class="setting-label">立即备份</span>
                  <button class="btn small primary" :disabled="!sync.status.bound || sync.status.syncing" @click="handleSyncNow">
                    {{ sync.status.syncing ? '备份中…' : '立即备份' }}
                  </button>
                </div>
              </template>
              <div v-else class="sync-hint">打开工作区后可为当前工作区绑定云端备份空间。</div>

              <div class="sync-status-line" :class="{ error: !!sync.status.lastError }">{{ syncStatusText }}</div>
            </template>

            <div v-if="message" class="sync-message" :class="messageKind">{{ message }}</div>
          </section>

          <section v-else class="tab-pane">
            <div class="pane-head">
              <div class="pane-title">更新</div>
              <div class="pane-desc">版本信息与自动更新</div>
            </div>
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
          </section>
        </div>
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
  width: 720px;
  max-width: calc(100vw - 48px);
  height: 540px;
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
.settings-main {
  flex: 1;
  min-height: 0;
  display: flex;
}
.settings-nav {
  width: 152px;
  flex: none;
  padding: 6px 8px 10px;
  border-right: 1px solid var(--border);
  background: var(--bg-sidebar);
  display: flex;
  flex-direction: column;
  gap: 2px;
  overflow-y: auto;
}
.nav-item {
  display: flex;
  align-items: center;
  gap: 8px;
  width: 100%;
  padding: 7px 10px;
  border-radius: 6px;
  font-size: 13px;
  color: var(--text-muted);
  text-align: left;
  transition: background 0.12s ease, color 0.12s ease;
}
.nav-item:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.nav-item.active {
  background: var(--bg-selected);
  color: var(--accent);
  font-weight: 600;
}
.nav-icon {
  width: 15px;
  height: 15px;
  flex: none;
}
.settings-content {
  flex: 1;
  min-width: 0;
  padding: 4px 24px 16px;
  overflow-y: auto;
}
.pane-head {
  padding: 8px 0 4px;
}
.pane-title {
  font-size: 14px;
  font-weight: 600;
  color: var(--text-strong);
}
.pane-desc {
  margin-top: 2px;
  font-size: 12px;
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
  max-width: 320px;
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
.ai-field {
  width: 240px;
  flex: none;
}
.ai-settings-actions {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  padding: 12px 0 4px;
}
.ai-env-hint {
  font-size: 11px;
  color: var(--text-faint);
  line-height: 1.4;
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
  padding-top: 8px;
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
@media (max-width: 600px) {
  .settings-main {
    flex-direction: column;
  }
  .settings-nav {
    width: auto;
    flex-direction: row;
    border-right: none;
    border-bottom: 1px solid var(--border);
    padding: 6px 8px;
  }
  .nav-item {
    width: auto;
    flex: none;
  }
}
</style>
