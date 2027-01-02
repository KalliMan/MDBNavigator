import { defineConfig } from 'vitest/config'

// Unit tests cover pure functions only, so they run in Node without the app's Vite plugins or a browser DOM.
export default defineConfig({
  test: {
    include: ['src/**/*.test.ts'],
    environment: 'node',
    // Vitest gives an empty text for an imported stylesheet. rowColors.test.ts reads the color tokens from index.css,
    // so that one file comes through as it is.
    css: { include: [/src\/index\.css/] },
  },
})
