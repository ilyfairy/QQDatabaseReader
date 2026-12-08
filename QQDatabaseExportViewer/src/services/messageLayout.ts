/**
 * 消息行的几何尺寸, 渲染 (MessageItem) 和虚拟列表的行高估算共用.
 * 消息用到的尺寸都从这里来, 渲染前就能算出确定的行高, 滚动时不测量行 (行高不会边滚边变)
 */
import { layout, prepare, type PreparedText } from '@chenglou/pretext'
import type { ChatExportMedia, ChatExportMessage, ChatExportReply, ChatExportSegment } from '@/types/chat-export'

/** 只用系统字体 (查看器离线使用): 西文 Roboto/Segoe UI, 然后是常见的中文和 emoji 字体 */
export const fontStack =
  "Roboto, 'Segoe UI', -apple-system, BlinkMacSystemFont, 'Helvetica Neue', 'PingFang SC', 'Hiragino Sans GB', " +
  "'Microsoft YaHei UI', 'Microsoft YaHei', 'Noto Sans SC', 'Noto Sans CJK SC', 'Source Han Sans SC', sans-serif, " +
  "'Apple Color Emoji', 'Segoe UI Emoji', 'Noto Color Emoji'"

export const geometry = {
  rowGapFirst: 10,
  rowGapContinuation: 2,
  dateRowHeight: 44,
  avatarSize: 36,
  avatarColumn: 44,
  headerHeight: 16,
  headerGap: 4,
  /** 气泡旁留给时间的宽度 */
  timeReserve: 48,
  bubbleMaxWidth: 680,
  textPaddingX: 14,
  textPaddingY: 9,
  blockPadding: 6,
  textLineHeight: 24,
  segmentGap: 6,
  quoteMarginTop: 8,
  quoteMarginX: 8,
  quotePaddingTop: 7,
  quotePaddingBottom: 8,
  quotePaddingStart: 14,
  quotePaddingEnd: 12,
  quoteNameHeight: 16,
  quoteNameGap: 1,
  quoteLineHeight: 20,
  quoteMaxLines: 3,
  reactionsGap: 4,
  reactionHeight: 24,
  voiceHeight: 36,
  voiceWidth: 220,
  fileCardHeight: 64,
  fileCardWidth: 280,
  infoCardWidth: 300,
  infoCardBodyHeight: 64,
  cardFooterHeight: 35,
  forwardCardWidth: 300,
  forwardPreviewMaxLines: 4,
  forwardLinkHeight: 32,
  systemRowPadding: 6,
  systemPillPaddingY: 4,
  systemPillPaddingX: 12,
  systemLineHeight: 16,
  systemMaxWidth: 720,
  systemSideMargin: 48,
} as const

const textFont = `16px ${fontStack}`
const quoteFont = `14px ${fontStack}`
const systemFont = `500 12px ${fontStack}`

export interface MediaBox {
  width: number
  height: number
}

/** 图片或视频的显示尺寸: 缩放到框内, 不放大, 不超过气泡允许的宽度 */
export function mediaDisplaySize(media: ChatExportMedia | null | undefined, kind: 'Image' | 'Video', availableWidth: number): MediaBox {
  const maxWidth = Math.max(48, Math.min(kind === 'Video' ? 320 : 280, availableWidth))
  const maxHeight = kind === 'Video' ? 240 : 280
  const sourceWidth = media?.width && media.width > 0 ? media.width : kind === 'Video' ? 320 : 200
  const sourceHeight = media?.height && media.height > 0 ? media.height : kind === 'Video' ? 180 : 150
  const scale = Math.min(maxWidth / sourceWidth, maxHeight / sourceHeight, 1)
  return {
    width: Math.max(1, Math.round(sourceWidth * scale)),
    height: Math.max(1, Math.round(sourceHeight * scale)),
  }
}

/**
 * 文件缺失的图片或视频的占位块, 和桌面端一样: 知道原尺寸时保持宽高比缩到 160x120 以内, 不知道时 88x72;
 * 至少 88x72, 放得下图标和一行字. 不按原尺寸显示, 免得丢了很多文件的备份满屏都是占位块
 */
export function missingMediaSize(media: ChatExportMedia | null | undefined, availableWidth: number): MediaBox {
  const minWidth = 88
  const minHeight = 72
  let width = minWidth
  let height = minHeight
  if (media?.width && media.width > 0 && media?.height && media.height > 0) {
    const scale = Math.min(160 / media.width, 120 / media.height, 1)
    width = Math.max(minWidth, Math.round(media.width * scale))
    height = Math.max(minHeight, Math.round(media.height * scale))
  }

  return { width: Math.min(width, Math.max(48, availableWidth)), height }
}

/** 占位块里的文字: 去掉复制用的方括号, "图片文件未找到" 说成 "图片未找到" */
export function missingMediaLabel(text: string | null | undefined, kind: 'Image' | 'Video') {
  let label = (text || '').trim()
  if (label.length > 2 && label.startsWith('[') && label.endsWith(']')) {
    label = label.slice(1, -1)
  }

  return label.replace('文件未找到', '未找到') || (kind === 'Video' ? '视频未找到' : '图片未找到')
}

export function isSystemHintMessage(message: ChatExportMessage) {
  return message.isSystemHint ||
    (message.raw.messageType === 5 && (message.raw.subMessageType === 11 || message.raw.subMessageType === 12))
}

export function segmentText(segment: ChatExportSegment) {
  return segment.displayText || segment.text || ''
}

/** 文字, @, 链接和 QQ 表情在段落里行内排列; 其余内容各占一块 */
export function isBlockSegment(segment: ChatExportSegment) {
  return !!segment.media || !!segment.forwardedMessage || !!segment.sharedContact || !!segment.miniApp
}

export type SegmentItem =
  | { kind: 'run'; key: string; segments: ChatExportSegment[] }
  | { kind: 'block'; key: string; segment: ChatExportSegment }
  | { kind: 'forward-link'; key: string }

/** 按顺序把消息的片段分成段落和块 */
export function segmentItems(message: ChatExportMessage): SegmentItem[] {
  const items: SegmentItem[] = []
  let run: ChatExportSegment[] = []
  const flush = () => {
    if (run.some((segment) => !!segmentText(segment) || !!segment.faceAssetPath)) {
      items.push({ kind: 'run', key: `run:${items.length}`, segments: run })
    }
    run = []
  }

  message.segments.forEach((segment) => {
    if (isBlockSegment(segment)) {
      flush()
      items.push({ kind: 'block', key: `block:${items.length}`, segment })
    } else {
      run.push(segment)
    }
  })
  flush()

  if (message.forwardedMessages.length > 0 && !message.segments.some((segment) => segment.forwardedMessage)) {
    items.push({ kind: 'forward-link', key: 'forward-link' })
  }

  if (items.length === 0 && message.displayText) {
    items.push({
      kind: 'run',
      key: 'fallback',
      segments: [{ type: 'Text', tone: 'Normal', text: message.displayText, displayText: message.displayText, isMention: false }],
    })
  }

  return items
}

/** 单独的图片, 视频或卡片不画气泡, 有引用时才需要气泡 */
export function bareSegment(message: ChatExportMessage): ChatExportSegment | null {
  const segment = message.segments.length === 1 ? message.segments[0] : undefined
  if (!segment || message.reply || (message.forwardedMessages.length > 0 && !segment.forwardedMessage)) {
    return null
  }

  const kind = segment.media?.kind
  return kind === 'Image' || kind === 'Video' || kind === 'File' ||
    segment.forwardedMessage || segment.sharedContact || segment.miniApp
    ? segment
    : null
}

/** 气泡内边距: 只有一个块 (语音, 带引用的图片) 时收紧, 文字时宽松 */
export function bubbleBodyPadding(items: SegmentItem[]) {
  const single = items.length === 1 && items[0]?.kind === 'block'
  return single
    ? { x: geometry.blockPadding, y: geometry.blockPadding }
    : { x: geometry.textPaddingX, y: geometry.textPaddingY }
}

export function bubbleMaxWidth(contentWidth: number) {
  const column = Math.max(160, contentWidth - geometry.avatarColumn)
  return Math.max(140, Math.floor(Math.min(geometry.bubbleMaxWidth, column - geometry.timeReserve)))
}

export function forwardCardHeight(previewLineCount: number) {
  const lines = Math.min(geometry.forwardPreviewMaxLines, previewLineCount)
  return 12 + 20 + (lines > 0 ? 4 + lines * 16 : 0) + geometry.cardFooterHeight + 12
}

export function infoCardHeight(hasFooter: boolean) {
  return geometry.infoCardBodyHeight + (hasFooter ? geometry.cardFooterHeight : 0)
}

export function infoCardFooter(segment: ChatExportSegment) {
  if (segment.sharedContact) {
    return segment.sharedContact.tag
  }

  return segment.miniApp?.hostName || segment.miniApp?.appName || ''
}

/** 块在给定宽度内的尺寸 */
export function blockBox(segment: ChatExportSegment, availableWidth: number): MediaBox {
  const media = segment.media
  if (media?.kind === 'Image' || media?.kind === 'Video') {
    return media.relativePath
      ? mediaDisplaySize(media, media.kind, availableWidth)
      : missingMediaSize(media, availableWidth)
  }

  if (media?.kind === 'Voice') {
    return { width: Math.min(availableWidth, geometry.voiceWidth), height: geometry.voiceHeight }
  }

  if (media?.kind === 'File') {
    return { width: Math.min(availableWidth, geometry.fileCardWidth), height: geometry.fileCardHeight }
  }

  if (segment.forwardedMessage) {
    return {
      width: Math.min(availableWidth, geometry.forwardCardWidth),
      height: forwardCardHeight(segment.forwardedMessage.previewLines.length),
    }
  }

  return {
    width: Math.min(availableWidth, geometry.infoCardWidth),
    height: infoCardHeight(!!infoCardFooter(segment)),
  }
}

export function showMessageHeader(message: ChatExportMessage, continuation: boolean, showSource: boolean) {
  return continuation ? message.isRecalled : !message.isOwn || message.isRecalled || showSource
}

/** 同一发送者同一天 5 分钟内的连续消息只显示一次头像和名字 */
export function isContinuationOf(previous: ChatExportMessage | undefined, message: ChatExportMessage) {
  if (!previous || isSystemHintMessage(previous) || isSystemHintMessage(message)) {
    return false
  }

  if (!!previous.isOwn !== !!message.isOwn ||
    previous.sender.key !== message.sender.key ||
    previous.sender.displayName !== message.sender.displayName) {
    return false
  }

  if (previous.messageTime <= 0 || message.messageTime <= 0 || previous.localTime.slice(0, 10) !== message.localTime.slice(0, 10)) {
    return false
  }

  const gap = message.messageTime - previous.messageTime
  return gap >= 0 && gap <= 300
}

export interface RowLayoutOptions {
  continuation: boolean
  showSource: boolean
  contentWidth: number
}

/** 消息行在时间线里的高度, 和 MessageItem 的绘制一致 */
export function estimateMessageRowHeight(message: ChatExportMessage, options: RowLayoutOptions) {
  if (isSystemHintMessage(message)) {
    return estimateSystemHintRowHeight(message, options.contentWidth)
  }

  const bubbleMax = bubbleMaxWidth(options.contentWidth)
  let height: number = options.continuation ? geometry.rowGapContinuation : geometry.rowGapFirst
  const top = height
  if (showMessageHeader(message, options.continuation, options.showSource)) {
    height += geometry.headerHeight + geometry.headerGap
  }

  height += estimateBubbleHeight(message, bubbleMax)
  if (message.reactions.length > 0) {
    height += geometry.reactionsGap + geometry.reactionHeight
  }

  if (!message.isOwn && !options.continuation) {
    height = Math.max(height, top + geometry.avatarSize)
  }

  return Math.ceil(height)
}

export function estimateBubbleHeight(message: ChatExportMessage, bubbleMax: number) {
  const bare = bareSegment(message)
  if (bare) {
    return blockBox(bare, bubbleMax).height
  }

  const items = segmentItems(message)
  const padding = bubbleBodyPadding(items)
  let height = padding.y * 2
  if (message.reply) {
    height += geometry.quoteMarginTop + estimateQuoteHeight(message.reply, bubbleMax)
  }

  const innerWidth = Math.max(1, bubbleMax - padding.x * 2)
  if (items.length === 0) {
    return height + geometry.textLineHeight
  }

  items.forEach((item, index) => {
    if (index > 0) {
      height += geometry.segmentGap
    }

    if (item.kind === 'run') {
      height += estimateTextHeight(runMeasureText(item.segments), innerWidth, geometry.textLineHeight, textFont, true)
    } else if (item.kind === 'block') {
      height += blockBox(item.segment, innerWidth).height
    } else {
      height += geometry.forwardLinkHeight
    }
  })

  return height
}

export function quoteTextWidth(bubbleMax: number) {
  return Math.max(1, bubbleMax - geometry.quoteMarginX * 2 - geometry.quotePaddingStart - geometry.quotePaddingEnd)
}

function estimateQuoteHeight(reply: ChatExportReply, bubbleMax: number) {
  const text = reply.previewText.trim()
  const lines = text
    ? Math.min(geometry.quoteMaxLines, Math.max(1, Math.round(
      estimateTextHeight(text, quoteTextWidth(bubbleMax), geometry.quoteLineHeight, quoteFont, false) / geometry.quoteLineHeight)))
    : 0
  return geometry.quotePaddingTop + geometry.quoteNameHeight + (lines > 0 ? geometry.quoteNameGap + lines * geometry.quoteLineHeight : 0) +
    geometry.quotePaddingBottom
}

export function systemHintText(message: ChatExportMessage) {
  const hint = message.systemHint
  const parts = hint
    ? [hint.sourceName, hint.action || message.displayText, hint.targetName, hint.faceAssetPath ? '口' : '', hint.suffix]
    : [message.displayText]
  return parts.filter(Boolean).join(' ')
}

export function systemPillMaxWidth(contentWidth: number) {
  return Math.max(120, Math.min(geometry.systemMaxWidth, contentWidth - geometry.systemSideMargin * 2))
}

function estimateSystemHintRowHeight(message: ChatExportMessage, contentWidth: number) {
  const textWidth = systemPillMaxWidth(contentWidth) - geometry.systemPillPaddingX * 2
  const textHeight = estimateTextHeight(systemHintText(message) || ' ', textWidth, geometry.systemLineHeight, systemFont, false)
  return Math.ceil(geometry.systemRowPadding * 2 + geometry.systemPillPaddingY * 2 + textHeight)
}

/** 用来测量的段落文字; QQ 表情图片大约和一个汉字一样宽 */
function runMeasureText(segments: ChatExportSegment[]) {
  return segments
    .map((segment) => segment.type === 'QQFace' && segment.faceAssetPath ? '口' : segmentText(segment))
    .join('')
}

const preparedTextCacheLimit = 512
const preparedTextCache = new Map<string, PreparedText>()

export function clearTextMeasureCache() {
  preparedTextCache.clear()
}

function estimateTextHeight(text: string, maxWidth: number, lineHeight: number, font: string, preWrap: boolean) {
  if (!text) {
    return lineHeight
  }

  const layoutText = text.replace(/\r\n/g, '\n').replace(/\r/g, ' ')
  const key = `${font}\0${preWrap ? 1 : 0}\0${layoutText}`
  let prepared = preparedTextCache.get(key)
  if (!prepared) {
    prepared = prepare(layoutText, font, { whiteSpace: preWrap ? 'pre-wrap' : 'normal' })
    if (preparedTextCache.size >= preparedTextCacheLimit) {
      const oldestKey = preparedTextCache.keys().next().value
      if (oldestKey !== undefined) {
        preparedTextCache.delete(oldestKey)
      }
    }
    preparedTextCache.set(key, prepared)
  }

  return Math.max(lineHeight, layout(prepared, maxWidth, lineHeight).height)
}
