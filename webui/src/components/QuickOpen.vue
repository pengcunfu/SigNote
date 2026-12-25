<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useTabsStore } from '@/stores/tabs'
import { useUiStore } from '@/stores/ui'
import { useWorkspaceStore } from '@/stores/workspace'
import { fuzzyMatch } from '@/utils/fuzzy'
import { basename, dirname, stripExtension } from '@/utils/path'

const ui = useUiStore()
const workspace = useWorkspaceStore()
const tabs = useTabsStore()

const query = ref('')
const selected = ref(0)
const inputEl = ref<HTMLInputElement | null>(null)
const listEl = ref<HTMLDivElement | null>(null)

interface Candidate {
  path: string
  name: string
  dir: string
  score: number
  positions: number[]
}

const candidates = computed<Candidate[]>(() => {
  const q = query.value.trim()
  const result: Candidate[] = []
  for (const path of workspace.allFiles) {
    const name = stripExtension(basename(path))
    const match = q ? fuzzyMatch(q, name) ?? fuzzyMatch(q, path) : { score: 0, positions: [] }
    if (!match) continue
    const positions = q ? fuzzyMatch(q, name)?.positions ?? [] : []
    result.push({ path, name, dir: dirname(path), score: match.score, positions })
  }
  result.sort((a, b) => b.score - a.score || a.path.localeCompare(b.path))
  return result.slice(0, 60)
})

watch(
  () => query.value,
  () => {
    selected.value = 0
  },
)

watch(
  () => selected.value,
  async () => {
    await nextTick()
    listEl.value?.querySelector('.quick-item.selected')?.scrollIntoView({ block: 'nearest' })
  },
)

function nameParts(candidate: Candidate): { ch: string; hit: boolean }[] {
  const hits = new Set(candidate.positions)
  return [...candidate.name].map((ch, i) => ({ ch, hit: hits.has(i) }))
}

function move(delta: number): void {
  const count = candidates.value.length
  if (count === 0) return
  selected.value = (selected.value + delta + count) % count
}

function choose(index?: number): void {
  const item = candidates.value[index ?? selected.value]
  if (!item) return
  ui.quickOpenVisible = false
  void tabs.openFile(item.path, { workspaceId: workspace.activeId ?? undefined })
}

function close(): void {
  ui.quickOpenVisible = false
}

onMounted(async () => {
  await nextTick()
  inputEl.value?.focus()
  if (workspace.allFiles.length === 0) void workspace.loadAllFiles()
})
</script>

<template>
  <div class="quick-overlay" @mousedown.self="close">
    <div class="quick-panel" @keydown.esc.stop="close">
      <input
        ref="inputEl"
        v-model="query"
        class="quick-input"
        placeholder="按文件名搜索并打开笔记…"
        spellcheck="false"
        @keydown.down.prevent="move(1)"
        @keydown.up.prevent="move(-1)"
        @keydown.enter.prevent="choose()"
        @keydown.tab.prevent="move($event.shiftKey ? -1 : 1)"
      />
      <div ref="listEl" class="quick-list">
        <div v-if="candidates.length === 0" class="quick-empty">
          {{ workspace.allFiles.length === 0 ? '当前工作区中没有笔记' : '没有匹配的笔记' }}
        </div>
        <button
          v-for="(item, index) in candidates"
          :key="item.path"
          class="quick-item"
          :class="{ selected: index === selected }"
          @mouseenter="selected = index"
          @click="choose(index)"
        >
          <span class="quick-name ellipsis">
            <template v-for="(part, i) in nameParts(item)" :key="i">
              <strong v-if="part.hit" class="hit">{{ part.ch }}</strong>
              <template v-else>{{ part.ch }}</template>
            </template>
          </span>
          <span v-if="item.dir" class="quick-dir ellipsis">{{ item.dir }}</span>
        </button>
      </div>
      <div class="quick-footer">
        <span><span class="kbd">↑↓</span> 选择</span>
        <span><span class="kbd">Enter</span> 打开</span>
        <span><span class="kbd">Esc</span> 关闭</span>
      </div>
    </div>
  </div>
</template>

<style scoped>
.quick-overlay {
  position: fixed;
  inset: 0;
  background: var(--bg-overlay);
  display: flex;
  justify-content: center;
  align-items: flex-start;
  padding-top: 12vh;
  z-index: 1300;
}
.quick-panel {
  width: 560px;
  max-width: calc(100vw - 48px);
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 12px;
  box-shadow: var(--shadow);
  overflow: hidden;
  display: flex;
  flex-direction: column;
}
.quick-input {
  height: 44px;
  padding: 0 16px;
  border: none;
  border-bottom: 1px solid var(--border);
  border-radius: 0;
  font-size: 15px;
  background: transparent;
}
.quick-input:focus {
  box-shadow: none;
  border-color: var(--border);
}
.quick-list {
  max-height: 46vh;
  overflow-y: auto;
  padding: 6px;
}
.quick-empty {
  padding: 22px;
  text-align: center;
  color: var(--text-faint);
}
.quick-item {
  display: flex;
  align-items: baseline;
  gap: 10px;
  width: 100%;
  padding: 7px 10px;
  border-radius: 6px;
  text-align: left;
  font-size: 13.5px;
}
.quick-item.selected {
  background: var(--bg-selected);
}
.quick-name {
  color: var(--text-strong);
  flex: none;
  max-width: 70%;
}
.quick-name .hit {
  color: var(--accent);
  font-weight: 700;
}
.quick-dir {
  color: var(--text-faint);
  font-size: 12px;
  flex: 1;
  min-width: 0;
}
.quick-footer {
  display: flex;
  gap: 16px;
  padding: 8px 14px;
  border-top: 1px solid var(--border);
  font-size: 11.5px;
  color: var(--text-faint);
}
</style>
