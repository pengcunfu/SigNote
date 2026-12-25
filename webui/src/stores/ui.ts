import { defineStore } from 'pinia'
import { ref } from 'vue'
import type { SidebarTab } from '@/bridge/contracts'

export interface ToastItem {
  id: number
  message: string
  kind: 'info' | 'success' | 'error'
}

export interface ContextMenuItem {
  label?: string
  shortcut?: string
  danger?: boolean
  disabled?: boolean
  separator?: boolean
  action?: () => void
}

export interface DialogRequest {
  kind: 'confirm' | 'prompt' | 'alert'
  title: string
  message?: string
  value?: string
  placeholder?: string
  confirmText?: string
  cancelText?: string
  danger?: boolean
  resolve: (value: string | boolean | null) => void
}

export type SettingsTab = 'appearance' | 'editor' | 'ai' | 'sync' | 'update'

export const useUiStore = defineStore('ui', () => {
  const toasts = ref<ToastItem[]>([])
  const contextMenu = ref<{ x: number; y: number; items: ContextMenuItem[] } | null>(null)
  const dialog = ref<DialogRequest | null>(null)
  const quickOpenVisible = ref(false)
  const settingsVisible = ref(false)
  const settingsTab = ref<SettingsTab>('appearance')
  const shortcutsVisible = ref(false)
  const authVisible = ref(false)
  const profileVisible = ref(false)
  const sidebarTab = ref<SidebarTab>('files')
  /** 中间区域的「工作空间」页面（可在有标签页时主动打开） */
  const workspaceHomeVisible = ref(false)
  /** 中间区域的「回收站」页面 */
  const trashVisible = ref(false)
  /** 右侧 AI 助手面板：首次打开后保持挂载，隐藏时保留对话与滚动位置 */
  const aiVisible = ref(false)
  const aiMounted = ref(false)
  /** 每次自增让搜索面板聚焦输入框 */
  const searchFocusTick = ref(0)
  /** 每次自增让查找栏聚焦输入框 */
  const findFocusTick = ref(0)
  let nextToastId = 1

  function toast(message: string, kind: ToastItem['kind'] = 'info', duration = 2200): void {
    const id = nextToastId++
    toasts.value.push({ id, message, kind })
    window.setTimeout(() => {
      toasts.value = toasts.value.filter((t) => t.id !== id)
    }, duration)
  }

  function openContextMenu(x: number, y: number, items: ContextMenuItem[]): void {
    contextMenu.value = { x, y, items: items.filter((i) => i.separator || i.label) }
  }

  function closeContextMenu(): void {
    contextMenu.value = null
  }

  function confirm(options: {
    title: string
    message?: string
    confirmText?: string
    danger?: boolean
  }): Promise<boolean> {
    return new Promise((resolve) => {
      dialog.value = {
        kind: 'confirm',
        ...options,
        resolve: (value) => resolve(value === true),
      }
    })
  }

  function alert(options: { title: string; message?: string; confirmText?: string }): Promise<void> {
    return new Promise((resolve) => {
      dialog.value = {
        kind: 'alert',
        ...options,
        resolve: () => resolve(),
      }
    })
  }

  function prompt(options: {
    title: string
    message?: string
    value?: string
    placeholder?: string
    confirmText?: string
  }): Promise<string | null> {
    return new Promise((resolve) => {
      dialog.value = {
        kind: 'prompt',
        ...options,
        resolve: (value) => resolve(typeof value === 'string' ? value : null),
      }
    })
  }

  function closeDialog(result: string | boolean | null): void {
    const current = dialog.value
    dialog.value = null
    current?.resolve(result)
  }

  function setAiVisible(visible: boolean): void {
    aiVisible.value = visible
    if (visible) aiMounted.value = true
  }

  function toggleAi(): void {
    setAiVisible(!aiVisible.value)
  }

  function openSettings(tab: SettingsTab = 'appearance'): void {
    settingsTab.value = tab
    settingsVisible.value = true
  }

  return {
    toasts,
    contextMenu,
    dialog,
    quickOpenVisible,
    settingsVisible,
    settingsTab,
    shortcutsVisible,
    authVisible,
    profileVisible,
    sidebarTab,
    workspaceHomeVisible,
    trashVisible,
    aiVisible,
    aiMounted,
    searchFocusTick,
    findFocusTick,
    toast,
    openContextMenu,
    closeContextMenu,
    confirm,
    alert,
    prompt,
    closeDialog,
    setAiVisible,
    toggleAi,
    openSettings,
  }
})
