<script setup lang="ts">
/** 全窗口看图: 滚轮和按钮缩放, 拖动, 旋转, 原始大小, 上一张和下一张 */
import { computed, onBeforeUnmount, reactive, watch } from 'vue'
import MIconButton from '@/ui/MIconButton.vue'
import type { ViewerImage } from '@/types/viewer'

const props = defineProps<{ images: readonly ViewerImage[] }>()
const open = defineModel<boolean>('open', { default: false })
const index = defineModel<number>('index', { default: 0 })

const view = reactive({ scale: 1, rotate: 0, x: 0, y: 0, natural: false })
const current = computed(() => props.images[index.value])
const transform = computed(() => `translate(${view.x}px, ${view.y}px) rotate(${view.rotate}deg) scale(${view.scale})`)

watch(index, reset)
watch(open, (value) => {
  reset()
  if (value) {
    document.addEventListener('keydown', handleKey, true)
  } else {
    document.removeEventListener('keydown', handleKey, true)
  }
}, { immediate: true })
onBeforeUnmount(() => document.removeEventListener('keydown', handleKey, true))

function reset() {
  Object.assign(view, { scale: 1, rotate: 0, x: 0, y: 0, natural: false })
}

function zoom(factor: number) {
  view.scale = Math.min(16, Math.max(0.1, view.scale * factor))
}

function step(delta: number) {
  const count = props.images.length
  if (count > 1) {
    index.value = (index.value + delta + count) % count
  }
}

function handleKey(event: KeyboardEvent) {
  if (event.key === 'Escape') {
    event.stopPropagation()
    event.preventDefault()
    open.value = false
  } else if (event.key === 'ArrowLeft') {
    step(-1)
  } else if (event.key === 'ArrowRight') {
    step(1)
  } else if (event.key === '+' || event.key === '=') {
    zoom(1.25)
  } else if (event.key === '-') {
    zoom(0.8)
  } else {
    return
  }

  event.stopPropagation()
}

function handleWheel(event: WheelEvent) {
  event.preventDefault()
  zoom(event.deltaY < 0 ? 1.15 : 1 / 1.15)
}

let drag: { x: number; y: number; originX: number; originY: number } | undefined
function startDrag(event: PointerEvent) {
  if (event.button !== 0) {
    return
  }
  drag = { x: event.clientX, y: event.clientY, originX: view.x, originY: view.y };
  (event.currentTarget as HTMLElement).setPointerCapture(event.pointerId)
}

function moveDrag(event: PointerEvent) {
  if (drag) {
    view.x = drag.originX + event.clientX - drag.x
    view.y = drag.originY + event.clientY - drag.y
  }
}

function endDrag() {
  drag = undefined
}

function toggleNatural() {
  view.natural = !view.natural
  view.scale = 1
}

function openOriginal() {
  if (current.value) {
    window.open(current.value.src, '_blank', 'noopener,noreferrer')
  }
}
</script>

<template>
  <div v-if="open" class="image-viewer" role="dialog" aria-modal="true" aria-label="查看图片" @wheel="handleWheel">
    <div class="image-viewer-stage" @click.self="open = false">
      <img
        v-if="current"
        :key="current.src"
        :src="current.src"
        :alt="current.alt"
        class="image-viewer-image"
        :class="{ natural: view.natural }"
        :style="{ transform }"
        draggable="false"
        @pointerdown="startDrag"
        @pointermove="moveDrag"
        @pointerup="endDrag"
        @pointercancel="endDrag"
        @dblclick="toggleNatural"
      />
    </div>
    <div v-if="images.length > 1" class="image-viewer-counter">{{ index + 1 }} / {{ images.length }}</div>
    <div class="image-viewer-toolbar" role="toolbar" aria-label="图片操作">
      <template v-if="images.length > 1">
        <MIconButton icon="chevron_left" label="上一张" @click="step(-1)" />
        <MIconButton icon="chevron_right" label="下一张" @click="step(1)" />
      </template>
      <MIconButton icon="rotate_right" label="旋转" @click="view.rotate += 90" />
      <MIconButton icon="fit_screen" :label="view.natural ? '适应窗口' : '原始大小'" @click="toggleNatural" />
      <MIconButton icon="zoom_out" label="缩小" @click="zoom(0.8)" />
      <MIconButton icon="zoom_in" label="放大" @click="zoom(1.25)" />
      <MIconButton icon="open_in_new" label="在新标签页打开" @click="openOriginal" />
      <MIconButton icon="close" label="关闭" @click="open = false" />
    </div>
  </div>
</template>
