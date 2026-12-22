<script setup lang="ts">
import { nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useUiStore, type ContextMenuItem } from '@/stores/ui'

const ui = useUiStore()
const menuEl = ref<HTMLElement | null>(null)
const position = ref({ left: 0, top: 0 })

watch(
  () => ui.contextMenu,
  async (menu) => {
    if (!menu) return
    position.value = { left: menu.x, top: menu.y }
    await nextTick()
    const el = menuEl.value
    if (!el) return
    const rect = el.getBoundingClientRect()
    let left = menu.x
    let top = menu.y
    if (left + rect.width > window.innerWidth - 8) left = Math.max(8, window.innerWidth - rect.width - 8)
    if (top + rect.height > window.innerHeight - 8) top = Math.max(8, window.innerHeight - rect.height - 8)
    position.value = { left, top }
  },
)

function onClickOutside(): void {
  if (ui.contextMenu) ui.closeContextMenu()
}

function onGlobalKey(event: KeyboardEvent): void {
  if (event.key === 'Escape' && ui.contextMenu) {
    event.stopPropagation()
    ui.closeContextMenu()
  }
}

onMounted(() => window.addEventListener('keydown', onGlobalKey, true))
onBeforeUnmount(() => window.removeEventListener('keydown', onGlobalKey, true))

function runItem(item: ContextMenuItem): void {
  if (item.disabled || item.separator) return
  ui.closeContextMenu()
  item.action?.()
}
</script>

<template>
  <div v-if="ui.contextMenu" class="ctx-layer" @mousedown.self="onClickOutside" @contextmenu.prevent="onClickOutside">
    <div ref="menuEl" class="ctx-menu" :style="{ left: position.left + 'px', top: position.top + 'px' }">
      <template v-for="(item, index) in ui.contextMenu.items" :key="index">
        <div v-if="item.separator" class="ctx-sep" />
        <button
          v-else
          class="ctx-item"
          :class="{ danger: item.danger, disabled: item.disabled }"
          @mousedown.prevent
          @click="runItem(item)"
        >
          <span class="ctx-label">{{ item.label }}</span>
          <span v-if="item.shortcut" class="ctx-shortcut">{{ item.shortcut }}</span>
        </button>
      </template>
    </div>
  </div>
</template>

<style scoped>
.ctx-layer {
  position: fixed;
  inset: 0;
  z-index: 1400;
}
.ctx-menu {
  position: fixed;
  min-width: 190px;
  padding: 5px;
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 8px;
  box-shadow: var(--shadow);
}
.ctx-item {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 24px;
  width: 100%;
  padding: 6px 10px;
  border-radius: 5px;
  text-align: left;
  font-size: 13px;
  color: var(--text);
}
.ctx-item:hover {
  background: var(--bg-hover);
}
.ctx-item.danger {
  color: var(--danger);
}
.ctx-item.disabled {
  opacity: 0.45;
  pointer-events: none;
}
.ctx-shortcut {
  color: var(--text-faint);
  font-size: 12px;
}
.ctx-sep {
  height: 1px;
  margin: 5px 6px;
  background: var(--border);
}
</style>
