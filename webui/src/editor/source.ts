import { EditorView, keymap, lineNumbers, highlightActiveLine, highlightActiveLineGutter, drawSelection, dropCursor, rectangularSelection, highlightSpecialChars, Decoration, type DecorationSet } from '@codemirror/view'
import { EditorState, StateEffect, StateField, RangeSetBuilder } from '@codemirror/state'
import { defaultKeymap, history, historyKeymap, indentWithTab, undo, redo } from '@codemirror/commands'
import { markdown, markdownLanguage } from '@codemirror/lang-markdown'
import { syntaxHighlighting, HighlightStyle, bracketMatching, indentOnInput } from '@codemirror/language'
import { tags } from '@lezer/highlight'
import type { EditorCommand, EditorController, FindStatus, OutlineItem } from './controller'
import type { EditorCallbacks } from './milkdown'

export interface CreateSourceOptions extends EditorCallbacks {
  root: HTMLElement
  markdown: string
}

const sourceHighlightStyle = HighlightStyle.define([
  { tag: tags.heading1, fontWeight: '700' },
  { tag: [tags.heading2, tags.heading3, tags.heading4, tags.heading5, tags.heading6], fontWeight: '700' },
  { tag: tags.strong, fontWeight: '700' },
  { tag: tags.emphasis, fontStyle: 'italic' },
  { tag: tags.strikethrough, textDecoration: 'line-through' },
  { tag: tags.link, color: 'var(--accent)' },
  { tag: tags.url, color: 'var(--text-muted)' },
  { tag: tags.monospace, fontFamily: 'var(--font-mono)', color: 'var(--code-text)' },
  { tag: tags.quote, color: 'var(--text-muted)' },
  { tag: [tags.meta, tags.processingInstruction, tags.contentSeparator], color: 'var(--text-faint)' },
])

interface FindRange {
  from: number
  to: number
}

const setFindEffect = StateEffect.define<{ matches: FindRange[]; current: number }>()

const findDecorations = StateField.define<DecorationSet>({
  create: () => Decoration.none,
  update(deco, tr) {
    for (const effect of tr.effects) {
      if (effect.is(setFindEffect)) {
        const builder = new RangeSetBuilder<Decoration>()
        const { matches, current } = effect.value
        for (let i = 0; i < matches.length; i++) {
          builder.add(
            matches[i].from,
            matches[i].to,
            Decoration.mark({ class: i === current ? 'sl-find-match sl-find-current' : 'sl-find-match' }),
          )
        }
        return builder.finish()
      }
    }
    return deco.map(tr.changes)
  },
  provide: (field) => EditorView.decorations.from(field),
})

function computeMatches(text: string, query: string, caseSensitive: boolean): FindRange[] {
  if (!query) return []
  const hay = caseSensitive ? text : text.toLowerCase()
  const needle = caseSensitive ? query : query.toLowerCase()
  const out: FindRange[] = []
  let index = 0
  while (true) {
    const found = hay.indexOf(needle, index)
    if (found < 0) break
    out.push({ from: found, to: found + needle.length })
    index = found + needle.length
  }
  return out
}

function parseOutline(text: string): { items: OutlineItem[]; lines: number[] } {
  const items: OutlineItem[] = []
  const lines: number[] = []
  let inFence = false
  let fenceMarker = ''
  const rawLines = text.split('\n')
  for (let i = 0; i < rawLines.length; i++) {
    const line = rawLines[i]
    const fence = /^\s*(`{3,}|~{3,})/.exec(line)
    if (fence) {
      if (!inFence) {
        inFence = true
        fenceMarker = fence[1][0]
      } else if (fence[1][0] === fenceMarker) {
        inFence = false
      }
      continue
    }
    if (inFence) continue
    const heading = /^(#{1,6})\s+(.+?)\s*#*\s*$/.exec(line)
    if (heading) {
      items.push({ level: heading[1].length, text: heading[2].trim(), index: items.length })
      lines.push(i + 1)
    }
  }
  return { items, lines }
}

export function createSourceController(options: CreateSourceOptions): EditorController {
  let applying = false
  let findQuery = ''
  let findCase = false
  let matches: FindRange[] = []
  let current = 0
  let outlineLines: number[] = []

  function emitOutline(): void {
    const parsed = parseOutline(view.state.doc.toString())
    outlineLines = parsed.lines
    options.onOutline(parsed.items)
  }

  function reportChange(): void {
    const text = view.state.doc.toString()
    options.onChange(text)
    emitOutline()
  }

  function computeForCurrentDoc(query: string, caseSensitive: boolean): FindRange[] {
    findQuery = query
    findCase = caseSensitive
    matches = computeMatches(view.state.doc.toString(), query, caseSensitive)
    if (matches.length === 0) current = 0
    else current = Math.min(current, matches.length - 1)
    return matches
  }

  function status(): FindStatus {
    return { total: matches.length, current: matches.length ? current + 1 : 0 }
  }

  function applyDecorations(scroll: boolean): FindStatus {
    view.dispatch({ effects: setFindEffect.of({ matches, current }) })
    if (scroll && matches.length > 0) {
      const match = matches[current]
      view.dispatch({
        selection: { anchor: match.from, head: match.to },
        effects: EditorView.scrollIntoView(match.from, { y: 'center' }),
      })
    }
    return status()
  }

  function wrapSelection(before: string, after = before): void {
    const main = view.state.selection.main
    const selected = view.state.sliceDoc(main.from, main.to)
    view.dispatch({
      changes: { from: main.from, to: main.to, insert: before + selected + after },
      selection: {
        anchor: main.from + before.length,
        head: main.from + before.length + selected.length,
      },
    })
    view.focus()
  }

  function transformLines(fn: (line: string) => string): void {
    const state = view.state
    const main = state.selection.main
    const first = state.doc.lineAt(main.from).number
    const last = state.doc.lineAt(main.to).number
    const changes: { from: number; to: number; insert: string }[] = []
    for (let n = first; n <= last; n++) {
      const line = state.doc.line(n)
      changes.push({ from: line.from, to: line.to, insert: fn(line.text) })
    }
    view.dispatch({ changes })
    view.focus()
  }

  function setHeading(level: number): void {
    transformLines((line) => '#'.repeat(level) + ' ' + line.replace(/^#{1,6}\s+/, ''))
  }

  function toggleLinePrefix(prefix: string, pattern: RegExp): void {
    const state = view.state
    const line = state.doc.lineAt(state.selection.main.from)
    if (pattern.test(line.text)) transformLines((text) => text.replace(pattern, ''))
    else transformLines((text) => prefix + text)
  }

  function insertText(text: string): void {
    const main = view.state.selection.main
    view.dispatch({
      changes: { from: main.from, to: main.to, insert: text },
      selection: { anchor: main.from + text.length },
    })
    view.focus()
  }

  function run(command: EditorCommand): void {
    switch (command) {
      case 'strong':
        wrapSelection('**')
        break
      case 'emphasis':
        wrapSelection('*')
        break
      case 'inlineCode':
        wrapSelection('`')
        break
      case 'strike':
        wrapSelection('~~')
        break
      case 'codeBlock': {
        const main = view.state.selection.main
        const selected = view.state.sliceDoc(main.from, main.to)
        const block = '```\n' + selected + '\n```'
        view.dispatch({
          changes: { from: main.from, to: main.to, insert: block },
          selection: { anchor: main.from + 4 + selected.length },
        })
        view.focus()
        break
      }
      case 'quote':
        toggleLinePrefix('> ', /^>\s?/)
        break
      case 'bulletList':
        toggleLinePrefix('- ', /^-\s+/)
        break
      case 'orderedList':
        toggleLinePrefix('1. ', /^\d+\.\s+/)
        break
      case 'taskList':
        toggleLinePrefix('- [ ] ', /^-\s\[[ xX]\]\s+/)
        break
      case 'hr': {
        const main = view.state.selection.main
        view.dispatch({ changes: { from: main.from, to: main.to, insert: '\n---\n' }, selection: { anchor: main.from + 5 } })
        view.focus()
        break
      }
      case 'table':
        insertText('| 列 1 | 列 2 | 列 3 |\n| --- | --- | --- |\n|  |  |  |\n')
        break
      case 'paragraph':
        transformLines((line) => line.replace(/^#{1,6}\s+/, ''))
        break
      case 'h1':
      case 'h2':
      case 'h3':
      case 'h4':
      case 'h5':
      case 'h6':
        setHeading(Number(command.slice(1)))
        break
      case 'undo':
        undo(view)
        view.focus()
        break
      case 'redo':
        redo(view)
        view.focus()
        break
    }
  }

  const state = EditorState.create({
    doc: options.markdown,
    extensions: [
      lineNumbers(),
      highlightActiveLineGutter(),
      highlightActiveLine(),
      highlightSpecialChars(),
      drawSelection(),
      dropCursor(),
      rectangularSelection(),
      history(),
      indentOnInput(),
      bracketMatching(),
      EditorView.lineWrapping,
      markdown({ base: markdownLanguage }),
      syntaxHighlighting(sourceHighlightStyle),
      findDecorations,
      EditorView.contentAttributes.of({ spellcheck: 'false', 'aria-label': 'Markdown 源码' }),
      EditorView.updateListener.of((update) => {
        if (update.docChanged && !applying) reportChange()
      }),
      keymap.of([
        // Ctrl+/ 是「切换所见即所得 / 源码模式」的全局快捷键；必须排在 defaultKeymap 之前吞掉
        // CodeMirror 自带的 toggleComment（否则会先把当前行包成 <!-- --> 注释）。
        { key: 'Mod-/', run: () => true },
        { key: 'Mod-b', run: () => (wrapSelection('**'), true) },
        { key: 'Mod-i', run: () => (wrapSelection('*'), true) },
        { key: 'Mod-e', run: () => (wrapSelection('`'), true) },
        { key: 'Mod-Shift-x', run: () => (wrapSelection('~~'), true) },
        { key: 'Mod-k', run: () => (options.onLinkRequest(), true) },
        { key: 'Mod-Shift-k', run: () => (run('codeBlock'), true) },
        { key: 'Mod-Shift-q', run: () => (run('quote'), true) },
        { key: 'Mod-Shift-8', run: () => (run('bulletList'), true) },
        { key: 'Mod-Shift-9', run: () => (run('orderedList'), true) },
        { key: 'Mod-0', run: () => (run('paragraph'), true) },
        { key: 'Mod-1', run: () => (setHeading(1), true) },
        { key: 'Mod-2', run: () => (setHeading(2), true) },
        { key: 'Mod-3', run: () => (setHeading(3), true) },
        { key: 'Mod-4', run: () => (setHeading(4), true) },
        { key: 'Mod-5', run: () => (setHeading(5), true) },
        { key: 'Mod-6', run: () => (setHeading(6), true) },
        ...defaultKeymap,
        ...historyKeymap,
        indentWithTab,
      ]),
    ],
  })

  const view = new EditorView({ state, parent: options.root })

  emitOutline()

  function stepFind(direction: 1 | -1): FindStatus {
    if (matches.length === 0) return status()
    current = (current + direction + matches.length) % matches.length
    return applyDecorations(true)
  }

  return {
    kind: 'source',
    getMarkdown: () => view.state.doc.toString(),
    setMarkdown(markdown: string) {
      applying = true
      try {
        view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: markdown } })
      } finally {
        applying = false
      }
      emitOutline()
      if (findQuery) {
        computeForCurrentDoc(findQuery, findCase)
        applyDecorations(false)
      }
    },
    focus: () => view.focus(),
    focusEditor: () => view.focus(),
    run,
    insertLink(href: string, text: string) {
      const main = view.state.selection.main
      const selected = view.state.sliceDoc(main.from, main.to) || text || '链接文本'
      const insert = `[${selected}](${href})`
      view.dispatch({
        changes: { from: main.from, to: main.to, insert },
        selection: { anchor: main.from + insert.length },
      })
      view.focus()
    },
    insertImage(src: string, alt: string) {
      const main = view.state.selection.main
      const insert = `![${alt || '图片'}](${src})`
      view.dispatch({
        changes: { from: main.from, to: main.to, insert },
        selection: { anchor: main.from + insert.length },
      })
      view.focus()
    },
    getOutline: () => parseOutline(view.state.doc.toString()).items,
    scrollToHeading(index: number) {
      const lineNumber = outlineLines[index]
      if (!lineNumber) return
      const line = view.state.doc.line(Math.min(lineNumber, view.state.doc.lines))
      view.dispatch({
        selection: { anchor: line.from },
        effects: EditorView.scrollIntoView(line.from, { y: 'center' }),
      })
      view.focus()
    },
    find(query: string, caseSensitive: boolean): FindStatus {
      if (!query) {
        findQuery = ''
        matches = []
        current = 0
        return applyDecorations(false)
      }
      computeForCurrentDoc(query, caseSensitive)
      if (matches.length === 0) return applyDecorations(false)
      const selectionFrom = view.state.selection.main.from
      const near = matches.findIndex((m) => m.from >= selectionFrom)
      current = near >= 0 ? near : 0
      return applyDecorations(true)
    },
    findNext: () => stepFind(1),
    findPrev: () => stepFind(-1),
    jumpToMatch(index: number): FindStatus {
      if (matches.length === 0) return status()
      current = Math.min(Math.max(index, 0), matches.length - 1)
      return applyDecorations(true)
    },
    replaceCurrent(replacement: string): FindStatus {
      if (matches.length === 0) return status()
      const match = matches[current]
      view.dispatch({ changes: { from: match.from, to: match.to, insert: replacement } })
      computeForCurrentDoc(findQuery, findCase)
      return applyDecorations(true)
    },
    replaceAll(replacement: string): FindStatus {
      if (matches.length === 0) return status()
      const changes = matches.map((m) => ({ from: m.from, to: m.to, insert: replacement }))
      view.dispatch({ changes })
      current = 0
      computeForCurrentDoc(findQuery, findCase)
      return applyDecorations(false)
    },
    clearFind(): void {
      findQuery = ''
      matches = []
      current = 0
      view.dispatch({ effects: setFindEffect.of({ matches: [], current: 0 }) })
    },
    openFind: () => options.onOpenFind(),
    destroy: () => view.destroy(),
  }
}
