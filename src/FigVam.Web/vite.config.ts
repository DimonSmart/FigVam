import { defineConfig, type Plugin } from 'vite';
import { icons } from 'lucide-react';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';

// Materialize the installed Lucide catalog at build time. The canvas does not
// depend on React or dynamically load remote icon data.
function lucideCatalog(): Plugin {
  const id = 'virtual:figvam-lucide';
  let cached: Record<string, string> | undefined;
  function getCatalog(): Record<string, string> {
      if (cached) return cached;
      const catalog: Record<string, string> = {};
      for (const Icon of Object.values(icons)) {
        const svg = renderToStaticMarkup(createElement(Icon, { width: '100%', height: '100%' }));
        const names = (/\bclass="([^"]+)"/.exec(svg)?.[1] ?? "").split(/\s+/);
        const name = names.find(value => /^lucide-[a-z0-9-]+$/.test(value) && value !== "lucide-icon")?.slice(7);
        if (name) catalog[name] = svg;
      }
      return cached = catalog;
  }
  return {
    name: 'figvam-lucide-catalog',
    resolveId(source) { return source === id ? '\0' + id : undefined; },
    load(source) {
      if (source !== '\0' + id) return;
      return 'export default ' + JSON.stringify(getCatalog());
    },
    generateBundle() {
      this.emitFile({ type: 'asset', fileName: 'lucide-icon-names.json', source: JSON.stringify(Object.keys(getCatalog()).sort()) });
    }
  };
}

// Only the browser application and independent headless capture are entry points.
// All shared implementation modules are bundled through normal imports.
export default defineConfig({
  plugins: [lucideCatalog()],
  define: { 'process.env.NODE_ENV': JSON.stringify('production') },
  build: {
    // Keep the browser targets used before the Vite 8 upgrade.
    target: ['chrome107', 'edge107', 'firefox104', 'safari16'],
    lib: {
      entry: {
        editor: 'src/app/editor.ts',
        'headless-preview': 'src/canvas/headless-preview.ts',
      },
      formats: ['es'],
      fileName: (_format, name) => name + '.js',
    },
    rolldownOptions: {
      onLog(level, log, handler) {
        // Base UI's React Server Components marker has no effect in this browser bundle.
        if (level === 'warn' && log.code === 'MODULE_LEVEL_DIRECTIVE'
          && /[\\/]node_modules[\\/]@base-ui[\\/](react|utils)[\\/]/.test(log.id ?? '')
          && log.message.includes('"use client"')) return;
        handler(level, log);
      },
      output: { chunkFileNames: 'figvam-chunk-[hash].js' },
    },
  },
});
