<script setup lang="ts">
import { nextTick, ref, watch } from 'vue'
import { useUiStore } from '@/stores/ui'

const ui = useUiStore()
const inputValue = ref('')
const inputEl = ref<HTMLInputElement | null>(null)

watch(
  () => ui.dialog,
  async (dialog) => {
    if (!dialog) return
    inputValue.value = dialog.value ?? ''
    if (dialog.kind === 'prompt') {
      await nextTick()
      inputEl.value?.focus()
      inputEl.value?.select()
    }
  },
)

function confirm(): void {
  const dialog = ui.dialog
  if (!dialog) return
  if (dialog.kind === 'prompt') {
    const value = inputValue.value.trim()
    if (!value) return
    ui.closeDialog(value)
  } else if (dialog.kind === 'confirm') {
    ui.closeDialog(true)
  } else {
    ui.closeDialog(null)
  }
}

function cancel(): void {
  const dialog = ui.dialog
  if (!dialog) return
  ui.closeDialog(dialog.kind === 'confirm' ? false : null)
}
</script>

<template>
  <div v-if="ui.dialog" class="dialog-overlay" @mousedown.self="cancel">
    <div class="dialog" role="dialog" @keydown.esc.stop="cancel">
      <div class="dialog-title">{{ ui.dialog.title }}</div>
      <div v-if="ui.dialog.message" class="dialog-message">{{ ui.dialog.message }}</div>
      <input
        v-if="ui.dialog.kind === 'prompt'"
        ref="inputEl"
        v-model="inputValue"
        class="dialog-input"
        :placeholder="ui.dialog.placeholder"
        spellcheck="false"
        @keydown.enter.prevent="confirm"
      />
      <div class="dialog-actions">
        <button v-if="ui.dialog.kind !== 'alert'" class="btn" @click="cancel">
          {{ ui.dialog.cancelText ?? '取消' }}
        </button>
        <button
          class="btn"
          :class="ui.dialog.danger ? 'danger' : 'primary'"
          :disabled="ui.dialog.kind === 'prompt' && !inputValue.trim()"
          @click="confirm"
        >
          {{ ui.dialog.confirmText ?? '确定' }}
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.dialog-overlay {
  position: fixed;
  inset: 0;
  background: var(--bg-overlay);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 1500;
}
.dialog {
  width: 400px;
  max-width: calc(100vw - 48px);
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 10px;
  box-shadow: var(--shadow);
  padding: 20px 22px 18px;
  user-select: none;
}
.dialog-title {
  font-size: 15px;
  font-weight: 600;
  color: var(--text-strong);
}
.dialog-message {
  margin-top: 8px;
  color: var(--text-muted);
  line-height: 1.6;
  word-break: break-word;
  white-space: pre-wrap;
}
.dialog-input {
  margin-top: 14px;
  width: 100%;
  height: 32px;
  padding: 0 10px;
}
.dialog-actions {
  margin-top: 18px;
  display: flex;
  justify-content: flex-end;
  gap: 8px;
}
</style>
