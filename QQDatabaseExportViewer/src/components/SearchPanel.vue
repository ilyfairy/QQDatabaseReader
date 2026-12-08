<script setup lang="ts">
/** 在当前聊天里搜索: 输入框, 扫描进度, 上一条和下一条, 结果列表 (虚拟化) */
import { useVirtualizer } from '@tanstack/vue-virtual'
import { computed, nextTick, ref } from 'vue'
import MIcon from '@/ui/MIcon.vue'
import MIconButton from '@/ui/MIconButton.vue'

export interface SearchHitView {
  key: string
  index: number
  preview: string
  sender: string
  time: string
}

const props = defineProps<{
  hits: readonly SearchHitView[]
  activeIndex: number
  status: string
  searching: boolean
  /** 搜索时的扫描进度 0~100 */
  progress: number
  /** 搜索结束且没有结果 */
  empty: boolean
}>()

const query = defineModel<string>('query', { default: '' })
const emit = defineEmits<{
  close: []
  cancel: []
  previous: []
  next: []
  jump: [index: number]
}>()

const input = ref<HTMLInputElement>()
const listRef = ref<HTMLElement>()
const hitRowHeight = 60

const virtualizer = useVirtualizer<HTMLElement, HTMLElement>(computed(() => ({
  count: props.hits.length,
  getScrollElement: () => listRef.value ?? null,
  estimateSize: () => hitRowHeight,
  overscan: 6,
})))
const virtualHits = computed(() => virtualizer.value.getVirtualItems())
const counter = computed(() => props.hits.length > 0 && props.activeIndex >= 0 ? `${props.activeIndex + 1}/${props.hits.length}` : '')

function focus() {
  void nextTick(() => {
    input.value?.focus()
    input.value?.select()
  })
}

function handleKey(event: KeyboardEvent) {
  if (event.key === 'Enter' && !event.isComposing) {
    event.preventDefault()
    if (event.shiftKey) {
      emit('previous')
    } else {
      emit('next')
    }
  }
}

/** 按关键词拆分预览文字, 用来标出命中部分 */
function previewParts(text: string) {
  const needle = query.value.trim().toLowerCase()
  if (!needle) {
    return [{ text, match: false }]
  }

  const position = text.toLowerCase().indexOf(needle)
  if (position < 0) {
    return [{ text, match: false }]
  }

  return [
    { text: text.slice(0, position), match: false },
    { text: text.slice(position, position + needle.length), match: true },
    { text: text.slice(position + needle.length), match: false },
  ]
}

function scrollActiveIntoView(index: number) {
  if (index >= 0) {
    virtualizer.value.scrollToIndex(index, { align: 'auto' })
  }
}

defineExpose({ focus, scrollActiveIntoView })
</script>

<template>
  <aside class="search-panel" aria-label="搜索聊天记录">
    <div class="search-panel-field">
      <MIcon name="search" :size="22" class="search-panel-lead" />
      <input
        ref="input"
        v-model="query"
        type="search"
        placeholder="搜索这个聊天"
        aria-label="搜索这个聊天"
        autocomplete="off"
        spellcheck="false"
        @keydown="handleKey"
      />
      <span v-if="counter" class="search-panel-counter">{{ counter }}</span>
      <MIconButton icon="keyboard_arrow_up" label="上一条 (Shift+Enter)" size="xs" :disabled="hits.length === 0" @click="emit('previous')" />
      <MIconButton icon="keyboard_arrow_down" label="下一条 (Enter)" size="xs" :disabled="hits.length === 0" @click="emit('next')" />
      <MIconButton icon="close" label="关闭搜索 (Esc)" size="xs" @click="emit('close')" />
    </div>
    <m3e-linear-progress-indicator v-if="searching" class="search-panel-progress" mode="determinate" :value="progress" />
    <div v-if="query.trim()" class="search-panel-status">
      <span>{{ status }}</span>
      <button v-if="searching" type="button" class="search-panel-cancel" @click="emit('cancel')">停止</button>
    </div>
    <div v-if="hits.length > 0" ref="listRef" class="search-panel-results">
      <div class="search-panel-spacer" :style="{ height: `${virtualizer.getTotalSize()}px` }">
        <button
          v-for="item in virtualHits"
          :key="hits[item.index]?.key ?? item.index"
          type="button"
          class="search-hit"
          :class="{ active: item.index === activeIndex }"
          :style="{ height: `${hitRowHeight}px`, transform: `translateY(${item.start}px)` }"
          @click="emit('jump', item.index)"
        >
          <span class="search-hit-meta">
            <strong>{{ hits[item.index]?.sender }}</strong>
            <time>{{ hits[item.index]?.time }}</time>
          </span>
          <span class="search-hit-preview">
            <template v-for="(part, partIndex) in previewParts(hits[item.index]?.preview ?? '')" :key="partIndex">
              <mark v-if="part.match">{{ part.text }}</mark>
              <template v-else>{{ part.text }}</template>
            </template>
          </span>
        </button>
      </div>
    </div>
    <div v-else-if="empty" class="search-panel-empty">
      <MIcon name="search_off" :size="28" />
      <span>没有找到</span>
    </div>
  </aside>
</template>
