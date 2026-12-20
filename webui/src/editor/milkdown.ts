import {
  Editor,
  rootCtx,
  defaultValueCtx,
  editorViewCtx,
} from '@milkdown/kit/core'
import {
  commonmark,
  toggleStrongCommand,
  toggleEmphasisCommand,
  toggleInlineCodeCommand,
  wrapInHeadingCommand,
  turnIntoTextCommand,
  createCodeBlockCommand,
  toggleBlockquoteCommand,
  toggleBulletListCommand,
  toggleOrderedListCommand,
  insertHrCommand,
  toggleLinkCommand,
} from '@milkdown/kit/preset/commonmark'
import {
  gfm,
  toggleStrikethroughCommand,
  toggleTaskListCommand,
  insertTableCommand,
} from '@milkdown/kit/preset/gfm'
import { history, undoCommand, redoCommand } from '@milkdown/kit/plugin/history'
import { listener, listenerCtx, listenerConfigCtx } from '@milkdown/kit/plugin/listener'
import { clipboard } from '@milkdown/kit/plugin/clipboard'
import { cursor } from '@milkdown/kit/plugin/cursor'
import { trailing } from '@milkdown/kit/plugin/trailing'
import { callCommand, getMarkdown, insert, setMarkdown as applyMarkdown, $prose } from '@milkdown/kit/utils'
import { Plugin, PluginKey, TextSelection } from '@milkdown/kit/prose/state'
import { keymap } from '@milkdown/kit/prose/keymap'
import { Decoration, DecorationSet, type EditorView } from '@milkdown/kit/prose/view'
import type { Node as ProseNode } from '@milkdown/kit/prose/model'
import type { Ctx } from '@milkdown/kit/ctx'
import type {
  EditorCommand,
  EditorController,
  FindStatus,
  OutlineItem,
} from './controller'
import { codeHighlightPlugin } from './highlight'

export interface EditorCallbacks {
  onChange(markdown: string): void
  onOutline(items: OutlineItem[]): void
  onLinkClick(href: string): void
  onOpenFind(): void
  onLinkRequest(): void
  onImageRequest(): void
}

export interface CreateMilkdownOptions extends EditorCallbacks {
  root: HTMLElement
  markdown: string
  resolveImage: (src: string) => string
}

interface FindState {
  query: string
  caseSensitive: boolean
  matches: { from: number; to: number }[]
  current: number
}

const EMPTY_FIND: FindState = { query: '', caseSensitive: false, matches: [], current: 0 }
const findPluginKey = new PluginKey<FindState>('sl-find')

export function extractOutline(doc: ProseNode): OutlineItem[] {
  const items: OutlineItem[] = []
  let index = 0
  doc.descendants((node) => {
    if (node.type.name === 'heading') {
      const text = node.textContent.trim()
      items.push({ level: Number(node.attrs.level) || 1, text: text || '未命名标题', index: index++ })
    }
  })
  return items
}

function computeMatches(doc: ProseNode, query: string, caseSensitive: boolean): { from: number; to: number }[] {
  if (!query) return []
  const needle = caseSensitive ? query : query.toLowerCase()
  const out: { from: number; to: number }[] = []
  doc.descendants((node, pos) => {
    if (!node.isText) return true
    const text = node.text ?? ''
    const hay = caseSensitive ? text : text.toLowerCase()
    let index = 0
    while (true) {
      const found = hay.indexOf(needle, index)
      if (found < 0) break
      out.push({ from: pos + found, to: pos + found + needle.length })
      index = found + needle.length
    }
    return false
  })
  return out
}

const findPlugin = $prose(
  () =>
    new Plugin<FindState>({
      key: findPluginKey,
      state: {
        init: () => EMPTY_FIND,
        apply(tr, prev, _old, newState) {
          const meta = tr.getMeta(findPluginKey) as Partial<FindState> | undefined
          if (meta) {
            const query = meta.query ?? prev.query
            const caseSensitive = meta.caseSensitive ?? prev.caseSensitive
            const matches = computeMatches(newState.doc, query, caseSensitive)
            let current = meta.current ?? prev.current
            if (matches.length === 0) current = 0
            else current = Math.min(Math.max(current, 0), matches.length - 1)
            return { query, caseSensitive, matches, current }
          }
          if (tr.docChanged && prev.query) {
            const matches = computeMatches(newState.doc, prev.query, prev.caseSensitive)
            const current = matches.length === 0 ? 0 : Math.min(prev.current, matches.length - 1)
            return { ...prev, matches, current }
          }
          return prev
        },
      },
      props: {
        decorations(state) {
          const s = findPluginKey.getState(state)
          if (!s || s.matches.length === 0) return null
          const decorations = s.matches.map((m, i) =>
            Decoration.inline(m.from, m.to, {
              class: i === s.current ? 'sl-find-match sl-find-current' : 'sl-find-match',
            }),
          )
          return DecorationSet.create(state.doc, decorations)
        },
      },
    }),
)

/** 图片节点用自定义 nodeView 渲染：把 Markdown 相对路径映射到 files.local。 */
function imageNodeViewPlugin(resolveImage: (src: string) => string) {
  return $prose(
    () =>
      new Plugin({
        props: {
          nodeViews: {
            image: (node) => {
              const img = document.createElement('img')
              const apply = (n: ProseNode) => {
                const src = String(n.attrs.src ?? '')
                const resolved = resolveImage(src)
                if (resolved) img.setAttribute('src', resolved)
                else img.removeAttribute('src')
                const alt = String(n.attrs.alt ?? '')
                if (alt) img.setAttribute('alt', alt)
                else img.removeAttribute('alt')
                const title = String(n.attrs.title ?? '')
                if (title) img.setAttribute('title', title)
                else img.removeAttribute('title')
                img.classList.add('sl-image')
              }
              apply(node)
              return {
                dom: img,
                update(next) {
                  if (next.type.name !== 'image') return false
                  apply(next)
                  return true
                },
                ignoreMutation: () => true,
              }
            },
          },
        },
      }),
  )
}

/** Ctrl/Cmd + 点击链接时交给宿主打开（外部链接）或在应用内打开（相对路径的笔记）。 */
function linkClickPlugin(onLinkClick: (href: string) => void) {
  return $prose(
    () =>
      new Plugin({
        props: {
          handleClick(_view, _pos, event) {
            if (!(event.ctrlKey || event.metaKey)) return false
            const target = event.target as HTMLElement | null
            const anchor = target?.closest('a')
            if (!anchor) return false
            const href = anchor.getAttribute('href') ?? ''
            if (!href) return false
            event.preventDefault()
            onLinkClick(href)
            return true
          },
        },
      }),
  )
}

/** Typora 风格快捷键（Milkdown 默认键位之外补充）。 */
const typoraKeymap = $prose((ctx: Ctx) => {
  const heading = (level: number) => () => callCommand(wrapInHeadingCommand.key, level)(ctx)
  return keymap({
    'Mod-1': heading(1),
    'Mod-2': heading(2),
    'Mod-3': heading(3),
    'Mod-4': heading(4),
    'Mod-5': heading(5),
    'Mod-6': heading(6),
    'Mod-0': () => callCommand(turnIntoTextCommand.key)(ctx),
    'Mod-Shift-k': () => callCommand(createCodeBlockCommand.key)(ctx),
    'Mod-Shift-q': () => callCommand(toggleBlockquoteCommand.key)(ctx),
    'Mod-Shift-8': () => callCommand(toggleBulletListCommand.key)(ctx),
    'Mod-Shift-9': () => callCommand(toggleOrderedListCommand.key)(ctx),
    'Mod-Shift-x': () => callCommand(toggleStrikethroughCommand.key)(ctx),
    'Mod-t': () => callCommand(insertTableCommand.key, { row: 3, col: 3 })(ctx),
  })
})

function escapeLinkText(text: string): string {
  return text.replace(/[[\]]/g, '\\$&')
}

export async function createMilkdownController(options: CreateMilkdownOptions): Promise<EditorController> {
  let applying = false
  let lastMarkdown = options.markdown
  let view: EditorView | null = null

  const editor = Editor.make()
    .config((ctx: Ctx) => {
      ctx.set(rootCtx, options.root)
      ctx.set(defaultValueCtx, options.markdown)
      ctx.set(listenerConfigCtx, { debounce: 90 })
      ctx.get(listenerCtx).markdownUpdated((innerCtx, markdown) => {
        if (applying) return
        if (markdown === lastMarkdown) return
        lastMarkdown = markdown
        options.onChange(markdown)
        const innerView = innerCtx.get(editorViewCtx)
        options.onOutline(extractOutline(innerView.state.doc))
      })
    })
    .use(commonmark)
    .use(gfm)
    .use(history)
    .use(listener)
    .use(clipboard)
    .use(cursor)
    .use(trailing)
    .use(typoraKeymap)
    .use(imageNodeViewPlugin(options.resolveImage))
    .use(linkClickPlugin(options.onLinkClick))
    .use(codeHighlightPlugin)
    .use(findPlugin)

  await editor.create()
  view = editor.action((ctx) => ctx.get(editorViewCtx))
  const editorView = view

  options.onOutline(extractOutline(editorView.state.doc))

  const getFind = (): FindState => findPluginKey.getState(editorView.state) ?? EMPTY_FIND

  function status(s: FindState = getFind()): FindStatus {
    return { total: s.matches.length, current: s.matches.length ? s.current + 1 : 0 }
  }

  function scrollToCurrent(): void {
    const s = getFind()
    const match = s.matches[s.current]
    if (!match) return
    const tr = editorView.state.tr
      .setSelection(TextSelection.create(editorView.state.doc, match.from, match.to))
      .scrollIntoView()
    editorView.dispatch(tr)
  }

  function runCommand(command: EditorCommand): void {
    editor.action((ctx: Ctx) => {
      switch (command) {
        case 'strong':
          callCommand(toggleStrongCommand.key)(ctx)
          break
        case 'emphasis':
          callCommand(toggleEmphasisCommand.key)(ctx)
          break
        case 'inlineCode':
          callCommand(toggleInlineCodeCommand.key)(ctx)
          break
        case 'strike':
          callCommand(toggleStrikethroughCommand.key)(ctx)
          break
        case 'codeBlock':
          callCommand(createCodeBlockCommand.key)(ctx)
          break
        case 'quote':
          callCommand(toggleBlockquoteCommand.key)(ctx)
          break
        case 'bulletList':
          callCommand(toggleBulletListCommand.key)(ctx)
          break
        case 'orderedList':
          callCommand(toggleOrderedListCommand.key)(ctx)
          break
        case 'taskList':
          callCommand(toggleTaskListCommand.key)(ctx)
          break
        case 'hr':
          callCommand(insertHrCommand.key)(ctx)
          break
        case 'table':
          callCommand(insertTableCommand.key, { row: 3, col: 3 })(ctx)
          break
        case 'paragraph':
          callCommand(turnIntoTextCommand.key)(ctx)
          break
        case 'h1':
        case 'h2':
        case 'h3':
        case 'h4':
        case 'h5':
        case 'h6':
          callCommand(wrapInHeadingCommand.key, Number(command.slice(1)))(ctx)
          break
        case 'undo':
          callCommand(undoCommand.key)(ctx)
          break
        case 'redo':
          callCommand(redoCommand.key)(ctx)
          break
      }
    })
    editorView.focus()
  }

  function scrollToHeading(index: number): void {
    const doc = editorView.state.doc
    let current = 0
    let target = -1
    doc.descendants((node, pos) => {
      if (node.type.name === 'heading') {
        if (current === index) {
          target = pos
          return false
        }
        current++
      }
      return true
    })
    if (target < 0) return
    const tr = editorView.state.tr
      .setSelection(TextSelection.near(doc.resolve(target + 1)))
      .scrollIntoView()
    editorView.dispatch(tr)
    editorView.focus()
  }

  function find(query: string, caseSensitive: boolean): FindStatus {
    if (!query) {
      editorView.dispatch(editorView.state.tr.setMeta(findPluginKey, { query: '', caseSensitive, current: 0 }))
      return { total: 0, current: 0 }
    }
    const selectionFrom = editorView.state.selection.from
    editorView.dispatch(editorView.state.tr.setMeta(findPluginKey, { query, caseSensitive, current: 0 }))
    const s = getFind()
    if (s.matches.length === 0) return { total: 0, current: 0 }
    const near = s.matches.findIndex((m) => m.from >= selectionFrom)
    const current = near >= 0 ? near : 0
    editorView.dispatch(editorView.state.tr.setMeta(findPluginKey, { current }))
    scrollToCurrent()
    return status()
  }

  function stepFind(direction: 1 | -1): FindStatus {
    const s = getFind()
    if (s.matches.length === 0) return status(s)
    const current = (s.current + direction + s.matches.length) % s.matches.length
    editorView.dispatch(editorView.state.tr.setMeta(findPluginKey, { current }))
    scrollToCurrent()
    return status()
  }

  function jumpToMatch(index: number): FindStatus {
    const s = getFind()
    if (s.matches.length === 0) return status(s)
    const current = Math.min(Math.max(index, 0), s.matches.length - 1)
    editorView.dispatch(editorView.state.tr.setMeta(findPluginKey, { current }))
    scrollToCurrent()
    return status()
  }

  function replaceOneMatch(replacement: string): FindStatus {
    const s = getFind()
    const match = s.matches[s.current]
    if (!match) return status(s)
    const tr = editorView.state.tr
      .insertText(replacement, match.from, match.to)
      .setMeta(findPluginKey, { current: s.current })
    editorView.dispatch(tr)
    return status()
  }

  function replaceAllMatches(replacement: string): FindStatus {
    const s = getFind()
    if (s.matches.length === 0) return status(s)
    const tr = editorView.state.tr
    for (let i = s.matches.length - 1; i >= 0; i--) {
      tr.insertText(replacement, s.matches[i].from, s.matches[i].to)
    }
    tr.setMeta(findPluginKey, { current: 0 })
    editorView.dispatch(tr)
    return status()
  }

  function clearFind(): void {
    editorView.dispatch(editorView.state.tr.setMeta(findPluginKey, { query: '', current: 0 }))
  }

  function setMarkdown(markdown: string): void {
    applying = true
    try {
      // 用常规解析器的 setMarkdown（带差异替换），不要用 replaceAll：后者走保留源码的
      // 解析器，列表续行等写法会被当成不支持节点包成 HTML 注释，导致内容被改写。
      editor.action(applyMarkdown(markdown, { addToHistory: false }))
    } finally {
      applying = false
    }
    lastMarkdown = editor.action(getMarkdown())
    options.onOutline(extractOutline(editorView.state.doc))
    const s = getFind()
    if (s.query) {
      editorView.dispatch(editorView.state.tr.setMeta(findPluginKey, { query: s.query, current: 0 }))
    }
  }

  return {
    kind: 'wysiwyg',
    getMarkdown: () => editor.action(getMarkdown()),
    setMarkdown,
    focus: () => editorView.focus(),
    focusEditor: () => editorView.focus(),
    run: runCommand,
    insertLink(href: string, text: string) {
      editor.action((ctx: Ctx) => {
        const selection = editorView.state.selection
        if (selection.empty) {
          insert(`[${escapeLinkText(text || '链接文本')}](${href})`)(ctx)
        } else {
          callCommand(toggleLinkCommand.key, { href })(ctx)
        }
      })
      editorView.focus()
    },
    insertImage(src: string, alt: string) {
      editor.action(insert(`![${escapeLinkText(alt || '图片')}](${src})`))
      editorView.focus()
    },
    getOutline: () => extractOutline(editorView.state.doc),
    scrollToHeading,
    find,
    findNext: () => stepFind(1),
    findPrev: () => stepFind(-1),
    jumpToMatch,
    replaceCurrent: replaceOneMatch,
    replaceAll: replaceAllMatches,
    clearFind,
    openFind: () => options.onOpenFind(),
    destroy: async () => {
      await editor.destroy()
    },
  }
}
