<script setup lang="ts">
/** 消息里的一个块: 图片, 视频, 语音, 文件卡片, 合并转发卡片, 名片或小程序卡片 */
import { computed } from 'vue'
import MIcon from '@/ui/MIcon.vue'
import VoiceSegment from './VoiceSegment.vue'
import { blockBox, forwardCardHeight, geometry, infoCardFooter, infoCardHeight, missingMediaLabel } from '@/services/messageLayout'
import { localAssetUrl, safeExternalUrl } from '@/services/safeUrl'
import type { ChatExportSegment } from '@/types/chat-export'

const props = defineProps<{
  segment: ChatExportSegment
  /** 块可用的宽度, 和行高估算用的是同一个值 */
  availableWidth: number
  /** 消息带有转发的消息, 卡片可以打开 */
  canOpenForward?: boolean
}>()

const emit = defineEmits<{
  openImage: [segment: ChatExportSegment]
  openForward: []
}>()

const media = computed(() => props.segment.media ?? null)
const mediaUrl = computed(() => localAssetUrl(media.value?.relativePath))
const box = computed(() => blockBox(props.segment, props.availableWidth))
const boxStyle = computed(() => ({ width: `${box.value.width}px`, height: `${box.value.height}px` }))
const forwardLines = computed(() => props.segment.forwardedMessage?.previewLines.slice(0, geometry.forwardPreviewMaxLines) ?? [])
const infoFooter = computed(() => infoCardFooter(props.segment))
const infoLink = computed(() => safeExternalUrl(props.segment.sharedContact?.jumpUrl ?? props.segment.miniApp?.jumpUrl))

const fileIcon = computed(() => {
  const name = (media.value?.fileName || media.value?.displayText || '').toLowerCase()
  const extension = name.includes('.') ? name.slice(name.lastIndexOf('.') + 1) : ''
  if (extension === 'pdf') {
    return 'picture_as_pdf'
  }
  if (['zip', 'rar', '7z', 'tar', 'gz', 'xz', 'bz2', 'zst'].includes(extension)) {
    return 'folder_zip'
  }
  if (['mp4', 'mkv', 'mov', 'avi', 'webm', 'flv', 'wmv'].includes(extension)) {
    return 'video_file'
  }
  if (['mp3', 'wav', 'flac', 'aac', 'ogg', 'm4a', 'amr', 'silk'].includes(extension)) {
    return 'audio_file'
  }
  if (['txt', 'md', 'doc', 'docx', 'xls', 'xlsx', 'ppt', 'pptx', 'csv', 'json', 'log'].includes(extension)) {
    return 'description'
  }
  return 'draft'
})

function formatFileSize(size?: number | null) {
  if (!size || size <= 0) {
    return ''
  }

  const units = ['B', 'KB', 'MB', 'GB']
  let value = size
  let unitIndex = 0
  while (value >= 1024 && unitIndex < units.length - 1) {
    value /= 1024
    unitIndex += 1
  }

  return `${value.toFixed(value >= 10 || unitIndex === 0 ? 0 : 1)} ${units[unitIndex]}`
}

function handleImageError(event: Event) {
  const image = event.currentTarget as HTMLImageElement | null
  image?.closest('.block-image')?.classList.add('load-failed')
}
</script>

<template>
  <button
    v-if="media?.kind === 'Image' && mediaUrl"
    type="button"
    class="block-image"
    tabindex="-1"
    :style="boxStyle"
    :aria-label="media.displayText || '图片'"
    @click="emit('openImage', segment)"
  >
    <img :src="mediaUrl" loading="lazy" decoding="async" :alt="media.displayText" @error="handleImageError" />
    <span class="block-image-error"><MIcon name="broken_image" :size="20" />{{ media.displayText || '图片加载失败' }}</span>
  </button>

  <video
    v-else-if="media?.kind === 'Video' && mediaUrl"
    class="block-video"
    controls
    preload="metadata"
    tabindex="-1"
    :style="boxStyle"
    :poster="localAssetUrl(media.coverRelativePath) || undefined"
    :src="mediaUrl"
  />

  <span v-else-if="media?.kind === 'Image' || media?.kind === 'Video'" class="block-missing" :style="boxStyle">
    <MIcon :name="media.kind === 'Video' ? 'videocam_off' : 'hide_image'" :size="24" />
    <span>{{ missingMediaLabel(media.displayText, media.kind) }}</span>
  </span>

  <VoiceSegment v-else-if="media?.kind === 'Voice'" :media="media" :style="{ width: `${box.width}px` }" />

  <component
    :is="mediaUrl ? 'a' : 'div'"
    v-else-if="media?.kind === 'File'"
    class="block-card file-card"
    :class="{ missing: !mediaUrl }"
    :style="boxStyle"
    :href="mediaUrl || undefined"
    :target="mediaUrl ? '_blank' : undefined"
    :rel="mediaUrl ? 'noopener noreferrer' : undefined"
    tabindex="-1"
  >
    <span class="card-tile file-tile"><MIcon :name="fileIcon" :size="22" /></span>
    <span class="card-text">
      <strong class="card-title">{{ media.fileName || media.displayText || '文件' }}</strong>
      <small class="card-sub">{{ mediaUrl ? (formatFileSize(media.fileSize) || '文件') : '文件没有导出' }}</small>
    </span>
  </component>

  <button
    v-else-if="segment.forwardedMessage"
    type="button"
    class="block-card forward-card"
    :class="{ interactive: canOpenForward }"
    :style="{ width: `${box.width}px`, height: `${forwardCardHeight(segment.forwardedMessage.previewLines.length)}px` }"
    :disabled="!canOpenForward"
    tabindex="-1"
    @click="emit('openForward')"
  >
    <strong class="card-title">{{ segment.forwardedMessage.title || '聊天记录' }}</strong>
    <span v-if="forwardLines.length > 0" class="forward-lines">
      <small v-for="(line, index) in forwardLines" :key="index">{{ line }}</small>
    </span>
    <span class="card-footer">
      <MIcon name="forum" :size="16" />
      <span>{{ segment.forwardedMessage.footer || '聊天记录' }}</span>
      <MIcon v-if="canOpenForward" class="card-chevron" name="chevron_right" :size="18" />
    </span>
  </button>

  <component
    :is="infoLink ? 'a' : 'div'"
    v-else
    class="block-card info-card"
    :class="{ interactive: !!infoLink }"
    :style="{ width: `${box.width}px`, height: `${infoCardHeight(!!infoFooter)}px` }"
    :href="infoLink || undefined"
    :target="infoLink ? '_blank' : undefined"
    :rel="infoLink ? 'noopener noreferrer' : undefined"
    tabindex="-1"
  >
    <span class="info-card-body">
      <span class="card-tile info-tile">
        <MIcon :name="segment.miniApp ? 'apps' : segment.sharedContact?.kind === 'Group' ? 'group' : 'person'" :size="22" />
      </span>
      <span class="card-text">
        <strong class="card-title">{{ segment.sharedContact?.title || segment.miniApp?.title || segment.displayText }}</strong>
        <small class="card-sub">{{ segment.sharedContact?.subtitle || segment.miniApp?.appName || '' }}</small>
      </span>
    </span>
    <span v-if="infoFooter" class="card-footer">
      <span>{{ infoFooter }}</span>
      <MIcon v-if="infoLink" class="card-chevron" name="open_in_new" :size="16" />
    </span>
  </component>
</template>
