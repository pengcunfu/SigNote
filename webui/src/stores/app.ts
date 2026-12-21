import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { rpc } from '@/bridge/rpc'
import type { AppInfo, AppSettings, ThemeName } from '@/bridge/contracts'

const DEFAULT_SETTINGS: AppSettings = {
  theme: 'light',
  sidebarVisible: true,
  sidebarWidth: 260,
  fontSize: 16,
  lineWidth: 760,
  autoSave: true,
  defaultMode: 'wysiwyg',
  autoCheckUpdates: true,
}

export const useAppStore = defineStore('app', () => {
  const info = ref<AppInfo | null>(null)
  const settings = ref<AppSettings>({ ...DEFAULT_SETTINGS })
  const maximized = ref(false)
  const ready = ref(false)

  const theme = computed<ThemeName>(() => settings.value.theme)
  const isDark = computed(() => settings.value.theme === 'dark')

  function applyTheme(): void {
    const root = document.documentElement
    root.dataset.theme = settings.value.theme
    root.classList.toggle('dark', settings.value.theme === 'dark')
    root.classList.toggle('light', settings.value.theme !== 'dark')
    try {
      localStorage.setItem('signote.theme', settings.value.theme)
    } catch {
      // 忽略
    }
  }

  async function updateSettings(patch: Partial<AppSettings>): Promise<void> {
    settings.value = await rpc.invoke('settings.update', { patch })
    applyTheme()
  }

  async function toggleTheme(): Promise<void> {
    await updateSettings({ theme: settings.value.theme === 'dark' ? 'light' : 'dark' })
  }

  async function toggleMaximize(): Promise<void> {
    const result = await rpc.invoke('window.toggleMaximize')
    maximized.value = result.maximized
  }

  async function init(): Promise<void> {
    rpc.on('window.stateChanged', (payload) => {
      maximized.value = payload.maximized
    })
    info.value = await rpc.invoke('app.ready')
    settings.value = { ...DEFAULT_SETTINGS, ...(await rpc.invoke('settings.get')) }
    applyTheme()
    ready.value = true
  }

  return {
    info,
    settings,
    maximized,
    ready,
    theme,
    isDark,
    applyTheme,
    updateSettings,
    toggleTheme,
    toggleMaximize,
    init,
  }
})
