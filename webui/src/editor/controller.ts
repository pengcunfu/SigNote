/** 编辑器控制器：所见即所得（Milkdown）与源码模式（CodeMirror）共用的统一接口。 */

export interface OutlineItem {
  level: number
  text: string
  index: number
}

export interface FindStatus {
  total: number
  /** 当前命中的 1-based 序号；无命中时为 0 */
  current: number
}

export type EditorCommand =
  | 'strong'
  | 'emphasis'
  | 'inlineCode'
  | 'strike'
  | 'codeBlock'
  | 'quote'
  | 'bulletList'
  | 'orderedList'
  | 'taskList'
  | 'hr'
  | 'table'
  | 'paragraph'
  | 'h1'
  | 'h2'
  | 'h3'
  | 'h4'
  | 'h5'
  | 'h6'
  | 'undo'
  | 'redo'

export interface EditorController {
  readonly kind: 'wysiwyg' | 'source'
  getMarkdown(): string
  setMarkdown(markdown: string): void
  focus(): void
  run(command: EditorCommand): void
  /** 在光标处插入链接：有选区时把选区变成链接文本，无选区时插入占位文本。 */
  insertLink(href: string, text: string): void
  insertImage(src: string, alt: string): void
  getOutline(): OutlineItem[]
  scrollToHeading(index: number): void
  find(query: string, caseSensitive: boolean): FindStatus
  findNext(): FindStatus
  findPrev(): FindStatus
  jumpToMatch(index: number): FindStatus
  replaceCurrent(replacement: string): FindStatus
  replaceAll(replacement: string): FindStatus
  clearFind(): void
  /** 打开查找栏并聚焦输入框（由 EditorPane 注入） */
  openFind(): void
  /** 把输入焦点交回编辑器正文 */
  focusEditor(): void
  /** 销毁编辑器实例（切换模式 / 关闭标签时调用） */
  destroy(): void | Promise<void>
}

let active: { tabId: string; controller: EditorController } | null = null

export function setActiveController(tabId: string, controller: EditorController): void {
  active = { tabId, controller }
}

export function clearActiveController(tabId: string, controller: EditorController): void {
  if (active && active.tabId === tabId && active.controller === controller) active = null
}

export function getActiveController(): EditorController | null {
  return active?.controller ?? null
}
