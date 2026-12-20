/** 字数 / 字符 / 行数统计（近似 Typora：中日韩字符逐字计数，其余按单词计数）。 */
export interface TextStats {
  words: number
  chars: number
  lines: number
}

export function computeStats(markdown: string): TextStats {
  const cjk = markdown.match(/[㐀-䶿一-鿿豈-﫿぀-ヿ가-힯]/g)
  const words = markdown.match(/[A-Za-z0-9_]+(?:['’-][A-Za-z0-9_]+)*/g)
  const chars = markdown.replace(/\s/g, '').length
  const lines = markdown.length === 0 ? 0 : markdown.split('\n').length
  return {
    words: (cjk?.length ?? 0) + (words?.length ?? 0),
    chars,
    lines,
  }
}
