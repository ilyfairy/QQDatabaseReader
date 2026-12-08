import { fileURLToPath, URL } from 'node:url'

import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { viteSingleFile } from 'vite-plugin-singlefile'

// https://vite.dev/config/
export default defineConfig({
  base: './',
  plugins: [
    // m3e-* 是 Web Components (Lit), 不当成 Vue 组件解析
    vue({ template: { compilerOptions: { isCustomElement: (tag) => tag.startsWith('m3e-') } } }),
    viteSingleFile(),
  ],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
    // 开发时也用 Lit 的生产版: 开发版会把 m3e 在元素上定义的自有属性当错误抛出
    conditions: ['module', 'browser', 'production'],
  },
  // 开发时预打包图标模块会把 @m3e/web/icon 复制成两份, 图标注册到另一份里显示不出来
  optimizeDeps: { exclude: ['@m3e/icons'] },
})
