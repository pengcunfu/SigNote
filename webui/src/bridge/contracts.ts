export interface AppInfo {
  name: string
  version: string
  dataDir: string
  devMode: boolean
  launchFile?: string | null
  updatedTo?: string | null
  rolledBackFrom?: string | null
  rolledBackTo?: string | null
  manualRollback?: boolean
}

export interface Workspace {
  id: string
  name: string
  path: string
  lastOpenedAt?: string | null
  /** 封面：null 为默认渐变，preset:<id> 为预设渐变，file:<文件名> 为自定义图片 */
  cover?: string | null
}

export interface FileEntry {
  name: string
  path: string
  isDir: boolean
  size: number
  mtimeMs: number
}

export interface DocumentReadResult {
  path: string
  content: string
  mtimeMs: number
  size: number
  encoding: string
  eol: string
}

export interface DocumentSaveResult {
  ok: boolean
  conflict: boolean
  mtimeMs: number
}

export interface DocumentStat {
  exists: boolean
  mtimeMs: number
}

export interface SearchMatch {
  path: string
  line: number
  column: number
  text: string
}

export interface SearchResult {
  query: string
  matches: SearchMatch[]
  truncated: boolean
  filesSearched: number
}

export interface TrashEntry {
  id: string
  name: string
  originalPath: string
  isDir: boolean
  deletedAt: string
  size: number
}

export type ThemeName = 'light' | 'dark'
export type EditorMode = 'wysiwyg' | 'source'
export type SidebarTab = 'files' | 'search' | 'outline'

export interface AppSettings {
  theme: ThemeName
  sidebarVisible: boolean
  sidebarWidth: number
  fontSize: number
  lineWidth: number
  autoSave: boolean
  defaultMode: EditorMode
  autoCheckUpdates: boolean
}

export interface WorkspaceSessionState {
  workspaceId: string
  openFiles: string[]
  activeFile?: string | null
  mode?: string | null
}

export interface SessionState {
  workspaceId?: string | null
  openFiles: string[]
  activeFile?: string | null
  sidebarTab?: string | null
  mode?: string | null
  activeWorkspaceId?: string | null
  workspaces?: WorkspaceSessionState[]
}

export interface WindowStateEvent {
  state: 'normal' | 'maximized' | 'minimized'
  maximized: boolean
}

export interface FilesChangedEvent {
  workspaceId: string
  dirs: string[]
  paths: string[]
  full: boolean
}

export interface SyncSummary {
  uploaded: number
  downloaded: number
  deletedLocal: number
  deletedRemote: number
  conflicts: number
  conflictFiles: string[]
  cursor: number
  syncedAt: string
}

export interface SyncStatus {
  workspaceId?: string | null
  loggedIn: boolean
  serverUrl: string
  configuredServerUrl?: string
  username: string
  autoSync: boolean
  bound: boolean
  spaceId?: string | null
  spaceName?: string | null
  cursor: number
  lastSyncAt?: string | null
  lastError?: string | null
  syncing: boolean
  lastSummary?: SyncSummary | null
}

export interface SyncSpaceInfo {
  id: string
  name: string
  rev: number
  fileCount: number
  createdAt: string
}

export interface SyncAuthResult {
  serverUrl: string
  username: string
  spaces: SyncSpaceInfo[]
}

export interface SyncNowResult {
  summary: SyncSummary
  status: SyncStatus
}

export interface UpdateInfoResult {
  currentVersion: string
  hasBackup: boolean
}

export interface UpdateCheckResult {
  currentVersion: string
  available: boolean
  version?: string | null
  downloadUrl?: string | null
  sha256?: string | null
  hasBackup: boolean
}

export interface UpdateInstallResult {
  ok: boolean
  version: string
  restarting: boolean
}

export interface UpdateProgressEvent {
  percent: number
  stage: 'downloading' | 'installing'
}

export interface AiConfigView {
  provider: string
  baseUrl: string
  model: string
  temperature: number
  hasApiKey: boolean
  apiKeyMasked: string
  apiKeyFromEnv: boolean
}

export interface AiConfigPatch {
  provider?: string
  baseUrl?: string
  model?: string
  temperature?: number
  apiKey?: string
  clearApiKey?: boolean
}

export interface AiToolTrace {
  name: string
  arguments: string
  summary: string
  ok: boolean
  /** 仅前端使用：工具正在执行中 */
  running?: boolean
}

export interface AiChatMessage {
  id: string
  role: 'user' | 'assistant'
  content: string
  tools?: AiToolTrace[] | null
  error?: string | null
  createdAt: number
}

export interface AiHistoryResult {
  workspaceId: string
  messages: AiChatMessage[]
  running: boolean
  turnId?: string | null
}

export interface AiSendResult {
  turnId: string
}

export interface AiTestResult {
  ok: boolean
  message: string
}

export type AiTurnEventType = 'start' | 'delta' | 'tool_start' | 'tool_end' | 'done' | 'error' | 'cancelled'

export interface AiTurnEvent {
  workspaceId: string
  turnId: string
  messageId: string
  type: AiTurnEventType
  userMessage?: AiChatMessage | null
  content?: string | null
  toolName?: string | null
  arguments?: string | null
  result?: string | null
  ok?: boolean | null
  error?: string | null
}

export interface EventMap {
  'window.stateChanged': WindowStateEvent
  'window.closeRequested': Record<string, never>
  'files.changed': FilesChangedEvent
  'sync.status': SyncStatus
  'update.progress': UpdateProgressEvent
  'ai.turn': AiTurnEvent
}

export interface MethodMap {
  'app.ready': { params: undefined; result: AppInfo }
  'app.info': { params: undefined; result: AppInfo }
  'window.minimize': { params: undefined; result: { ok: boolean } }
  'window.toggleMaximize': { params: undefined; result: { maximized: boolean } }
  'window.close': { params: { force?: boolean } | undefined; result: { ok: boolean } }
  'window.drag': { params: undefined; result: { ok: boolean } }
  'window.resize': { params: { edge: string }; result: { ok: boolean } }
  'log.error': { params: { message: string; stack?: string; source?: string }; result: { ok: boolean } }
  'shell.openExternal': { params: { url: string }; result: { ok: boolean } }

  'workspace.open': { params: { path: string }; result: Workspace }
  'workspace.create': { params: { name: string }; result: Workspace }
  'workspace.importFolder': { params: { path: string }; result: Workspace }
  'workspace.activate': { params: { id: string }; result: Workspace }
  'workspace.close': { params: undefined; result: { ok: boolean } }
  'workspace.recent': { params: undefined; result: { items: Workspace[]; currentId?: string | null } }
  'workspace.rename': { params: { id: string; name: string }; result: Workspace }
  'workspace.setCover': { params: { id: string; cover: string | null }; result: Workspace }
  'workspace.pickCover': { params: { id: string }; result: Workspace | null }
  'workspace.removeRecent': { params: { id: string }; result: { ok: boolean } }
  'workspace.pickFolder': { params: { title?: string } | undefined; result: { path?: string | null } }

  'document.pickFiles': { params: { title?: string } | undefined; result: { paths: string[] } }
  'document.read': { params: { workspaceId?: string; path: string }; result: DocumentReadResult }
  'document.save': {
    params: {
      workspaceId?: string
      path: string
      content: string
      baseMtimeMs: number
      eol: string
      encoding: string
      force?: boolean
    }
    result: DocumentSaveResult
  }
  'document.stat': { params: { workspaceId?: string; path: string }; result: DocumentStat }

  'files.tree': { params: { workspaceId?: string; dir: string }; result: { entries: FileEntry[] } }
  'files.listAll': { params: { workspaceId?: string } | undefined; result: { files: string[] } }
  'files.create': {
    params: { workspaceId?: string; parent: string; name: string; kind: 'file' | 'dir' }
    result: { path: string }
  }
  'files.rename': { params: { workspaceId?: string; path: string; newName: string }; result: { path: string } }
  'files.delete': { params: { workspaceId?: string; path: string }; result: { ok: boolean } }
  'files.import': {
    params: { workspaceId?: string; parent?: string; paths: string[] }
    result: { paths: string[] }
  }
  'files.reveal': { params: { workspaceId?: string; path: string }; result: { ok: boolean } }
  'files.search': {
    params: { workspaceId?: string; query: string; caseSensitive?: boolean }
    result: SearchResult
  }

  'trash.list': { params: { workspaceId?: string } | undefined; result: { items: TrashEntry[] } }
  'trash.restore': { params: { workspaceId?: string; id: string }; result: { path: string } }
  'trash.delete': { params: { workspaceId?: string; id: string }; result: { ok: boolean } }
  'trash.empty': { params: { workspaceId?: string } | undefined; result: { ok: boolean } }

  'settings.get': { params: undefined; result: AppSettings }
  'settings.update': { params: { patch: Partial<AppSettings> }; result: AppSettings }

  'session.load': { params: undefined; result: SessionState }
  'session.save': { params: { state: SessionState }; result: { ok: boolean } }

  'sync.status': { params: { workspaceId?: string } | undefined; result: SyncStatus }
  'sync.login': { params: { serverUrl: string; username: string; password: string }; result: SyncAuthResult }
  'sync.register': { params: { serverUrl: string; username: string; password: string }; result: SyncAuthResult }
  'sync.logout': { params: undefined; result: SyncStatus }
  'sync.spaces': { params: undefined; result: { items: SyncSpaceInfo[] } }
  'sync.createSpace': { params: { name: string }; result: SyncSpaceInfo }
  'sync.bind': { params: { workspaceId?: string; spaceId: string; spaceName?: string }; result: SyncStatus }
  'sync.unbind': { params: { workspaceId?: string } | undefined; result: SyncStatus }
  'sync.setAutoSync': { params: { workspaceId?: string; enabled: boolean }; result: SyncStatus }
  'sync.now': { params: { workspaceId?: string } | undefined; result: SyncNowResult }

  'update.info': { params: undefined; result: UpdateInfoResult }
  'update.check': { params: undefined; result: UpdateCheckResult }
  'update.install': { params: { version?: string } | undefined; result: UpdateInstallResult }
  'update.rollback': { params: undefined; result: { ok: boolean } }

  'ai.config.get': { params: undefined; result: AiConfigView }
  'ai.config.update': { params: { patch: AiConfigPatch }; result: AiConfigView }
  'ai.test': { params: undefined; result: AiTestResult }
  'ai.history': { params: { workspaceId?: string } | undefined; result: AiHistoryResult }
  'ai.send': { params: { workspaceId?: string; message: string; activePath?: string }; result: AiSendResult }
  'ai.stop': { params: { workspaceId?: string } | undefined; result: { ok: boolean } }
  'ai.clear': { params: { workspaceId?: string } | undefined; result: { ok: boolean } }
}

export type Method = keyof MethodMap
export type Params<M extends Method> = MethodMap[M]['params']
export type Result<M extends Method> = MethodMap[M]['result']
