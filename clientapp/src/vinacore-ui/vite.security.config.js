/**
 * Reusable high-speed Vite production hardening & mangling preset for VinaCore SPAs.
 * Compatible with Vite 8 (Oxc/Rolldown) and Vite 5–7 (esbuild/Rollup).
 * Eliminates sourcemaps, strips debugger/comments via minification, and scrambles
 * chunk/entry/asset filenames into opaque hashes with ZERO runtime FPS drag.
 */
export function createVinaSecureViteConfig(overrides = {}) {
  const buildOverrides = overrides.build || {};
  const rollupOverrides = buildOverrides.rollupOptions || {};
  const outputOverrides = rollupOverrides.output || {};

  return {
    ...overrides,
    define: {
      'process.env.NODE_ENV': '"production"',
      ...(overrides.define || {})
    },
    build: {
      sourcemap: false,
      minify: true,
      cssCodeSplit: true,
      reportCompressedSize: false,
      chunkSizeWarningLimit: 900,
      ...buildOverrides,
      rollupOptions: {
        ...rollupOverrides,
        output: {
          entryFileNames: 'assets/[hash].js',
          chunkFileNames: 'assets/[hash].js',
          assetFileNames: 'assets/[hash][extname]',
          ...outputOverrides
        }
      }
    }
  };
}

export const vinaSecureBuildOptions = createVinaSecureViteConfig().build;
