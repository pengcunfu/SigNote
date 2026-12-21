import { defineStore } from 'pinia'
import { ref } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { UpdateCheckResult } from '@/bridge/contracts'
import { useTabsStore } from '@/stores/tabs'

export const useUpdateStore = defineStore('update', () => {
  const currentVersion = ref('')
  const hasBackup = ref(false)
  const checking = ref(false)
  const installing = ref(false)
  const progress = ref(0)
  const stage = ref<'idle' | 'downloading' | 'installing'>('idle')
  const availableVersion = ref<string | null>(null)
  const statusText = ref('')
  const error = ref('')
  let initialized = false

  function init(): void {
    if (initialized) return
    initialized = true
    rpc.on('update.progress', (payload) => {
      progress.value = Math.max(0, Math.min(100, Math.round(payload.percent)))
      if (payload.stage) stage.value = payload.stage
    })
    void refreshInfo()
  }

  async function refreshInfo(): Promise<void> {
    try {
      const info = await rpc.invoke('update.info')
      currentVersion.value = info.currentVersion
      hasBackup.value = info.hasBackup
    } catch {
      // 桥接未就绪时忽略
    }
  }

  async function check(options?: { silent?: boolean }): Promise<UpdateCheckResult | null> {
    if (checking.value) return null
    checking.value = true
    error.value = ''
    if (!options?.silent) statusText.value = '正在检查更新…'
    try {
      const result = await rpc.invoke('update.check')
      currentVersion.value = result.currentVersion
      hasBackup.value = result.hasBackup
      if (result.available && result.version) {
        availableVersion.value = result.version
        statusText.value = `发现新版本 v${result.version}`
      } else {
        availableVersion.value = null
        statusText.value = `当前已是最新版本 v${result.currentVersion}`
      }
      return result
    } catch (cause) {
      error.value = cause instanceof Error ? cause.message : String(cause)
      statusText.value = ''
      throw cause
    } finally {
      checking.value = false
    }
  }

  /** 下载并安装更新：先保存全部文档，再交给宿主替换 exe 并关闭当前窗口。 */
  async function install(version?: string): Promise<void> {
    if (installing.value) return
    const tabs = useTabsStore()
    installing.value = true
    progress.value = 0
    stage.value = 'downloading'
    error.value = ''
    try {
      await tabs.flushAll()
      await rpc.invoke(
        'update.install',
        { version: version ?? availableVersion.value ?? undefined },
        { timeoutMs: 0 },
      )
      stage.value = 'installing'
      await rpc.invoke('window.close', { force: true }).catch(() => {})
    } catch (cause) {
      installing.value = false
      stage.value = 'idle'
      error.value = cause instanceof Error ? cause.message : String(cause)
      throw cause
    }
  }

  async function rollback(): Promise<void> {
    if (installing.value) return
    const tabs = useTabsStore()
    installing.value = true
    stage.value = 'installing'
    error.value = ''
    try {
      await tabs.flushAll()
      await rpc.invoke('update.rollback')
      await rpc.invoke('window.close', { force: true }).catch(() => {})
    } catch (cause) {
      installing.value = false
      stage.value = 'idle'
      error.value = cause instanceof Error ? cause.message : String(cause)
      throw cause
    }
  }

  return {
    currentVersion,
    hasBackup,
    checking,
    installing,
    progress,
    stage,
    availableVersion,
    statusText,
    error,
    init,
    refreshInfo,
    check,
    install,
    rollback,
  }
})
