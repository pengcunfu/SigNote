<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { Tab } from '@/stores/tabs'
import { useTabsStore } from '@/stores/tabs'
import { useWorkspaceStore } from '@/stores/workspace'
import { useAppStore } from '@/stores/app'
import { useUiStore } from '@/stores/ui'
import {
  clearActiveController,
  setActiveController,
  type EditorController,
  type FindStatus,
} from '@/editor/controller'
import { createMilkdownController } from '@/editor/milkdown'
import { createSourceController } from '@/editor/source'
import { makeImageResolver } from '@/editor/image'
import { isExternalUrl, isMarkdownPath, resolveRelative } from '@/utils/path'
import FindBar from './FindBar.vue'

const props = defineProps<{ tab: Tab; active: boolean }>()

const tabs = useTabsStore()
const workspace = useWorkspaceStore()
const app = useAppStore()
const ui = useUiStore()

const wysiwygHost = ref<HTMLDivElement | null>(null)
const sourceHost = ref<HTMLDivElement | null>(null)
const findBar = ref<InstanceType<typeof FindBar> | null>(null)
const findOpen = ref(false)
const findQuery = ref('')
const findCase = ref(false)
const findStatus = ref<FindStatus>({ total: 0, current: 0 })

let controller: EditorController | null = null
let mountSeq = 0

const styleVars = computed(() => ({
  '--editor-font-size': `${app.settings.fontSize}px`,
  '--editor-line-width': `${app.settings.lineWidth}px`,
}))

const deletedFile = computed(() => props.tab.external?.kind === 'deleted')
const changedExternally = computed(() => props.tab.external?.kind === 'changed')

async function destroyController(): Promise<void> {
  const current = controller
  controller = null
  if (current) {
    clearActiveController(props.tab.id, current)
    try {
      await current.destroy()
    } catch {
      // 忽略销毁异常
    }
  }
}

function occurrenceOrdinal(content: string, query: string, line: number, column: number): number {
  const lines = content.split('\n')
  let offset = 0
  for (let i = 0; i < Math.min(line - 1, lines.length); i++) offset += lines[i].length + 1
  offset += Math.max(0, column - 1)
  const before = content.slice(0, offset).toLowerCase()
  const needle = query.toLowerCase()
  if (!needle) return 0
  let count = 0
  let index = 0
  while (true) {
    const found = before.indexOf(needle, index)
    if (found < 0) break
    count++
    index = found + needle.length
  }
  return count
}

async function mountController(): Promise<void> {
  const seq = ++mountSeq
  await destroyController()
  if (seq !== mountSeq) return
  const ws = workspace.workspace
  if (!ws) return
  const isWysiwyg = props.tab.mode === 'wysiwyg'
  const root = isWysiwyg ? wysiwygHost.value : sourceHost.value
  if (!root) return
  root.innerHTML = ''

  const callbacks = {
    onChange: (markdown: string) => tabs.updateContent(props.tab.id, markdown),
    onOutline: (items: Parameters<typeof tabs.updateOutline>[1]) => tabs.updateOutline(props.tab.id, items),
    onLinkClick: (href: string) => handleLinkClick(href),
    onOpenFind: () => openFind(),
    onLinkRequest: () => void requestLink(),
    onImageRequest: () => void requestImage(),
  }

  let created: EditorController
  try {
    if (isWysiwyg) {
      const resolveImage = makeImageResolver(ws.id, props.tab.path)
      created = await createMilkdownController({
        root,
        markdown: props.tab.content,
        resolveImage,
        ...callbacks,
      })
    } else {
      created = createSourceController({ root, markdown: props.tab.content, ...callbacks })
    }
  } catch (error) {
    void rpc.invoke('log.error', {
      message: `编辑器创建失败：${error instanceof Error ? error.message : String(error)}`,
      stack: error instanceof Error ? error.stack : undefined,
      source: 'editor.mount',
    })
    ui.toast('编辑器初始化失败，请尝试切换源码模式或重新打开笔记', 'error')
    return
  }

  if (seq !== mountSeq) {
    void created.destroy()
    return
  }
  controller = created
  if (props.active) setActiveController(props.tab.id, created)
  if (findOpen.value && findQuery.value) {
    findStatus.value = created.find(findQuery.value, findCase.value)
  }
}

function handleLinkClick(href: string): void {
  if (!href) return
  if (isExternalUrl(href)) {
    void rpc.invoke('shell.openExternal', { url: href })
    return
  }
  if (href.startsWith('#')) {
    const target = decodeURIComponent(href.slice(1))
    const found = props.tab.outline.find((o) => o.text === target)
    if (found) controller?.scrollToHeading(found.index)
    return
  }
  const rel = resolveRelative(props.tab.path, href)
  if (rel && isMarkdownPath(rel)) {
    void tabs.openFile(rel)
  } else {
    ui.toast('仅支持打开工作区内的 Markdown 笔记链接', 'info')
  }
}

async function requestLink(): Promise<void> {
  const href = await ui.prompt({
    title: '插入链接',
    message: '有选中文本时把选中内容变成链接，否则插入新链接。',
    placeholder: 'https://example.com 或 其他笔记.md',
    confirmText: '确定',
  })
  if (!href || !controller) return
  controller.insertLink(href.trim(), '链接文本')
  controller.focusEditor()
}

async function requestImage(): Promise<void> {
  const src = await ui.prompt({
    title: '插入图片',
    message: '支持相对当前笔记的路径（如 assets/pic.png）或网络地址。',
    placeholder: 'assets/pic.png',
    confirmText: '插入',
  })
  if (!src || !controller) return
  controller.insertImage(src.trim(), '图片')
  controller.focusEditor()
}

function openFind(): void {
  findOpen.value = true
  void nextTick(() => {
    findBar.value?.focusInput()
    if (controller && findQuery.value) {
      findStatus.value = controller.find(findQuery.value, findCase.value)
    }
  })
}

function closeFind(): void {
  findOpen.value = false
  findStatus.value = { total: 0, current: 0 }
  controller?.clearFind()
  controller?.focusEditor()
}

function onQueryChange(value: string): void {
  findQuery.value = value
  if (!controller) return
  if (!value) {
    controller.clearFind()
    findStatus.value = { total: 0, current: 0 }
    return
  }
  findStatus.value = controller.find(value, findCase.value)
}

function onCaseChange(value: boolean): void {
  findCase.value = value
  if (controller && findQuery.value) findStatus.value = controller.find(findQuery.value, value)
}

function findNext(): void {
  if (controller && findQuery.value) findStatus.value = controller.findNext()
}

function findPrev(): void {
  if (controller && findQuery.value) findStatus.value = controller.findPrev()
}

function replaceOne(text: string): void {
  if (controller && findQuery.value) findStatus.value = controller.replaceCurrent(text)
}

function replaceAll(text: string): void {
  if (controller && findQuery.value) findStatus.value = controller.replaceAll(text)
}

async function retryLoad(): Promise<void> {
  props.tab.loadError = null
  await tabs.reloadTab(props.tab.id)
}

function closeDeletedTab(): void {
  props.tab.savedContent = props.tab.content
  void tabs.closeTab(props.tab.id)
}

function onKeydown(event: KeyboardEvent): void {
  // 编辑器内部 Ctrl+F / Ctrl+H 由全局快捷键路由到 openFind；这里无需额外处理
  if (event.key === 'Escape' && findOpen.value) {
    event.stopPropagation()
    closeFind()
  }
}

onMounted(async () => {
  await nextTick()
  await mountController()
})

onBeforeUnmount(() => {
  mountSeq++
  void destroyController()
})

watch(
  () => props.tab.mode,
  async () => {
    await nextTick()
    await mountController()
  },
)

watch(
  () => props.tab.reloadToken,
  () => {
    if (!controller) return
    controller.setMarkdown(props.tab.content)
    const normalized = controller.getMarkdown()
    tabs.markClean(props.tab.id, normalized)
    if (findOpen.value && findQuery.value) {
      findStatus.value = controller.find(findQuery.value, findCase.value)
    }
  },
)

watch(
  () => props.active,
  (active) => {
    if (active) {
      if (controller) {
        setActiveController(props.tab.id, controller)
        if (findOpen.value && findQuery.value) {
          findStatus.value = controller.find(findQuery.value, findCase.value)
        }
      }
      void nextTick(() => controller?.focusEditor())
    } else {
      if (controller) {
        clearActiveController(props.tab.id, controller)
        controller.clearFind()
      }
      findOpen.value = false
      findStatus.value = { total: 0, current: 0 }
    }
  },
)

watch(
  () => props.tab.jump,
  async (jump) => {
    if (!jump || !props.active || !jump.query) return
    await nextTick()
    if (!controller) return
    findOpen.value = true
    findQuery.value = jump.query
    await nextTick()
    findBar.value?.focusInput()
    findStatus.value = controller.find(jump.query, findCase.value)
    if (jump.line !== undefined) {
      const ordinal = occurrenceOrdinal(props.tab.content, jump.query, jump.line, jump.column ?? 1)
      findStatus.value = controller.jumpToMatch(ordinal)
    }
  },
)
</script>

<template>
  <div class="editor-pane" :style="styleVars" @keydown="onKeydown">
    <div v-if="tab.loadError" class="editor-banner error">
      <span class="banner-text">加载失败：{{ tab.loadError }}</span>
      <span class="banner-actions">
        <button class="banner-btn" @click="retryLoad">重试</button>
      </span>
    </div>
    <div v-else-if="deletedFile" class="editor-banner error">
      <span class="banner-text">文件已被删除或移动，当前内容仍在编辑器中。</span>
      <span class="banner-actions">
        <button class="banner-btn" @click="tabs.resolveExternal(tab.id, 'recreate')">重新创建文件</button>
        <button class="banner-btn" @click="closeDeletedTab">关闭标签</button>
      </span>
    </div>
    <div v-else-if="tab.conflict" class="editor-banner warning">
      <span class="banner-text">保存冲突：文件在磁盘上已被其他程序修改。</span>
      <span class="banner-actions">
        <button class="banner-btn" @click="tabs.resolveConflict(tab.id, 'overwrite')">覆盖磁盘</button>
        <button class="banner-btn" @click="tabs.resolveConflict(tab.id, 'reload')">重新加载</button>
      </span>
    </div>
    <div v-else-if="changedExternally" class="editor-banner warning">
      <span class="banner-text">文件已在外部被修改。</span>
      <span class="banner-actions">
        <button class="banner-btn" @click="tabs.resolveExternal(tab.id, 'reload')">重新加载</button>
        <button class="banner-btn" @click="tabs.resolveExternal(tab.id, 'keep')">保留我的修改</button>
      </span>
    </div>
    <div v-else-if="tab.saveError" class="editor-banner error">
      <span class="banner-text">保存失败：{{ tab.saveError }}</span>
      <span class="banner-actions">
        <button class="banner-btn" @click="tabs.saveTab(tab.id, true)">重试保存</button>
      </span>
    </div>

    <div class="editor-body">
      <div v-show="tab.mode === 'wysiwyg'" ref="wysiwygHost" class="wysiwyg-host" />
      <div v-show="tab.mode === 'source'" ref="sourceHost" class="source-host" />
      <FindBar
        v-if="findOpen"
        ref="findBar"
        :query="findQuery"
        :case-sensitive="findCase"
        :status="findStatus"
        @update:query="onQueryChange"
        @update:case-sensitive="onCaseChange"
        @next="findNext"
        @prev="findPrev"
        @replace="replaceOne"
        @replace-all="replaceAll"
        @close="closeFind"
      />
    </div>
  </div>
</template>

<style scoped>
.editor-pane {
  position: absolute;
  inset: 0;
  display: flex;
  flex-direction: column;
  background: var(--bg);
}
.editor-banner {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 14px;
  padding: 6px 16px;
  font-size: 12.5px;
  border-bottom: 1px solid transparent;
  flex: none;
}
.editor-banner.warning {
  background: var(--warning-bg);
  border-bottom-color: var(--warning-border);
  color: var(--warning-text);
}
.editor-banner.error {
  background: var(--error-bg);
  border-bottom-color: var(--error-border);
  color: var(--error-text);
}
.banner-actions {
  display: inline-flex;
  gap: 6px;
}
.banner-btn {
  padding: 2px 10px;
  border-radius: 4px;
  border: 1px solid currentColor;
  font-size: 12px;
  opacity: 0.9;
}
.banner-btn:hover {
  background: var(--bg-hover);
  opacity: 1;
}
.editor-body {
  position: relative;
  flex: 1;
  min-height: 0;
}
.wysiwyg-host,
.source-host {
  position: absolute;
  inset: 0;
  overflow: hidden;
}
</style>
