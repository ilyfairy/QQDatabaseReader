/**
 * 查看器的 Material 3 主题: 白底加蓝色点缀. 强调色 (自己的气泡, 链接, 按钮) 由 m3e-theme 从蓝色种子色算出,
 * 背景和容器这些表面色在 main.css 里换成不带色调的白和灰 (html[data-scheme] 覆盖 m3e 写在 html 上的值).
 * 只能切换浅色/深色/跟随系统, 选择保存在当前浏览器 (file:// 页面共用一份存储, 对查看器的偏好来说没问题)
 */
import { ref, watch } from 'vue'

export type SchemeMode = 'auto' | 'light' | 'dark'

export const themeSeed = '#0099FF'
export const themeVariant = 'tonal-spot'

const storageKey = 'qq-database-export-viewer-scheme'

function loadScheme(): SchemeMode {
  try {
    const saved = localStorage.getItem(storageKey)
    return saved === 'light' || saved === 'dark' ? saved : 'auto'
  } catch {
    return 'auto'
  }
}

/** 当前的明暗选择, 改它即可切换 */
export const schemeMode = ref<SchemeMode>(loadScheme())

/** 现在是否显示深色 (选择跟随系统时随系统) */
export const isDarkScheme = ref(false)

/** 在 body 下创建 m3e-theme 并把挂载点移进去, 菜单和浮层也能用到颜色 token */
export function installTheme() {
  const element = document.createElement('m3e-theme')
  element.setAttribute('color', themeSeed)
  element.setAttribute('variant', themeVariant)
  element.setAttribute('motion', 'expressive')
  const app = document.getElementById('app')
  if (!app) {
    return
  }

  document.body.insertBefore(element, app)
  element.appendChild(app)

  // 自己写的样式按 html[data-scheme] 区分深浅色, 跟随这里的设置而不只是系统
  const systemDark = window.matchMedia('(prefers-color-scheme: dark)')
  const applyScheme = () => {
    const dark = schemeMode.value === 'dark' || (schemeMode.value === 'auto' && systemDark.matches)
    isDarkScheme.value = dark
    document.documentElement.dataset.scheme = dark ? 'dark' : 'light'
  }
  systemDark.addEventListener('change', applyScheme)

  watch(schemeMode, (value) => {
    element.setAttribute('scheme', value)
    applyScheme()
    try {
      if (value === 'auto') {
        localStorage.removeItem(storageKey)
      } else {
        localStorage.setItem(storageKey, value)
      }
    } catch {
      // 存储不可用 (被禁用, 无痕模式) 时选择只在本次页面有效
    }
  }, { immediate: true })
}
