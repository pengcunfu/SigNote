<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { SessionState } from '@/bridge/contracts'
import {
  adjustFontSize,
  autoCheckForUpdates,
  createWorkspaceDialog,
  importFilesDialog,
  importFolderDialog,
  openFileByPath,
  openFind,
  openSearchPanel,
  requestCloseWindow,
  showStartupNotice,
  toggleSidebar,
} from '@/actions'
import { useAiStore } from '@/stores/ai'
import { useAppStore } from '@/stores/app'
import { useSyncStore } from '@/stores/sync'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useUpdateStore } from '@/stores/update'
import { useWorkspaceStore } from '@/stores/workspace'
import TitleBar from '@/components/TitleBar.vue'
import Sidebar from '@/components/Sidebar.vue'
import TabBar from '@/components/TabBar.vue'
import EditorPane from '@/components/EditorPane.vue'
import WorkspaceHome from '@/components/WorkspaceHome.vue'
import TrashView from '@/components/TrashView.vue'
import StatusBar from '@/components/StatusBar.vue'
import QuickOpen from '@/components/QuickOpen.vue'
import DialogHost from '@/components/DialogHost.vue'
import ContextMenu from '@/components/ContextMenu.vue'
import ToastHost from '@/components/ToastHost.vue'
import SettingsDialog from '@/components/SettingsDialog.vue'
import ShortcutsDialog from '@/components/ShortcutsDialog.vue'
import AuthDialog from '@/components/AuthDialog.vue'
import ProfileDialog from '@/components/ProfileDialog.vue'
import UpdateOverlay from '@/components/UpdateOverlay.vue'
import AiPanel from '@/components/AiPanel.vue'

const app = useAppStore()
const ui = useUiStore()
const workspace = useWorkspaceStore()
const tabs = useTabsStore()
const sync = useSyncStore()
const update = useUpdateStore()
const ai = useAiStore()

const booted = ref(false)
let sessionTimer = 0
let disposed = false

/** 没有打开的笔记时显示「工作空间」页面；有标签页时也可从菜单主动打开 */
const showTrash = computed(() => ui.trashVisible)
const showHome = computed(
  () => !ui.trashVisible && (ui.workspaceHomeVisible || tabs.tabs.length === 0),
)

async function bootstrap(): Promise<void> {
  await app.init()
  sync.init()
  update.init()
  void ai.init()

  rpc.on('window.closeRequested', () => {
    void requestCloseWindow()
  })
  rpc.on('files.changed', (payload) => {
    void workspace.handleFilesChanged(payload)
  })

  await workspace.loadRecent()

  let session: SessionState | null = null
  try {
    session = await rpc.invoke('session.load')
  } catch {
    session = null
  }
  if (session?.sidebarTab === 'files' || session?.sidebarTab === 'search' || session?.sidebarTab === 'outline') {
    ui.sidebarTab = session.sidebarTab
  }

  // 恢复上次激活的工作区
  const restoreActiveId = session?.activeWorkspaceId || session?.workspaceId || workspace.backendCurrentId || null
  if (restoreActiveId && workspace.recent.some((w) => w.id === restoreActiveId)) {
    await workspace.activateWorkspace(restoreActiveId)
  }

  // 恢复各工作区分别打开的标签
  const entries = session?.workspaces?.length
    ? session.workspaces
    : session?.workspaceId
      ? [{
          workspaceId: session.workspaceId,
          openFiles: session.openFiles ?? [],
          activeFile: session.activeFile,
          mode: session.mode,
        }]
      : []
  for (const entry of entries) {
    if (!workspace.recent.some((w) => w.id === entry.workspaceId)) continue
    const restoreMode = entry.mode === 'source' ? 'source' : undefined
    for (const file of entry.openFiles ?? []) {
      await tabs.openFile(file, { workspaceId: entry.workspaceId, activate: false, mode: restoreMode })
    }
    const active = entry.activeFile ? tabs.findByPath(entry.activeFile, entry.workspaceId) : undefined
    if (active) {
      tabs.activate(active.id)
    } else {
      const wsTabs = tabs.tabsOf(entry.workspaceId)
      if (wsTabs.length > 0) tabs.activate(wsTabs[0].id)
    }
  }

  // 通过文件关联 / 命令行启动时打开指定文件
  const launchFile = app.info?.launchFile
  if (launchFile) {
    await openFileByPath(launchFile)
  }

  booted.value = true
  scheduleSessionSave()
  showStartupNotice()

  // 正式版启动后静默检查更新（开发模式不打扰）
  if (app.settings.autoCheckUpdates && !app.info?.devMode) {
    window.setTimeout(() => {
      if (!disposed) void autoCheckForUpdates()
    }, 3000)
  }
}

function scheduleSessionSave(): void {
  if (!booted.value || disposed) return
  window.clearTimeout(sessionTimer)
  sessionTimer = window.setTimeout(() => {
    void saveSession()
  }, 450)
}

async function saveSession(): Promise<void> {
  const active = tabs.activeTab
  const ids = new Set<string>(tabs.allTabs.map((t) => t.workspaceId))
  if (workspace.activeId) ids.add(workspace.activeId)
  const workspaces = [...ids].map((id) => {
    const list = tabs.tabsOf(id)
    const activeTabId = tabs.activeIdFor(id)
    const wsActive = list.find((t) => t.id === activeTabId) ?? null
    return {
      workspaceId: id,
      openFiles: list.map((t) => t.path),
      activeFile: wsActive?.path ?? null,
      mode: wsActive?.mode ?? null,
    }
  })
  const state: SessionState = {
    workspaceId: workspace.activeId ?? null,
    openFiles: tabs.tabs.map((t) => t.path),
    activeFile: active?.path ?? null,
    sidebarTab: ui.sidebarTab,
    mode: active?.mode ?? null,
    activeWorkspaceId: workspace.activeId ?? null,
    workspaces,
  }
  try {
    await rpc.invoke('session.save', { state })
  } catch {
    // 会话保存失败不影响使用
  }
}

watch(
  () => [
    workspace.activeId ?? '',
    tabs.allTabs.map((t) => `${t.workspaceId}:${t.path}`).join('\u0000'),
    Object.entries(tabs.activeByWorkspace)
      .map(([id, tabId]) => `${id}=${tabId ?? ''}`)
      .join('\u0000'),
    ui.sidebarTab,
    tabs.activeTab?.mode ?? '',
  ],
  () => scheduleSessionSave(),
)

watch(
  () => workspace.activeId ?? '',
  () => {
    void sync.refresh()
  },
)

// 打开或切换笔记后自动退出「工作空间」页面
watch(
  () => tabs.activeId,
  (id) => {
    if (id) {
      if (ui.workspaceHomeVisible) ui.workspaceHomeVisible = false
      if (ui.trashVisible) ui.trashVisible = false
    }
  },
)

function isEditableTarget(target: EventTarget | null): boolean {
  const el = target as HTMLElement | null
  if (!el || !el.tagName) return false
  return el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.isContentEditable
}

function onKeyDown(event: KeyboardEvent): void {
  if (event.key === 'Escape') {
    if (ui.dialog) return
    if (ui.authVisible) ui.authVisible = false
    else if (ui.profileVisible) ui.profileVisible = false
    else if (ui.settingsVisible) ui.settingsVisible = false
    return
  }
  const mod = event.ctrlKey || event.metaKey
  if (!mod) return
  if (ui.dialog || ui.quickOpenVisible) return

  // Ctrl+` 全局切换右侧 AI 助手（输入框聚焦时也响应）
  if (event.code === 'Backquote' && !event.shiftKey) {
    event.preventDefault()
    ui.toggleAi()
    return
  }
  // AI 助手面板聚焦时其余快捷键交给面板与输入框自身处理
  const targetEl = event.target as HTMLElement | null
  if (targetEl?.closest?.('.ai-panel')) return

  const key = event.key.toLowerCase()
  const editable = isEditableTarget(event.target)

  if (event.shiftKey) {
    switch (key) {
      case 'f':
        event.preventDefault()
        openSearchPanel()
        return
      case 'l':
        event.preventDefault()
        toggleSidebar()
        return
      case 'n':
        event.preventDefault()
        void createWorkspaceDialog()
        return
      case 'o':
        event.preventDefault()
        void importFolderDialog()
        return
      case 'tab':
        event.preventDefault()
        tabs.cycle(-1)
        return
    }
  }

  switch (key) {
    case 's':
      event.preventDefault()
      void tabs.saveActive()
      return
    case 'n':
      event.preventDefault()
      void tabs.createNote('')
      return
    case 'o':
      event.preventDefault()
      void importFilesDialog()
      return
    case 'w':
      event.preventDefault()
      void tabs.closeActive()
      return
    case 'p':
      event.preventDefault()
      if (workspace.workspace) ui.quickOpenVisible = true
      return
    case 'f':
    case 'h':
      event.preventDefault()
      if (tabs.activeTab) openFind()
      return
    case 'tab':
      event.preventDefault()
      tabs.cycle(1)
      return
    case '/':
      event.preventDefault()
      if (tabs.activeId) tabs.toggleMode(tabs.activeId)
      return
    case ',':
      event.preventDefault()
      if (ui.settingsVisible) ui.settingsVisible = false
      else ui.openSettings()
      return
    case '=':
    case '+':
      event.preventDefault()
      adjustFontSize(1)
      return
    case '-':
      event.preventDefault()
      adjustFontSize(-1)
      return
    case '0':
      if (!editable) {
        event.preventDefault()
        adjustFontSize(0)
      }
      return
  }
}

onMounted(() => {
  window.addEventListener('keydown', onKeyDown)
  void bootstrap().catch((error) => {
    void rpc.invoke('log.error', {
      message: `启动失败：${error instanceof Error ? error.message : String(error)}`,
      stack: error instanceof Error ? error.stack : undefined,
      source: 'app.bootstrap',
    })
  })
})

onBeforeUnmount(() => {
  disposed = true
  window.clearTimeout(sessionTimer)
  window.removeEventListener('keydown', onKeyDown)
})
</script>

<template>
  <div class="app-shell" :class="{ booted }">
    <TitleBar />
    <div class="app-body">
      <Sidebar v-if="app.settings.sidebarVisible" />
      <main class="main-area">
        <TabBar v-if="tabs.tabs.length > 0" />
        <div class="editor-area">
          <EditorPane
            v-for="tab in tabs.tabs"
            v-show="!showHome && !showTrash && tab.id === tabs.activeId"
            :key="tab.id"
            :tab="tab"
            :active="tab.id === tabs.activeId"
          />
          <WorkspaceHome v-if="showHome" />
          <TrashView v-if="showTrash" />
        </div>
      </main>
      <AiPanel v-if="ui.aiMounted" v-show="ui.aiVisible" />
    </div>
    <StatusBar />
    <QuickOpen v-if="ui.quickOpenVisible" />
    <SettingsDialog />
    <ShortcutsDialog />
    <AuthDialog />
    <ProfileDialog />
    <DialogHost />
    <ContextMenu />
    <ToastHost />
    <UpdateOverlay />
  </div>
</template>

<style scoped>
.app-shell {
  height: 100%;
  display: flex;
  flex-direction: column;
  background: var(--bg);
  opacity: 0;
}
.app-shell.booted {
  opacity: 1;
  transition: opacity 0.15s ease;
}
.app-body {
  flex: 1;
  min-height: 0;
  display: flex;
}
.main-area {
  flex: 1;
  min-width: 0;
  display: flex;
  flex-direction: column;
}
.editor-area {
  position: relative;
  flex: 1;
  min-height: 0;
  background: var(--bg);
}
</style>
