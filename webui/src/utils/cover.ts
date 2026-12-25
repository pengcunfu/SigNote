import type { Workspace } from '@/bridge/contracts'

export interface CoverPreset {
  id: string
  label: string
  gradient: string
}

/** 预设封面渐变（id 需与后端 WorkspaceService.PresetCovers 保持一致） */
export const COVER_PRESETS: CoverPreset[] = [
  { id: 'aurora', label: '极光', gradient: 'linear-gradient(135deg, #667eea 0%, #764ba2 100%)' },
  { id: 'sunset', label: '日落', gradient: 'linear-gradient(135deg, #f97316 0%, #ec4899 100%)' },
  { id: 'ocean', label: '海洋', gradient: 'linear-gradient(135deg, #0ea5e9 0%, #2563eb 100%)' },
  { id: 'forest', label: '森林', gradient: 'linear-gradient(135deg, #34d399 0%, #047857 100%)' },
  { id: 'lavender', label: '薰衣草', gradient: 'linear-gradient(135deg, #a78bfa 0%, #6d28d9 100%)' },
  { id: 'rose', label: '玫瑰', gradient: 'linear-gradient(135deg, #fb7185 0%, #be123c 100%)' },
  { id: 'sand', label: '暖沙', gradient: 'linear-gradient(135deg, #fbbf24 0%, #d97706 100%)' },
  { id: 'midnight', label: '午夜', gradient: 'linear-gradient(135deg, #475569 0%, #0f172a 100%)' },
]

const DEFAULT_GRADIENTS = [
  'linear-gradient(135deg, #60a5fa 0%, #6366f1 100%)',
  'linear-gradient(135deg, #34d399 0%, #0d9488 100%)',
  'linear-gradient(135deg, #f472b6 0%, #a855f7 100%)',
  'linear-gradient(135deg, #fb923c 0%, #ef4444 100%)',
  'linear-gradient(135deg, #38bdf8 0%, #0ea5e9 100%)',
  'linear-gradient(135deg, #a3e635 0%, #22c55e 100%)',
]

const PRESET_PREFIX = 'preset:'
const FILE_PREFIX = 'file:'

/** 是否为自定义图片封面 */
export function isImageCover(workspace: Workspace): boolean {
  return !!workspace.cover && workspace.cover.startsWith(FILE_PREFIX)
}

/** 自定义封面图片的 files.local 地址；非图片封面返回 null */
export function coverImageUrl(workspace: Workspace): string | null {
  if (!isImageCover(workspace)) return null
  const version = encodeURIComponent(workspace.cover ?? '')
  return `https://files.local/cover?workspaceId=${encodeURIComponent(workspace.id)}&v=${version}`
}

/** 工作区封面渐变：预设封面按 id 取色，未设置封面时按 Id 稳定映射到默认渐变 */
export function coverGradient(workspace: Workspace): string {
  const cover = workspace.cover ?? ''
  if (cover.startsWith(PRESET_PREFIX)) {
    const preset = COVER_PRESETS.find((item) => item.id === cover.slice(PRESET_PREFIX.length))
    if (preset) return preset.gradient
  }
  let hash = 0
  for (const ch of workspace.id || workspace.name) {
    hash = (hash * 31 + ch.charCodeAt(0)) >>> 0
  }
  return DEFAULT_GRADIENTS[hash % DEFAULT_GRADIENTS.length]
}

/** 默认封面上的首字图标 */
export function coverInitial(name: string): string {
  const trimmed = name.trim()
  if (!trimmed) return 'S'
  return [...trimmed][0]?.toUpperCase() ?? 'S'
}
