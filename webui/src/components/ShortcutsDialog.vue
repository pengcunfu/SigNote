<script setup lang="ts">
import { nextTick, ref, watch } from 'vue'
import { useUiStore } from '@/stores/ui'

const ui = useUiStore()
const panelEl = ref<HTMLDivElement | null>(null)

interface ShortcutItem {
  label: string
  keys: string[]
}

interface ShortcutGroup {
  title: string
  items: ShortcutItem[]
}

const groups: ShortcutGroup[] = [
  {
    title: '文件',
    items: [
      { label: '新建笔记', keys: ['Ctrl+N'] },
      { label: '导入文件', keys: ['Ctrl+O'] },
      { label: '新建工作区', keys: ['Ctrl+Shift+N'] },
      { label: '导入文件夹', keys: ['Ctrl+Shift+O'] },
      { label: '保存', keys: ['Ctrl+S'] },
      { label: '关闭标签', keys: ['Ctrl+W'] },
      { label: '切换标签', keys: ['Ctrl+Tab'] },
      { label: '快速打开', keys: ['Ctrl+P'] },
    ],
  },
  {
    title: '编辑',
    items: [
      { label: '撤销', keys: ['Ctrl+Z'] },
      { label: '重做', keys: ['Ctrl+Shift+Z'] },
      { label: '查找替换', keys: ['Ctrl+F'] },
      { label: '文件夹搜索', keys: ['Ctrl+Shift+F'] },
    ],
  },
  {
    title: '格式',
    items: [
      { label: '加粗', keys: ['Ctrl+B'] },
      { label: '斜体', keys: ['Ctrl+I'] },
      { label: '行内代码', keys: ['Ctrl+E'] },
      { label: '删除线', keys: ['Ctrl+Shift+X'] },
      { label: '链接', keys: ['Ctrl+K'] },
    ],
  },
  {
    title: '段落',
    items: [
      { label: '标题 1~6 级', keys: ['Ctrl+1~6'] },
      { label: '正文', keys: ['Ctrl+0'] },
      { label: '引用', keys: ['Ctrl+Shift+Q'] },
      { label: '代码块', keys: ['Ctrl+Shift+K'] },
      { label: '无序列表', keys: ['Ctrl+Shift+8'] },
      { label: '有序列表', keys: ['Ctrl+Shift+9'] },
      { label: '表格', keys: ['Ctrl+T'] },
    ],
  },
  {
    title: '视图',
    items: [
      { label: '切换源码模式', keys: ['Ctrl+/'] },
      { label: '切换侧边栏', keys: ['Ctrl+Shift+L'] },
      { label: 'AI 助手', keys: ['Ctrl+`'] },
      { label: '增大字号', keys: ['Ctrl+='] },
      { label: '减小字号', keys: ['Ctrl+-'] },
      { label: '重置字号', keys: ['Ctrl+0'] },
    ],
  },
]

function close(): void {
  ui.shortcutsVisible = false
}

function splitKeys(combo: string): string[] {
  return combo.split('+')
}

watch(
  () => ui.shortcutsVisible,
  async (open) => {
    if (!open) return
    await nextTick()
    panelEl.value?.focus()
  },
)
</script>

<template>
  <div v-if="ui.shortcutsVisible" class="shortcuts-overlay" @mousedown.self="close">
    <div
      ref="panelEl"
      class="shortcuts-panel"
      role="dialog"
      aria-label="快捷键"
      tabindex="-1"
      @keydown.esc.stop="close"
    >
      <div class="shortcuts-header">
        <span class="shortcuts-title">快捷键</span>
        <button class="icon-btn" title="关闭 (Esc)" @click="close">
          <svg width="11" height="11" viewBox="0 0 10 10">
            <path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.4" />
          </svg>
        </button>
      </div>

      <div class="shortcuts-body">
        <section v-for="group in groups" :key="group.title" class="shortcut-group">
          <h3 class="group-title">{{ group.title }}</h3>
          <div class="group-grid">
            <div v-for="item in group.items" :key="item.label" class="shortcut-item">
              <span class="shortcut-label">{{ item.label }}</span>
              <span class="shortcut-keys">
                <template v-for="(combo, ci) in item.keys" :key="combo">
                  <span v-if="ci > 0" class="combo-sep">/</span>
                  <span class="combo">
                    <template v-for="(key, ki) in splitKeys(combo)" :key="ki">
                      <span v-if="ki > 0" class="key-plus">+</span>
                      <kbd class="key">{{ key }}</kbd>
                    </template>
                  </span>
                </template>
              </span>
            </div>
          </div>
        </section>

        <div class="shortcut-tip">
          提示：按住 Ctrl 点击编辑器中的链接，可打开外部链接或跳转到其他笔记。
        </div>
      </div>

      <div class="shortcuts-footer">
        <button class="btn primary" @click="close">知道了</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.shortcuts-overlay {
  position: fixed;
  inset: 0;
  background: var(--bg-overlay);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 1450;
}
.shortcuts-panel {
  width: 600px;
  max-width: calc(100vw - 48px);
  max-height: calc(100vh - 80px);
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 12px;
  box-shadow: var(--shadow);
  display: flex;
  flex-direction: column;
  overflow: hidden;
  outline: none;
}
.shortcuts-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 14px 16px 10px 20px;
}
.shortcuts-title {
  font-size: 15px;
  font-weight: 600;
  color: var(--text-strong);
}
.shortcuts-body {
  padding: 2px 20px 12px;
  overflow-y: auto;
}
.shortcut-group {
  margin-top: 12px;
}
.group-title {
  margin: 0 0 6px;
  font-size: 12px;
  font-weight: 600;
  color: var(--text-faint);
  letter-spacing: 0.04em;
}
.group-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  column-gap: 24px;
  row-gap: 2px;
}
.shortcut-item {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  min-height: 30px;
  padding: 0 2px;
  border-bottom: 1px solid var(--border);
}
.shortcut-label {
  font-size: 13px;
  color: var(--text);
  white-space: nowrap;
}
.shortcut-keys {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  flex: none;
}
.combo {
  display: inline-flex;
  align-items: center;
  gap: 3px;
}
.combo-sep {
  color: var(--text-faint);
  font-size: 12px;
  margin: 0 1px;
}
.key-plus {
  color: var(--text-faint);
  font-size: 11px;
}
.key {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-width: 20px;
  height: 20px;
  padding: 0 5px;
  font-family: var(--font-mono);
  font-size: 11px;
  line-height: 1;
  color: var(--text);
  background: var(--bg-code);
  border: 1px solid var(--border-strong);
  border-bottom-width: 2px;
  border-radius: 4px;
  white-space: nowrap;
}
.shortcut-tip {
  margin-top: 14px;
  padding: 8px 12px;
  border-radius: 6px;
  background: var(--accent-soft);
  font-size: 12.5px;
  line-height: 1.5;
  color: var(--text-muted);
}
.shortcuts-footer {
  display: flex;
  justify-content: flex-end;
  padding: 12px 20px;
  border-top: 1px solid var(--border);
}
</style>
