import { fileURLToPath, URL } from 'node:url'
import vue from '@vitejs/plugin-vue'
import { defineConfig } from 'vite'

export default defineConfig({
  // 宿主把 dist 映射到 https://signote.local/，用相对路径保证资源在虚拟主机下可加载
  base: './',
  plugins: [vue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  build: {
    target: 'es2022',
    outDir: 'dist',
    emptyOutDir: true,
    chunkSizeWarningLimit: 8000,
  },
  server: {
    // 不常用端口，避免与常见开发服务冲突（make run 通过 --port 传入同一个值）
    port: 47321,
    strictPort: true,
  },
})
