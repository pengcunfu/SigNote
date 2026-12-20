import { encodePathSegments, isImageUrl, resolveRelative } from '@/utils/path'

/**
 * Markdown 中的图片地址 → WebView 可加载的地址。
 * 相对路径经宿主 files.local 虚拟主机读取工作区内的文件；网络 / data 地址原样返回。
 */
export function makeImageResolver(workspaceId: string, docPath: string): (src: string) => string {
  return (src: string) => {
    if (!src) return ''
    if (isImageUrl(src)) return src
    const rel = resolveRelative(docPath, src)
    if (!rel) return src
    return `https://files.local/get?workspaceId=${encodeURIComponent(workspaceId)}&path=${encodePathSegments(rel)}`
  }
}
