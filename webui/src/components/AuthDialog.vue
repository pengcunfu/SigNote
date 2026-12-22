<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { useSyncStore } from '@/stores/sync'
import { useUiStore } from '@/stores/ui'
import BrandLogo from './BrandLogo.vue'

const ui = useUiStore()
const sync = useSyncStore()

const mode = ref<'login' | 'register'>('login')
const username = ref('')
const password = ref('')
const confirmPassword = ref('')
const busy = ref(false)
const error = ref('')
const userInput = ref<HTMLInputElement | null>(null)

const configuredServer = computed(() => (sync.status.configuredServerUrl || '').trim())

function errorText(value: unknown): string {
  return value instanceof Error ? value.message : String(value)
}

async function focusFirst(): Promise<void> {
  await nextTick()
  userInput.value?.focus()
}

watch(
  () => ui.authVisible,
  (open) => {
    if (!open) return
    error.value = ''
    busy.value = false
    password.value = ''
    confirmPassword.value = ''
    mode.value = 'login'
    if (sync.status.username) username.value = sync.status.username
    void sync.refresh()
    void focusFirst()
  },
)

watch(mode, () => {
  error.value = ''
  confirmPassword.value = ''
})

function close(): void {
  if (busy.value) return
  ui.authVisible = false
}

function switchMode(next: 'login' | 'register'): void {
  if (busy.value || mode.value === next) return
  mode.value = next
}

async function submit(): Promise<void> {
  if (busy.value) return
  error.value = ''
  const server = configuredServer.value
  const user = username.value.trim()
  if (!server) {
    error.value = '未配置服务器地址，请在 .env 中设置 SIGNOTE_SYNC_SERVER_URL 后重启应用'
    return
  }
  if (!user) {
    error.value = '请输入用户名'
    userInput.value?.focus()
    return
  }
  if (!password.value) {
    error.value = '请输入密码'
    return
  }
  if (mode.value === 'register') {
    if (password.value.length < 6) {
      error.value = '密码长度需为 6 到 128 个字符'
      return
    }
    if (password.value !== confirmPassword.value) {
      error.value = '两次输入的密码不一致'
      return
    }
  }
  busy.value = true
  try {
    await sync.login(server, user, password.value, mode.value === 'register')
    password.value = ''
    confirmPassword.value = ''
    ui.authVisible = false
    if (mode.value === 'register') {
      ui.toast(sync.status.bound ? '注册成功，已自动开启云端备份' : '注册成功，已登录', 'success')
    } else {
      ui.toast(sync.status.bound ? '登录成功，已自动开启云端备份' : '登录成功', 'success')
    }
  } catch (err) {
    error.value = errorText(err)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div v-if="ui.authVisible" class="auth-overlay" @mousedown.self="close">
    <div class="auth-card" role="dialog" aria-label="登录" @keydown.esc.stop="close">
      <div class="auth-head">
        <BrandLogo :size="40" />
        <div class="auth-title">
          <h2>燧岚笔记</h2>
          <p>{{ mode === 'register' ? '注册账号，开启云端备份与多设备同步' : '登录账号，开启云端备份与多设备同步' }}</p>
        </div>
        <button class="icon-btn auth-close" title="关闭 (Esc)" @click="close">
          <svg width="11" height="11" viewBox="0 0 10 10"><path d="M1 1l8 8M9 1l-8 8" stroke="currentColor" stroke-width="1.4" /></svg>
        </button>
      </div>

      <div class="auth-tabs">
        <button :class="{ active: mode === 'login' }" :disabled="busy" @click="switchMode('login')">登录</button>
        <button :class="{ active: mode === 'register' }" :disabled="busy" @click="switchMode('register')">注册</button>
      </div>

      <form class="auth-form" @submit.prevent="submit">
        <div class="auth-server">
          <span class="auth-server-label">服务器</span>
          <span class="auth-server-value ellipsis" :class="{ missing: !configuredServer }" :title="configuredServer">
            {{ configuredServer || '未配置（请在 .env 中设置 SIGNOTE_SYNC_SERVER_URL）' }}
          </span>
        </div>
        <label class="auth-field">
          <span>用户名</span>
          <input
            ref="userInput"
            v-model="username"
            class="auth-input"
            placeholder="3-32 位字母、数字、下划线、短横线、点或 @"
            spellcheck="false"
            autocomplete="username"
          />
        </label>
        <label class="auth-field">
          <span>密码</span>
          <input
            v-model="password"
            class="auth-input"
            type="password"
            placeholder="至少 6 位"
            :autocomplete="mode === 'register' ? 'new-password' : 'current-password'"
          />
        </label>
        <label v-if="mode === 'register'" class="auth-field">
          <span>确认密码</span>
          <input
            v-model="confirmPassword"
            class="auth-input"
            type="password"
            placeholder="再次输入密码"
            autocomplete="new-password"
          />
        </label>

        <div v-if="error" class="auth-error">{{ error }}</div>

        <button class="btn primary auth-submit" type="submit" :disabled="busy">
          {{ busy ? (mode === 'register' ? '注册中…' : '登录中…') : (mode === 'register' ? '注册并登录' : '登录') }}
        </button>
      </form>

      <div class="auth-foot">
        {{ mode === 'register' ? '已有账号？' : '还没有账号？' }}
        <button class="link-btn" :disabled="busy" @click="switchMode(mode === 'register' ? 'login' : 'register')">
          {{ mode === 'register' ? '去登录' : '立即注册' }}
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.auth-overlay {
  position: fixed;
  inset: 0;
  background: var(--bg-overlay);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 1460;
}
.auth-card {
  width: 400px;
  max-width: calc(100vw - 48px);
  background: var(--bg-elevated);
  border: 1px solid var(--border-strong);
  border-radius: 12px;
  box-shadow: var(--shadow);
  padding: 20px 24px 18px;
}
.auth-head {
  display: flex;
  align-items: center;
  gap: 12px;
  position: relative;
}
.auth-title {
  min-width: 0;
  flex: 1;
}
.auth-title h2 {
  margin: 0;
  font-size: 16px;
  font-weight: 700;
  color: var(--text-strong);
}
.auth-title p {
  margin: 3px 0 0;
  font-size: 12px;
  color: var(--text-muted);
}
.auth-close {
  position: absolute;
  top: -4px;
  right: -8px;
}
.auth-tabs {
  display: flex;
  gap: 4px;
  margin-top: 18px;
  padding: 3px;
  border-radius: 8px;
  background: var(--bg-hover);
}
.auth-tabs button {
  flex: 1;
  height: 28px;
  border-radius: 6px;
  font-size: 13px;
  color: var(--text-muted);
}
.auth-tabs button.active {
  background: var(--bg-elevated);
  color: var(--text-strong);
  font-weight: 600;
  box-shadow: var(--shadow-sm);
}
.auth-form {
  display: flex;
  flex-direction: column;
  gap: 12px;
  margin-top: 16px;
}
.auth-server {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 7px 10px;
  border-radius: var(--radius-sm);
  background: var(--bg-hover);
  font-size: 12.5px;
}
.auth-server-label {
  flex: none;
  color: var(--text-muted);
}
.auth-server-value {
  min-width: 0;
  color: var(--text);
}
.auth-server-value.missing {
  color: var(--danger);
}
.auth-field {
  display: flex;
  flex-direction: column;
  gap: 5px;
  font-size: 12.5px;
  color: var(--text-muted);
}
.auth-input {
  height: 34px;
  padding: 0 10px;
  font-size: 13px;
}
.auth-error {
  font-size: 12.5px;
  color: var(--danger);
  line-height: 1.5;
  word-break: break-word;
}
.auth-submit {
  height: 34px;
  margin-top: 2px;
}
.auth-foot {
  margin-top: 14px;
  text-align: center;
  font-size: 12.5px;
  color: var(--text-faint);
}
.link-btn {
  color: var(--accent);
  font-size: 12.5px;
  padding: 0 2px;
}
.link-btn:hover {
  text-decoration: underline;
}
</style>
