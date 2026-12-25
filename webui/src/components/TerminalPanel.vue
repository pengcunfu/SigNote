<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { Terminal, type ITheme } from '@xterm/xterm'
import { FitAddon } from '@xterm/addon-fit'
import { WebLinksAddon } from '@xterm/addon-web-links'
import '@xterm/xterm/css/xterm.css'
import { rpc } from '@/bridge/rpc'
import type { TerminalDataEvent, TerminalExitEvent } from '@/bridge/contracts'
import { useAppStore } from '@/stores/app'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'
import { base64ToBytes, textToBase64 } from '@/utils/base64'
import { FILE_TREE_DRAG_MIME, type FileTreeDragPayload } from '@/utils/drag'
import { basename } from '@/utils/path'

type TerminalPhase = 'idle' | 'starting' | 'running' | 'exited' | 'error'

const WIDTH_STORAGE_KEY = 'signote.terminalWidth'
const DEFAULT_WIDTH = 520
const MIN_WIDTH = 320
const MAX_WIDTH = 1000

const LIGHT_THEME: ITheme = {
  background: '#ffffff',
  foreground: '#2f2f2f',
  cursor: '#2f6feb',
  cursorAccent: '#ffffff',
  selectionBackground: 'rgba(47, 111, 235, 0.24)',
  black: '#24292f',
  red: '#cf222e',
  green: '#116329',
  yellow: '#7a5a00',
  blue: '#0969da',
  magenta: '#8250df',
  cyan: '#1b7c83',
  white: '#6e7781',
  brightBlack: '#57606a',
  brightRed: '#a40e26',
  brightGreen: '#1a7f37',
  brightYellow: '#9a6700',
  brightBlue: '#218bff',
  brightMagenta: '#a475f9',
  brightCyan: '#3192aa',
  brightWhite: '#8c959f',
}

const DARK_THEME: ITheme = {
  background: '#1f1f1f',
  foreground: '#cfcfcf',
  cursor: '#58a6ff',
  cursorAccent: '#1f1f1f',
  selectionBackground: 'rgba(88, 166, 255, 0.3)',
  black: '#484f58',
  red: '#ff7b72',
  green: '#3fb950',
  yellow: '#d29922',
  blue: '#58a6ff',
  magenta: '#bc8cff',
  cyan: '#39c5cf',
  white: '#b1bac4',
  brightBlack: '#6e7681',
  brightRed: '#ffa198',
  brightGreen: '#56d364',
  brightYellow: '#e3b341',
  brightBlue: '#79c8ff',
  brightMagenta: '#d2a8ff',
  brightCyan: '#56d4dd',
  brightWhite: '#f0f6fc',
}

const app = useAppStore()
const ui = useUiStore()
const workspace = useWorkspaceStore()

const containerEl = ref<HTMLDivElement | null>(null)
const phase = ref<TerminalPhase>('idle')
const errorText = ref('')
const sessionCwd = ref('')
const sessionCommand = ref('')
const width = ref(loadWidth())
const dragWidth = ref<number | null>(null)
const dragging = ref(false)
const dragOver = ref(false)

const panelWidth = computed(() => dragWidth.value ?? width.value)
const cwdName = computed(() => {
  const path = sessionCwd.value.replace(/\\/g, '/').replace(/\/+$/, '')
  return path ? basename(path) : ''
})
const cwdTitle = computed(() => sessionCwd.value || '当前文件夹')
const phaseLabel = computed(() => {
  switch (phase.value) {
    case 'starting':
      return '启动中…'
    case 'running':
      return '运行中'
    case 'exited':
      return '已退出'
    case 'error':
      return '启动失败'
    default:
      return '未启动'
  }
})

let term: Terminal | null = null
let fitAddon: FitAddon | null = null
let resizeObserver: ResizeObserver | null = null
let resizeFrame = 0
let sessionId: number | null = null
let pendingData: TerminalDataEvent[] = []
let pendingExit: TerminalExitEvent | null = null
let disposed = false
const unsubscribers: Array<() => void> = []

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

function terminalTheme(): ITheme {
  return app.isDark ? DARK_THEME : LIGHT_THEME
}

function scheduleFit(): void {
  if (resizeFrame || disposed) return
  resizeFrame = window.requestAnimationFrame(() => {
    resizeFrame = 0
    fit()
  })
}

function fit(): void {
  if (!fitAddon || !containerEl.value) return
  const rect = containerEl.value.getBoundingClientRect()
  if (rect.width < 40 || rect.height < 40) return
  try {
    fitAddon.fit()
  } catch {
    // 面板被隐藏时忽略
  }
}

async function copySelection(): Promise<void> {
  if (!term) return
  const selection = term.getSelection()
  if (!selection) return
  try {
    await navigator.clipboard.writeText(selection)
    return
  } catch {
    // 回退到 execCommand
  }
  try {
    const textarea = document.createElement('textarea')
    textarea.value = selection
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

function createTerminal(): void {
  if (!containerEl.value) return
  const terminal = new Terminal({
    fontFamily: "'Cascadia Mono', 'Cascadia Code', 'JetBrains Mono', Consolas, 'Courier New', monospace",
    fontSize: 13,
    lineHeight: 1.25,
    cursorBlink: true,
    scrollback: 5000,
    theme: terminalTheme(),
  })

  terminal.attachCustomKeyEventHandler((event) => {
    if (event.type !== 'keydown') return true
    const mod = event.ctrlKey || event.metaKey
    if (mod && event.code === 'Backquote' && !event.shiftKey) {
      event.preventDefault()
      event.stopPropagation()
      ui.toggleTerminal()
      return false
    }
    // 选中文本时 Ctrl+C / Ctrl+Shift+C 复制，不向终端发送中断信号
    if (mod && event.key.toLowerCase() === 'c' && terminal.hasSelection()) {
      void copySelection()
      return false
    }
    return true
  })

  terminal.onData((data) => {
    writeInput(data)
  })

  terminal.onResize(({ cols, rows }) => {
    if (sessionId === null || phase.value !== 'running') return
    void rpc.invoke('terminal.resize', { sessionId, cols, rows }).catch(() => {})
  })

  fitAddon = new FitAddon()
  terminal.loadAddon(fitAddon)
  terminal.loadAddon(new WebLinksAddon())
  terminal.open(containerEl.value)
  term = terminal

  resizeObserver = new ResizeObserver(() => scheduleFit())
  resizeObserver.observe(containerEl.value)
}

function writeInput(data: string): void {
  if (sessionId === null || phase.value !== 'running' || data.length === 0) return
  void rpc.invoke('terminal.write', { sessionId, data: textToBase64(data) }).catch(() => {})
}

/** 计算拖入终端后要输入的路径文本：始终使用工作区内的完整绝对路径（含空格自动加引号）。 */
function buildInsertText(relativePath: string): string {
  const currentWorkspace = workspace.workspace
  const rel = relativePath.replace(/\\/g, '/').replace(/^\/+/, '')
  let target: string
  if (currentWorkspace) {
    const root = currentWorkspace.path.replace(/\//g, '\\').replace(/\\+$/, '')
    target = `${root}\\${rel.replace(/\//g, '\\')}`
  } else {
    target = rel.replace(/\//g, '\\')
  }
  if (/\s/.test(target)) target = `"${target}"`
  return target + ' '
}

function isFileTreeDrag(event: DragEvent): boolean {
  const types = event.dataTransfer?.types
  if (!types) return false
  return Array.from(types).includes(FILE_TREE_DRAG_MIME)
}

function onDragEnter(event: DragEvent): void {
  if (!isFileTreeDrag(event)) return
  event.preventDefault()
  event.stopPropagation()
  if (phase.value === 'running') dragOver.value = true
}

function onDragOver(event: DragEvent): void {
  if (!isFileTreeDrag(event)) return
  event.preventDefault()
  event.stopPropagation()
  const accepting = phase.value === 'running' && sessionId !== null
  if (event.dataTransfer) event.dataTransfer.dropEffect = accepting ? 'copy' : 'none'
  dragOver.value = accepting
}

function onDragLeave(event: DragEvent): void {
  const current = event.currentTarget as HTMLElement | null
  const related = event.relatedTarget as Node | null
  if (!current || !related || !current.contains(related)) dragOver.value = false
}

function onDrop(event: DragEvent): void {
  dragOver.value = false
  if (!isFileTreeDrag(event)) return
  event.preventDefault()
  event.stopPropagation()
  if (phase.value !== 'running' || sessionId === null) {
    ui.toast('终端尚未运行，无法插入文件路径', 'info')
    return
  }
  const raw = event.dataTransfer?.getData(FILE_TREE_DRAG_MIME)
  if (!raw) return
  let payload: FileTreeDragPayload
  try {
    payload = JSON.parse(raw) as FileTreeDragPayload
  } catch {
    return
  }
  if (!payload?.path) return
  writeInput(buildInsertText(payload.path))
  term?.focus()
}

function handleExit(payload: TerminalExitEvent): void {
  sessionId = null
  phase.value = 'exited'
  const text = payload.exitCode === 0 ? '进程已退出' : `进程已退出（代码 ${payload.exitCode}）`
  term?.write(`\r\n\x1b[2m[Claude Code ${text}]\x1b[0m\r\n`)
}

function onDataEvent(payload: TerminalDataEvent): void {
  if (sessionId !== null) {
    if (payload.sessionId === sessionId) term?.write(base64ToBytes(payload.data))
    return
  }
  if (phase.value === 'starting') pendingData.push(payload)
}

function onExitEvent(payload: TerminalExitEvent): void {
  if (sessionId !== null) {
    if (payload.sessionId === sessionId) handleExit(payload)
    return
  }
  if (phase.value === 'starting') pendingExit = payload
}

async function start(): Promise<void> {
  if (!term || disposed || phase.value === 'starting') return
  if (sessionId !== null) {
    const oldId = sessionId
    sessionId = null
    await rpc.invoke('terminal.stop', { sessionId: oldId }).catch(() => {})
    if (disposed) return
  }

  pendingData = []
  pendingExit = null
  errorText.value = ''
  phase.value = 'starting'
  await nextTick()
  fit()
  const cols = term.cols || 80
  const rows = term.rows || 24

  try {
    const result = await rpc.invoke('terminal.start', { cols, rows })
    if (disposed) {
      void rpc.invoke('terminal.stop', { sessionId: result.sessionId }).catch(() => {})
      return
    }
    const activeSessionId = result.sessionId
    sessionId = activeSessionId
    sessionCwd.value = result.cwd
    sessionCommand.value = result.command
    phase.value = 'running'

    const buffered = pendingData
    pendingData = []
    for (const item of buffered) {
      if (item.sessionId === activeSessionId) term?.write(base64ToBytes(item.data))
    }
    const exit = pendingExit as TerminalExitEvent | null
    pendingExit = null
    if (exit && exit.sessionId === activeSessionId) {
      handleExit(exit)
      return
    }

    fit()
    if (term) {
      void rpc
        .invoke('terminal.resize', { sessionId: activeSessionId, cols: term.cols, rows: term.rows })
        .catch(() => {})
    }
    term?.focus()
  } catch (error) {
    pendingData = []
    pendingExit = null
    phase.value = 'error'
    errorText.value = error instanceof Error ? error.message : String(error)
  }
}

async function restart(): Promise<void> {
  if (!term || phase.value === 'starting') return
  term.reset()
  sessionCwd.value = ''
  await start()
}

function clearTerminal(): void {
  term?.clear()
}

function focusTerminal(): void {
  term?.focus()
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
  if (!dragging.value) return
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

watch(
  () => ui.terminalVisible,
  async (visible) => {
    if (!visible) return
    await nextTick()
    scheduleFit()
    term?.focus()
  },
)

watch(
  () => app.isDark,
  () => {
    if (term) term.options.theme = terminalTheme()
  },
)

onMounted(() => {
  createTerminal()
  unsubscribers.push(rpc.on('terminal.data', onDataEvent))
  unsubscribers.push(rpc.on('terminal.exit', onExitEvent))
  void start()
})

onBeforeUnmount(() => {
  disposed = true
  if (resizeFrame) window.cancelAnimationFrame(resizeFrame)
  window.removeEventListener('pointermove', onResizeMove)
  window.removeEventListener('pointerup', onResizeEnd)
  resizeObserver?.disconnect()
  for (const off of unsubscribers) off()
  unsubscribers.length = 0
  const id = sessionId
  sessionId = null
  if (id !== null) void rpc.invoke('terminal.stop', { sessionId: id }).catch(() => {})
  term?.dispose()
  term = null
})
</script>

<template>
  <aside
    class="terminal-panel"
    :class="{ dragging, 'drop-active': dragOver }"
    :style="{ width: panelWidth + 'px' }"
    @dragenter.capture="onDragEnter"
    @dragover.capture="onDragOver"
    @dragleave.capture="onDragLeave"
    @drop.capture="onDrop"
  >
    <div class="terminal-header">
      <span class="terminal-status-dot" :class="phase" />
      <span class="terminal-title">Claude Code</span>
      <span
        v-if="cwdName"
        class="terminal-cwd ellipsis"
        :title="sessionCwd"
      >{{ cwdName }}</span>
      <span class="terminal-phase" :class="phase">{{ phaseLabel }}</span>
      <div class="terminal-actions">
        <button class="icon-btn" title="重新启动 Claude Code" @click="restart">
          <svg width="14" height="14" viewBox="0 0 16 16">
            <path d="M13 8a5 5 0 1 1-1.5-3.5M13 2.5v2.8h-2.8" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
          </svg>
        </button>
        <button class="icon-btn" title="清屏" @click="clearTerminal">
          <svg width="14" height="14" viewBox="0 0 16 16">
            <path d="M2.5 4h11M6 4V2.8h4V4M4.2 4l.6 8.4c.05.6.5 1 1.1 1h4.2c.6 0 1.05-.4 1.1-1L11.8 4" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round" />
          </svg>
        </button>
        <button class="icon-btn" title="关闭终端 (Ctrl+`)" @click="ui.setTerminalVisible(false)">
          <svg width="13" height="13" viewBox="0 0 10 10">
            <path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.3" />
          </svg>
        </button>
      </div>
    </div>

    <div class="terminal-body">
      <div ref="containerEl" class="terminal-xterm" :title="sessionCommand" @click="focusTerminal" />
      <div v-if="phase === 'error'" class="terminal-error">
        <p>{{ errorText }}</p>
        <button class="btn primary" @click="restart">重试</button>
      </div>
      <div v-if="dragOver" class="terminal-drop-hint">
        <span>松开以插入文件路径</span>
      </div>
    </div>

    <div class="terminal-resizer" title="拖动调整终端宽度" @pointerdown.prevent="startResize" />
  </aside>
</template>

<style scoped>
.terminal-panel {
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
.terminal-header {
  display: flex;
  align-items: center;
  gap: 6px;
  height: 36px;
  padding: 0 6px 0 10px;
  flex: none;
  background: var(--bg-chrome);
  border-bottom: 1px solid var(--border);
}
.terminal-status-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--text-faint);
  flex: none;
}
.terminal-status-dot.starting {
  background: var(--warning-text);
  animation: terminal-pulse 1s ease-in-out infinite;
}
.terminal-status-dot.running {
  background: var(--success);
}
.terminal-status-dot.error {
  background: var(--danger);
}
.terminal-title {
  font-size: 12.5px;
  font-weight: 600;
  color: var(--text-strong);
  flex: none;
}
.terminal-cwd {
  min-width: 0;
  flex: 1;
  font-size: 11.5px;
  color: var(--text-faint);
}
.terminal-phase {
  flex: none;
  margin-left: auto;
  font-size: 11px;
  color: var(--text-faint);
}
.terminal-phase.error {
  color: var(--danger);
}
.terminal-actions {
  display: flex;
  gap: 1px;
  flex: none;
}
.terminal-actions .icon-btn {
  width: 26px;
  height: 26px;
}
.terminal-body {
  position: relative;
  flex: 1;
  min-height: 0;
  background: var(--bg);
}
.terminal-xterm {
  position: absolute;
  inset: 0;
  padding: 8px 4px 8px 10px;
}
.terminal-xterm :deep(.xterm) {
  height: 100%;
}
.terminal-xterm :deep(.xterm-viewport) {
  background: transparent !important;
}
.terminal-error {
  position: absolute;
  inset: 0;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 12px;
  padding: 24px;
  background: var(--bg);
  color: var(--text-muted);
  text-align: center;
  font-size: 13px;
  user-select: text;
}
.terminal-error p {
  margin: 0;
  max-width: 38ch;
  line-height: 1.6;
  white-space: pre-wrap;
  word-break: break-word;
}
.terminal-panel.drop-active {
  border-left-color: var(--accent);
}
.terminal-drop-hint {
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
.terminal-resizer {
  position: absolute;
  top: 0;
  bottom: 0;
  left: -3px;
  width: 6px;
  cursor: col-resize;
  z-index: 5;
}
.terminal-resizer:hover,
.terminal-panel.dragging .terminal-resizer {
  background: var(--accent-soft);
}
@keyframes terminal-pulse {
  0%,
  100% {
    opacity: 0.35;
  }
  50% {
    opacity: 1;
  }
}
</style>
