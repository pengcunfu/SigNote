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

export interface SessionState {
  workspaceId?: string | null
  openFiles: string[]
  activeFile?: string | null
  sidebarTab?: string | null
  mode?: string | null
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

export interface TerminalStartResult {
  sessionId: number
  cwd: string
  command: string
}

export interface TerminalDataEvent {
  sessionId: number
  /** Base64 编码的终端输出字节，前端解码为 Uint8Array 后写入 xterm.js */
  data: string
}

export interface TerminalExitEvent {
  sessionId: number
  exitCode: number
}

export interface EventMap {
  'window.stateChanged': WindowStateEvent
  'window.closeRequested': Record<string, never>
  'files.changed': FilesChangedEvent
  'sync.status': SyncStatus
  'update.progress': UpdateProgressEvent
  'terminal.data': TerminalDataEvent
  'terminal.exit': TerminalExitEvent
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
  'workspace.close': { params: undefined; result: { ok: boolean } }
  'workspace.recent': { params: undefined; result: { items: Workspace[] } }
  'workspace.removeRecent': { params: { id: string }; result: { ok: boolean } }
  'workspace.pickFolder': { params: { title?: string } | undefined; result: { path?: string | null } }

  'document.pickFile': { params: { title?: string } | undefined; result: { path?: string | null } }
  'document.read': { params: { path: string }; result: DocumentReadResult }
  'document.save': {
    params: {
      path: string
      content: string
      baseMtimeMs: number
      eol: string
      encoding: string
      force?: boolean
    }
    result: DocumentSaveResult
  }
  'document.stat': { params: { path: string }; result: DocumentStat }

  'files.tree': { params: { dir: string }; result: { entries: FileEntry[] } }
  'files.listAll': { params: undefined; result: { files: string[] } }
  'files.create': { params: { parent: string; name: string; kind: 'file' | 'dir' }; result: { path: string } }
  'files.rename': { params: { path: string; newName: string }; result: { path: string } }
  'files.delete': { params: { path: string }; result: { ok: boolean } }
  'files.reveal': { params: { path: string }; result: { ok: boolean } }
  'files.search': { params: { query: string; caseSensitive?: boolean }; result: SearchResult }

  'settings.get': { params: undefined; result: AppSettings }
  'settings.update': { params: { patch: Partial<AppSettings> }; result: AppSettings }

  'session.load': { params: undefined; result: SessionState }
  'session.save': { params: { state: SessionState }; result: { ok: boolean } }

  'sync.status': { params: undefined; result: SyncStatus }
  'sync.login': { params: { serverUrl: string; username: string; password: string }; result: SyncAuthResult }
  'sync.register': { params: { serverUrl: string; username: string; password: string }; result: SyncAuthResult }
  'sync.logout': { params: undefined; result: SyncStatus }
  'sync.spaces': { params: undefined; result: { items: SyncSpaceInfo[] } }
  'sync.createSpace': { params: { name: string }; result: SyncSpaceInfo }
  'sync.bind': { params: { spaceId: string; spaceName?: string }; result: SyncStatus }
  'sync.unbind': { params: undefined; result: SyncStatus }
  'sync.setAutoSync': { params: { enabled: boolean }; result: SyncStatus }
  'sync.now': { params: undefined; result: SyncNowResult }

  'update.info': { params: undefined; result: UpdateInfoResult }
  'update.check': { params: undefined; result: UpdateCheckResult }
  'update.install': { params: { version?: string } | undefined; result: UpdateInstallResult }
  'update.rollback': { params: undefined; result: { ok: boolean } }

  'terminal.start': { params: { cols: number; rows: number }; result: TerminalStartResult }
  'terminal.write': { params: { sessionId: number; data: string }; result: { ok: boolean } }
  'terminal.resize': { params: { sessionId: number; cols: number; rows: number }; result: { ok: boolean } }
  'terminal.stop': { params: { sessionId: number }; result: { ok: boolean } }
}

export type Method = keyof MethodMap
export type Params<M extends Method> = MethodMap[M]['params']
export type Result<M extends Method> = MethodMap[M]['result']
