<script setup lang="ts">
/**
 * 一条消息, 画法和桌面端一致: 别人的靠左带头像, 自己的靠右用主色容器, 同一发送者的连续消息合成一组, 系统提示居中一行.
 * 尺寸来自 messageLayout, 虚拟列表可以预先算出行高
 */
import { computed } from 'vue'
import MIcon from '@/ui/MIcon.vue'
import MessageBlock from './MessageBlock.vue'
import {
  bareSegment,
  bubbleBodyPadding,
  geometry,
  isSystemHintMessage,
  segmentItems,
  segmentText,
  showMessageHeader,
} from '@/services/messageLayout'
import { localAssetUrl, safeExternalUrl } from '@/services/safeUrl'
import type { ChatExportMessage, ChatExportSegment } from '@/types/chat-export'
import type { ViewerImage } from '@/types/viewer'

const props = defineProps<{
  message: ChatExportMessage
  /** 气泡可用的宽度 (由时间线宽度算出) */
  bubbleMax: number
  /** 系统提示可用的宽度 */
  systemMax?: number
  continuation?: boolean
  showSource?: boolean
  sourceLabel?: string
  highlighted?: boolean
  /** 在合并转发对话框里: 头像更小, 普通文档流 */
  compact?: boolean
}>()

const emit = defineEmits<{
  replyClick: [reply: NonNullable<ChatExportMessage['reply']>, sourceMessage?: ChatExportMessage]
  openImage: [images: ViewerImage[], index: number]
  openForward: [message: ChatExportMessage]
}>()

const system = computed(() => isSystemHintMessage(props.message))
const own = computed(() => !!props.message.isOwn)
const header = computed(() => showMessageHeader(props.message, !!props.continuation, !!props.showSource))
const headerShowsTime = computed(() => header.value && !own.value)
const bare = computed(() => bareSegment(props.message))
const items = computed(() => segmentItems(props.message))
const padding = computed(() => bubbleBodyPadding(items.value))
const shortTime = computed(() => props.message.localTime.slice(11, 16))
const avatarUrl = computed(() => localAssetUrl(props.message.sender.avatarPath))
const avatarText = computed(() => Array.from(props.message.sender.displayName.trim())[0] ?? '?')
const canOpenForward = computed(() => props.message.forwardedMessages.length > 0)
const rootStyle = computed(() => ({
  '--bubble-max': `${props.bubbleMax}px`,
  '--system-max': `${props.systemMax ?? geometry.systemMaxWidth}px`,
}))

const sourceText = computed(() => {
  if (props.sourceLabel) {
    return props.sourceLabel
  }

  switch (props.message.raw.conversationType) {
    case 'Group':
    case 'Private':
      return 'QQNT'
    case 'PCQQGroup':
    case 'PCQQPrivate':
      return 'PCQQ'
    case 'AndroidMobileQQGroup':
    case 'AndroidMobileQQPrivate':
      return 'AndroidQQ'
    case 'Icalingua':
      return 'Icalingua'
    case 'WeComGroup':
    case 'WeComPrivate':
      return '企业微信'
    default:
      return props.message.raw.conversationType
  }
})

function toneClass(segment: ChatExportSegment) {
  return segment.tone === 'Mention' || segment.isMention ? 'mention' : segment.tone === 'Warning' ? 'warning' : ''
}

function openImage(segment: ChatExportSegment) {
  const images: ViewerImage[] = []
  let index = 0
  for (const item of props.message.segments) {
    const src = item.media?.kind === 'Image' ? localAssetUrl(item.media.relativePath) : ''
    if (!src) {
      continue
    }
    if (item === segment) {
      index = images.length
    }
    images.push({ src, alt: item.media?.displayText || '图片' })
  }

  if (images.length > 0) {
    emit('openImage', images, index)
  }
}
</script>

<template>
  <article
    class="message"
    :class="{
      'message--system': system,
      'message--own': own && !system,
      'message--continuation': continuation && !system,
      'message--highlighted': highlighted,
      'message--compact': compact,
    }"
    :style="rootStyle"
  >
    <div v-if="system" class="system-pill">
      <template v-if="message.systemHint && (message.systemHint.action || message.systemHint.sourceName)">
        <span v-if="message.systemHint.sourceName" class="system-person">{{ message.systemHint.sourceName }}</span>
        <span>{{ message.systemHint.action || message.displayText }}</span>
        <span v-if="message.systemHint.targetName" class="system-person">{{ message.systemHint.targetName }}</span>
        <img
          v-if="localAssetUrl(message.systemHint.faceAssetPath)"
          class="system-face"
          :src="localAssetUrl(message.systemHint.faceAssetPath)"
          alt=""
        />
        <span v-if="message.systemHint.suffix">{{ message.systemHint.suffix }}</span>
      </template>
      <span v-else>{{ message.displayText }}</span>
    </div>

    <template v-else>
      <div v-if="!own" class="message-avatar-column">
        <span v-if="!continuation" class="message-avatar">
          <img v-if="avatarUrl" :src="avatarUrl" loading="lazy" decoding="async" alt="" />
          <span v-else>{{ avatarText }}</span>
        </span>
      </div>

      <div class="message-main">
        <div v-if="header" class="message-header">
          <span v-if="!own" class="message-sender">{{ message.sender.displayName }}</span>
          <time v-if="headerShowsTime" class="message-header-time" :title="message.localTime">{{ shortTime }}</time>
          <span v-if="message.isRecalled" class="message-chip message-chip--recalled">已撤回</span>
          <span v-if="showSource" class="message-chip">{{ sourceText }}</span>
        </div>

        <div class="bubble-line">
          <MessageBlock
            v-if="bare"
            class="bare-block"
            :segment="bare"
            :available-width="bubbleMax"
            :can-open-forward="canOpenForward"
            @open-image="openImage"
            @open-forward="emit('openForward', message)"
          />
          <div
            v-else
            class="bubble"
            :class="{ 'bubble--recalled': message.isRecalled }"
          >
            <button
              v-if="message.reply"
              type="button"
              class="quote"
              tabindex="-1"
              @click="emit('replyClick', message.reply, message)"
            >
              <span class="quote-name">{{ message.reply.senderName || '回复' }}</span>
              <span v-if="message.reply.previewText.trim()" class="quote-text">{{ message.reply.previewText }}</span>
            </button>
            <div class="bubble-body" :style="{ padding: `${padding.y}px ${padding.x}px` }">
              <template v-for="item in items" :key="item.key">
                <p v-if="item.kind === 'run'" class="run">
                  <template v-for="(segment, index) in item.segments" :key="index">
                    <a
                      v-if="safeExternalUrl(segment.linkUrl)"
                      class="run-link"
                      :class="toneClass(segment)"
                      :href="safeExternalUrl(segment.linkUrl)"
                      target="_blank"
                      rel="noopener noreferrer"
                      tabindex="-1"
                    >{{ segmentText(segment) }}</a>
                    <img
                      v-else-if="segment.type === 'QQFace' && localAssetUrl(segment.faceAssetPath)"
                      class="run-face"
                      :src="localAssetUrl(segment.faceAssetPath)"
                      :alt="segment.faceName || segmentText(segment)"
                      :title="segment.faceName || undefined"
                    />
                    <span v-else :class="toneClass(segment)">{{ segmentText(segment) }}</span>
                  </template>
                </p>
                <MessageBlock
                  v-else-if="item.kind === 'block'"
                  :segment="item.segment"
                  :available-width="bubbleMax - padding.x * 2"
                  :can-open-forward="canOpenForward"
                  @open-image="openImage"
                  @open-forward="emit('openForward', message)"
                />
                <button v-else type="button" class="forward-link" tabindex="-1" @click="emit('openForward', message)">
                  <MIcon name="forum" :size="18" />
                  <span>查看 {{ message.forwardedMessages.length }} 条转发消息</span>
                </button>
              </template>
            </div>
          </div>
          <time v-if="!headerShowsTime && shortTime" class="message-time" :title="message.localTime">{{ shortTime }}</time>
        </div>

        <div v-if="message.reactions.length > 0" class="reactions">
          <span v-for="reaction in message.reactions" :key="reaction.faceId" class="reaction">
            <img v-if="localAssetUrl(reaction.faceAssetPath)" :src="localAssetUrl(reaction.faceAssetPath)" alt="" />
            <span v-else>{{ reaction.displayText }}</span>
            <span>{{ reaction.count }}</span>
          </span>
        </div>
      </div>
    </template>
  </article>
</template>
