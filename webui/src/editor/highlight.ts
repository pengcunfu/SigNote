import hljs from 'highlight.js/lib/common'
import { $prose } from '@milkdown/kit/utils'
import { Plugin } from '@milkdown/kit/prose/state'
import type { Node as ProseNode } from '@milkdown/kit/prose/model'
import { Decoration, DecorationSet } from '@milkdown/kit/prose/view'

interface TokenRange {
  from: number
  to: number
  className: string
}

const cache = new Map<string, TokenRange[]>()
const MAX_CACHE = 200
const MAX_HIGHLIGHT_LENGTH = 30000

function decodeEntities(text: string): string {
  return text
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&quot;/g, '"')
    .replace(/&#x27;/g, "'")
    .replace(/&#39;/g, "'")
    .replace(/&amp;/g, '&')
}

/** 把 highlight.js 输出的 <span class="hljs-xxx"> 片段还原成纯文本偏移区间。 */
function parseHighlightHtml(html: string): TokenRange[] {
  const ranges: TokenRange[] = []
  const stack: string[] = []
  let offset = 0
  let i = 0
  while (i < html.length) {
    const ch = html[i]
    if (ch === '<') {
      const end = html.indexOf('>', i)
      if (end < 0) break
      const tag = html.slice(i + 1, end)
      if (tag.startsWith('/')) {
        stack.pop()
      } else {
        const match = /class="([^"]*)"/.exec(tag)
        stack.push(match ? match[1] : '')
      }
      i = end + 1
    } else {
      let next = html.indexOf('<', i)
      if (next < 0) next = html.length
      const text = decodeEntities(html.slice(i, next))
      const start = offset
      offset += text.length
      const cls = stack[stack.length - 1]
      if (cls && text.length > 0) {
        const last = ranges[ranges.length - 1]
        if (last && last.to === start && last.className === cls) {
          last.to = offset
        } else {
          ranges.push({ from: start, to: offset, className: cls })
        }
      }
      i = next
    }
  }
  return ranges
}

function highlightCode(code: string, language: string): TokenRange[] {
  if (!code || code.length > MAX_HIGHLIGHT_LENGTH) return []
  const key = `${language}\u0000${code}`
  const cached = cache.get(key)
  if (cached) return cached

  let ranges: TokenRange[] = []
  try {
    const lang = language && hljs.getLanguage(language) ? language : ''
    const html = lang
      ? hljs.highlight(code, { language: lang, ignoreIllegals: true }).value
      : hljs.highlightAuto(code).value
    ranges = parseHighlightHtml(html)
  } catch {
    ranges = []
  }

  if (cache.size >= MAX_CACHE) cache.clear()
  cache.set(key, ranges)
  return ranges
}

function buildDecorations(doc: ProseNode): DecorationSet | null {
  const decorations: Decoration[] = []
  doc.descendants((node, pos) => {
    if (node.type.name !== 'code_block') return true
    const language = String(node.attrs.language ?? '').trim()
    const start = pos + 1
    decorations.push(
      Decoration.node(pos, pos + node.nodeSize, {
        class: 'sl-codeblock',
        'data-language': language || 'text',
      }),
    )
    const text = node.textContent
    for (const token of highlightCode(text, language)) {
      if (token.from >= token.to) continue
      decorations.push(Decoration.inline(start + token.from, start + token.to, { class: token.className }))
    }
    return false
  })
  if (decorations.length === 0) return null
  return DecorationSet.create(doc, decorations)
}

/** 代码块语法高亮：用 highlight.js 给 code_block 内的文本打上 hljs-* 类名装饰。 */
export const codeHighlightPlugin = $prose(
  () =>
    new Plugin({
      props: {
        decorations(state) {
          return buildDecorations(state.doc)
        },
      },
    }),
)
