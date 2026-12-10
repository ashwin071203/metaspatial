import { defineConfig } from 'vitest/config'
import react from '@vitejs/plugin-react'
import { fileURLToPath, URL } from 'node:url'

// 'vite' talks to the API on :5080; --mode demo to a demo-seeded API on :5081 (E2E); --mode fresh to an empty throwaway API on :5082 (first-run E2E).
export default defineConfig(({ mode }) => {
const apiTarget = process.env.METASPATIAL_API_URL ?? ({ demo: 'http://localhost:5081', fresh: 'http://localhost:5082' } as Record<string, string>)[mode] ?? 'http://localhost:5080'
return {
  plugins: [react()],
  resolve: { alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) } },
  server: {
    port: 5173,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: false, ws: true },
      '/health': { target: apiTarget },
    },
  },
  build: { target: 'es2022', sourcemap: true, chunkSizeWarningLimit: 1200 },
  test: { include: ['src/**/*.test.{ts,tsx}'], environment: 'jsdom', globals: true, setupFiles: ['./src/test/setup.ts'], css: false },
}
})
