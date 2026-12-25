import type { Method, Params, Result } from './contracts'

export interface Transport {
  send(message: unknown, additionalObjects?: unknown[]): void
  onMessage(handler: (data: unknown) => void): () => void
}

declare global {
  interface Window {
    chrome?: {
      webview?: {
        postMessage(message: unknown): void
        postMessageWithAdditionalObjects?(message: unknown, additionalObjects: ArrayLike<unknown>): void
        addEventListener(type: 'message', listener: (event: MessageEvent) => void): void
        removeEventListener(type: 'message', listener: (event: MessageEvent) => void): void
      }
    }
  }
}

/** WebView2：JS → C# 用 postMessage，C# → JS 用 PostWebMessageAsJson。 */
class WebViewTransport implements Transport {
  private readonly webview = window.chrome!.webview!

  send(message: unknown, additionalObjects?: unknown[]): void {
    if (additionalObjects?.length && this.webview.postMessageWithAdditionalObjects) {
      this.webview.postMessageWithAdditionalObjects(message, additionalObjects)
      return
    }
    this.webview.postMessage(message)
  }

  onMessage(handler: (data: unknown) => void): () => void {
    const listener = (event: MessageEvent) => handler(event.data)
    this.webview.addEventListener('message', listener)
    return () => this.webview.removeEventListener('message', listener)
  }
}

/** 普通浏览器里预览 UI 用的内存假后端：一个示例工作区 + 几篇示例笔记。 */
class MockTransport implements Transport {
  private files: Record<string, string> = {
    '欢迎使用 SigNote.md': [
      '# 欢迎使用 SigNote',
      '',
      '这是一款参考 **Typora** 的所见即所得 Markdown 笔记软件。',
      '',
      '## 你可以做什么',
      '',
      '- 在左侧文件树中管理文件夹里的 `.md` 笔记',
      '- 直接在当前页面里编辑，格式即时渲染',
      '- 按 `Ctrl+/` 切换源码模式，按 `Ctrl+P` 快速打开文件',
      '',
      '> 提示：这是浏览器预览模式（Mock 数据），完整功能请在桌面应用中体验。',
      '',
      '| 功能 | 快捷键 |',
      '| --- | --- |',
      '| 快速打开 | Ctrl+P |',
      '| 全文搜索 | Ctrl+Shift+F |',
      '| 源码模式 | Ctrl+/ |',
      '',
      '```ts',
      'function hello(name: string) {',
      "  return `你好，${name}`",
      '}',
      '```',
      '',
    ].join('\n'),
    '笔记/读书清单.md': '# 读书清单\n\n- [ ] 《人类简史》\n- [x] 《设计中的设计》\n',
  }
  private listeners: Array<(data: unknown) => void> = []

  send(message: unknown, _additionalObjects?: unknown[]): void {
    const request = message as { id: number; method: string; params?: Record<string, unknown> }
    try {
      const result = this.handle(request.method, request.params ?? {})
      this.emit({ id: request.id, result })
    } catch (error) {
      this.emit({
        id: request.id,
        error: { code: 'E_MOCK', message: error instanceof Error ? error.message : String(error) },
      })
    }
  }

  onMessage(handler: (data: unknown) => void): () => void {
    this.listeners.push(handler)
    return () => {
      this.listeners = this.listeners.filter((h) => h !== handler)
    }
  }

  private emit(data: unknown) {
    for (const handler of this.listeners) handler(data)
  }

  private settings = {
    theme: 'light',
    sidebarVisible: true,
    sidebarWidth: 260,
    fontSize: 16,
    lineWidth: 760,
    autoSave: true,
    defaultMode: 'wysiwyg',
    autoCheckUpdates: true,
  }

  private handle(method: string, params: Record<string, unknown>): unknown {
    const files = this.files
    switch (method) {
      case 'app.ready':
      case 'app.info':
        return {
          name: 'SigNote（浏览器预览）',
          version: '0.1.0',
          dataDir: '(mock)',
          devMode: true,
          launchFile: null,
        }
      case 'window.toggleMaximize':
        return { maximized: false }
      case 'window.minimize':
      case 'window.close':
      case 'window.drag':
      case 'window.resize':
      case 'log.error':
      case 'shell.openExternal':
      case 'workspace.close':
      case 'workspace.removeRecent':
      case 'files.delete':
      case 'files.reveal':
      case 'session.save':
        return { ok: true }
      case 'workspace.open':
        return { id: 'mock', name: '示例工作区', path: String(params.path ?? 'D:\\笔记') }
      case 'workspace.create':
        return { id: 'mock', name: String(params.name ?? '我的笔记'), path: 'D:\\笔记\\Workspaces\\我的笔记' }
      case 'workspace.importFolder':
        return { id: 'mock', name: '导入的工作区', path: 'D:\\笔记\\Workspaces\\导入的工作区' }
      case 'workspace.activate':
        return { id: String(params.id ?? 'mock'), name: '示例工作区', path: 'D:\\笔记' }
      case 'workspace.rename':
        return { id: String(params.id ?? 'mock'), name: String(params.name ?? '示例工作区'), path: 'D:\\笔记' }
      case 'workspace.setCover':
        return {
          id: String(params.id ?? 'mock'),
          name: '示例工作区',
          path: 'D:\\笔记',
          cover: params.cover == null ? null : String(params.cover),
        }
      case 'workspace.pickCover':
        return null
      case 'workspace.recent':
        return { items: [{ id: 'mock', name: '示例工作区', path: 'D:\\笔记', cover: null }], currentId: 'mock' }
      case 'workspace.pickFolder':
        return { path: null }
      case 'trash.list':
        return { items: [] }
      case 'trash.restore':
        return { path: String(params.id ?? '') }
      case 'trash.delete':
      case 'trash.empty':
        return { ok: true }
      case 'document.pickFiles':
        return { paths: [] }
      case 'files.tree': {
        const dir = String(params.dir ?? '')
        const prefix = dir ? dir + '/' : ''
        const names = new Set<string>()
        const entries = []
        for (const path of Object.keys(files)) {
          if (!path.startsWith(prefix)) continue
          const rest = path.slice(prefix.length)
          const slash = rest.indexOf('/')
          if (slash >= 0) {
            const name = rest.slice(0, slash)
            if (!names.has(name)) {
              names.add(name)
              entries.push({ name, path: prefix + name, isDir: true, size: 0, mtimeMs: Date.now() })
            }
          } else {
            entries.push({ name: rest, path, isDir: false, size: files[path].length, mtimeMs: Date.now() })
          }
        }
        entries.sort((a, b) => Number(b.isDir) - Number(a.isDir) || a.name.localeCompare(b.name))
        return { entries }
      }
      case 'files.listAll':
        return { files: Object.keys(files) }
      case 'files.create': {
        const parent = String(params.parent ?? '')
        const name = String(params.name ?? '')
        const kind = String(params.kind ?? 'file')
        const full = (parent ? parent + '/' : '') + name + (kind === 'file' && !name.includes('.') ? '.md' : '')
        if (kind === 'dir') files[full + '/.keep'] = ''
        else files[full] = ''
        return { path: full }
      }
      case 'files.rename': {
        const path = String(params.path ?? '')
        const newName = String(params.newName ?? '')
        const parent = path.includes('/') ? path.slice(0, path.lastIndexOf('/') + 1) : ''
        const target = parent + newName + (newName.includes('.') || path.includes('/') ? '' : '.md')
        if (path in files) {
          files[target] = files[path]
          delete files[path]
        }
        return { path: target }
      }
      case 'files.import':
        return { paths: Array.isArray(params.paths) ? params.paths.map(String) : [] }
      case 'files.search': {
        const query = String(params.query ?? '').toLowerCase()
        const matches: { path: string; line: number; column: number; text: string }[] = []
        for (const [path, content] of Object.entries(files)) {
          content.split('\n').forEach((line, i) => {
            if (line.toLowerCase().includes(query)) matches.push({ path, line: i + 1, column: 1, text: line.trim() })
          })
        }
        return { query, matches, truncated: false, filesSearched: Object.keys(files).length }
      }
      case 'document.read': {
        const path = String(params.path ?? '')
        return {
          path,
          content: files[path] ?? '',
          mtimeMs: Date.now(),
          size: (files[path] ?? '').length,
          encoding: 'utf-8',
          eol: 'lf',
        }
      }
      case 'document.save': {
        const path = String(params.path ?? '')
        files[path] = String(params.content ?? '')
        return { ok: true, conflict: false, mtimeMs: Date.now() }
      }
      case 'document.stat':
        return { exists: String(params.path ?? '') in files, mtimeMs: Date.now() }
      case 'settings.get':
        return { ...this.settings }
      case 'settings.update': {
        Object.assign(this.settings, params.patch ?? {})
        return { ...this.settings }
      }
      case 'session.load':
        return { openFiles: [] }
      case 'sync.status':
        return {
          workspaceId: String(params.workspaceId ?? 'mock'),
          loggedIn: false,
          serverUrl: '',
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
      case 'sync.logout':
        return this.handle('sync.status', params)
      case 'update.info':
        return { currentVersion: '0.2.0', hasBackup: false }
      case 'update.check':
        return { currentVersion: '0.2.0', available: false, hasBackup: false }
      case 'update.install':
      case 'update.rollback':
        throw new Error('浏览器预览模式不支持自动更新')
      case 'ai.config.get':
        return {
          provider: 'deepseek',
          baseUrl: 'https://api.deepseek.com',
          model: 'deepseek-chat',
          temperature: 0.3,
          hasApiKey: false,
          apiKeyMasked: '',
          apiKeyFromEnv: false,
        }
      case 'ai.config.update':
        return this.handle('ai.config.get', params)
      case 'ai.history':
        return {
          workspaceId: String(params.workspaceId ?? ''),
          messages: [],
          running: false,
          turnId: null,
        }
      case 'ai.send':
      case 'ai.test':
        throw new Error('浏览器预览模式不支持 AI 助手')
      case 'ai.stop':
      case 'ai.clear':
        return { ok: true }
      case 'sync.spaces':
        return { items: [] }
      case 'sync.login':
      case 'sync.register':
      case 'sync.now':
        throw new Error('浏览器预览模式不支持同步')
      default:
        return {}
    }
  }
}

export function createTransport(): Transport {
  return window.chrome?.webview ? new WebViewTransport() : new MockTransport()
}

export type { Method, Params, Result }
