<script setup lang="ts">
import { useAppStore } from '@/stores/app'
import { useUiStore } from '@/stores/ui'

const app = useAppStore()
const ui = useUiStore()

function setFontSize(event: Event): void {
  const value = Number((event.target as HTMLInputElement).value)
  void app.updateSettings({ fontSize: value })
}

function setLineWidth(event: Event): void {
  const value = Number((event.target as HTMLInputElement).value)
  void app.updateSettings({ lineWidth: value })
}
</script>

<template>
  <div v-if="ui.settingsVisible" class="settings-overlay" @mousedown.self="ui.settingsVisible = false">
    <div class="settings-panel" @keydown.esc.stop="ui.settingsVisible = false">
      <div class="settings-header">
        <span class="settings-title">设置</span>
        <button class="icon-btn" title="关闭 (Esc)" @click="ui.settingsVisible = false">
          <svg width="11" height="11" viewBox="0 0 10 10"><path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.4" /></svg>
        </button>
      </div>

      <div class="settings-body">
        <div class="setting-group-title">外观</div>
        <div class="setting-row">
          <span class="setting-label">主题</span>
          <div class="segmented">
            <button :class="{ active: app.settings.theme === 'light' }" @click="app.updateSettings({ theme: 'light' })">浅色</button>
            <button :class="{ active: app.settings.theme === 'dark' }" @click="app.updateSettings({ theme: 'dark' })">深色</button>
          </div>
        </div>

        <div class="setting-group-title">编辑器</div>
        <div class="setting-row">
          <span class="setting-label">正文字号 <em>{{ app.settings.fontSize }} px</em></span>
          <input
            class="slider"
            type="range"
            min="12"
            max="28"
            step="1"
            :value="app.settings.fontSize"
            @input="setFontSize"
          />
        </div>
        <div class="setting-row">
          <span class="setting-label">正文最大宽度 <em>{{ app.settings.lineWidth }} px</em></span>
          <input
            class="slider"
            type="range"
            min="560"
            max="1200"
            step="20"
            :value="app.settings.lineWidth"
            @input="setLineWidth"
          />
        </div>
        <div class="setting-row">
          <span class="setting-label">自动保存 <em>停止输入约 1 秒后写入磁盘</em></span>
          <label class="switch">
            <input
              type="checkbox"
              :checked="app.settings.autoSave"
              @change="app.updateSettings({ autoSave: ($event.target as HTMLInputElement).checked })"
            />
            <span class="switch-track" />
          </label>
        </div>
        <div class="setting-row">
          <span class="setting-label">新打开笔记的默认模式</span>
          <div class="segmented">
            <button :class="{ active: app.settings.defaultMode === 'wysiwyg' }" @click="app.updateSettings({ defaultMode: 'wysiwyg' })">实时预览</button>
            <button :class="{ active: app.settings.defaultMode === 'source' }" @click="app.updateSettings({ defaultMode: 'source' })">源码模式</button>
          </div>
        </div>
      </div>

      <div class="settings-footer">
        <span v-if="app.info" class="settings-version">{{ app.info.name }} v{{ app.info.version }}</span>
        <button class="btn primary" @click="ui.settingsVisible = false">完成</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.settings-overlay {
  position: fixed;
  inset: 0;
  background: var(--bg-overlay);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 1450;
}
.settings-panel {
  width: 480px;
  max-width: calc(100vw - 48px);
  max-height: calc(100vh - 80px);
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 12px;
  box-shadow: var(--shadow);
  display: flex;
  flex-direction: column;
  overflow: hidden;
}
.settings-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 14px 16px 10px 20px;
}
.settings-title {
  font-size: 15px;
  font-weight: 600;
  color: var(--text-strong);
}
.settings-body {
  padding: 4px 20px 16px;
  overflow-y: auto;
}
.setting-group-title {
  margin: 12px 0 4px;
  font-size: 12px;
  font-weight: 600;
  color: var(--text-faint);
}
.setting-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  min-height: 40px;
  border-bottom: 1px solid var(--border);
}
.setting-row:last-child {
  border-bottom: none;
}
.setting-label {
  font-size: 13px;
  color: var(--text);
  display: flex;
  align-items: baseline;
  gap: 8px;
}
.setting-label em {
  font-style: normal;
  font-size: 11.5px;
  color: var(--text-faint);
}
.slider {
  width: 160px;
  accent-color: var(--accent);
}
.segmented {
  display: inline-flex;
  padding: 2px;
  border-radius: 7px;
  background: var(--bg-hover);
  flex: none;
}
.segmented button {
  padding: 4px 12px;
  border-radius: 5px;
  font-size: 12.5px;
  color: var(--text-muted);
}
.segmented button.active {
  background: var(--bg-elevated);
  color: var(--text-strong);
  box-shadow: var(--shadow-sm);
  font-weight: 600;
}
.switch {
  position: relative;
  display: inline-flex;
  flex: none;
  cursor: pointer;
}
.switch input {
  position: absolute;
  opacity: 0;
  width: 0;
  height: 0;
}
.switch-track {
  width: 36px;
  height: 20px;
  border-radius: 10px;
  background: var(--border-strong);
  position: relative;
  transition: background 0.15s ease;
}
.switch-track::after {
  content: '';
  position: absolute;
  left: 2px;
  top: 2px;
  width: 16px;
  height: 16px;
  border-radius: 50%;
  background: #fff;
  transition: transform 0.15s ease;
  box-shadow: 0 1px 2px rgba(0, 0, 0, 0.25);
}
.switch input:checked + .switch-track {
  background: var(--accent);
}
.switch input:checked + .switch-track::after {
  transform: translateX(16px);
}
.settings-footer {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 12px 20px;
  border-top: 1px solid var(--border);
}
.settings-version {
  font-size: 12px;
  color: var(--text-faint);
}
</style>
