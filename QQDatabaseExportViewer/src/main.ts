import './ui/m3e'
import './assets/main.css'

import { createApp } from 'vue'

import App from './App.vue'
import { fontStack } from './services/messageLayout'
import { installTheme } from './ui/theme'

// 时间线测量文字用的字体和页面一致
document.documentElement.style.setProperty('--viewer-font', fontStack)
installTheme()

const app = createApp(App)

app.mount('#app')
