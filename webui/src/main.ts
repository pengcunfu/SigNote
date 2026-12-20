import { createApp } from 'vue'
import { createPinia } from 'pinia'
import '@milkdown/kit/prose/view/style/prosemirror.css'
import '@milkdown/kit/prose/tables/style/tables.css'
import './styles/tokens.css'
import './styles/base.css'
import './styles/markdown.css'
import App from './App.vue'
import { rpc } from './bridge/rpc'

const app = createApp(App)
app.use(createPinia())

app.config.errorHandler = (error, _instance, info) => {
  const normalized = error instanceof Error ? error : new Error(String(error))
  void rpc
    .invoke('log.error', {
      message: normalized.message,
      stack: normalized.stack,
      source: `vue:${info}`,
    })
    .catch(() => {})
}

window.addEventListener('error', (event) => {
  void rpc
    .invoke('log.error', {
      message: event.message,
      stack: event.error instanceof Error ? event.error.stack : undefined,
      source: 'window.error',
    })
    .catch(() => {})
})

window.addEventListener('unhandledrejection', (event) => {
  const error = event.reason instanceof Error ? event.reason : new Error(String(event.reason))
  void rpc
    .invoke('log.error', { message: error.message, stack: error.stack, source: 'unhandledrejection' })
    .catch(() => {})
})

app.mount('#app')
