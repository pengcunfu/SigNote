<script setup lang="ts">
import { ref } from 'vue'
import type { FindStatus } from '@/editor/controller'

const props = defineProps<{
  query: string
  caseSensitive: boolean
  status: FindStatus
}>()

const emit = defineEmits<{
  'update:query': [value: string]
  'update:caseSensitive': [value: boolean]
  next: []
  prev: []
  replace: [text: string]
  replaceAll: [text: string]
  close: []
}>()

const inputEl = ref<HTMLInputElement | null>(null)
const replaceEl = ref<HTMLInputElement | null>(null)
const replaceVisible = ref(false)

function focusInput(): void {
  inputEl.value?.focus()
  inputEl.value?.select()
}

function onInput(event: Event): void {
  emit('update:query', (event.target as HTMLInputElement).value)
}

function onKeydown(event: KeyboardEvent): void {
  if (event.key === 'Enter') {
    event.preventDefault()
    if (event.shiftKey) emit('prev')
    else emit('next')
  } else if (event.key === 'Escape') {
    event.preventDefault()
    emit('close')
  }
}

function onReplaceKeydown(event: KeyboardEvent): void {
  if (event.key === 'Enter') {
    event.preventDefault()
    emit('replace', (event.target as HTMLInputElement).value)
  } else if (event.key === 'Escape') {
    event.preventDefault()
    emit('close')
  }
}

defineExpose({ focusInput, replaceVisible })
void props
</script>

<template>
  <div class="find-bar" @mousedown.stop>
    <div class="find-row">
      <input
        ref="inputEl"
        class="find-input"
        :value="query"
        placeholder="查找"
        spellcheck="false"
        @input="onInput"
        @keydown="onKeydown"
      />
      <span class="find-count" :class="{ none: query && status.total === 0 }">
        {{ query ? (status.total === 0 ? '无结果' : `${status.current} / ${status.total}`) : '' }}
      </span>
      <button
        class="icon-btn small"
        :class="{ active: caseSensitive }"
        title="区分大小写"
        @click="emit('update:caseSensitive', !caseSensitive)"
      >
        Aa
      </button>
      <button class="icon-btn small" title="上一个 (Shift+Enter)" :disabled="status.total === 0" @click="emit('prev')">
        <svg width="12" height="12" viewBox="0 0 12 12"><path d="M2 8l4-4 4 4" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" /></svg>
      </button>
      <button class="icon-btn small" title="下一个 (Enter)" :disabled="status.total === 0" @click="emit('next')">
        <svg width="12" height="12" viewBox="0 0 12 12"><path d="M2 4l4 4 4-4" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" /></svg>
      </button>
      <button
        class="icon-btn small"
        :class="{ active: replaceVisible }"
        title="替换"
        @click="replaceVisible = !replaceVisible"
      >
        <svg width="13" height="13" viewBox="0 0 16 16">
          <path d="M2 5h9l-2.2-2.2M14 11H5l2.2 2.2" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>
      <button class="icon-btn small" title="关闭 (Esc)" @click="emit('close')">
        <svg width="11" height="11" viewBox="0 0 10 10"><path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.4" /></svg>
      </button>
    </div>
    <div v-if="replaceVisible" class="find-row replace-row">
      <input
        ref="replaceEl"
        class="find-input"
        placeholder="替换为"
        spellcheck="false"
        @keydown="onReplaceKeydown"
      />
      <button class="find-btn" :disabled="status.total === 0" @click="emit('replace', replaceEl?.value ?? '')">替换</button>
      <button class="find-btn" :disabled="status.total === 0" @click="emit('replaceAll', replaceEl?.value ?? '')">全部替换</button>
    </div>
  </div>
</template>

<style scoped>
.find-bar {
  position: absolute;
  top: 10px;
  right: 22px;
  width: 420px;
  max-width: calc(100% - 44px);
  padding: 6px 8px;
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 8px;
  box-shadow: var(--shadow-sm);
  z-index: 30;
  user-select: none;
}
.find-row {
  display: flex;
  align-items: center;
  gap: 4px;
}
.replace-row {
  margin-top: 6px;
  padding-top: 6px;
  border-top: 1px solid var(--border);
}
.find-input {
  flex: 1;
  min-width: 0;
  height: 26px;
  padding: 0 8px;
  font-size: 13px;
}
.find-count {
  min-width: 58px;
  text-align: center;
  font-size: 12px;
  color: var(--text-muted);
  white-space: nowrap;
}
.find-count.none {
  color: var(--danger);
}
.icon-btn.small {
  width: 24px;
  height: 24px;
  font-size: 11px;
  font-weight: 600;
}
.icon-btn:disabled {
  opacity: 0.35;
  pointer-events: none;
}
.find-btn {
  height: 26px;
  padding: 0 10px;
  border-radius: var(--radius-sm);
  border: 1px solid var(--border-strong);
  background: var(--bg-elevated);
  font-size: 12px;
  white-space: nowrap;
}
.find-btn:hover {
  background: var(--bg-hover);
}
.find-btn:disabled {
  opacity: 0.4;
  pointer-events: none;
}
</style>
