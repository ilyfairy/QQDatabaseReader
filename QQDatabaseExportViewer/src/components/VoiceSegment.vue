<script setup lang="ts">
/** 语音消息: 圆形播放键, 静态波形和时长. 不能解码的文件改为链接到文件 */
import { computed } from 'vue'
import MIcon from '@/ui/MIcon.vue'
import { localAssetUrl } from '@/services/safeUrl'
import { failedVoiceUrls, playingVoiceUrl, toggleVoice } from '@/services/voicePlayer'
import type { ChatExportMedia } from '@/types/chat-export'

const props = defineProps<{ media: ChatExportMedia }>()

const url = computed(() => localAssetUrl(props.media.relativePath))
const playing = computed(() => !!url.value && playingVoiceUrl.value === url.value)
const failed = computed(() => !!url.value && failedVoiceUrls.has(url.value))
const duration = computed(() => {
  const milliseconds = props.media.durationMilliseconds
  if (!milliseconds || milliseconds <= 0) {
    return ''
  }

  const seconds = Math.max(1, Math.round(milliseconds / 1000))
  return seconds < 60 ? `${seconds}"` : `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`
})
// 装饰波形的竖条高度, 语音越长竖条越多
const bars = computed(() => {
  const seconds = Math.max(1, Math.round((props.media.durationMilliseconds ?? 0) / 1000))
  const count = Math.min(22, 8 + Math.round(seconds / 3))
  return Array.from({ length: count }, (_, index) => 6 + ((index * 7 + 3) % 11) + (index % 3 === 0 ? 3 : 0))
})
</script>

<template>
  <div class="voice" :class="{ playing, missing: !url || failed }">
    <a
      v-if="failed"
      class="voice-button"
      :href="url"
      target="_blank"
      rel="noopener noreferrer"
      tabindex="-1"
      title="浏览器无法播放这个语音格式, 打开文件"
    >
      <MIcon name="audio_file" :size="20" />
    </a>
    <button
      v-else
      type="button"
      class="voice-button"
      tabindex="-1"
      :disabled="!url"
      :aria-label="playing ? '暂停' : '播放语音'"
      @click="toggleVoice(url)"
    >
      <MIcon :name="url ? (playing ? 'pause' : 'play_arrow') : 'graphic_eq'" :size="22" filled />
    </button>
    <span class="voice-wave" aria-hidden="true">
      <i v-for="(height, index) in bars" :key="index" :style="{ height: `${height}px` }" />
    </span>
    <span class="voice-duration">{{ failed ? '无法播放' : !url ? (media.displayText || '语音') : duration }}</span>
  </div>
</template>
