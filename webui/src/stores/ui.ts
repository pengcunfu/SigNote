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

export const useUiStore = defineStore('ui', () => {
  const toasts = ref<ToastItem[]>([])
  const contextMenu = ref<{ x: number; y: number; items: ContextMenuItem[] } | null>(null)
  const dialog = ref<DialogRequest | null>(null)
  const quickOpenVisible = ref(false)
  const settingsVisible = ref(false)
  const shortcutsVisible = ref(false)
  const authVisible = ref(false)
  const profileVisible = ref(false)
  const sidebarTab = ref<SidebarTab>('files')
  /** 右侧 Claude Code 终端面板：首次打开后保持挂载，隐藏时保留终端会话 */
  const terminalVisible = ref(false)
  const terminalMounted = ref(false)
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

  function setTerminalVisible(visible: boolean): void {
    terminalVisible.value = visible
    if (visible) terminalMounted.value = true
  }

  function toggleTerminal(): void {
    setTerminalVisible(!terminalVisible.value)
  }

  return {
    toasts,
    contextMenu,
    dialog,
    quickOpenVisible,
    settingsVisible,
    shortcutsVisible,
    authVisible,
    profileVisible,
    sidebarTab,
    terminalVisible,
    terminalMounted,
    searchFocusTick,
    findFocusTick,
    toast,
    openContextMenu,
    closeContextMenu,
    confirm,
    alert,
    prompt,
    closeDialog,
    setTerminalVisible,
    toggleTerminal,
  }
})
