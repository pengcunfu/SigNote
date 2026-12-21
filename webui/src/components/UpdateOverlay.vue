<script setup lang="ts">
import { computed } from 'vue'
import { useUpdateStore } from '@/stores/update'

const update = useUpdateStore()

const title = computed(() => {
  if (update.stage === 'installing') return '正在安装更新'
  return update.availableVersion ? `正在下载更新 v${update.availableVersion}` : '正在下载更新'
})

const detail = computed(() => {
  if (update.stage === 'installing') return '应用即将自动重启，请稍候…'
  return `${update.progress}%`
})
</script>

<template>
  <div v-if="update.installing" class="update-overlay">
    <div class="update-card">
      <div class="update-title">{{ title }}</div>
      <div class="update-bar">
        <div
          class="update-bar-fill"
          :class="{ indeterminate: update.stage === 'installing' }"
          :style="update.stage === 'downloading' ? { width: `${update.progress}%` } : undefined"
        />
      </div>
      <div class="update-detail">{{ detail }}</div>
    </div>
  </div>
</template>

<style scoped>
.update-overlay {
  position: fixed;
  inset: 0;
  background: var(--bg-overlay);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 1900;
}
.update-card {
  width: 340px;
  max-width: calc(100vw - 48px);
  padding: 20px 22px 18px;
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 10px;
  box-shadow: var(--shadow);
  user-select: none;
}
.update-title {
  font-size: 14px;
  font-weight: 600;
  color: var(--text-strong);
}
.update-bar {
  margin-top: 14px;
  height: 6px;
  border-radius: 3px;
  background: var(--bg-hover);
  overflow: hidden;
}
.update-bar-fill {
  height: 100%;
  border-radius: 3px;
  background: var(--accent);
  transition: width 0.15s ease;
}
.update-bar-fill.indeterminate {
  width: 40%;
  animation: update-indeterminate 1.1s ease-in-out infinite;
}
.update-detail {
  margin-top: 8px;
  font-size: 12px;
  color: var(--text-muted);
}
@keyframes update-indeterminate {
  0% {
    transform: translateX(-100%);
  }
  100% {
    transform: translateX(250%);
  }
}
</style>
