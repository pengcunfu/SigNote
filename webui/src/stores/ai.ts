import { defineStore } from 'pinia'
import { computed, reactive, ref } from 'vue'
import { rpc } from '@/bridge/rpc'
import type {
  AiChatMessage,
  AiConfigPatch,
  AiConfigView,
  AiTestResult,
  AiToolTrace,
  AiTurnEvent,
} from '@/bridge/contracts'
import { useWorkspaceStore } from '@/stores/workspace'

const NONE_KEY = '__none__'

const DEFAULT_CONFIG: AiConfigView = {
  provider: 'deepseek',
  baseUrl: 'https://api.deepseek.com',
  model: 'deepseek-chat',
  temperature: 0.3,
  hasApiKey: false,
  apiKeyMasked: '',
  apiKeyFromEnv: false,
}

interface ConversationState {
  messages: AiChatMessage[]
  running: boolean
  stopping: boolean
  turnId: string | null
  loaded: boolean
  loading: boolean
}

function emptyState(): ConversationState {
  return { messages: [], running: false, stopping: false, turnId: null, loaded: false, loading: false }
}

function eventKey(workspaceId: string | undefined | null): string {
  return workspaceId ? workspaceId : NONE_KEY
}

function cloneMessage(message: AiChatMessage): AiChatMessage {
  return {
    id: message.id,
    role: message.role,
    content: message.content ?? '',
    tools: message.tools ? message.tools.map((t) => ({ ...t })) : undefined,
    error: message.error ?? null,
    createdAt: message.createdAt ?? Date.now(),
  }
}

export const useAiStore = defineStore('ai', () => {
  const config = ref<AiConfigView>({ ...DEFAULT_CONFIG })
  const conversations = reactive<Record<string, ConversationState>>({})
  const initialized = ref(false)
  const configLoaded = ref(false)

  function currentKey(): string {
    return eventKey(useWorkspaceStore().activeId)
  }

  function ensureState(key: string): ConversationState {
    if (!conversations[key]) conversations[key] = emptyState()
    return conversations[key]
  }

  const activeKey = computed(() => eventKey(useWorkspaceStore().activeId))
  const messages = computed<AiChatMessage[]>(() => conversations[activeKey.value]?.messages ?? [])
  const running = computed(() => conversations[activeKey.value]?.running ?? false)
  const stopping = computed(() => conversations[activeKey.value]?.stopping ?? false)
  const ready = computed(() => config.value.hasApiKey)

  function findAssistant(state: ConversationState, messageId: string): AiChatMessage {
    let target = state.messages.find((m) => m.id === messageId && m.role === 'assistant')
    if (!target) {
      target = {
        id: messageId,
        role: 'assistant',
        content: '',
        tools: [],
        createdAt: Date.now(),
      }
      state.messages.push(target)
    }
    return target
  }

  function finishTools(tools: AiToolTrace[] | null | undefined): void {
    if (!tools) return
    for (const tool of tools) {
      if (tool.running) tool.running = false
    }
  }

  function handleTurn(event: AiTurnEvent): void {
    const key = eventKey(event.workspaceId)
    const state = ensureState(key)

    switch (event.type) {
      case 'start': {
        if (event.userMessage && !state.messages.some((m) => m.id === event.userMessage!.id)) {
          state.messages.push(cloneMessage(event.userMessage))
        }
        if (!state.messages.some((m) => m.id === event.messageId)) {
          state.messages.push({
            id: event.messageId,
            role: 'assistant',
            content: '',
            tools: [],
            createdAt: Date.now(),
          })
        }
        state.running = true
        state.stopping = false
        state.turnId = event.turnId
        state.loaded = true
        break
      }
      case 'delta': {
        const assistant = findAssistant(state, event.messageId)
        assistant.content += event.content ?? ''
        state.running = true
        break
      }
      case 'tool_start': {
        const assistant = findAssistant(state, event.messageId)
        if (!assistant.tools) assistant.tools = []
        assistant.tools.push({
          name: event.toolName ?? '',
          arguments: event.arguments ?? '',
          summary: '',
          ok: true,
          running: true,
        })
        state.running = true
        break
      }
      case 'tool_end': {
        const assistant = findAssistant(state, event.messageId)
        if (!assistant.tools) assistant.tools = []
        let target: AiToolTrace | undefined
        for (let i = assistant.tools.length - 1; i >= 0; i--) {
          const tool = assistant.tools[i]
          if (tool.running && (!event.toolName || tool.name === event.toolName)) {
            target = tool
            break
          }
        }
        if (!target) {
          for (let i = assistant.tools.length - 1; i >= 0; i--) {
            if (assistant.tools[i].running) {
              target = assistant.tools[i]
              break
            }
          }
        }
        if (!target) {
          target = { name: event.toolName ?? '', arguments: event.arguments ?? '', summary: '', ok: true, running: true }
          assistant.tools.push(target)
        }
        target.summary = event.result ?? ''
        target.ok = event.ok !== false
        target.running = false
        break
      }
      case 'done': {
        const assistant = findAssistant(state, event.messageId)
        if (event.content != null) assistant.content = event.content
        finishTools(assistant.tools)
        state.running = false
        state.stopping = false
        state.turnId = null
        break
      }
      case 'cancelled': {
        const assistant = findAssistant(state, event.messageId)
        if (event.content != null) assistant.content = event.content
        finishTools(assistant.tools)
        state.running = false
        state.stopping = false
        state.turnId = null
        break
      }
      case 'error': {
        const assistant = findAssistant(state, event.messageId)
        if (event.content != null) assistant.content = event.content
        assistant.error = event.error || '请求失败'
        finishTools(assistant.tools)
        state.running = false
        state.stopping = false
        state.turnId = null
        break
      }
    }
  }

  async function init(): Promise<void> {
    if (initialized.value) return
    initialized.value = true
    rpc.on('ai.turn', handleTurn)
    await loadConfig()
  }

  async function loadConfig(): Promise<AiConfigView> {
    try {
      config.value = await rpc.invoke('ai.config.get')
      configLoaded.value = true
    } catch {
      // 浏览器预览或宿主异常时保留默认配置
      configLoaded.value = true
    }
    return config.value
  }

  async function saveConfig(patch: AiConfigPatch): Promise<AiConfigView> {
    config.value = await rpc.invoke('ai.config.update', { patch })
    configLoaded.value = true
    return config.value
  }

  async function testConnection(): Promise<AiTestResult> {
    return rpc.invoke('ai.test', undefined, { timeoutMs: 60000 })
  }

  async function loadHistory(workspaceId?: string, force = false): Promise<void> {
    const key = eventKey(workspaceId)
    const state = ensureState(key)
    if (state.loading) return
    if (state.loaded && !force) return
    if (state.loaded && force && state.running) return
    state.loading = true
    try {
      const result = await rpc.invoke('ai.history', { workspaceId: workspaceId || undefined })
      if (state.running && state.messages.length > 0) {
        // 后台仍在回复时保留本地流式草稿
        state.loaded = true
        return
      }
      state.messages = (result.messages ?? []).map(cloneMessage)
      state.running = result.running
      state.turnId = result.turnId ?? null
      state.loaded = true
    } catch {
      state.loaded = true
    } finally {
      state.loading = false
    }
  }

  async function send(text: string, activePath?: string): Promise<void> {
    const workspace = useWorkspaceStore()
    await rpc.invoke('ai.send', {
      workspaceId: workspace.activeId ?? undefined,
      message: text,
      activePath: activePath || undefined,
    })
  }

  async function stop(): Promise<void> {
    const workspace = useWorkspaceStore()
    const state = ensureState(eventKey(workspace.activeId))
    state.stopping = true
    try {
      const result = await rpc.invoke('ai.stop', { workspaceId: workspace.activeId ?? undefined })
      if (!result.ok) state.stopping = false
    } catch {
      state.stopping = false
    }
  }

  async function clear(): Promise<void> {
    const workspace = useWorkspaceStore()
    const state = ensureState(eventKey(workspace.activeId))
    try {
      await rpc.invoke('ai.clear', { workspaceId: workspace.activeId ?? undefined })
    } finally {
      state.messages = []
      state.running = false
      state.stopping = false
      state.turnId = null
      state.loaded = true
    }
  }

  return {
    config,
    conversations,
    initialized,
    configLoaded,
    activeKey,
    messages,
    running,
    stopping,
    ready,
    init,
    ensureState,
    loadConfig,
    saveConfig,
    testConnection,
    loadHistory,
    send,
    stop,
    clear,
  }
})
