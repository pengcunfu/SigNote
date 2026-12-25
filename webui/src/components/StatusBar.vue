<script setup lang="ts">
import { computed } from 'vue'
import { openAuthDialog, openProfileDialog, syncNowWithToast } from '@/actions'
import { useAppStore } from '@/stores/app'
import { useSyncStore } from '@/stores/sync'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'

const app = useAppStore()
const tabs = useTabsStore()
const ui = useUiStore()
const workspace = useWorkspaceStore()
const sync = useSyncStore()

const tab = computed(() => tabs.activeTab)

const syncLabel = computed(() => {
  if (sync.status.syncing) return '备份中…'
  if (!sync.status.loggedIn || !sync.status.bound) return '云端备份'
  if (sync.status.lastError) return '备份失败'
  return '已备份'
})

const syncTitle = computed(() => {
  if (!sync.status.loggedIn) return '点击登录云端备份账号'
  if (!sync.status.bound) return '当前文件夹尚未绑定备份空间，点击设置'
  if (sync.status.lastError) return `上次备份失败：${sync.status.lastError}`
  if (sync.status.syncing) return '正在备份…'
  const time = sync.status.lastSyncAt ? new Date(sync.status.lastSyncAt).toLocaleString() : ''
  return `备份空间：${sync.status.spaceName || sync.status.spaceId}${time ? `（上次备份 ${time}）` : ''}，点击立即备份`
})

function handleSyncClick(): void {
  if (!sync.status.loggedIn) {
    openAuthDialog()
    return
  }
  if (!sync.status.bound) {
    openProfileDialog()
    return
  }
  void syncNowWithToast()
}

const saveState = computed<{ text: string; kind: 'clean' | 'dirty' | 'saving' | 'error' }>(() => {
  const current = tab.value
  if (!current) return { text: '', kind: 'clean' }
  if (current.external?.kind === 'deleted') return { text: '文件已删除', kind: 'error' }
  if (current.conflict || current.saveError) return { text: '保存失败', kind: 'error' }
  if (current.saving) return { text: '正在保存…', kind: 'saving' }
  if (current.content !== current.savedContent) {
    return app.settings.autoSave ? { text: '待自动保存', kind: 'dirty' } : { text: '未保存', kind: 'dirty' }
  }
  return { text: '已保存', kind: 'clean' }
})

function toggleSidebar(): void {
  void app.updateSettings({ sidebarVisible: !app.settings.sidebarVisible })
}

function toggleMode(): void {
  if (tabs.activeId) tabs.toggleMode(tabs.activeId)
}
</script>

<template>
  <footer class="statusbar">
    <div class="status-left">
      <button
        class="status-btn"
        :class="{ active: app.settings.sidebarVisible }"
        title="切换侧边栏 (Ctrl+Shift+L)"
        @click="toggleSidebar"
      >
        <svg width="14" height="14" viewBox="0 0 16 16">
          <rect x="1.5" y="2.5" width="13" height="11" rx="2" fill="none" stroke="currentColor" stroke-width="1.2" />
          <path d="M6 2.5v11" stroke="currentColor" stroke-width="1.2" />
        </svg>
      </button>
      <button
        v-if="tab"
        class="status-btn mode-btn"
        :class="{ active: tab.mode === 'source' }"
        :title="tab.mode === 'source' ? '切换回所见即所得 (Ctrl+/)' : '切换到源码模式 (Ctrl+/)'"
        @click="toggleMode"
      >
        <svg width="14" height="14" viewBox="0 0 16 16">
          <path d="M5.5 4.5L2 8l3.5 3.5M10.5 4.5L14 8l-3.5 3.5M9 3l-2 10" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
        <span>{{ tab.mode === 'source' ? '源码模式' : '实时预览' }}</span>
      </button>
      <span v-if="workspace.workspace" class="status-workspace ellipsis" :title="workspace.workspace.path">
        {{ workspace.workspace.name }}
      </span>
      <button
        v-if="workspace.workspace"
        class="status-btn sync-btn"
        :class="{ active: sync.status.syncing, error: !!sync.status.lastError }"
        :title="syncTitle"
        @click="handleSyncClick"
      >
        <svg width="13" height="13" viewBox="0 0 16 16">
          <path d="M13.5 8a5.5 5.5 0 0 1-9.6 3.7M2.5 8a5.5 5.5 0 0 1 9.6-3.7" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" />
          <path d="M12.4 1.8v2.8H9.6M3.6 14.2v-2.8h2.8" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
        <span>{{ syncLabel }}</span>
      </button>
    </div>
    <div class="status-right">
      <template v-if="tab">
        <span class="status-item" title="字数">{{ tab.wordCount }} 字</span>
        <span class="status-item" title="字符数（不含空白）">{{ tab.charCount }} 字符</span>
        <span class="status-item" title="行数">{{ tab.lineCount }} 行</span>
        <span class="status-sep" />
        <span class="status-item save-state" :class="saveState.kind">{{ saveState.text }}</span>
      </template>
      <button
        class="status-btn"
        :class="{ active: ui.terminalVisible }"
        title="Claude Code 终端 (Ctrl+`)"
        @click="ui.toggleTerminal()"
      >
        <svg width="14" height="14" viewBox="0 0 16 16">
          <rect x="1.5" y="2.5" width="13" height="11" rx="2" fill="none" stroke="currentColor" stroke-width="1.2" />
          <path d="M4.5 6l2 2-2 2M8.2 10h3.2" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>
      <button class="status-btn" :title="app.isDark ? '切换到浅色主题' : '切换到深色主题'" @click="app.toggleTheme()">
        <svg v-if="!app.isDark" width="14" height="14" viewBox="0 0 16 16">
          <circle cx="8" cy="8" r="3" fill="none" stroke="currentColor" stroke-width="1.3" />
          <path d="M8 1.5v1.6M8 12.9v1.6M1.5 8h1.6M12.9 8h1.6M3.4 3.4l1.1 1.1M11.5 11.5l1.1 1.1M12.6 3.4l-1.1 1.1M4.5 11.5l-1.1 1.1" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" />
        </svg>
        <svg v-else width="14" height="14" viewBox="0 0 16 16">
          <path d="M13.5 9.8A5.8 5.8 0 0 1 6.2 2.5a5.8 5.8 0 1 0 7.3 7.3z" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" />
        </svg>
      </button>
      <button class="status-btn" title="设置 (Ctrl+,)" @click="ui.settingsVisible = true">
        <svg width="14" height="14" viewBox="0 0 16 16">
          <circle cx="8" cy="8" r="2.1" fill="none" stroke="currentColor" stroke-width="1.3" />
          <path d="M8 1.5v1.6M8 12.9v1.6M1.5 8h1.6M12.9 8h1.6M3.4 3.4l1.1 1.1M11.5 11.5l1.1 1.1M12.6 3.4l-1.1 1.1M4.5 11.5l-1.1 1.1" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" />
        </svg>
      </button>
    </div>
  </footer>
</template>

<style scoped>
.statusbar {
  height: var(--statusbar-height);
  flex: none;
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 0 6px;
  background: var(--bg-chrome);
  border-top: 1px solid var(--border);
  font-size: 12px;
  color: var(--text-muted);
  user-select: none;
}
.status-left,
.status-right {
  display: flex;
  align-items: center;
  gap: 2px;
  min-width: 0;
  height: 100%;
}
.status-btn {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  height: 20px;
  padding: 0 6px;
  border-radius: 4px;
  color: var(--text-muted);
  font-size: 12px;
}
.status-btn:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.status-btn.active {
  color: var(--accent);
}
.mode-btn.active {
  color: var(--accent);
  font-weight: 600;
}
.status-workspace {
  margin-left: 6px;
  padding-left: 10px;
  border-left: 1px solid var(--border);
  max-width: 180px;
  color: var(--text-faint);
}
.status-item {
  padding: 0 6px;
  white-space: nowrap;
}
.status-sep {
  width: 1px;
  height: 12px;
  background: var(--border);
  margin: 0 4px;
}
.save-state.clean {
  color: var(--text-faint);
}
.save-state.dirty,
.save-state.saving {
  color: var(--warning-text);
}
.save-state.error {
  color: var(--danger);
}
.sync-btn {
  margin-left: 4px;
}
.sync-btn.error {
  color: var(--danger);
}
</style>
