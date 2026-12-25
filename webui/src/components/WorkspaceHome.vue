<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import type { Workspace } from '@/bridge/contracts'
import { createWorkspaceDialog, importFilesDialog, importFolderDialog } from '@/actions'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'
import {
  COVER_PRESETS,
  coverGradient,
  coverImageUrl,
  coverInitial,
} from '@/utils/cover'
import BrandLogo from './BrandLogo.vue'

const workspace = useWorkspaceStore()
const tabs = useTabsStore()
const ui = useUiStore()

const opening = ref(false)
/** 当前正在设置封面的工作区 Id */
const coverTargetId = ref<string | null>(null)
const coverBusy = ref(false)

const activeWorkspace = computed(() => workspace.workspace)
const coverTarget = computed<Workspace | null>(
  () => workspace.recent.find((item) => item.id === coverTargetId.value) ?? null,
)

const shortcuts = [
  ['新建笔记', 'Ctrl+N'],
  ['快速打开', 'Ctrl+P'],
  ['导入文件', 'Ctrl+O'],
  ['源码模式', 'Ctrl+/'],
]

async function withOpening(action: () => Promise<unknown>): Promise<void> {
  if (opening.value) return
  opening.value = true
  try {
    await action()
  } finally {
    opening.value = false
  }
}

function createWorkspace(): void {
  void withOpening(() => createWorkspaceDialog())
}

function importFolder(): void {
  void withOpening(() => importFolderDialog())
}

function importFiles(): void {
  void importFilesDialog()
}

async function openWorkspace(item: Workspace): Promise<void> {
  ui.workspaceHomeVisible = false
  ui.trashVisible = false
  if (item.id === workspace.activeId) return
  await workspace.activateWorkspace(item.id)
}

async function newNote(): Promise<void> {
  ui.workspaceHomeVisible = false
  ui.trashVisible = false
  await tabs.createNote('')
}

async function rename(item: Workspace): Promise<void> {
  const name = await ui.prompt({
    title: '重命名工作空间',
    message: item.path,
    value: item.name,
    placeholder: '工作空间名称',
    confirmText: '保存',
  })
  if (name === null || !name.trim() || name.trim() === item.name) return
  await workspace.renameWorkspace(item.id, name.trim())
}

async function remove(item: Workspace): Promise<void> {
  const ok = await ui.confirm({
    title: '从列表移除工作空间？',
    message: `将把「${item.name}」从工作空间列表移除，笔记仍保留在应用数据目录中，不会被删除。`,
    confirmText: '移除',
    danger: true,
  })
  if (!ok) return
  if (item.id === workspace.activeId) {
    await workspace.closeWorkspace(item.id)
  } else {
    await workspace.removeRecent(item.id)
  }
}

function openCoverPicker(item: Workspace): void {
  coverTargetId.value = item.id
}

function closeCoverPicker(): void {
  if (coverBusy.value) return
  coverTargetId.value = null
}

async function choosePreset(presetId: string): Promise<void> {
  const target = coverTarget.value
  if (!target || coverBusy.value) return
  coverBusy.value = true
  try {
    await workspace.setCover(target.id, `preset:${presetId}`)
  } finally {
    coverBusy.value = false
  }
}

async function chooseImage(): Promise<void> {
  const target = coverTarget.value
  if (!target || coverBusy.value) return
  coverBusy.value = true
  try {
    const updated = await workspace.pickCover(target.id)
    if (updated) coverTargetId.value = null
  } finally {
    coverBusy.value = false
  }
}

async function clearCover(): Promise<void> {
  const target = coverTarget.value
  if (!target || coverBusy.value) return
  coverBusy.value = true
  try {
    await workspace.setCover(target.id, null)
  } finally {
    coverBusy.value = false
  }
}

function onKeyDown(event: KeyboardEvent): void {
  if (event.key !== 'Escape') return
  if (coverTargetId.value) {
    closeCoverPicker()
    return
  }
  if (ui.dialog || ui.quickOpenVisible || ui.settingsVisible || ui.shortcutsVisible) return
  if (ui.workspaceHomeVisible && tabs.tabs.length > 0) {
    ui.workspaceHomeVisible = false
  }
}

onMounted(() => window.addEventListener('keydown', onKeyDown))
onBeforeUnmount(() => window.removeEventListener('keydown', onKeyDown))
</script>

<template>
  <div class="workspace-home">
    <div class="home-scroll">
      <div class="home-inner">
        <header class="home-header">
          <div class="home-heading">
            <BrandLogo :size="34" />
            <div>
              <h1>工作空间</h1>
              <p>选择一个工作空间继续写作，或新建、导入文件夹</p>
            </div>
          </div>
          <div class="home-actions">
            <button v-if="tabs.tabs.length > 0" class="btn" @click="ui.workspaceHomeVisible = false">
              返回编辑
            </button>
            <button class="btn" @click="ui.trashVisible = true">回收站</button>
            <button class="btn" @click="importFolder">导入文件夹…</button>
            <button class="btn primary" @click="createWorkspace">新建工作空间</button>
          </div>
        </header>

        <section v-if="activeWorkspace" class="active-strip">
          <div class="active-row">
            <div class="active-info">
              <span class="active-dot" />
              <div class="active-text">
                <div class="active-name ellipsis">当前工作空间：{{ activeWorkspace.name }}</div>
                <div class="active-path ellipsis" :title="activeWorkspace.path">{{ activeWorkspace.path }}</div>
              </div>
            </div>
            <div class="active-actions">
              <button class="btn primary" @click="newNote">新建笔记</button>
              <button class="btn" @click="importFiles">导入文件…</button>
              <button class="btn" @click="ui.quickOpenVisible = true">快速打开</button>
            </div>
          </div>
          <div class="active-hints">
            <span v-for="[label, keys] in shortcuts" :key="label" class="hint">
              <span class="kbd">{{ keys }}</span>{{ label }}
            </span>
          </div>
        </section>

        <section v-if="workspace.recent.length > 0" class="workspace-grid">
          <article
            v-for="item in workspace.recent"
            :key="item.id"
            class="ws-card"
            :class="{ active: item.id === workspace.activeId }"
            role="button"
            tabindex="0"
            :title="item.path"
            @click="openWorkspace(item)"
            @keydown.enter.prevent="openWorkspace(item)"
            @keydown.space.prevent="openWorkspace(item)"
          >
            <div class="ws-cover" :style="{ background: coverGradient(item) }">
              <img
                v-if="coverImageUrl(item)"
                class="cover-img"
                :src="coverImageUrl(item)!"
                alt=""
                draggable="false"
              />
              <span v-else class="cover-initial">{{ coverInitial(item.name) }}</span>
              <span v-if="item.id === workspace.activeId" class="cover-badge">当前</span>
              <div class="cover-actions">
                <button class="cover-btn" title="设置封面" @click.stop="openCoverPicker(item)">封面</button>
                <button class="cover-btn" title="重命名" @click.stop="rename(item)">重命名</button>
                <button class="cover-btn danger" title="从列表移除" @click.stop="remove(item)">移除</button>
              </div>
            </div>
            <div class="ws-meta">
              <div class="ws-name ellipsis">{{ item.name }}</div>
              <div class="ws-path ellipsis" :title="item.path">{{ item.path }}</div>
            </div>
          </article>

          <button class="ws-card add-card" title="新建工作空间" @click="createWorkspace">
            <span class="add-plus">+</span>
            <span class="add-label">新建工作空间</span>
            <span class="add-sub">创建在应用数据目录中</span>
          </button>
        </section>

        <section v-else class="home-empty">
          <BrandLogo :size="56" />
          <h2>还没有工作空间</h2>
          <p>工作空间会创建在应用数据目录下，笔记自动参与云端备份。</p>
          <div class="empty-actions">
            <button class="btn primary" @click="createWorkspace">新建工作空间</button>
            <button class="btn" @click="importFolder">导入文件夹…</button>
            <button class="btn" @click="importFiles">导入文件…</button>
          </div>
        </section>
      </div>
    </div>

    <!-- 封面设置弹窗 -->
    <div v-if="coverTarget" class="cover-overlay" @mousedown.self="closeCoverPicker">
      <div class="cover-dialog" role="dialog" aria-label="设置封面">
        <div class="cover-dialog-head">
          <div class="cover-dialog-titles">
            <div class="cover-dialog-title">设置封面</div>
            <div class="cover-dialog-sub ellipsis">{{ coverTarget.name }}</div>
          </div>
          <button class="cover-close" title="关闭" :disabled="coverBusy" @click="closeCoverPicker">×</button>
        </div>

        <div class="cover-preview" :style="{ background: coverGradient(coverTarget) }">
          <img
            v-if="coverImageUrl(coverTarget)"
            class="cover-img"
            :src="coverImageUrl(coverTarget)!"
            alt=""
            draggable="false"
          />
          <span v-else class="cover-initial">{{ coverInitial(coverTarget.name) }}</span>
        </div>

        <div class="cover-section-title">预设封面</div>
        <div class="preset-grid">
          <button
            v-for="preset in COVER_PRESETS"
            :key="preset.id"
            class="preset-btn"
            :class="{ selected: coverTarget.cover === `preset:${preset.id}` }"
            :title="preset.label"
            :style="{ background: preset.gradient }"
            :disabled="coverBusy"
            @click="choosePreset(preset.id)"
          >
            <span>{{ preset.label }}</span>
          </button>
        </div>

        <div class="cover-dialog-actions">
          <button class="btn" :disabled="coverBusy" @click="chooseImage">从本地选择图片…</button>
          <button class="btn" :disabled="coverBusy || !coverTarget.cover" @click="clearCover">恢复默认</button>
          <span class="action-spacer" />
          <button class="btn primary" :disabled="coverBusy" @click="closeCoverPicker">完成</button>
        </div>
        <div class="cover-tip">
          支持 png / jpg / jpeg / webp / gif / bmp，最大 20 MB。图片会复制到应用数据目录，不会改动原文件。
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.workspace-home {
  position: absolute;
  inset: 0;
  overflow: hidden;
  background: var(--bg);
}
.home-scroll {
  position: absolute;
  inset: 0;
  overflow-y: auto;
}
.home-inner {
  max-width: 1080px;
  margin: 0 auto;
  padding: 36px 32px 56px;
}
.home-header {
  display: flex;
  align-items: flex-end;
  justify-content: space-between;
  gap: 20px;
  flex-wrap: wrap;
}
.home-heading {
  display: flex;
  align-items: center;
  gap: 14px;
  min-width: 0;
}
.home-heading h1 {
  margin: 0;
  font-size: 22px;
  font-weight: 700;
  color: var(--text-strong);
  letter-spacing: 0.02em;
}
.home-heading p {
  margin: 4px 0 0;
  font-size: 12.5px;
  color: var(--text-muted);
}
.home-actions {
  display: flex;
  gap: 8px;
  flex: none;
}

.active-strip {
  margin-top: 24px;
  padding: 14px 16px 12px;
  border: 1px solid var(--border);
  border-radius: 12px;
  background: var(--bg-sidebar);
  display: flex;
  flex-direction: column;
  gap: 10px;
}
.active-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  flex-wrap: wrap;
}
.active-info {
  display: flex;
  align-items: center;
  gap: 10px;
  min-width: 0;
  flex: 1;
}
.active-dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
  background: var(--success);
  flex: none;
}
.active-text {
  min-width: 0;
}
.active-name {
  font-size: 13.5px;
  font-weight: 600;
  color: var(--text-strong);
}
.active-path {
  margin-top: 2px;
  font-size: 11.5px;
  color: var(--text-faint);
}
.active-actions {
  display: flex;
  gap: 8px;
  flex: none;
}
.active-hints {
  display: flex;
  flex-wrap: wrap;
  gap: 6px 18px;
  border-top: 1px dashed var(--border);
  padding-top: 10px;
  font-size: 12px;
  color: var(--text-muted);
}
.hint {
  display: inline-flex;
  align-items: center;
  gap: 6px;
}

.workspace-grid {
  margin-top: 24px;
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
  gap: 18px;
}
.ws-card {
  display: flex;
  flex-direction: column;
  text-align: left;
  border: 1px solid var(--border);
  border-radius: 12px;
  background: var(--bg-elevated);
  overflow: hidden;
  transition: transform 0.14s ease, box-shadow 0.14s ease, border-color 0.14s ease;
  outline: none;
}
.ws-card:hover,
.ws-card:focus-visible {
  transform: translateY(-2px);
  border-color: var(--border-strong);
  box-shadow: var(--shadow-sm);
}
.ws-card.active {
  border-color: var(--accent);
  box-shadow: 0 0 0 2px var(--accent-soft);
}
.ws-cover {
  position: relative;
  height: 118px;
  display: flex;
  align-items: center;
  justify-content: center;
  overflow: hidden;
}
.ws-cover::after {
  content: '';
  position: absolute;
  inset: 0;
  background: linear-gradient(180deg, rgba(0, 0, 0, 0) 40%, rgba(0, 0, 0, 0.18) 100%);
  pointer-events: none;
}
.cover-img {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  object-fit: cover;
  display: block;
}
.cover-initial {
  position: relative;
  z-index: 1;
  font-size: 40px;
  font-weight: 700;
  color: rgba(255, 255, 255, 0.92);
  text-shadow: 0 2px 10px rgba(0, 0, 0, 0.22);
  user-select: none;
}
.cover-badge {
  position: absolute;
  left: 10px;
  top: 10px;
  z-index: 2;
  padding: 2px 8px;
  border-radius: 10px;
  background: rgba(255, 255, 255, 0.92);
  color: var(--text-strong);
  font-size: 11px;
  font-weight: 600;
  box-shadow: 0 1px 4px rgba(0, 0, 0, 0.12);
}
.cover-actions {
  position: absolute;
  right: 8px;
  top: 8px;
  z-index: 3;
  display: flex;
  gap: 4px;
  opacity: 0;
  transition: opacity 0.12s ease;
}
.ws-card:hover .cover-actions,
.ws-card:focus-within .cover-actions {
  opacity: 1;
}
.cover-btn {
  height: 22px;
  padding: 0 8px;
  border-radius: 6px;
  background: rgba(20, 20, 20, 0.58);
  color: #fff;
  font-size: 11px;
  backdrop-filter: blur(4px);
  transition: background 0.12s ease;
}
.cover-btn:hover {
  background: rgba(20, 20, 20, 0.78);
}
.cover-btn.danger:hover {
  background: var(--danger);
}
.ws-meta {
  padding: 10px 12px 12px;
  min-width: 0;
}
.ws-name {
  font-size: 13.5px;
  font-weight: 600;
  color: var(--text-strong);
}
.ws-path {
  margin-top: 3px;
  font-size: 11.5px;
  color: var(--text-faint);
}

.add-card {
  align-items: center;
  justify-content: center;
  gap: 4px;
  min-height: 176px;
  border-style: dashed;
  border-color: var(--border-strong);
  background: transparent;
  color: var(--text-muted);
  padding: 18px;
}
.add-card:hover,
.add-card:focus-visible {
  color: var(--accent);
  border-color: var(--accent);
  background: var(--accent-soft);
  box-shadow: none;
}
.add-plus {
  font-size: 28px;
  line-height: 1;
  font-weight: 300;
}
.add-label {
  font-size: 13px;
  font-weight: 600;
}
.add-sub {
  font-size: 11.5px;
  color: var(--text-faint);
}

.home-empty {
  margin-top: 72px;
  display: flex;
  flex-direction: column;
  align-items: center;
  text-align: center;
  gap: 6px;
}
.home-empty h2 {
  margin: 12px 0 0;
  font-size: 18px;
  font-weight: 700;
  color: var(--text-strong);
}
.home-empty p {
  margin: 0;
  font-size: 13px;
  color: var(--text-muted);
}
.empty-actions {
  display: flex;
  gap: 8px;
  margin-top: 16px;
  flex-wrap: wrap;
  justify-content: center;
}

/* 封面设置弹窗 */
.cover-overlay {
  position: fixed;
  inset: 0;
  z-index: 1400;
  background: var(--bg-overlay);
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 24px;
}
.cover-dialog {
  width: 520px;
  max-width: 100%;
  max-height: calc(100vh - 48px);
  overflow-y: auto;
  padding: 18px 20px 16px;
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 12px;
  box-shadow: var(--shadow);
  user-select: none;
}
.cover-dialog-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 12px;
}
.cover-dialog-titles {
  min-width: 0;
}
.cover-dialog-title {
  font-size: 15px;
  font-weight: 600;
  color: var(--text-strong);
}
.cover-dialog-sub {
  margin-top: 2px;
  font-size: 12px;
  color: var(--text-muted);
}
.cover-close {
  width: 26px;
  height: 26px;
  border-radius: 6px;
  font-size: 18px;
  line-height: 1;
  color: var(--text-muted);
  flex: none;
}
.cover-close:hover:not(:disabled) {
  background: var(--bg-hover);
  color: var(--text);
}
.cover-preview {
  position: relative;
  margin-top: 14px;
  height: 132px;
  border-radius: 10px;
  overflow: hidden;
  display: flex;
  align-items: center;
  justify-content: center;
  border: 1px solid var(--border);
}
.cover-section-title {
  margin-top: 16px;
  font-size: 12px;
  font-weight: 600;
  color: var(--text-muted);
}
.preset-grid {
  margin-top: 8px;
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 8px;
}
.preset-btn {
  height: 54px;
  border-radius: 8px;
  border: 2px solid transparent;
  color: #fff;
  font-size: 11.5px;
  font-weight: 600;
  text-shadow: 0 1px 3px rgba(0, 0, 0, 0.28);
  transition: transform 0.12s ease, box-shadow 0.12s ease, border-color 0.12s ease;
}
.preset-btn:hover:not(:disabled) {
  transform: translateY(-1px);
  box-shadow: var(--shadow-sm);
}
.preset-btn.selected {
  border-color: var(--text-strong);
  box-shadow: 0 0 0 2px var(--accent-soft);
}
.preset-btn:disabled {
  opacity: 0.6;
  cursor: default;
}
.cover-dialog-actions {
  margin-top: 16px;
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}
.action-spacer {
  flex: 1;
}
.cover-tip {
  margin-top: 10px;
  font-size: 11.5px;
  line-height: 1.5;
  color: var(--text-faint);
}
</style>
