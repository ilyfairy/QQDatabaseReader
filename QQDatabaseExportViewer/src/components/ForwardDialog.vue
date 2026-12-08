<script setup lang="ts">
/** 合并转发在页面上的对话框里查看; 里面嵌套的转发在同一个对话框里打开, 返回回到上一层 */
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import MIconButton from '@/ui/MIconButton.vue'
import MessageItem from './MessageItem.vue'
import { geometry, isContinuationOf } from '@/services/messageLayout'
import type { ChatExportMessage } from '@/types/chat-export'
import type { ViewerImage } from '@/types/viewer'

const props = defineProps<{ message: ChatExportMessage | null }>()
const emit = defineEmits<{
  close: []
  openImage: [images: ViewerImage[], index: number]
}>()

interface Level {
  title: string
  messages: ChatExportMessage[]
}

const levels = ref<Level[]>([])
const viewportWidth = ref(window.innerWidth)
const current = computed(() => levels.value[levels.value.length - 1])
const dialogWidth = computed(() => Math.min(600, viewportWidth.value - 32))
// 扣除对话框内边距和小头像列, 再给时间留位置
const bubbleMax = computed(() => Math.max(140, Math.min(480, dialogWidth.value - 32 - 36 - geometry.timeReserve)))

watch(() => props.message, (message) => {
  levels.value = message ? [{ title: forwardTitle(message), messages: message.forwardedMessages }] : []
}, { immediate: true })

onMounted(() => {
  window.addEventListener('resize', updateWidth)
  document.addEventListener('keydown', handleKey, true)
})
onBeforeUnmount(() => {
  window.removeEventListener('resize', updateWidth)
  document.removeEventListener('keydown', handleKey, true)
})

function updateWidth() {
  viewportWidth.value = window.innerWidth
}

function handleKey(event: KeyboardEvent) {
  if (event.key !== 'Escape' || !props.message || document.querySelector('.image-viewer')) {
    return
  }

  event.preventDefault()
  event.stopPropagation()
  back()
}

function forwardTitle(message: ChatExportMessage) {
  return message.segments.find((segment) => segment.forwardedMessage)?.forwardedMessage?.title || '聊天记录'
}

function openNested(message: ChatExportMessage) {
  if (message.forwardedMessages.length > 0) {
    levels.value = [...levels.value, { title: forwardTitle(message), messages: message.forwardedMessages }]
  }
}

function back() {
  if (levels.value.length > 1) {
    levels.value = levels.value.slice(0, -1)
  } else {
    emit('close')
  }
}
</script>

<template>
  <div v-if="message && current" class="forward-scrim" @click.self="emit('close')">
    <section class="forward-dialog" role="dialog" aria-modal="true" :aria-label="current.title" :style="{ width: `${dialogWidth}px` }">
      <header class="forward-dialog-header">
        <MIconButton v-if="levels.length > 1" icon="arrow_back" label="返回" @click="back" />
        <div class="forward-dialog-title">
          <h2>{{ current.title }}</h2>
          <p>{{ current.messages.length }} 条消息</p>
        </div>
        <MIconButton icon="close" label="关闭" @click="emit('close')" />
      </header>
      <div class="forward-dialog-body">
        <MessageItem
          v-for="(item, index) in current.messages"
          :key="`${levels.length}:${item.key}:${index}`"
          :message="item"
          :bubble-max="bubbleMax"
          :system-max="dialogWidth - 64"
          :continuation="isContinuationOf(current.messages[index - 1], item)"
          compact
          @open-image="(images, imageIndex) => emit('openImage', images, imageIndex)"
          @open-forward="openNested"
        />
      </div>
    </section>
  </div>
</template>
