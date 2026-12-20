/**
 * 快速打开的模糊匹配：按顺序匹配字符（子序列），返回得分与命中位置；不匹配返回 null。
 * 连续命中、词首命中得分更高，路径越短排序越靠前。
 */
export interface FuzzyMatch {
  score: number
  positions: number[]
}

export function fuzzyMatch(query: string, target: string): FuzzyMatch | null {
  if (!query) return { score: 0, positions: [] }
  const q = query.toLowerCase()
  const t = target.toLowerCase()
  const positions: number[] = []
  let score = 0
  let ti = 0
  let lastHit = -2
  for (let qi = 0; qi < q.length; qi++) {
    const ch = q[qi]
    let found = -1
    for (; ti < t.length; ti++) {
      if (t[ti] === ch) {
        found = ti
        break
      }
    }
    if (found < 0) return null
    positions.push(found)
    if (found === lastHit + 1) score += 6
    else score += 1
    if (found === 0 || '/_- .'.includes(t[found - 1])) score += 4
    lastHit = found
    ti = found + 1
  }
  score -= Math.min(6, Math.floor(target.length / 20))
  return { score, positions }
}
