import { defineStore } from 'pinia'
import { ref } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { SyncSpaceInfo, SyncStatus, SyncSummary } from '@/bridge/contracts'

const DEFAULT_STATUS: SyncStatus = {
  workspaceId: null,
  loggedIn: false,
  serverUrl: '',
  configuredServerUrl: '',
  username: '',
  autoSync: true,
  bound: false,
  spaceId: null,
  spaceName: null,
  cursor: 0,
  lastSyncAt: null,
  lastError: null,
  syncing: false,
  lastSummary: null,
}

export const useSyncStore = defineStore('sync', () => {
  const status = ref<SyncStatus>({ ...DEFAULT_STATUS })
  const spaces = ref<SyncSpaceInfo[]>([])
  const loadingSpaces = ref(false)
  let initialized = false

  function applyStatus(next: SyncStatus | null | undefined): void {
    if (!next) return
    status.value = { ...DEFAULT_STATUS, ...next }
  }

  async function refresh(): Promise<void> {
    try {
      applyStatus(await rpc.invoke('sync.status'))
    } catch {
      // 桥接未就绪或未打开工作区时忽略
    }
  }

  function init(): void {
    if (initialized) return
    initialized = true
    rpc.on('sync.status', (payload) => {
      // workspaceId 为空表示账号级状态变化（如退出登录），同样刷新
      if (!payload.workspaceId || payload.workspaceId === status.value.workspaceId) {
        applyStatus(payload)
      }
    })
    void refresh()
  }

  async function loadSpaces(): Promise<void> {
    if (!status.value.loggedIn) {
      spaces.value = []
      return
    }
    loadingSpaces.value = true
    try {
      const result = await rpc.invoke('sync.spaces')
      spaces.value = result.items
    } finally {
      loadingSpaces.value = false
    }
  }

  async function login(serverUrl: string, username: string, password: string, register = false): Promise<void> {
    const result = await rpc.invoke(register ? 'sync.register' : 'sync.login', { serverUrl, username, password })
    spaces.value = result.spaces
    await refresh()
  }

  async function logout(): Promise<void> {
    applyStatus(await rpc.invoke('sync.logout'))
    spaces.value = []
  }

  async function createSpace(name: string): Promise<SyncSpaceInfo> {
    const space = await rpc.invoke('sync.createSpace', { name })
    spaces.value = [...spaces.value, space]
    return space
  }

  async function bindSpace(space: SyncSpaceInfo): Promise<void> {
    applyStatus(await rpc.invoke('sync.bind', { spaceId: space.id, spaceName: space.name }))
  }

  async function unbind(): Promise<void> {
    applyStatus(await rpc.invoke('sync.unbind'))
  }

  async function setAutoSync(enabled: boolean): Promise<void> {
    applyStatus(await rpc.invoke('sync.setAutoSync', { enabled }))
  }

  async function syncNow(): Promise<SyncSummary> {
    try {
      const result = await rpc.invoke('sync.now', undefined, { timeoutMs: 120000 })
      applyStatus(result.status)
      return result.summary
    } catch (error) {
      await refresh()
      throw error
    }
  }

  return {
    status,
    spaces,
    loadingSpaces,
    init,
    refresh,
    applyStatus,
    loadSpaces,
    login,
    logout,
    createSpace,
    bindSpace,
    unbind,
    setAutoSync,
    syncNow,
  }
})
