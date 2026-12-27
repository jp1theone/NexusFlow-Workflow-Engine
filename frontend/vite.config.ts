import { fileURLToPath, URL } from 'node:url'
import vue from '@vitejs/plugin-vue'
import { defineConfig } from 'vitest/config'

export default defineConfig({
  plugins: [vue()],
  server: {
    proxy: { '/api': { target: process.env.NEXUSFLOW_API_URL || 'http://localhost:5048', changeOrigin: true } },
  },
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
      '@contracts': fileURLToPath(new URL('../contracts', import.meta.url)),
    },
  },
  test: {
    environment: 'jsdom',
    pool: 'threads',
    clearMocks: true,
  },
})
