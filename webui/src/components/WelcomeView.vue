<script setup lang="ts">
import { ref } from 'vue'
import {
  createWorkspaceDialog,
  importFilesDialog,
  importFolderDialog,
  openAuthDialog,
  openProfileDialog,
} from '@/actions'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useSyncStore } from '@/stores/sync'
import { useWorkspaceStore } from '@/stores/workspace'
import BrandLogo from './BrandLogo.vue'

const workspace = useWorkspaceStore()
const tabs = useTabsStore()
const ui = useUiStore()
const sync = useSyncStore()
const opening = ref(false)

async function createWorkspace(): Promise<void> {
  if (opening.value) return
  opening.value = true
  try {
    await createWorkspaceDialog()
  } finally {
    opening.value = false
  }
}

async function importFolder(): Promise<void> {
  if (opening.value) return
  opening.value = true
  try {
    await importFolderDialog()
  } finally {
    opening.value = false
  }
}

function importFiles(): void {
  void importFilesDialog()
}

async function openRecent(item: { id: string; path: string }): Promise<void> {
  if (workspace.activeId === item.id) return
  await workspace.activateWorkspace(item.id)
}

async function removeRecent(event: MouseEvent, item: { id: string; name: string }): Promise<void> {
  event.stopPropagation()
  const ok = await ui.confirm({
    title: '从列表移除工作区？',
    message: `将把「${item.name}」从工作区列表移除，笔记仍保留在应用数据目录中，不会被删除。`,
    confirmText: '移除',
    danger: true,
  })
  if (!ok) return
  await workspace.removeRecent(item.id)
}

async function newNote(): Promise<void> {
  await tabs.createNote('')
}

const shortcuts = [
  ['快速打开', 'Ctrl+P'],
  ['新建笔记', 'Ctrl+N'],
  ['导入文件', 'Ctrl+O'],
  ['新建工作区', 'Ctrl+Shift+N'],
  ['导入文件夹', 'Ctrl+Shift+O'],
  ['保存', 'Ctrl+S'],
  ['源码模式', 'Ctrl+/'],
  ['查找替换', 'Ctrl+F'],
  ['切换侧边栏', 'Ctrl+Shift+L'],
]
</script>

<template>
  <div class="welcome">
    <!-- 没有打开工作区 -->
    <div v-if="!workspace.workspace" class="welcome-inner">
      <div class="hero">
        <BrandLogo :size="64" />
        <h1>SigNote</h1>
        <p>所见即所得的 Markdown 笔记，笔记保存在应用数据目录并自动参与云端备份</p>
      </div>
      <div class="hero-actions">
        <button class="btn primary large" @click="createWorkspace">新建工作区</button>
        <button class="btn large" @click="importFolder">导入文件夹…</button>
        <button class="btn large" @click="importFiles">导入文件…</button>
      </div>
      <button class="cloud-entry" @click="sync.status.loggedIn ? openProfileDialog() : openAuthDialog()">
        <span class="cloud-dot" :class="{ on: sync.status.loggedIn }" />
        {{ sync.status.loggedIn ? `个人信息：${sync.status.username}` : '登录云端备份账号' }}
      </button>
      <div v-if="workspace.recent.length > 0" class="recent">
        <div class="recent-title">工作区（笔记保存在应用数据目录，可同时管理 Java、Python 等多个工作区）</div>
        <button
          v-for="item in workspace.recent"
          :key="item.id"
          class="recent-item"
          :title="item.path"
          @click="openRecent(item)"
        >
          <span class="recent-icon">
            <svg width="16" height="16" viewBox="0 0 16 16">
              <path d="M1.5 4.2c0-.7.5-1.2 1.2-1.2h3.1l1.5 1.6h6c.7 0 1.2.5 1.2 1.2v6c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2z" fill="currentColor" opacity="0.8" />
            </svg>
          </span>
          <span class="recent-name ellipsis">{{ item.name }}</span>
          <span class="recent-path ellipsis">{{ item.path }}</span>
          <span class="recent-remove" title="从列表中移除" @click="removeRecent($event, item)">×</span>
        </button>
      </div>
    </div>

    <!-- 已打开工作区但没有打开的笔记 -->
    <div v-else class="welcome-inner">
      <div class="hero small">
        <BrandLogo :size="44" />
        <h1>{{ workspace.workspace.name }}</h1>
        <p class="path">{{ workspace.workspace.path }}</p>
      </div>
      <div class="hero-actions">
        <button class="btn primary large" @click="newNote">新建笔记</button>
        <button class="btn large" @click="importFiles">导入文件…</button>
        <button class="btn large" @click="ui.quickOpenVisible = true">快速打开</button>
      </div>
      <div class="shortcut-grid">
        <div v-for="[label, keys] in shortcuts" :key="label" class="shortcut-row">
          <span>{{ label }}</span>
          <span class="kbd">{{ keys }}</span>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.welcome {
  position: absolute;
  inset: 0;
  overflow-y: auto;
  display: flex;
  align-items: center;
  justify-content: center;
  background: var(--bg);
}
.welcome-inner {
  width: 560px;
  max-width: calc(100% - 48px);
  display: flex;
  flex-direction: column;
  align-items: center;
  padding: 40px 0 60px;
}
.hero {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 6px;
  text-align: center;
}
.hero h1 {
  margin: 14px 0 0;
  font-size: 24px;
  font-weight: 700;
  color: var(--text-strong);
  letter-spacing: 0.02em;
}
.hero.small h1 {
  font-size: 20px;
  margin-top: 10px;
}
.hero p {
  margin: 4px 0 0;
  font-size: 13.5px;
  color: var(--text-muted);
}
.hero p.path {
  font-size: 12px;
  color: var(--text-faint);
  word-break: break-all;
}
.hero-actions {
  display: flex;
  gap: 10px;
  margin-top: 26px;
}
.btn.large {
  height: 36px;
  padding: 0 20px;
  font-size: 13.5px;
  border-radius: 8px;
}
.cloud-entry {
  margin-top: 14px;
  display: inline-flex;
  align-items: center;
  gap: 7px;
  font-size: 12.5px;
  color: var(--text-muted);
  padding: 4px 10px;
  border-radius: 6px;
}
.cloud-entry:hover {
  background: var(--bg-hover);
  color: var(--text);
}
.cloud-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--text-faint);
}
.cloud-dot.on {
  background: var(--success);
}
.recent {
  width: 100%;
  margin-top: 36px;
}
.recent-title {
  font-size: 12px;
  font-weight: 600;
  color: var(--text-faint);
  padding: 0 8px 6px;
}
.recent-item {
  display: flex;
  align-items: center;
  gap: 10px;
  width: 100%;
  padding: 8px 10px;
  border-radius: 7px;
  text-align: left;
  font-size: 13px;
}
.recent-item:hover {
  background: var(--bg-hover);
}
.recent-icon {
  color: var(--text-muted);
  display: inline-flex;
  flex: none;
}
.recent-name {
  flex: none;
  max-width: 40%;
  color: var(--text-strong);
  font-weight: 500;
}
.recent-path {
  flex: 1;
  min-width: 0;
  color: var(--text-faint);
  font-size: 12px;
}
.recent-remove {
  flex: none;
  width: 20px;
  height: 20px;
  line-height: 18px;
  text-align: center;
  border-radius: 4px;
  color: var(--text-faint);
  opacity: 0;
  font-size: 15px;
}
.recent-item:hover .recent-remove {
  opacity: 1;
}
.recent-remove:hover {
  background: var(--bg-active);
  color: var(--text);
}
.shortcut-grid {
  margin-top: 30px;
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 8px 36px;
  width: 100%;
  max-width: 420px;
}
.shortcut-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 12.5px;
  color: var(--text-muted);
}
</style>
