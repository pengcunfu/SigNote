<script setup lang="ts">
import { computed, ref } from 'vue'
import { rpc } from '@/bridge/rpc'
import {
  adjustFontSize,
  checkForUpdatesInteractive,
  createWorkspaceDialog,
  importFilesDialog,
  importFolderDialog,
  insertImagePrompt,
  insertLinkPrompt,
  logoutAccount,
  openAuthDialog,
  openFind,
  openProfileDialog,
  openSearchPanel,
  runEditorCommand,
  showAbout,
  showShortcuts,
  syncNowWithToast,
  toggleAi,
  toggleSidebar,
} from '@/actions'
import { useAppStore } from '@/stores/app'
import { useSyncStore } from '@/stores/sync'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'
import BrandLogo from './BrandLogo.vue'
import WorkspaceSwitcher from './WorkspaceSwitcher.vue'

interface MenuItem {
  label?: string
  shortcut?: string
  action?: () => void
  disabled?: boolean
  danger?: boolean
  separator?: boolean
  checked?: boolean
}

interface MenuDef {
  id: string
  label: string
  items: MenuItem[]
}

const app = useAppStore()
const tabs = useTabsStore()
const ui = useUiStore()
const workspace = useWorkspaceStore()
const sync = useSyncStore()
const openMenuId = ref<string | null>(null)

const hasWorkspace = computed(() => !!workspace.workspace)
const hasTab = computed(() => !!tabs.activeTab)
const isSource = computed(() => tabs.activeTab?.mode === 'source')
const canSync = computed(() => sync.status.loggedIn && sync.status.bound)

const accountItems = computed<MenuItem[]>(() => {
  if (!sync.status.loggedIn) {
    return [
      { label: '登录云端备份…', action: () => openAuthDialog() },
      { label: '云端备份设置…', action: () => ui.openSettings('sync') },
    ]
  }
  return [
    { label: '个人信息…', action: () => openProfileDialog() },
    { label: '云端备份设置…', action: () => ui.openSettings('sync') },
    {
      label: sync.status.syncing ? '正在备份…' : '立即备份',
      disabled: !canSync.value || sync.status.syncing,
      action: () => void syncNowWithToast(),
    },
    { separator: true },
    { label: '退出登录', danger: true, action: () => void logoutAccount() },
  ]
})

const menus = computed<MenuDef[]>(() => [
  {
    id: 'file',
    label: '文件',
    items: [
      { label: '新建笔记', shortcut: 'Ctrl+N', disabled: !hasWorkspace.value, action: () => void tabs.createNote('') },
      { label: '新建文件夹', disabled: !hasWorkspace.value, action: () => void workspace.createFolder('') },
      { separator: true },
      { label: '导入文件…', shortcut: 'Ctrl+O', action: () => void importFilesDialog() },
      { label: '新建工作区…', shortcut: 'Ctrl+Shift+N', action: () => void createWorkspaceDialog() },
      { label: '导入文件夹为新工作区…', shortcut: 'Ctrl+Shift+O', action: () => void importFolderDialog() },
      { separator: true },
      { label: '保存', shortcut: 'Ctrl+S', disabled: !hasTab.value, action: () => void tabs.saveActive() },
      { separator: true },
      { label: '关闭标签', shortcut: 'Ctrl+W', disabled: !hasTab.value, action: () => void tabs.closeActive() },
      { label: '关闭当前工作区', disabled: !hasWorkspace.value, action: () => void workspace.closeWorkspace() },
      { separator: true },
      {
        label: sync.status.syncing ? '正在备份…' : '立即备份',
        disabled: !canSync.value || sync.status.syncing,
        action: () => void syncNowWithToast(),
      },
      { label: '云端备份设置…', action: () => ui.openSettings('sync') },
      { separator: true },
      { label: '设置…', shortcut: 'Ctrl+,', action: () => ui.openSettings() },
      { label: '退出', action: () => void rpc.invoke('window.close') },
    ],
  },
  {
    id: 'edit',
    label: '编辑',
    items: [
      { label: '撤销', shortcut: 'Ctrl+Z', disabled: !hasTab.value, action: () => runEditorCommand('undo') },
      { label: '重做', shortcut: 'Ctrl+Shift+Z', disabled: !hasTab.value, action: () => runEditorCommand('redo') },
      { separator: true },
      { label: '查找 / 替换', shortcut: 'Ctrl+F', disabled: !hasTab.value, action: () => openFind() },
      { label: '在当前工作区中搜索', shortcut: 'Ctrl+Shift+F', disabled: !hasWorkspace.value, action: () => openSearchPanel() },
      { separator: true },
      { label: '快速打开', shortcut: 'Ctrl+P', disabled: !hasWorkspace.value, action: () => (ui.quickOpenVisible = true) },
    ],
  },
  {
    id: 'paragraph',
    label: '段落',
    items: [
      { label: '一级标题', shortcut: 'Ctrl+1', action: () => runEditorCommand('h1') },
      { label: '二级标题', shortcut: 'Ctrl+2', action: () => runEditorCommand('h2') },
      { label: '三级标题', shortcut: 'Ctrl+3', action: () => runEditorCommand('h3') },
      { label: '四级标题', shortcut: 'Ctrl+4', action: () => runEditorCommand('h4') },
      { label: '五级标题', shortcut: 'Ctrl+5', action: () => runEditorCommand('h5') },
      { label: '六级标题', shortcut: 'Ctrl+6', action: () => runEditorCommand('h6') },
      { label: '正文', shortcut: 'Ctrl+0', action: () => runEditorCommand('paragraph') },
      { separator: true },
      { label: '引用', shortcut: 'Ctrl+Shift+Q', action: () => runEditorCommand('quote') },
      { label: '代码块', shortcut: 'Ctrl+Shift+K', action: () => runEditorCommand('codeBlock') },
      { label: '表格', shortcut: 'Ctrl+T', action: () => runEditorCommand('table') },
      { label: '分割线', action: () => runEditorCommand('hr') },
      { separator: true },
      { label: '无序列表', shortcut: 'Ctrl+Shift+8', action: () => runEditorCommand('bulletList') },
      { label: '有序列表', shortcut: 'Ctrl+Shift+9', action: () => runEditorCommand('orderedList') },
      { label: '任务列表', action: () => runEditorCommand('taskList') },
    ],
  },
  {
    id: 'format',
    label: '格式',
    items: [
      { label: '加粗', shortcut: 'Ctrl+B', action: () => runEditorCommand('strong') },
      { label: '斜体', shortcut: 'Ctrl+I', action: () => runEditorCommand('emphasis') },
      { label: '删除线', shortcut: 'Ctrl+Shift+X', action: () => runEditorCommand('strike') },
      { label: '行内代码', shortcut: 'Ctrl+E', action: () => runEditorCommand('inlineCode') },
      { separator: true },
      { label: '超链接', shortcut: 'Ctrl+K', action: () => void insertLinkPrompt() },
      { label: '图片', action: () => void insertImagePrompt() },
    ],
  },
  {
    id: 'view',
    label: '视图',
    items: [
      {
        label: '工作空间',
        action: () => {
          ui.trashVisible = false
          ui.workspaceHomeVisible = true
        },
      },
      {
        label: '回收站',
        action: () => {
          ui.workspaceHomeVisible = false
          ui.trashVisible = true
        },
      },
      { separator: true },
      { label: '切换侧边栏', shortcut: 'Ctrl+Shift+L', action: () => toggleSidebar() },
      { label: '文件列表', disabled: !hasWorkspace.value, action: () => showSidebar('files') },
      { label: '文件夹搜索', disabled: !hasWorkspace.value, action: () => showSidebar('search') },
      { label: '文档大纲', action: () => showSidebar('outline') },
      { separator: true },
      { label: 'AI 助手', shortcut: 'Ctrl+`', checked: ui.aiVisible, action: () => toggleAi() },
      { label: '源码模式', shortcut: 'Ctrl+/', disabled: !hasTab.value, checked: isSource.value, action: () => toggleMode() },
      { label: app.isDark ? '切换到浅色主题' : '切换到深色主题', action: () => void app.toggleTheme() },
      { separator: true },
      { label: '放大字号', shortcut: 'Ctrl+=', action: () => adjustFontSize(1) },
      { label: '缩小字号', shortcut: 'Ctrl+-', action: () => adjustFontSize(-1) },
      { label: '重置字号', shortcut: 'Ctrl+0', action: () => adjustFontSize(0) },
    ],
  },
  {
    id: 'account',
    label: '账号',
    items: accountItems.value,
  },
  {
    id: 'help',
    label: '帮助',
    items: [
      { label: '检查更新…', action: () => void checkForUpdatesInteractive() },
      { separator: true },
      { label: '快捷键一览', action: () => showShortcuts() },
      { label: '关于 SigNote', action: () => showAbout() },
    ],
  },
])

function showSidebar(tab: 'files' | 'search' | 'outline'): void {
  ui.sidebarTab = tab
  if (!app.settings.sidebarVisible) void app.updateSettings({ sidebarVisible: true })
}

function toggleMode(): void {
  if (tabs.activeId) tabs.toggleMode(tabs.activeId)
}

function toggleMenu(id: string): void {
  openMenuId.value = openMenuId.value === id ? null : id
}

function hoverMenu(id: string): void {
  if (openMenuId.value !== null) openMenuId.value = id
}

function runItem(item: MenuItem): void {
  if (item.disabled || item.separator) return
  openMenuId.value = null
  item.action?.()
}

function onMouseDown(event: MouseEvent): void {
  if (event.button !== 0) return
  const target = event.target as HTMLElement
  if (target.closest('.titlebar-interactive')) return
  void rpc.invoke('window.drag').catch(() => {})
}

function onDoubleClick(event: MouseEvent): void {
  const target = event.target as HTMLElement
  if (target.closest('.titlebar-interactive')) return
  void app.toggleMaximize()
}

function minimize(): void {
  void rpc.invoke('window.minimize').catch(() => {})
}

function close(): void {
  void rpc.invoke('window.close').catch(() => {})
}

</script>

<template>
  <header class="titlebar" @mousedown="onMouseDown" @dblclick="onDoubleClick">
    <div class="brand">
      <BrandLogo :size="20" />
      <span class="app-name">燧岚笔记</span>
      <span v-if="app.info?.devMode" class="dev-badge" title="开发模式（Debug 构建），与正式版区分">DEV</span>
    </div>
    <nav class="menubar titlebar-interactive">
      <div
        v-for="menu in menus"
        :key="menu.id"
        class="menu-root"
        @mouseenter="hoverMenu(menu.id)"
      >
        <button
          class="menu-button"
          :class="{ open: openMenuId === menu.id }"
          @mousedown.prevent
          @click="toggleMenu(menu.id)"
        >
          {{ menu.label }}
        </button>
        <div v-if="openMenuId === menu.id" class="menu-dropdown">
          <template v-for="(item, index) in menu.items" :key="index">
            <div v-if="item.separator" class="menu-sep" />
            <button
              v-else
              class="menu-item"
              :class="{ disabled: item.disabled, danger: item.danger }"
              :disabled="item.disabled"
              @mousedown.prevent
              @click="runItem(item)"
            >
              <span class="menu-check">{{ item.checked ? '✓' : '' }}</span>
              <span class="menu-label">{{ item.label }}</span>
              <span class="menu-shortcut">{{ item.shortcut }}</span>
            </button>
          </template>
        </div>
      </div>
    </nav>
    <div class="spacer" />
    <div class="titlebar-interactive workspace-chip">
      <WorkspaceSwitcher variant="chip" />
    </div>
    <button
      class="ai-chip titlebar-interactive"
      :class="{ on: ui.aiVisible }"
      title="打开 / 收起 AI 助手（Ctrl+`）"
      @mousedown.prevent
      @click="toggleAi()"
    >
      <svg width="14" height="14" viewBox="0 0 16 16">
        <path d="M7.4 2.2l1.3 3.7 3.7 1.3-3.7 1.3-1.3 3.7-1.3-3.7-3.7-1.3 3.7-1.3z" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linejoin="round" />
        <path d="M12.6 1.8v2.4M11.4 3h2.4" stroke="currentColor" stroke-width="1.2" stroke-linecap="round" />
      </svg>
      <span>AI 助手</span>
    </button>
    <button
      class="account-chip titlebar-interactive"
      :class="{ on: sync.status.loggedIn }"
      :title="sync.status.loggedIn ? '查看个人信息' : '登录云端备份账号'"
      @mousedown.prevent
      @click="sync.status.loggedIn ? openProfileDialog() : openAuthDialog()"
    >
      <span class="account-avatar">
        <svg width="12" height="12" viewBox="0 0 16 16">
          <circle cx="8" cy="5.4" r="2.8" fill="none" stroke="currentColor" stroke-width="1.3" />
          <path d="M2.6 14c.5-2.6 2.7-4 5.4-4s4.9 1.4 5.4 4" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" />
        </svg>
      </span>
      <span class="account-name ellipsis">{{ sync.status.loggedIn ? sync.status.username : '登录' }}</span>
    </button>
    <div class="win-buttons titlebar-interactive">
      <button class="win-btn" title="最小化" @click="minimize">
        <svg width="10" height="10" viewBox="0 0 10 10"><path d="M0 5h10" stroke="currentColor" stroke-width="1.2" /></svg>
      </button>
      <button class="win-btn" :title="app.maximized ? '还原' : '最大化'" @click="app.toggleMaximize()">
        <svg v-if="!app.maximized" width="10" height="10" viewBox="0 0 10 10">
          <rect x="0.6" y="0.6" width="8.8" height="8.8" fill="none" stroke="currentColor" stroke-width="1.2" />
        </svg>
        <svg v-else width="10" height="10" viewBox="0 0 10 10">
          <rect x="0.6" y="2.6" width="6.8" height="6.8" fill="none" stroke="currentColor" stroke-width="1.2" />
          <path d="M2.6 2.6V0.6h6.8v6.8H7.4" fill="none" stroke="currentColor" stroke-width="1.2" />
        </svg>
      </button>
      <button class="win-btn close" title="关闭" @click="close">
        <svg width="10" height="10" viewBox="0 0 10 10"><path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.2" /></svg>
      </button>
    </div>
    <div v-if="openMenuId" class="menu-dismiss" @mousedown="openMenuId = null" @contextmenu.prevent="openMenuId = null" />
  </header>
</template>

<style scoped>
.titlebar {
  height: var(--titlebar-height);
  flex: none;
  display: flex;
  align-items: center;
  gap: 4px;
  padding-left: 12px;
  background: var(--bg-chrome);
  border-bottom: 1px solid var(--border);
  position: relative;
  user-select: none;
}
.brand {
  display: flex;
  align-items: center;
  gap: 8px;
  margin-right: 10px;
  flex: none;
}
.app-name {
  font-size: 13px;
  font-weight: 600;
  color: var(--text-strong);
  letter-spacing: 0.02em;
}
.dev-badge {
  padding: 0 5px;
  height: 16px;
  line-height: 16px;
  border-radius: 4px;
  background: var(--accent);
  color: #fff;
  font-size: 10px;
  font-weight: 700;
}
.menubar {
  display: flex;
  align-items: center;
  gap: 1px;
}
.menu-root {
  position: relative;
}
.menu-button {
  height: 26px;
  padding: 0 10px;
  border-radius: 5px;
  font-size: 12.5px;
  color: var(--text-muted);
}
.menu-button:hover,
.menu-button.open {
  background: var(--bg-hover);
  color: var(--text-strong);
}
.menu-dropdown {
  position: absolute;
  top: calc(100% + 4px);
  left: 0;
  min-width: 232px;
  padding: 5px;
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 8px;
  box-shadow: var(--shadow);
  z-index: 1002;
  cursor: default;
}
.menu-item {
  display: flex;
  align-items: center;
  gap: 4px;
  width: 100%;
  padding: 6px 10px 6px 4px;
  border-radius: 5px;
  text-align: left;
  font-size: 13px;
  color: var(--text);
}
.menu-item:hover:not(.disabled) {
  background: var(--bg-hover);
}
.menu-item.disabled {
  opacity: 0.42;
  pointer-events: none;
}
.menu-item.danger {
  color: var(--danger);
}
.menu-check {
  width: 16px;
  text-align: center;
  font-size: 12px;
  color: var(--accent);
  flex: none;
}
.menu-label {
  flex: 1;
  white-space: nowrap;
}
.menu-shortcut {
  color: var(--text-faint);
  font-size: 12px;
  margin-left: 24px;
  white-space: nowrap;
}
.menu-sep {
  height: 1px;
  margin: 5px 6px;
  background: var(--border);
}
.spacer {
  flex: 1;
  height: 100%;
}
.workspace-chip {
  flex: none;
  margin-right: 4px;
}
.account-chip {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  height: 24px;
  max-width: 170px;
  padding: 0 9px 0 4px;
  margin-right: 4px;
  border-radius: 12px;
  border: 1px solid var(--border);
  color: var(--text-muted);
  font-size: 12px;
  flex: none;
}
.ai-chip {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  height: 24px;
  padding: 0 10px 0 7px;
  margin-right: 2px;
  border-radius: 12px;
  border: 1px solid var(--border);
  color: var(--text-muted);
  font-size: 12px;
  flex: none;
  transition: background 0.12s ease, color 0.12s ease, border-color 0.12s ease;
}
.ai-chip:hover {
  background: var(--bg-hover);
  color: var(--text-strong);
}
.ai-chip.on {
  background: var(--accent-soft);
  border-color: var(--accent);
  color: var(--accent);
}
.account-chip:hover {
  background: var(--bg-hover);
  color: var(--text-strong);
}
.account-chip.on {
  color: var(--text);
}
.account-avatar {
  width: 18px;
  height: 18px;
  border-radius: 50%;
  background: var(--bg-active);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex: none;
}
.account-chip.on .account-avatar {
  background: var(--accent);
  color: #fff;
}
.account-name {
  min-width: 0;
}
.win-buttons {
  display: flex;
  align-self: stretch;
}
.win-btn {
  width: 46px;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  color: var(--text-muted);
  transition: background 0.1s ease, color 0.1s ease;
}
.win-btn:hover {
  background: var(--bg-hover);
  color: var(--text-strong);
}
.win-btn.close:hover {
  background: #e81123;
  color: #fff;
}
.menu-dismiss {
  position: fixed;
  inset: 0;
  z-index: 1001;
}
</style>
