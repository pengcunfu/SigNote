<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { AiToolTrace } from '@/bridge/contracts'
import { useAiStore } from '@/stores/ai'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'
import { FILE_TREE_DRAG_MIME, type FileTreeDragPayload } from '@/utils/drag'
import MarkdownView from '@/components/MarkdownView.vue'

const WIDTH_STORAGE_KEY = 'signote.aiPanelWidth'
const DEFAULT_WIDTH = 460
const MIN_WIDTH = 340
const MAX_WIDTH = 900

const ai = useAiStore()
const ui = useUiStore()
const workspace = useWorkspaceStore()
const tabs = useTabsStore()

const scrollEl = ref<HTMLDivElement | null>(null)
const inputEl = ref<HTMLTextAreaElement | null>(null)
const width = ref(loadWidth())
const dragWidth = ref<number | null>(null)
const dragging = ref(false)
const dragOver = ref(false)
const sending = ref(false)
const drafts = reactive<Record<string, string>>({})
let stickToBottom = true

const panelWidth = computed(() => dragWidth.value ?? width.value)
const messages = computed(() => ai.messages)
const running = computed(() => ai.running)
const stopping = computed(() => ai.stopping)
const text = computed({
  get: () => drafts[ai.activeKey] ?? '',
  set: (value: string) => {
    drafts[ai.activeKey] = value
  },
})
const configured = computed(() => ai.config.hasApiKey)
const modelLabel = computed(() => ai.config.model || '未配置模型')
const workspaceName = computed(() => workspace.workspace?.name || '未打开工作区')
const activeTab = computed(() => tabs.activeTab)
const activeNoteName = computed(() => {
  const tab = activeTab.value
  if (!tab || tab.workspaceId !== workspace.activeId) return ''
  return tab.name
})
const canSubmit = computed(() => text.value.trim().length > 0 && !running.value && !sending.value)
const lastMessage = computed(() => messages.value[messages.value.length - 1] ?? null)
const showThinking = computed(
  () =>
    running.value &&
    lastMessage.value?.role === 'assistant' &&
    !lastMessage.value.content &&
    !(lastMessage.value.tools && lastMessage.value.tools.length > 0),
)

const suggestions = [
  { icon: '📝', label: '总结当前笔记', prompt: '请总结我当前打开的笔记的要点，保持简洁。' },
  { icon: '✨', label: '润色当前笔记', prompt: '请帮我润色当前打开的笔记，让表达更清晰流畅，并保持原有结构。' },
  { icon: '🗂️', label: '整理工作区笔记', prompt: '请列出这个工作区的所有笔记，并给出分类与整理建议。' },
  { icon: '📌', label: '新建本周计划', prompt: '请在本工作区新建一篇《本周计划》笔记，包含目标、待办事项和复盘三部分框架。' },
]

function clampWidth(value: number): number {
  const available = Math.max(MIN_WIDTH, window.innerWidth - 420)
  const max = Math.min(MAX_WIDTH, available)
  return Math.round(Math.min(max, Math.max(MIN_WIDTH, value)))
}

function loadWidth(): number {
  try {
    const raw = localStorage.getItem(WIDTH_STORAGE_KEY)
    const value = raw ? Number(raw) : NaN
    if (Number.isFinite(value)) return clampWidth(value)
  } catch {
    // 忽略本地存储不可用
  }
  return DEFAULT_WIDTH
}

function saveWidth(value: number): void {
  try {
    localStorage.setItem(WIDTH_STORAGE_KEY, String(value))
  } catch {
    // 忽略
  }
}

function toolLabel(name: string): string {
  switch (name) {
    case 'list_files':
      return '列出笔记'
    case 'read_file':
      return '读取笔记'
    case 'search_files':
      return '搜索笔记'
    case 'write_file':
      return '写入笔记'
    case 'rename_file':
      return '重命名'
    case 'delete_file':
      return '删除笔记'
    default:
      return name || '调用工具'
  }
}

function parseArgs(raw: string): Record<string, unknown> | null {
  try {
    const parsed = JSON.parse(raw || '{}')
    return parsed && typeof parsed === 'object' ? (parsed as Record<string, unknown>) : null
  } catch {
    return null
  }
}

function toolDetail(tool: AiToolTrace): string {
  const args = parseArgs(tool.arguments)
  if (!args) return ''
  if (typeof args.path === 'string' && args.path) return args.path
  if (typeof args.dir === 'string' && args.dir) return args.dir
  if (typeof args.query === 'string' && args.query) return `“${args.query}”`
  const newName = typeof args.newName === 'string' ? args.newName : ''
  if (newName) return newName
  return ''
}

function prettyArgs(raw: string): string {
  const args = parseArgs(raw)
  if (!args) return raw || '{}'
  try {
    const textValue = JSON.stringify(args, null, 2)
    return textValue.length > 2000 ? textValue.slice(0, 2000) + '…' : textValue
  } catch {
    return raw
  }
}

function toolStateLabel(tool: AiToolTrace): string {
  if (tool.running) return '执行中…'
  return tool.ok ? tool.summary || '已完成' : tool.summary || '失败'
}

function scrollToBottom(force = false): void {
  void nextTick(() => {
    const el = scrollEl.value
    if (!el) return
    if (force || stickToBottom) el.scrollTop = el.scrollHeight
  })
}

function onScroll(): void {
  const el = scrollEl.value
  if (!el) return
  stickToBottom = el.scrollHeight - el.scrollTop - el.clientHeight < 90
}

function autoGrow(): void {
  const el = inputEl.value
  if (!el) return
  el.style.height = 'auto'
  el.style.height = Math.min(el.scrollHeight, 144) + 'px'
}

async function sendMessage(preset?: string): Promise<void> {
  if (ai.running || sending.value) return
  const content = (preset ?? text.value).trim()
  if (!content) return
  if (!ai.config.hasApiKey) {
    ui.openSettings('ai')
    ui.toast('请先在设置中配置大模型的 API Key', 'info', 2600)
    return
  }
  sending.value = true
  const tab = activeTab.value
  const activePath = tab && tab.workspaceId === workspace.activeId ? tab.path : undefined
  try {
    drafts[ai.activeKey] = ''
    autoGrow()
    stickToBottom = true
    scrollToBottom(true)
    await ai.send(content, activePath)
  } catch (error) {
    drafts[ai.activeKey] = content
    autoGrow()
    const message = error instanceof Error ? error.message : String(error)
    if (/API Key|配置|接口地址|模型/.test(message)) ui.openSettings('ai')
    ui.toast(message, 'error', 3600)
  } finally {
    sending.value = false
    await nextTick()
    inputEl.value?.focus()
  }
}

function onInputKeydown(event: KeyboardEvent): void {
  if (event.key !== 'Enter' || event.shiftKey) return
  if (event.isComposing || event.keyCode === 229) return
  event.preventDefault()
  void sendMessage()
}

async function stopReply(): Promise<void> {
  if (!ai.running || ai.stopping) return
  try {
    await ai.stop()
  } catch (error) {
    ui.toast(error instanceof Error ? error.message : String(error), 'error')
  }
}

async function newChat(): Promise<void> {
  if (messages.value.length === 0 && !ai.running) {
    inputEl.value?.focus()
    return
  }
  const ok = await ui.confirm({
    title: '开始新对话',
    message: '将清空当前工作区的 AI 对话记录，是否继续？',
    confirmText: '清空',
    danger: true,
  })
  if (!ok) return
  try {
    await ai.clear()
    drafts[ai.activeKey] = ''
    autoGrow()
    stickToBottom = true
    await nextTick()
    inputEl.value?.focus()
  } catch (error) {
    ui.toast(error instanceof Error ? error.message : String(error), 'error')
  }
}

function useSuggestion(prompt: string): void {
  drafts[ai.activeKey] = prompt
  void nextTick(() => {
    autoGrow()
    inputEl.value?.focus()
    const el = inputEl.value
    if (el) el.setSelectionRange(prompt.length, prompt.length)
  })
}

function openAiSettings(): void {
  ui.openSettings('ai')
}

async function copyText(value: string): Promise<void> {
  try {
    await navigator.clipboard.writeText(value)
    return
  } catch {
    // 回退到 execCommand
  }
  try {
    const textarea = document.createElement('textarea')
    textarea.value = value
    textarea.style.position = 'fixed'
    textarea.style.opacity = '0'
    document.body.appendChild(textarea)
    textarea.select()
    document.execCommand('copy')
    document.body.removeChild(textarea)
  } catch {
    // 复制失败忽略
  }
}

async function onMessagesClick(event: MouseEvent): Promise<void> {
  const target = event.target as HTMLElement | null
  if (!target) return
  const copyBtn = target.closest('.md-copy') as HTMLElement | null
  if (copyBtn) {
    const code = copyBtn.closest('.md-code')?.querySelector('code')?.textContent ?? ''
    await copyText(code)
    copyBtn.textContent = '已复制'
    window.setTimeout(() => {
      if (copyBtn.isConnected) copyBtn.textContent = '复制'
    }, 1200)
    return
  }
  const anchor = target.closest('a') as HTMLAnchorElement | null
  if (anchor) {
    event.preventDefault()
    const href = anchor.getAttribute('href') ?? ''
    if (/^(https?:|mailto:)/i.test(href)) void rpc.invoke('shell.openExternal', { url: href }).catch(() => {})
  }
}

function onDragEnter(event: DragEvent): void {
  if (!isFileTreeDrag(event)) return
  event.preventDefault()
  event.stopPropagation()
  dragOver.value = true
}

function onDragOver(event: DragEvent): void {
  if (!isFileTreeDrag(event)) return
  event.preventDefault()
  event.stopPropagation()
  if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy'
  dragOver.value = true
}

function onDragLeave(event: DragEvent): void {
  const current = event.currentTarget as HTMLElement | null
  const related = event.relatedTarget as Node | null
  if (!current || !related || !current.contains(related)) dragOver.value = false
}

function isFileTreeDrag(event: DragEvent): boolean {
  const types = event.dataTransfer?.types
  return !!types && Array.from(types).includes(FILE_TREE_DRAG_MIME)
}

function insertAtCursor(value: string): void {
  const el = inputEl.value
  const current = drafts[ai.activeKey] ?? ''
  if (!el) {
    drafts[ai.activeKey] = current + value
    return
  }
  const start = el.selectionStart ?? current.length
  const end = el.selectionEnd ?? current.length
  drafts[ai.activeKey] = current.slice(0, start) + value + current.slice(end)
  void nextTick(() => {
    autoGrow()
    el.focus()
    const pos = start + value.length
    el.setSelectionRange(pos, pos)
  })
}

function onDrop(event: DragEvent): void {
  dragOver.value = false
  if (!isFileTreeDrag(event)) return
  event.preventDefault()
  event.stopPropagation()
  const raw = event.dataTransfer?.getData(FILE_TREE_DRAG_MIME)
  if (!raw) return
  let payload: FileTreeDragPayload
  try {
    payload = JSON.parse(raw) as FileTreeDragPayload
  } catch {
    return
  }
  if (!payload?.path) return
  insertAtCursor(`@${payload.path} `)
}

function startResize(event: PointerEvent): void {
  dragging.value = true
  dragWidth.value = width.value
  ;(event.target as HTMLElement).setPointerCapture(event.pointerId)
  window.addEventListener('pointermove', onResizeMove)
  window.addEventListener('pointerup', onResizeEnd)
}

function onResizeMove(event: PointerEvent): void {
  if (!dragging.value) return
  dragWidth.value = clampWidth(window.innerWidth - event.clientX)
}

function onResizeEnd(): void {
  dragging.value = false
  window.removeEventListener('pointermove', onResizeMove)
  window.removeEventListener('pointerup', onResizeEnd)
  const finalWidth = dragWidth.value
  dragWidth.value = null
  if (finalWidth !== null) {
    width.value = finalWidth
    saveWidth(finalWidth)
  }
}

const streamTick = computed(() => {
  const list = messages.value
  const last = list[list.length - 1]
  const toolCount = last?.tools?.length ?? 0
  const runningTool = last?.tools?.some((t) => t.running) ? 1 : 0
  return `${list.length}:${last?.content.length ?? 0}:${toolCount}:${runningTool}`
})

watch(streamTick, () => scrollToBottom())

watch(
  () => ai.activeKey,
  async () => {
    dragOver.value = false
    stickToBottom = true
    await nextTick()
    autoGrow()
    await ai.loadHistory(workspace.activeId ?? undefined)
    scrollToBottom(true)
  },
)

watch(
  () => ui.aiVisible,
  async (visible) => {
    if (!visible) return
    await nextTick()
    if (!ai.configLoaded) void ai.loadConfig()
    await ai.loadHistory(workspace.activeId ?? undefined)
    scrollToBottom(true)
    inputEl.value?.focus()
  },
)

onMounted(() => {
  if (!ai.configLoaded) void ai.loadConfig()
  void ai.loadHistory(workspace.activeId ?? undefined).then(() => scrollToBottom(true))
  void nextTick(() => {
    autoGrow()
    inputEl.value?.focus()
  })
})

onBeforeUnmount(() => {
  window.removeEventListener('pointermove', onResizeMove)
  window.removeEventListener('pointerup', onResizeEnd)
})
</script>

<template>
  <aside
    class="ai-panel"
    :class="{ dragging, 'drop-active': dragOver }"
    :style="{ width: panelWidth + 'px' }"
    @dragenter.capture="onDragEnter"
    @dragover.capture="onDragOver"
    @dragleave.capture="onDragLeave"
    @drop.capture="onDrop"
  >
    <div class="ai-header">
      <span class="ai-status-dot" :class="{ running, ready: configured && !running }" />
      <span class="ai-title">AI 助手</span>
      <span class="ai-workspace ellipsis" :title="workspace.workspace?.path || workspaceName">{{ workspaceName }}</span>
      <span class="ai-model ellipsis" :title="ai.config.baseUrl">{{ modelLabel }}</span>
      <div class="ai-actions">
        <button class="icon-btn" title="开始新对话" @click="newChat">
          <svg width="14" height="14" viewBox="0 0 16 16">
            <path d="M8 3.2v9.6M3.2 8h9.6" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" />
          </svg>
        </button>
        <button class="icon-btn" title="AI 助手设置" @click="openAiSettings">
          <svg width="14" height="14" viewBox="0 0 16 16">
            <circle cx="8" cy="8" r="2.1" fill="none" stroke="currentColor" stroke-width="1.3" />
            <path d="M8 1.5v1.6M8 12.9v1.6M1.5 8h1.6M12.9 8h1.6M3.4 3.4l1.1 1.1M11.5 11.5l1.1 1.1M12.6 3.4l-1.1 1.1M4.5 11.5l-1.1 1.1" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" />
          </svg>
        </button>
        <button class="icon-btn" title="关闭 AI 助手 (Ctrl+`)" @click="ui.setAiVisible(false)">
          <svg width="13" height="13" viewBox="0 0 10 10">
            <path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.3" />
          </svg>
        </button>
      </div>
    </div>

    <div v-if="!configured && ai.configLoaded" class="ai-config-banner">
      <div class="ai-config-text">
        <strong>尚未配置大模型 API Key</strong>
        <span>配置后即可让 AI 助手读写和整理当前工作区的笔记。</span>
      </div>
      <button class="btn small primary" @click="openAiSettings">去设置</button>
    </div>

    <div ref="scrollEl" class="ai-messages" @scroll="onScroll" @click="onMessagesClick">
      <div v-if="messages.length === 0" class="ai-empty">
        <div class="ai-empty-icon">
          <svg width="26" height="26" viewBox="0 0 16 16">
            <path d="M7.4 2.2l1.3 3.7 3.7 1.3-3.7 1.3-1.3 3.7-1.3-3.7-3.7-1.3 3.7-1.3z" fill="none" stroke="currentColor" stroke-width="1.1" stroke-linejoin="round" />
            <path d="M12.6 1.8v2.4M11.4 3h2.4" stroke="currentColor" stroke-width="1.1" stroke-linecap="round" />
          </svg>
        </div>
        <div class="ai-empty-title">有什么可以帮你？</div>
        <div class="ai-empty-desc">
          我可以阅读、搜索、新建和整理<span v-if="workspace.workspace">「{{ workspaceName }}」</span>里的 Markdown 笔记。
          <template v-if="!workspace.workspace">打开工作区后即可操作笔记文件。</template>
        </div>
        <div class="ai-suggestions">
          <button
            v-for="item in suggestions"
            :key="item.label"
            class="ai-suggestion"
            :disabled="!workspace.workspace"
            @click="useSuggestion(item.prompt)"
          >
            <span class="ai-suggestion-icon">{{ item.icon }}</span>
            <span>{{ item.label }}</span>
          </button>
        </div>
      </div>

      <div v-for="message in messages" :key="message.id" class="ai-msg" :class="message.role">
        <template v-if="message.role === 'user'">
          <div class="ai-user-bubble">{{ message.content }}</div>
        </template>
        <template v-else>
          <div class="ai-avatar">
            <svg width="14" height="14" viewBox="0 0 16 16">
              <path d="M7.4 2.2l1.3 3.7 3.7 1.3-3.7 1.3-1.3 3.7-1.3-3.7-3.7-1.3 3.7-1.3z" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linejoin="round" />
            </svg>
          </div>
          <div class="ai-assistant-body">
            <div v-if="message.tools && message.tools.length > 0" class="ai-tools">
              <details
                v-for="(tool, index) in message.tools"
                :key="index"
                class="ai-tool"
                :class="{ failed: !tool.ok && !tool.running }"
                :open="tool.running || false"
              >
                <summary>
                  <span class="ai-tool-icon" :class="{ running: tool.running, ok: tool.ok && !tool.running, fail: !tool.ok && !tool.running }">
                    <svg v-if="tool.running" class="ai-spin" width="12" height="12" viewBox="0 0 16 16">
                      <path d="M8 2.2a5.8 5.8 0 1 1-5.5 3.9" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" />
                    </svg>
                    <svg v-else-if="tool.ok" width="12" height="12" viewBox="0 0 16 16">
                      <path d="M3.2 8.4l3 3 6.6-6.8" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" />
                    </svg>
                    <svg v-else width="12" height="12" viewBox="0 0 16 16">
                      <path d="M4 4l8 8M12 4l-8 8" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" />
                    </svg>
                  </span>
                  <span class="ai-tool-name">{{ toolLabel(tool.name) }}</span>
                  <span class="ai-tool-detail ellipsis">{{ toolDetail(tool) }}</span>
                  <span class="ai-tool-state ellipsis">{{ toolStateLabel(tool) }}</span>
                </summary>
                <div class="ai-tool-body">
                  <div class="ai-tool-section-title">参数</div>
                  <pre class="ai-tool-args">{{ prettyArgs(tool.arguments) }}</pre>
                  <template v-if="tool.summary">
                    <div class="ai-tool-section-title">结果</div>
                    <div class="ai-tool-summary">{{ tool.summary }}</div>
                  </template>
                </div>
              </details>
            </div>

            <MarkdownView v-if="message.content" class="ai-markdown" :content="message.content" />
            <div v-if="showThinking && message.id === lastMessage?.id" class="ai-thinking">
              <span />
              <span />
              <span />
              <em>正在思考…</em>
            </div>
            <div v-else-if="running && message.id === lastMessage?.id && message.content" class="ai-cursor" />
            <div v-if="message.error" class="ai-error">{{ message.error }}</div>
          </div>
        </template>
      </div>
    </div>

    <div class="ai-composer">
      <div v-if="activeNoteName" class="ai-context-row">
        <span class="ai-context-pill" :title="activeTab?.path">
          <svg width="11" height="11" viewBox="0 0 16 16">
            <path d="M4.2 2.2h5.6l2.8 2.8v8.8H4.2z" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linejoin="round" />
          </svg>
          <span class="ellipsis">当前笔记：{{ activeNoteName }}</span>
        </span>
      </div>
      <div class="ai-input-box">
        <textarea
          ref="inputEl"
          v-model="text"
          class="ai-input"
          rows="1"
          :placeholder="configured ? '输入消息，Enter 发送，Shift+Enter 换行' : '请先在设置中配置模型 API Key'"
          @input="autoGrow"
          @keydown="onInputKeydown"
        />
        <div class="ai-input-footer">
          <span class="ai-input-hint">
            <template v-if="running">{{ stopping ? '正在停止…' : 'AI 正在回复中…' }}</template>
            <template v-else>可拖入左侧文件引用路径</template>
          </span>
          <button
            v-if="running"
            class="ai-send-btn stop"
            title="停止回复"
            @click="stopReply"
          >
            <svg width="12" height="12" viewBox="0 0 12 12">
              <rect x="1.8" y="1.8" width="8.4" height="8.4" rx="1.4" fill="currentColor" />
            </svg>
          </button>
          <button
            v-else
            class="ai-send-btn"
            :disabled="!canSubmit"
            :title="configured ? '发送 (Enter)' : '配置 API Key 后发送'"
            @click="sendMessage()"
          >
            <svg width="14" height="14" viewBox="0 0 16 16">
              <path d="M8 13V3.2M3.8 7.4L8 3.2l4.2 4.2" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" />
            </svg>
          </button>
        </div>
      </div>
    </div>

    <div v-if="dragOver" class="ai-drop-hint">
      <span>松开以引用文件</span>
    </div>

    <div class="ai-resizer" title="拖动调整 AI 助手宽度" @pointerdown.prevent="startResize" />
  </aside>
</template>

<style scoped>
.ai-panel {
  position: relative;
  flex: none;
  display: flex;
  flex-direction: column;
  min-width: 0;
  max-width: 65vw;
  background: var(--bg);
  border-left: 1px solid var(--border);
  user-select: none;
}
.ai-header {
  display: flex;
  align-items: center;
  gap: 6px;
  height: 36px;
  padding: 0 6px 0 10px;
  flex: none;
  background: var(--bg-chrome);
  border-bottom: 1px solid var(--border);
}
.ai-status-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--text-faint);
  flex: none;
}
.ai-status-dot.ready {
  background: var(--success);
}
.ai-status-dot.running {
  background: var(--accent);
  animation: ai-pulse 1s ease-in-out infinite;
}
.ai-title {
  font-size: 12.5px;
  font-weight: 600;
  color: var(--text-strong);
  flex: none;
}
.ai-workspace {
  min-width: 0;
  flex: 0 1 auto;
  font-size: 11.5px;
  color: var(--text-faint);
  margin-left: 2px;
}
.ai-model {
  min-width: 0;
  max-width: 120px;
  flex: none;
  margin-left: auto;
  padding: 1px 7px;
  border-radius: 9px;
  background: var(--bg-hover);
  color: var(--text-muted);
  font-size: 10.5px;
}
.ai-actions {
  display: flex;
  gap: 1px;
  flex: none;
}
.ai-actions .icon-btn {
  width: 26px;
  height: 26px;
}
.ai-config-banner {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 9px 12px;
  background: var(--warning-bg);
  border-bottom: 1px solid var(--warning-border);
  color: var(--warning-text);
  flex: none;
}
.ai-config-text {
  flex: 1;
  min-width: 0;
  display: flex;
  flex-direction: column;
  gap: 2px;
}
.ai-config-text strong {
  font-size: 12.5px;
}
.ai-config-text span {
  font-size: 11.5px;
  opacity: 0.85;
  line-height: 1.45;
}
.ai-messages {
  flex: 1;
  min-height: 0;
  overflow-y: auto;
  padding: 16px 14px 18px;
  display: flex;
  flex-direction: column;
  gap: 14px;
  user-select: text;
}
.ai-empty {
  display: flex;
  flex-direction: column;
  align-items: center;
  text-align: center;
  padding: 28px 12px 8px;
  margin: auto 0;
}
.ai-empty-icon {
  width: 46px;
  height: 46px;
  border-radius: 14px;
  display: flex;
  align-items: center;
  justify-content: center;
  background: var(--accent-soft);
  color: var(--accent);
  margin-bottom: 12px;
}
.ai-empty-title {
  font-size: 15px;
  font-weight: 600;
  color: var(--text-strong);
}
.ai-empty-desc {
  margin-top: 6px;
  max-width: 32ch;
  font-size: 12.5px;
  line-height: 1.65;
  color: var(--text-muted);
}
.ai-suggestions {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 8px;
  width: 100%;
  margin-top: 18px;
}
.ai-suggestion {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 8px 10px;
  border: 1px solid var(--border);
  border-radius: 8px;
  background: var(--bg-chrome);
  color: var(--text);
  font-size: 12px;
  text-align: left;
  transition: border-color 0.12s ease, background 0.12s ease, color 0.12s ease;
}
.ai-suggestion:hover:not(:disabled) {
  border-color: var(--accent);
  background: var(--bg-hover);
  color: var(--text-strong);
}
.ai-suggestion:disabled {
  opacity: 0.45;
  cursor: default;
}
.ai-suggestion-icon {
  font-size: 13px;
  flex: none;
}
.ai-msg {
  display: flex;
  gap: 8px;
  min-width: 0;
}
.ai-msg.user {
  justify-content: flex-end;
}
.ai-user-bubble {
  max-width: 88%;
  padding: 8px 11px;
  border-radius: 10px 10px 3px 10px;
  background: var(--bg-selected);
  color: var(--text-strong);
  font-size: 13px;
  line-height: 1.65;
  white-space: pre-wrap;
  word-break: break-word;
}
.ai-avatar {
  width: 24px;
  height: 24px;
  flex: none;
  border-radius: 50%;
  display: flex;
  align-items: center;
  justify-content: center;
  margin-top: 1px;
  background: var(--accent-soft);
  color: var(--accent);
}
.ai-assistant-body {
  flex: 1;
  min-width: 0;
  font-size: 13px;
  line-height: 1.7;
  color: var(--text);
}
.ai-tools {
  display: flex;
  flex-direction: column;
  gap: 5px;
  margin: 4px 0 8px;
}
.ai-tool {
  border: 1px solid var(--border);
  border-radius: 7px;
  background: var(--bg-chrome);
  font-size: 11.5px;
  overflow: hidden;
}
.ai-tool.failed {
  border-color: var(--error-border);
}
.ai-tool summary {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 5px 8px;
  cursor: pointer;
  list-style: none;
  color: var(--text-muted);
}
.ai-tool summary::-webkit-details-marker {
  display: none;
}
.ai-tool summary:hover {
  background: var(--bg-hover);
}
.ai-tool-icon {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 13px;
  height: 13px;
  flex: none;
  color: var(--text-faint);
}
.ai-tool-icon.ok {
  color: var(--success);
}
.ai-tool-icon.fail {
  color: var(--danger);
}
.ai-tool-icon.running {
  color: var(--accent);
}
.ai-tool-name {
  flex: none;
  font-weight: 600;
  color: var(--text);
}
.ai-tool-detail {
  min-width: 0;
  flex: 0 1 auto;
  color: var(--text-muted);
}
.ai-tool-state {
  margin-left: auto;
  flex: 0 1 auto;
  max-width: 45%;
  color: var(--text-faint);
  text-align: right;
}
.ai-tool-body {
  padding: 6px 8px 8px;
  border-top: 1px solid var(--border);
  user-select: text;
}
.ai-tool-section-title {
  font-size: 10.5px;
  color: var(--text-faint);
  margin-bottom: 3px;
}
.ai-tool-args {
  margin: 0 0 6px;
  padding: 6px 7px;
  border-radius: 5px;
  background: var(--bg-code);
  color: var(--text);
  font-family: var(--font-mono);
  font-size: 11px;
  line-height: 1.5;
  white-space: pre-wrap;
  word-break: break-word;
  max-height: 160px;
  overflow: auto;
}
.ai-tool-summary {
  color: var(--text-muted);
  line-height: 1.55;
  word-break: break-word;
}
.ai-markdown {
  min-width: 0;
  word-break: break-word;
}
.ai-markdown :deep(p) {
  margin: 0 0 8px;
}
.ai-markdown :deep(p:last-child) {
  margin-bottom: 0;
}
.ai-markdown :deep(h1),
.ai-markdown :deep(h2),
.ai-markdown :deep(h3),
.ai-markdown :deep(h4),
.ai-markdown :deep(h5),
.ai-markdown :deep(h6) {
  margin: 12px 0 6px;
  font-weight: 600;
  color: var(--text-strong);
  line-height: 1.4;
}
.ai-markdown :deep(h1) {
  font-size: 18px;
}
.ai-markdown :deep(h2) {
  font-size: 16px;
}
.ai-markdown :deep(h3) {
  font-size: 14.5px;
}
.ai-markdown :deep(h4),
.ai-markdown :deep(h5),
.ai-markdown :deep(h6) {
  font-size: 13px;
}
.ai-markdown :deep(ul),
.ai-markdown :deep(ol) {
  margin: 4px 0 8px;
  padding-left: 20px;
}
.ai-markdown :deep(li) {
  margin: 3px 0;
  line-height: 1.65;
}
.ai-markdown :deep(li::marker) {
  color: var(--text-muted);
}
.ai-markdown :deep(blockquote) {
  margin: 6px 0;
  padding: 4px 10px;
  border-left: 3px solid var(--border-strong);
  color: var(--text-muted);
  background: var(--bg-chrome);
  border-radius: 0 5px 5px 0;
}
.ai-markdown :deep(hr) {
  border: none;
  border-top: 1px solid var(--border);
  margin: 10px 0;
}
.ai-markdown :deep(a) {
  color: var(--accent);
  text-decoration: none;
}
.ai-markdown :deep(a:hover) {
  text-decoration: underline;
}
.ai-markdown :deep(code) {
  padding: 1px 4px;
  border-radius: 4px;
  background: var(--bg-code-inline);
  font-family: var(--font-mono);
  font-size: 12px;
  color: var(--text-strong);
}
.ai-markdown :deep(.md-code) {
  margin: 8px 0;
  border: 1px solid var(--border);
  border-radius: 7px;
  overflow: hidden;
  background: var(--bg-code);
}
.ai-markdown :deep(.md-code-head) {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 3px 8px;
  background: var(--bg-chrome);
  border-bottom: 1px solid var(--border);
  font-size: 10.5px;
  color: var(--text-faint);
  font-family: var(--font-mono);
}
.ai-markdown :deep(.md-copy) {
  font-size: 10.5px;
  color: var(--text-muted);
  padding: 1px 4px;
  border-radius: 3px;
  font-family: var(--font-ui);
}
.ai-markdown :deep(.md-copy:hover) {
  background: var(--bg-hover);
  color: var(--text-strong);
}
.ai-markdown :deep(.md-code pre) {
  margin: 0;
  padding: 8px 10px;
  overflow-x: auto;
}
.ai-markdown :deep(.md-code pre code) {
  padding: 0;
  background: transparent;
  color: var(--code-text);
  font-size: 12px;
  line-height: 1.6;
  white-space: pre;
}
.ai-markdown :deep(.md-table-wrap) {
  margin: 8px 0;
  overflow-x: auto;
}
.ai-markdown :deep(table) {
  border-collapse: collapse;
  font-size: 12px;
  min-width: 60%;
}
.ai-markdown :deep(th),
.ai-markdown :deep(td) {
  border: 1px solid var(--border);
  padding: 4px 8px;
  text-align: left;
}
.ai-markdown :deep(th) {
  background: var(--bg-chrome);
  font-weight: 600;
  color: var(--text-strong);
}
.ai-thinking {
  display: flex;
  align-items: center;
  gap: 4px;
  height: 22px;
  color: var(--text-faint);
  font-size: 12px;
}
.ai-thinking span {
  width: 5px;
  height: 5px;
  border-radius: 50%;
  background: var(--text-faint);
  animation: ai-bounce 1.2s infinite ease-in-out;
}
.ai-thinking span:nth-child(2) {
  animation-delay: 0.15s;
}
.ai-thinking span:nth-child(3) {
  animation-delay: 0.3s;
}
.ai-thinking em {
  font-style: normal;
  margin-left: 4px;
}
.ai-cursor {
  display: inline-block;
  width: 6px;
  height: 13px;
  margin-top: 2px;
  background: var(--accent);
  border-radius: 1px;
  animation: ai-blink 1s steps(2, start) infinite;
}
.ai-error {
  margin-top: 7px;
  padding: 7px 9px;
  border-radius: 6px;
  background: var(--error-bg);
  border: 1px solid var(--error-border);
  color: var(--error-text);
  font-size: 12px;
  line-height: 1.55;
  white-space: pre-wrap;
  word-break: break-word;
}
.ai-composer {
  flex: none;
  padding: 8px 10px 10px;
  border-top: 1px solid var(--border);
  background: var(--bg);
}
.ai-context-row {
  display: flex;
  margin-bottom: 6px;
}
.ai-context-pill {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  max-width: 100%;
  padding: 2px 7px;
  border-radius: 10px;
  background: var(--bg-hover);
  color: var(--text-muted);
  font-size: 11px;
}
.ai-context-pill svg {
  flex: none;
}
.ai-context-pill .ellipsis {
  min-width: 0;
}
.ai-input-box {
  border: 1px solid var(--border-strong);
  border-radius: 10px;
  background: var(--bg-input);
  padding: 8px 8px 6px;
  transition: border-color 0.12s ease, box-shadow 0.12s ease;
}
.ai-input-box:focus-within {
  border-color: var(--accent);
  box-shadow: 0 0 0 2px var(--accent-soft);
}
.ai-input {
  display: block;
  width: 100%;
  min-height: 24px;
  max-height: 144px;
  padding: 0;
  border: none;
  background: transparent;
  color: var(--text);
  font-size: 13px;
  line-height: 1.55;
  resize: none;
  overflow-y: auto;
}
.ai-input:focus {
  border-color: transparent;
  box-shadow: none;
}
.ai-input::placeholder {
  color: var(--text-faint);
}
.ai-input-footer {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  margin-top: 4px;
}
.ai-input-hint {
  font-size: 11px;
  color: var(--text-faint);
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.ai-send-btn {
  width: 26px;
  height: 26px;
  flex: none;
  border-radius: 7px;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  background: var(--accent);
  color: #fff;
  transition: background 0.12s ease, opacity 0.12s ease;
}
.ai-send-btn:hover:not(:disabled) {
  background: var(--accent-hover);
}
.ai-send-btn:disabled {
  opacity: 0.35;
  cursor: default;
}
.ai-send-btn.stop {
  background: var(--danger);
}
.ai-send-btn.stop:hover {
  background: var(--danger-hover);
}
.ai-panel.drop-active {
  border-left-color: var(--accent);
}
.ai-drop-hint {
  position: absolute;
  inset: 6px;
  z-index: 6;
  display: flex;
  align-items: center;
  justify-content: center;
  border: 1.5px dashed var(--accent);
  border-radius: 8px;
  background: var(--bg-elevated);
  color: var(--accent);
  font-size: 13px;
  font-weight: 600;
  pointer-events: none;
}
.ai-resizer {
  position: absolute;
  top: 0;
  bottom: 0;
  left: -3px;
  width: 6px;
  cursor: col-resize;
  z-index: 5;
}
.ai-resizer:hover,
.ai-panel.dragging .ai-resizer {
  background: var(--accent-soft);
}
.ai-spin {
  animation: ai-rotate 0.9s linear infinite;
}
@keyframes ai-pulse {
  0%,
  100% {
    opacity: 0.35;
  }
  50% {
    opacity: 1;
  }
}
@keyframes ai-rotate {
  to {
    transform: rotate(360deg);
  }
}
@keyframes ai-bounce {
  0%,
  80%,
  100% {
    opacity: 0.25;
    transform: translateY(0);
  }
  40% {
    opacity: 1;
    transform: translateY(-3px);
  }
}
@keyframes ai-blink {
  0%,
  49% {
    opacity: 1;
  }
  50%,
  100% {
    opacity: 0;
  }
}
</style>
