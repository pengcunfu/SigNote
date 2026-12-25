import hljs from 'highlight.js/lib/common'

/** 轻量 Markdown 渲染器：先整体转义 HTML，再按语法生成安全的 HTML，用于渲染 AI 回复。 */

function escapeHtml(text: string): string {
  return text
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;')
}

function sanitizeUrl(raw: string): string | null {
  const url = raw.trim()
  if (/^(https?:\/\/|mailto:)/i.test(url)) return url
  return null
}

function renderInline(raw: string): string {
  const inlineCodes: string[] = []
  let text = raw.replace(/`([^`\n]+)`/g, (_m, code: string) => {
    inlineCodes.push(`<code>${escapeHtml(code)}</code>`)
    return `\u0001IC${inlineCodes.length - 1}\u0001`
  })

  text = escapeHtml(text)

  // 链接：[文字](地址)，只允许 http(s) 与 mailto；地址先占位，避免后续强调语法破坏 href
  const linkUrls: string[] = []
  text = text.replace(/\[([^\]]+)\]\(([^)\s]+)(?:\s+&quot;[^&]*&quot;)?\)/g, (match, label: string, url: string) => {
    const safe = sanitizeUrl(url.replace(/&amp;/g, '&'))
    if (!safe) return label
    linkUrls.push(escapeHtml(safe))
    return `<a href="\u0002URL${linkUrls.length - 1}\u0002" rel="noopener noreferrer">${label}</a>`
  })

  text = text.replace(/\*\*([^*\n]+)\*\*/g, '<strong>$1</strong>')
  text = text.replace(/__([^_\n]+)__/g, '<strong>$1</strong>')
  text = text.replace(/(^|[^*])\*([^*\n]+)\*(?!\*)/g, '$1<em>$2</em>')
  text = text.replace(/~~([^~\n]+)~~/g, '<del>$1</del>')

  text = text.replace(/\u0002URL(\d+)\u0002/g, (_m, index: string) => linkUrls[Number(index)] ?? '')
  text = text.replace(/\u0001IC(\d+)\u0001/g, (_m, index: string) => inlineCodes[Number(index)] ?? '')
  return text
}

function renderCodeBlock(language: string, code: string): string {
  const lang = language.trim().toLowerCase()
  let highlighted: string
  try {
    if (lang && hljs.getLanguage(lang)) {
      highlighted = hljs.highlight(code, { language: lang, ignoreIllegals: true }).value
    } else {
      highlighted = escapeHtml(code)
    }
  } catch {
    highlighted = escapeHtml(code)
  }
  const label = lang ? escapeHtml(lang) : 'text'
  return (
    `<div class="md-code">` +
    `<div class="md-code-head"><span>${label}</span><button class="md-copy" type="button">复制</button></div>` +
    `<pre><code class="hljs">${highlighted}</code></pre>` +
    `</div>`
  )
}

function isTableSeparator(line: string): boolean {
  return /^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)+\|?\s*$/.test(line)
}

function splitTableRow(line: string): string[] {
  let row = line.trim()
  if (row.startsWith('|')) row = row.slice(1)
  if (row.endsWith('|')) row = row.slice(0, -1)
  return row.split('|').map((cell) => cell.trim())
}

function isSpecialStart(line: string): boolean {
  const trimmed = line.trim()
  return (
    trimmed.length === 0 ||
    trimmed.startsWith('```') ||
    /^#{1,6}\s/.test(trimmed) ||
    /^(-{3,}|\*{3,}|_{3,})$/.test(trimmed) ||
    /^>\s?/.test(trimmed) ||
    /^([-*+]|\d+\.)\s+/.test(trimmed) ||
    trimmed.startsWith('|')
  )
}

export function renderMarkdown(source: string): string {
  const text = (source ?? '').replace(/\r\n?/g, '\n')
  const codeBlocks: string[] = []
  let protectedText = text.replace(/```([^\n`]*)\n([\s\S]*?)(?:```|$)/g, (_m, lang: string, code: string) => {
    codeBlocks.push(renderCodeBlock(lang, code.replace(/\n$/, '')))
    return `\u0000CODE${codeBlocks.length - 1}\u0000`
  })

  const lines = protectedText.split('\n')
  const html: string[] = []
  let index = 0

  while (index < lines.length) {
    const line = lines[index]
    const trimmed = line.trim()

    if (trimmed.length === 0) {
      index++
      continue
    }

    const placeholder = /^\u0000CODE(\d+)\u0000$/.exec(trimmed)
    if (placeholder) {
      html.push(codeBlocks[Number(placeholder[1])] ?? '')
      index++
      continue
    }

    const heading = /^(#{1,6})\s+(.*)$/.exec(trimmed)
    if (heading) {
      const level = heading[1].length
      html.push(`<h${level}>${renderInline(heading[2].replace(/\s+#+\s*$/, ''))}</h${level}>`)
      index++
      continue
    }

    if (/^(-{3,}|\*{3,}|_{3,})$/.test(trimmed)) {
      html.push('<hr />')
      index++
      continue
    }

    // 表格
    if (trimmed.includes('|') && index + 1 < lines.length && isTableSeparator(lines[index + 1])) {
      const header = splitTableRow(line)
      index += 2
      const rows: string[][] = []
      while (index < lines.length && lines[index].trim().length > 0 && lines[index].includes('|')) {
        rows.push(splitTableRow(lines[index]))
        index++
      }
      const headHtml = header.map((cell) => `<th>${renderInline(cell)}</th>`).join('')
      const bodyHtml = rows
        .map((row) => `<tr>${header.map((_, i) => `<td>${renderInline(row[i] ?? '')}</td>`).join('')}</tr>`)
        .join('')
      html.push(`<div class="md-table-wrap"><table><thead><tr>${headHtml}</tr></thead><tbody>${bodyHtml}</tbody></table></div>`)
      continue
    }

    // 引用块
    if (/^>\s?/.test(trimmed)) {
      const quoteLines: string[] = []
      while (index < lines.length && /^\s*>\s?/.test(lines[index])) {
        quoteLines.push(lines[index].replace(/^\s*>\s?/, ''))
        index++
      }
      html.push(`<blockquote>${quoteLines.map((item) => renderInline(item)).join('<br />')}</blockquote>`)
      continue
    }

    // 列表
    const listMatch = /^(\s*)([-*+]|\d+\.)\s+(.*)$/.exec(line)
    if (listMatch) {
      const ordered = /\d+\./.test(listMatch[2])
      const tag = ordered ? 'ol' : 'ul'
      const items: string[] = []
      while (index < lines.length) {
        const itemMatch = /^(\s*)([-*+]|\d+\.)\s+(.*)$/.exec(lines[index])
        if (!itemMatch) break
        const isOrderedItem = /\d+\./.test(itemMatch[2])
        if (isOrderedItem !== ordered) break
        let itemText = itemMatch[3]
        let checkbox = ''
        const task = /^\[([ xX])\]\s+(.*)$/.exec(itemText)
        if (task) {
          checkbox = task[1].toLowerCase() === 'x' ? '☑ ' : '☐ '
          itemText = task[2]
        }
        items.push(`<li${checkbox ? ' class="md-task"' : ''}>${checkbox}${renderInline(itemText)}</li>`)
        index++
      }
      html.push(`<${tag}>${items.join('')}</${tag}>`)
      continue
    }

    // 普通段落：连续文本行合并为一个段落，保留换行
    const paragraphLines: string[] = []
    while (index < lines.length && lines[index].trim().length > 0) {
      const current = lines[index]
      if (paragraphLines.length > 0 && isSpecialStart(current)) break
      const currentPlaceholder = /^\u0000CODE(\d+)\u0000$/.exec(current.trim())
      if (currentPlaceholder) break
      paragraphLines.push(current)
      index++
    }
    if (paragraphLines.length > 0) {
      html.push(`<p>${paragraphLines.map((item) => renderInline(item.trim())).join('<br />')}</p>`)
    }
  }

  return html.join('')
}
