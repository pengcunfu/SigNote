/** 正斜杠相对路径工具（与宿主 Core 层的路径约定一致）。 */

export function basename(path: string): string {
  const index = path.lastIndexOf('/')
  return index < 0 ? path : path.slice(index + 1)
}

export function dirname(path: string): string {
  const index = path.lastIndexOf('/')
  return index < 0 ? '' : path.slice(0, index)
}

export function stripExtension(name: string): string {
  const index = name.lastIndexOf('.')
  return index <= 0 ? name : name.slice(0, index)
}

export function extension(name: string): string {
  const index = name.lastIndexOf('.')
  return index <= 0 ? '' : name.slice(index).toLowerCase()
}

/** 规范化相对路径：处理 ./ 与 ../，越出工作区根目录时返回 null。 */
export function normalizeRelative(path: string): string | null {
  const parts: string[] = []
  for (const segment of path.replace(/\\/g, '/').split('/')) {
    if (!segment || segment === '.') continue
    if (segment === '..') {
      if (parts.length === 0) return null
      parts.pop()
    } else {
      parts.push(segment)
    }
  }
  return parts.join('/')
}

/** 相对当前文档所在目录解析链接 / 图片路径，返回相对工作区根目录的路径。 */
export function resolveRelative(docPath: string, href: string): string | null {
  let target = href
  try {
    target = decodeURIComponent(href)
  } catch {
    // 保留原始值
  }
  target = target.split('#')[0].split('?')[0]
  if (!target) return null
  if (target.startsWith('/')) return normalizeRelative(target.slice(1))
  const base = dirname(docPath)
  return normalizeRelative(base ? `${base}/${target}` : target)
}

export function isExternalUrl(url: string): boolean {
  return /^(https?:|mailto:|tel:)/i.test(url)
}

export function isImageUrl(url: string): boolean {
  return /^(https?:|data:|blob:)/i.test(url)
}

export function isMarkdownPath(path: string): boolean {
  return /\.(md|markdown|mdown|mkd|mkdn|txt)$/i.test(path)
}

/** 把相对路径编码成 files.local 查询参数用的形式。 */
export function encodePathSegments(path: string): string {
  return path.split('/').map(encodeURIComponent).join('/')
}
