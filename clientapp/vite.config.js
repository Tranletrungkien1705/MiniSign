import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// SPA build ra tháº³ng ../wwwroot Ä‘á»ƒ ASP.NET serve tÄ©nh. emptyOutDir=false Ä‘á»ƒ giá»¯ file khĂ¡c trong wwwroot.
export default defineConfig({
  plugins: [react()],
  base: '/',
  build: {
    sourcemap: false,
    outDir: '../wwwroot',
    emptyOutDir: false,
    assetsDir: 'assets',
    rollupOptions: {
      output: {
        manualChunks(id) {
          if (id.includes('node_modules')) return 'vendor'
          if (id.includes('vinacore-ui') || id.includes('@vinacore/ui-kit')) return 'vinacore-ui'
          return undefined
        }
      }
    }
  },
  server: {
    proxy: { '/api': 'http://localhost:5080' }
  }
})
