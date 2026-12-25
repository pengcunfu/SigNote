<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { SessionState } from '@/bridge/contracts'
import {
  adjustFontSize,
  autoCheckForUpdates,
  openFileByPath,
  openFileDialog,
  openFind,
  openFolderDialog,
  openSearchPanel,
  requestCloseWindow,
  showStartupNotice,
  toggleSidebar,
} from '@/actions'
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
import WelcomeView from '@/components/WelcomeView.vue'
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
import TerminalPanel from '@/components/TerminalPanel.vue'

const app = useAppStore()
const ui = useUiStore()
const workspace = useWorkspaceStore()
const tabs = useTabsStore()
const sync = useSyncStore()
const update = useUpdateStore()

const booted = ref(false)
let sessionTimer = 0
let disposed = false

async function bootstrap(): Promise<void> {
  await app.init()
  sync.init()
  update.init()

  rpc.on('window.closeRequested', () => {
    void requestCloseWindow()
  })
  rpc.on('files.changed', (payload) => {
    void workspace.handleFilesChanged(payload.dirs, payload.paths, payload.full)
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

  // 恢复上次工作区与打开的标签
  if (session?.workspaceId) {
    const recentItem = workspace.recent.find((w) => w.id === session!.workspaceId)
    if (recentItem) {
      const ws = await workspace.openWorkspace(recentItem.path)
      if (ws) {
        const restoreMode = session.mode === 'source' ? 'source' : undefined
        for (const file of session.openFiles ?? []) {
          await tabs.openFile(file, { activate: false, mode: restoreMode })
        }
        if (session.activeFile) {
          const active = tabs.findByPath(session.activeFile)
          if (active) tabs.activate(active.id)
        } else if (tabs.tabs.length > 0) {
          tabs.activate(tabs.tabs[0].id)
        }
      }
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
  const state: SessionState = {
    workspaceId: workspace.workspace?.id ?? null,
    openFiles: tabs.tabs.map((t) => t.path),
    activeFile: active?.path ?? null,
    sidebarTab: ui.sidebarTab,
    mode: active?.mode ?? null,
  }
  try {
    await rpc.invoke('session.save', { state })
  } catch {
    // 会话保存失败不影响使用
  }
}

watch(
  () => [
    workspace.workspace?.id ?? '',
    tabs.tabs.map((t) => t.path).join('\u0000'),
    tabs.activeId ?? '',
    ui.sidebarTab,
    tabs.activeTab?.mode ?? '',
  ],
  () => scheduleSessionSave(),
)

watch(
  () => workspace.workspace?.id ?? '',
  () => {
    void sync.refresh()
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

  // Ctrl+` 全局切换右侧 Claude Code 终端（终端获得焦点时也响应）
  if (event.code === 'Backquote' && !event.shiftKey) {
    event.preventDefault()
    ui.toggleTerminal()
    return
  }
  // 终端聚焦时其余快捷键交给终端自身处理
  const targetEl = event.target as HTMLElement | null
  if (targetEl?.closest?.('.terminal-panel')) return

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
      case 'o':
        event.preventDefault()
        void openFolderDialog()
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
      void openFileDialog()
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
      ui.settingsVisible = !ui.settingsVisible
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
            v-show="tab.id === tabs.activeId"
            :key="tab.id"
            :tab="tab"
            :active="tab.id === tabs.activeId"
          />
          <WelcomeView v-if="tabs.tabs.length === 0" />
        </div>
      </main>
      <TerminalPanel v-if="ui.terminalMounted" v-show="ui.terminalVisible" />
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
