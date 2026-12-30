import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

// https://vite.dev/config/
export default defineConfig(({ isSsrBuild }) => ({
  plugins: [react(), tailwindcss()],
  appType: 'mpa',                          // an unknown address is a 404, not the front page
  build: { copyPublicDir: !isSsrBuild },   // the second build is only for prerender.mjs
}))
