<script setup lang="ts">
import { useVirtualizer, type VirtualItem } from '@tanstack/vue-virtual'
import { computed, nextTick, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue'
import ConversationList from '@/components/ConversationList.vue'
import ForwardDialog from '@/components/ForwardDialog.vue'
import ImageViewer from '@/components/ImageViewer.vue'
import MessageItem from '@/components/MessageItem.vue'
import SearchPanel, { type SearchHitView } from '@/components/SearchPanel.vue'
import { loadChatExport, loadChatExportFromFile, loadMessageChunk } from '@/services/chatExportLoader'
import {
  bubbleMaxWidth,
  clearTextMeasureCache,
  estimateMessageRowHeight,
  geometry,
  isContinuationOf,
  systemPillMaxWidth,
} from '@/services/messageLayout'
import { localAssetUrl } from '@/services/safeUrl'
import { stopVoice } from '@/services/voicePlayer'
import MIcon from '@/ui/MIcon.vue'
import MIconButton from '@/ui/MIconButton.vue'
import MMenuButton, { type MenuEntry } from '@/ui/MMenuButton.vue'
import { schemeMode, type SchemeMode } from '@/ui/theme'
import type {
  ChatExportChat,
  ChatExportConversation,
  ChatExportDocument,
  ChatExportMessage,
  ChatExportMessageIndex,
  ChatExportReply,
} from '@/types/chat-export'
import type { ViewerImage } from '@/types/viewer'

type TimelineRowMeta =
  | {
      kind: 'date'
      key: string
      label: string
      size: number
    }
  | {
      kind: 'message'
      key: string
      messageIndex: number
    }

type TimelineRow =
  | {
      kind: 'date'
      key: string
      label: string
      size: number
    }
  | {
      kind: 'message'
      key: string
      message: ChatExportMessage
      messageIndex: number
      size: number
    }

interface RenderedTimelineRow {
  virtualRow: VirtualItem
  row: TimelineRow
}

interface FullTimelineRow {
  rowIndex: number
  row: TimelineRow
}

const searchDebounceMilliseconds = 500
const keyScrollStepRatio = 0.9
const defaultMessageRowSize = 96
const loadedMessageChunkLimit = 8
const visibleMessageLoadDelayMilliseconds = 150
const defaultTimelineContentWidth = 760
const defaultConversationListWidth = 320
const minConversationListWidth = 240
const maxConversationListWidth = 520
const collapseConversationListThreshold = 160
const collapsedConversationListWidth = 64
const narrowLayoutQuery = '(max-width: 720px)'

const documentData = ref<ChatExportDocument | null>(null)
const errorMessage = ref('')
const fileInput = ref<HTMLInputElement | null>(null)
const timelineRef = ref<HTMLElement | null>(null)
const timelineScrollRef = ref<HTMLDivElement | null>(null)
const conversationListRef = ref<HTMLElement | null>(null)
const searchPanelRef = ref<InstanceType<typeof SearchPanel> | null>(null)
const isSearchOpen = ref(false)
const isVirtualizationEnabled = ref(true)
const isLoadingAllMessages = ref(false)
const conversationListWidth = ref(defaultConversationListWidth)
const isConversationListCollapsed = ref(false)
const isConversationListResizing = ref(false)
const isNarrow = ref(false)
const narrowScreen = ref<'list' | 'chat'>('list')
const searchText = ref('')
const searchHits = shallowRef<SearchHitView[]>([])
const activeSearchIndex = ref(-1)
const searchStatus = ref('')
const searchProgress = ref(0)
const isSearching = ref(false)
const isSearchEmpty = ref(false)
const transientHighlightKey = ref('')
const timelineContentWidth = ref(defaultTimelineContentWidth)
const activeChatKey = ref('')
const viewerImages = shallowRef<ViewerImage[]>([])
const viewerIndex = ref(0)
const isImageViewerOpen = ref(false)
const forwardMessage = shallowRef<ChatExportMessage | null>(null)

let searchTimer = 0
let visibleLoadTimer = 0
let transientHighlightTimer = 0
let searchRequestId = 0
let activeChatLoadVersion = 0
let timelineResizeObserver: ResizeObserver | null = null
let narrowMedia: MediaQueryList | null = null
let conversationListResizeLeft = 0
let conversationListWidthBeforeResize = defaultConversationListWidth
let lastExpandedConversationListWidth = defaultConversationListWidth
let documentResizeCursor = ''
let documentResizeUserSelect = ''
const messageCache = shallowRef(new Map<number, ChatExportMessage>())
const rowSizeCache = shallowRef(new Map<number, number>())
const continuationCache = new Map<number, boolean>()
const loadingChunks = new Map<string, Promise<void>>()
const loadedChunkRanges: Array<{ key: string; index: number; start: number; count: number }> = []
const searchChunkCache = new Map<string, Promise<ChatExportMessage[]>>()
const replyIndexBySeq = new Map<string, ChatExportMessageIndex>()
const replyIndexByMessageId = new Map<string, ChatExportMessageIndex>()
const replyIndexByRandom = new Map<string, ChatExportMessageIndex>()

const rows = computed<TimelineRowMeta[]>(() => {
  const result: TimelineRowMeta[] = []
  const chat = activeChat.value
  const source = chat?.messages ?? []
  const count = chat?.messageCount ?? source.length
  const timelineDates = chat?.timelineDates

  if (timelineDates?.length) {
    let dateIndex = 0
    for (let index = 0; index < count; index++) {
      while (timelineDates[dateIndex]?.messageIndex === index) {
        const date = timelineDates[dateIndex]
        if (!date) {
          break
        }
        result.push({
          kind: 'date',
          key: `date:${date.label}:${index}`,
          label: date.label,
          size: geometry.dateRowHeight,
        })
        dateIndex++
      }

      const message = messageAt(index)
      result.push({
        kind: 'message',
        key: message?.key ?? `message:${index}`,
        messageIndex: index,
      })
    }

    return result
  }

  let previousDate = ''

  for (let index = 0; index < count; index++) {
    const message = source[index]
    if (!message) {
      continue
    }

    const date = message.localTime.slice(0, 10) || '未知日期'
    if (date !== previousDate) {
      result.push({
        kind: 'date',
        key: `date:${date}:${index}`,
        label: date,
        size: geometry.dateRowHeight,
      })
      previousDate = date
    }

    result.push({
      kind: 'message',
      key: message.key,
      messageIndex: index,
    })
  }

  return result
})

const hasSearch = computed(() => searchText.value.trim().length > 0)
const currentHit = computed(() =>
  activeSearchIndex.value >= 0 ? searchHits.value[activeSearchIndex.value] : undefined,
)
const exportedChats = computed<ChatExportChat[]>(() => {
  const data = documentData.value
  if (!data) {
    return []
  }

  if (data.chats?.length) {
    return data.chats
  }

  return [createLegacyChat(data)]
})
const activeChat = computed(() =>
  exportedChats.value.find((chat) => chat.key === activeChatKey.value) ?? exportedChats.value[0] ?? null,
)
const activeConversation = computed(() => activeChat.value?.conversation ?? documentData.value?.conversation ?? null)
const activeMessageCount = computed(() => activeChat.value?.messageCount ?? 0)
const isMergedExport = computed(() => exportedChats.value.length > 1 || documentData.value?.conversation.logicalType === 'merged')
const showConversationList = computed(() => isMergedExport.value && (!isNarrow.value || narrowScreen.value === 'list'))
const showChatPane = computed(() => !isMergedExport.value || !isNarrow.value || narrowScreen.value === 'chat')
const bubbleMax = computed(() => bubbleMaxWidth(timelineContentWidth.value))
const systemMax = computed(() => systemPillMaxWidth(timelineContentWidth.value))
const showSourceLabels = computed(() => (activeConversation.value?.sources.length ?? 0) > 1)
const viewerStyle = computed<Record<string, string>>(() => {
  if (!isMergedExport.value || isNarrow.value) {
    return {} as Record<string, string>
  }

  const width = isConversationListCollapsed.value ? collapsedConversationListWidth : conversationListWidth.value
  return {
    '--conversation-list-width': `${width}px`,
  }
})
const themeIcon = computed(() => schemeMode.value === 'dark' ? 'dark_mode' : schemeMode.value === 'light' ? 'light_mode' : 'brightness_auto')
const themeMenu = computed<MenuEntry[]>(() => [
  { key: 'auto', label: '跟随系统', icon: 'brightness_auto', type: 'radio', checked: schemeMode.value === 'auto' },
  { key: 'light', label: '浅色', icon: 'light_mode', type: 'radio', checked: schemeMode.value === 'light' },
  { key: 'dark', label: '深色', icon: 'dark_mode', type: 'radio', checked: schemeMode.value === 'dark' },
])
const moreMenu = computed<MenuEntry[]>(() => [
  ...(isNarrow.value
    ? [
        { key: 'top', label: '回到最早', icon: 'vertical_align_top' },
        { key: 'bottom', label: '回到最新', icon: 'vertical_align_bottom' },
        { key: 'divider', type: 'divider' as const },
      ]
    : []),
  { key: 'virtualization', label: '虚拟化列表', type: 'checkbox', checked: isVirtualizationEnabled.value, disabled: isLoadingAllMessages.value },
])

function createLegacyChat(data: ChatExportDocument): ChatExportChat {
  return {
    key: data.conversation.key,
    conversation: data.conversation,
    participants: data.participants,
    messageCount: data.metadata.messageCount ?? data.messages?.length ?? 0,
    messages: data.messages,
    messageChunks: data.messageChunks,
    timelineDates: data.timelineDates,
    messageIndex: data.messageIndex,
  }
}

function chunkCacheKey(chunk: { key?: string; index: number }) {
  return chunk.key ?? String(chunk.index)
}
const rowVirtualizer = useVirtualizer<HTMLDivElement, HTMLDivElement>(
  computed(() => ({
    count: rows.value.length,
    getScrollElement: () => timelineScrollRef.value,
    estimateSize: rowSize,
    getItemKey: (index) => rows.value[index]?.key ?? index,
    overscan: 12,
  })),
)
const virtualRows = computed(() => rowVirtualizer.value.getVirtualItems())
const timelineHeight = computed(() => rowVirtualizer.value.getTotalSize())
const renderedRows = computed<RenderedTimelineRow[]>(() =>
  virtualRows.value.flatMap((virtualRow) => {
    const row = materializeRow(virtualRow.index)
    return row ? [{ virtualRow, row }] : []
  }),
)
const fullRows = computed<FullTimelineRow[]>(() => {
  if (isVirtualizationEnabled.value) {
    return []
  }

  return rows.value.flatMap((_, rowIndex) => {
    const row = materializeRow(rowIndex)
    return row ? [{ rowIndex, row }] : []
  })
})

onMounted(async () => {
  document.addEventListener('keydown', handleGlobalKeyDown, true)
  narrowMedia = window.matchMedia(narrowLayoutQuery)
  isNarrow.value = narrowMedia.matches
  narrowMedia.addEventListener('change', handleNarrowChange)

  try {
    documentData.value = await loadChatExport()
    await afterDocumentLoaded()
  } catch (error) {
    errorMessage.value = error instanceof Error ? error.message : String(error)
  }
})

onUnmounted(() => {
  document.removeEventListener('keydown', handleGlobalKeyDown, true)
  narrowMedia?.removeEventListener('change', handleNarrowChange)
  window.clearTimeout(searchTimer)
  window.clearTimeout(visibleLoadTimer)
  window.clearTimeout(transientHighlightTimer)
  finishConversationListResize()
  timelineResizeObserver?.disconnect()
  stopVoice()
})

watch(searchText, () => {
  scheduleSearch()
})

function handleNarrowChange(event: MediaQueryListEvent) {
  isNarrow.value = event.matches
  void nextTick(() => observeTimelineResize())
}

async function afterDocumentLoaded() {
  activeChatKey.value = exportedChats.value[0]?.key ?? ''
  narrowScreen.value = isMergedExport.value ? 'list' : 'chat'
  await activateChat(activeChatKey.value)
}

async function activateChat(chatKey: string) {
  const chat = exportedChats.value.find((item) => item.key === chatKey) ?? exportedChats.value[0]
  if (!chat) {
    return
  }

  activeChatKey.value = chat.key
  activeChatLoadVersion += 1
  searchRequestId += 1
  isLoadingAllMessages.value = false
  searchText.value = ''
  searchHits.value = []
  activeSearchIndex.value = -1
  searchStatus.value = ''
  isSearching.value = false
  isSearchEmpty.value = false
  transientHighlightKey.value = ''
  forwardMessage.value = null
  stopVoice()
  resetLoadedMessages()
  await nextTick()
  observeTimelineResize()
  rowVirtualizer.value.scrollToOffset(0, { behavior: 'auto' })
  if (isVirtualizationEnabled.value) {
    await ensureVisibleMessagesLoaded()
  } else {
    await loadFullTimelineForActiveChat(true)
  }
}

function resetLoadedMessages() {
  messageCache.value = new Map()
  rowSizeCache.value = new Map()
  continuationCache.clear()
  loadingChunks.clear()
  loadedChunkRanges.splice(0)
  searchChunkCache.clear()
  clearTextMeasureCache()
  rebuildReplyIndex()
}

function rebuildReplyIndex() {
  replyIndexBySeq.clear()
  replyIndexByMessageId.clear()
  replyIndexByRandom.clear()

  const chat = activeChat.value
  if (chat?.messageIndex) {
    for (const message of chat.messageIndex) {
      addReplyIndex(message)
    }
    return
  }

  chat?.messages?.forEach((message, index) => addReplyIndex({
    index,
    key: message.key,
    conversationKey: message.raw.conversationKey,
    messageId: message.messageId,
    messageRandom: message.messageRandom,
    messageSeq: message.messageSeq,
  }))
}

function addReplyIndex(message: ChatExportMessageIndex) {
  if (message.messageSeq !== 0) {
    addReplyIndexValue(replyIndexBySeq, message.conversationKey, message.messageSeq, message)
  }
  if (message.messageId !== 0) {
    addReplyIndexValue(replyIndexByMessageId, message.conversationKey, message.messageId, message)
  }
  if (message.messageRandom !== 0) {
    addReplyIndexValue(replyIndexByRandom, message.conversationKey, message.messageRandom, message)
  }
}

function addReplyIndexValue(
  map: Map<string, ChatExportMessageIndex>,
  conversationKey: string,
  value: number,
  message: ChatExportMessageIndex,
) {
  const preciseKey = replyLookupKey(conversationKey, value)
  if (!map.has(preciseKey)) {
    map.set(preciseKey, message)
  }

  const fallbackKey = replyLookupKey('', value)
  if (!map.has(fallbackKey)) {
    map.set(fallbackKey, message)
  }
}

function replyLookupKey(conversationKey: string | undefined, value: number) {
  return `${conversationKey || '*'}:${value}`
}

watch(virtualRows, () => {
  if (isVirtualizationEnabled.value) {
    scheduleVisibleMessagesLoad()
  }
})

function rowSize(index: number) {
  const row = rows.value[index]
  if (!row) {
    return defaultMessageRowSize
  }

  return row.kind === 'date'
    ? row.size
    : rowSizeCache.value.get(index) ?? defaultMessageRowSize
}

function materializeRow(index: number): TimelineRow | null {
  const row = rows.value[index]
  if (!row) {
    return null
  }

  if (row.kind === 'date') {
    return row
  }

  const message = messageAt(row.messageIndex)
  if (!message) {
    scheduleVisibleMessagesLoad()
    return null
  }

  ensureMessageRowSize(row.messageIndex)

  return {
    kind: 'message',
    key: message.key,
    message,
    messageIndex: row.messageIndex,
    size: rowSize(index),
  }
}

function messageAt(messageIndex: number) {
  return activeChat.value?.messages?.[messageIndex] ?? messageCache.value.get(messageIndex)
}

/** 这条消息是否接着上一条的分组; 两条都加载后判断一次并记住 */
function continuationAt(messageIndex: number) {
  if (messageIndex <= 0) {
    return false
  }

  const cached = continuationCache.get(messageIndex)
  if (cached !== undefined) {
    return cached
  }

  const message = messageAt(messageIndex)
  const previous = messageAt(messageIndex - 1)
  if (!message || !previous) {
    return false
  }

  const value = isContinuationOf(previous, message)
  continuationCache.set(messageIndex, value)
  return value
}

async function ensureVisibleMessagesLoaded() {
  if (!isVirtualizationEnabled.value) {
    return
  }

  const pending = virtualRows.value
    .map((row) => rows.value[row.index])
    .filter((row): row is Extract<TimelineRowMeta, { kind: 'message' }> =>
      row?.kind === 'message' &&
      (!messageAt(row.messageIndex) || !rowSizeCache.value.has(messageIndexToRowIndex(row.messageIndex))),
    )

  await Promise.all(pending.map(async (row) => {
    await ensureMessageLoaded(row.messageIndex)
    ensureMessageRowSize(row.messageIndex)
  }))
}

function scheduleVisibleMessagesLoad() {
  if (!isVirtualizationEnabled.value) {
    return
  }

  window.clearTimeout(visibleLoadTimer)
  visibleLoadTimer = window.setTimeout(() => {
    void ensureVisibleMessagesLoaded()
  }, visibleMessageLoadDelayMilliseconds)
}

async function setVirtualization(enabled: boolean) {
  if (enabled === isVirtualizationEnabled.value) {
    return
  }

  if (!enabled) {
    await disableVirtualization()
    return
  }

  enableVirtualization()
}

async function disableVirtualization() {
  isVirtualizationEnabled.value = false
  await loadFullTimelineForActiveChat(true)
}

async function loadFullTimelineForActiveChat(scrollToTop: boolean) {
  isLoadingAllMessages.value = true
  window.clearTimeout(visibleLoadTimer)
  try {
    await loadAllMessages()
    for (let index = 0; index < rows.value.length; index++) {
      const row = rows.value[index]
      if (row?.kind === 'message') {
        ensureMessageRowSize(row.messageIndex)
      }
    }
    await nextTick()
    if (scrollToTop) {
      timelineScrollElement()?.scrollTo({ top: 0, behavior: 'auto' })
    }
  } finally {
    isLoadingAllMessages.value = false
  }
}

function enableVirtualization() {
  isVirtualizationEnabled.value = true
  void nextTick().then(() => {
    recomputeCachedRowSizes()
    rowVirtualizer.value.scrollToOffset(0, { behavior: 'auto' })
    scheduleVisibleMessagesLoad()
  })
}

async function loadAllMessages() {
  const chat = activeChat.value
  const total = chat?.messageCount ?? chat?.messages?.length ?? 0
  if (!chat || total <= 0) {
    return
  }

  if (chat.messages) {
    return
  }

  const loadVersion = activeChatLoadVersion
  for (let index = 0; index < total;) {
    if (loadVersion !== activeChatLoadVersion) {
      return
    }

    const messageIndex = index
    await ensureMessageLoaded(messageIndex)
    if (loadVersion !== activeChatLoadVersion) {
      return
    }

    const chunk = chat.messageChunks?.find((item) =>
      messageIndex >= item.start && messageIndex < item.start + item.count,
    )
    index += chunk ? Math.max(1, chunk.count - Math.max(0, messageIndex - chunk.start)) : 1
    await nextFrame()
  }
}

async function ensureMessageLoaded(messageIndex: number) {
  const chat = activeChat.value
  if (!chat || chat.messages?.[messageIndex] || messageCache.value.has(messageIndex)) {
    return
  }

  const chunk = chat.messageChunks?.find((item) =>
    messageIndex >= item.start && messageIndex < item.start + item.count,
  )
  if (!chunk) {
    return
  }

  const cacheKey = chunkCacheKey(chunk)
  let loadTask = loadingChunks.get(cacheKey)
  if (!loadTask) {
    loadTask = loadMessageChunkIntoCache(chat, chunk, activeChatLoadVersion)
    loadingChunks.set(cacheKey, loadTask)
    loadTask.finally(() => {
      if (loadingChunks.get(cacheKey) === loadTask) {
        loadingChunks.delete(cacheKey)
      }
    })
  }

  await loadTask
}

async function loadMessagesForLookup(messageIndex: number) {
  const chat = activeChat.value
  if (!chat) {
    return []
  }

  if (chat.messages) {
    return chat.messages
  }

  const chunk = chat.messageChunks?.find((item) =>
    messageIndex >= item.start && messageIndex < item.start + item.count,
  )
  if (!chunk) {
    return []
  }

  const cacheKey = chunkCacheKey(chunk)
  let task = searchChunkCache.get(cacheKey)
  if (!task) {
    task = loadMessageChunk(chat, chunk.start)
    searchChunkCache.set(cacheKey, task)
    task.finally(() => {
      if (searchChunkCache.get(cacheKey) === task) {
        searchChunkCache.delete(cacheKey)
      }
    })
  }

  return task
}

async function loadMessageChunkIntoCache(
  chat: ChatExportChat,
  chunk: { key?: string; index: number; start: number; count: number },
  loadVersion: number,
) {
  const messages = await loadMessageChunk(chat, chunk.start)
  if (loadVersion !== activeChatLoadVersion) {
    return
  }

  const nextMessages = new Map(messageCache.value)
  for (let offset = 0; offset < messages.length; offset++) {
    const message = messages[offset]
    if (!message) {
      continue
    }
    const absoluteIndex = chunk.start + offset
    nextMessages.set(absoluteIndex, message)
  }
  rememberLoadedChunk(nextMessages, chunk)
  messageCache.value = nextMessages

  // 这一块之后的第一条消息可能接着这里的最后一条: 它的行高是在不知道的情况下算的
  refreshBoundaryRowSize(chunk.start + chunk.count)
}

function refreshBoundaryRowSize(messageIndex: number) {
  if (continuationCache.has(messageIndex) || !messageAt(messageIndex) || !messageAt(messageIndex - 1)) {
    return
  }

  const rowIndex = messageIndexToRowIndex(messageIndex)
  if (rowIndex < 0 || !rowSizeCache.value.has(rowIndex)) {
    return
  }

  const nextSizes = new Map(rowSizeCache.value)
  nextSizes.delete(rowIndex)
  rowSizeCache.value = nextSizes
  ensureMessageRowSize(messageIndex)
}

function rememberLoadedChunk(
  cache: Map<number, ChatExportMessage>,
  chunk: { key?: string; index: number; start: number; count: number },
) {
  const cacheKey = chunkCacheKey(chunk)
  const existingIndex = loadedChunkRanges.findIndex((item) => item.key === cacheKey)
  if (existingIndex >= 0) {
    loadedChunkRanges.splice(existingIndex, 1)
  }

  loadedChunkRanges.push({ ...chunk, key: cacheKey })
  if (!isVirtualizationEnabled.value) {
    return
  }

  while (loadedChunkRanges.length > loadedMessageChunkLimit) {
    const removed = loadedChunkRanges.shift()
    if (!removed) {
      break
    }

    for (let index = removed.start; index < removed.start + removed.count; index++) {
      cache.delete(index)
    }
  }
}

function messageIndexToRowIndex(messageIndex: number) {
  const timelineDates = activeChat.value?.timelineDates
  if (timelineDates?.length) {
    return messageIndex + countTimelineDatesBeforeOrAt(messageIndex, timelineDates)
  }

  return rows.value.findIndex(row => row.kind === 'message' && row.messageIndex === messageIndex)
}

function countTimelineDatesBeforeOrAt(messageIndex: number, timelineDates: ChatExportDocument['timelineDates']) {
  let low = 0
  let high = timelineDates?.length ?? 0

  while (low < high) {
    const middle = Math.floor((low + high) / 2)
    if ((timelineDates?.[middle]?.messageIndex ?? Number.MAX_SAFE_INTEGER) <= messageIndex) {
      low = middle + 1
    } else {
      high = middle
    }
  }

  return low
}

function ensureMessageRowSize(messageIndex: number) {
  const message = messageAt(messageIndex)
  if (!message) {
    return
  }

  const rowIndex = messageIndexToRowIndex(messageIndex)
  if (rowIndex < 0 || rowSizeCache.value.has(rowIndex)) {
    return
  }

  const nextSizes = new Map(rowSizeCache.value)
  const size = estimateRowSize(message, messageIndex)
  nextSizes.set(rowIndex, size)
  rowSizeCache.value = nextSizes
  rowVirtualizer.value.resizeItem(rowIndex, size)
}

function estimateRowSize(message: ChatExportMessage, messageIndex: number) {
  return estimateMessageRowHeight(message, {
    continuation: continuationAt(messageIndex),
    showSource: showSourceLabels.value,
    contentWidth: timelineContentWidth.value,
  })
}

function observeTimelineResize() {
  timelineResizeObserver?.disconnect()
  timelineResizeObserver = null
  updateTimelineContentWidth(true)

  const element = timelineScrollRef.value
  if (!element || typeof ResizeObserver === 'undefined') {
    return
  }

  timelineResizeObserver = new ResizeObserver(() => updateTimelineContentWidth())
  timelineResizeObserver.observe(element)
}

function updateTimelineContentWidth(force = false) {
  const element = timelineScrollRef.value
  if (!element) {
    return
  }

  const style = window.getComputedStyle(element)
  const contentWidth = Math.max(
    1,
    Math.floor(element.clientWidth - cssPixels(style.paddingLeft) - cssPixels(style.paddingRight)),
  )

  if (!force && Math.abs(contentWidth - timelineContentWidth.value) < 1) {
    return
  }

  const anchorRowIndex = force ? -1 : currentViewportAnchorRowIndex()
  timelineContentWidth.value = contentWidth
  recomputeCachedRowSizes()
  if (isVirtualizationEnabled.value && anchorRowIndex >= 0) {
    window.requestAnimationFrame(() => {
      rowVirtualizer.value.scrollToIndex(anchorRowIndex, { align: 'center', behavior: 'auto' })
      scheduleVisibleMessagesLoad()
    })
  }
}

function recomputeCachedRowSizes() {
  const touchedRowIndexes = new Set(rowSizeCache.value.keys())
  for (const virtualRow of virtualRows.value) {
    touchedRowIndexes.add(virtualRow.index)
  }

  const nextSizes = new Map<number, number>()
  for (const rowIndex of touchedRowIndexes) {
    const row = rows.value[rowIndex]
    if (!row) {
      continue
    }

    if (row.kind === 'date') {
      rowVirtualizer.value.resizeItem(rowIndex, row.size)
      continue
    }

    const message = messageAt(row.messageIndex)
    if (!message) {
      rowVirtualizer.value.resizeItem(rowIndex, defaultMessageRowSize)
      continue
    }

    const size = estimateRowSize(message, row.messageIndex)
    nextSizes.set(rowIndex, size)
    rowVirtualizer.value.resizeItem(rowIndex, size)
  }

  rowSizeCache.value = nextSizes
  scheduleVisibleMessagesLoad()
}

function cssPixels(value: string) {
  const parsed = Number.parseFloat(value)
  return Number.isFinite(parsed) ? parsed : 0
}

function currentViewportAnchorRowIndex() {
  const element = timelineScrollRef.value
  if (!element) {
    return -1
  }

  const containerRect = element.getBoundingClientRect()
  const targetY = containerRect.top + containerRect.height / 2
  let bestIndex = -1
  let bestDistance = Number.POSITIVE_INFINITY

  for (const row of element.querySelectorAll<HTMLElement>('.timeline-row')) {
    const rowIndex = Number(row.dataset.index)
    if (!Number.isFinite(rowIndex)) {
      continue
    }

    const rect = row.getBoundingClientRect()
    const distance = Math.abs((rect.top + rect.bottom) / 2 - targetY)
    if (distance < bestDistance) {
      bestDistance = distance
      bestIndex = rowIndex
    }
  }

  return bestIndex
}

/** 和桌面端日期胶囊一样显示 "7月7日"; 不是今年时才带年份 */
function formatDateLabel(label: string) {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(label)
  if (!match) {
    return label
  }

  const year = Number(match[1])
  const month = Number(match[2])
  const day = Number(match[3])
  return year === new Date().getFullYear() ? `${month}月${day}日` : `${year}年${month}月${day}日`
}

function conversationTypeLabel(type: string) {
  return type.includes('Group') || type === 'Group'
    ? '群聊'
    : type.includes('Private') || type === 'Private'
      ? '私聊'
      : type
}

function logicalLabel(conversation: ChatExportConversation) {
  if (!conversation.logicalId) {
    return conversationTypeLabel(conversation.type)
  }

  return conversation.logicalType === 'group'
    ? `群号 ${conversation.logicalId}`
    : conversation.logicalType === 'private'
      ? `QQ ${conversation.logicalId}`
      : conversation.logicalId
}

const headerSubtitle = computed(() => {
  const conversation = activeConversation.value
  if (!conversation) {
    return ''
  }

  const parts = [logicalLabel(conversation), `${activeMessageCount.value.toLocaleString('zh-CN')} 条消息`]
  if (conversation.sources.length > 1) {
    parts.push(`${conversation.sources.length} 个数据库来源`)
  }
  return parts.join(' · ')
})

function messageSourceLabel(message: ChatExportMessage) {
  return activeConversation.value?.sources.find((source) =>
    source.key === message.raw.conversationKey,
  )?.title
}

function chooseChatJson() {
  fileInput.value?.click()
}

async function loadSelectedChatJson(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file) {
    return
  }

  try {
    documentData.value = await loadChatExportFromFile(file)
    errorMessage.value = ''
    searchText.value = ''
    searchHits.value = []
    activeSearchIndex.value = -1
    window.scrollTo({ top: 0 })
    await afterDocumentLoaded()
  } catch (error) {
    errorMessage.value = error instanceof Error ? error.message : String(error)
  } finally {
    input.value = ''
  }
}

function createSearchText(message: ChatExportMessage) {
  const parts: Array<string | null | undefined> = [
    message.displayText,
    message.reply?.previewText,
    message.systemHint?.action,
    message.systemHint?.sourceName,
    message.systemHint?.targetName,
  ]

  for (const segment of message.segments) {
    parts.push(segment.displayText, segment.text)
    if (segment.media) {
      parts.push(segment.media.displayText, segment.media.fileName)
    }
    if (segment.forwardedMessage) {
      parts.push(segment.forwardedMessage.title, segment.forwardedMessage.footer, ...segment.forwardedMessage.previewLines)
    }
    if (segment.sharedContact) {
      parts.push(segment.sharedContact.title, segment.sharedContact.subtitle, segment.sharedContact.tag)
    }
    if (segment.miniApp) {
      parts.push(segment.miniApp.appName, segment.miniApp.title, segment.miniApp.hostName)
    }
  }

  return parts.filter(Boolean).join('\n')
}

function createSearchPreviewText(message: ChatExportMessage) {
  const text = message.displayText || message.systemHint?.action || message.segments
    .map((segment) => segment.displayText || segment.text)
    .filter(Boolean)
    .join(' ')

  return text.replace(/\s+/g, ' ').trim() || '[消息]'
}

function scheduleSearch() {
  window.clearTimeout(searchTimer)
  searchRequestId += 1
  isSearching.value = false
  isSearchEmpty.value = false
  searchTimer = window.setTimeout(runSearch, searchDebounceMilliseconds)
}

function runSearch() {
  const query = searchText.value.trim()
  searchRequestId += 1
  const requestId = searchRequestId

  if (!query) {
    searchHits.value = []
    activeSearchIndex.value = -1
    searchStatus.value = ''
    isSearching.value = false
    isSearchEmpty.value = false
    return
  }

  searchHits.value = []
  activeSearchIndex.value = -1
  isSearching.value = true
  isSearchEmpty.value = false
  searchProgress.value = 0
  searchStatus.value = '正在搜索...'
  void searchInBatches(requestId, query)
}

async function searchInBatches(requestId: number, query: string) {
  const chat = activeChat.value
  const normalizedQuery = normalizeSearchText(query)
  if (!chat || !normalizedQuery) {
    applySearchResults(requestId, query, [])
    return
  }

  const hits: SearchHitView[] = []
  const total = chat.messageCount ?? chat.messages?.length ?? 0
  for (let index = 0; index < total;) {
    if (requestId !== searchRequestId || query !== searchText.value.trim()) {
      isSearching.value = false
      return
    }

    const messages = await loadMessagesForLookup(index)
    if (requestId !== searchRequestId || query !== searchText.value.trim()) {
      isSearching.value = false
      return
    }

    const chunk = chat.messageChunks?.find((item) =>
      index >= item.start && index < item.start + item.count,
    )
    const baseIndex = chat.messages ? 0 : chunk?.start ?? index
    const startOffset = Math.max(0, index - baseIndex)
    for (let offset = startOffset; offset < messages.length && index < total; offset++, index++) {
      const message = messages[offset]
      if (message && normalizeSearchText(createSearchText(message)).includes(normalizedQuery)) {
        hits.push({
          key: message.key,
          index,
          preview: createPreview(createSearchPreviewText(message), query),
          sender: message.sender.displayName,
          time: message.localTime.slice(0, 16),
        })
      }
    }

    if (messages.length === 0) {
      index++
    }

    applySearchResults(requestId, query, hits.slice(), false, index, total)
    await nextFrame()
  }

  applySearchResults(requestId, query, hits, true, total, total)
}

async function openSearch() {
  isSearchOpen.value = true
  await nextTick()
  searchPanelRef.value?.focus()
}

function toggleSearch() {
  if (isSearchOpen.value) {
    closeSearch()
  } else {
    void openSearch()
  }
}

function closeSearch() {
  cancelSearch()
  isSearchOpen.value = false
}

function cancelSearch() {
  window.clearTimeout(searchTimer)
  searchRequestId += 1
  isSearching.value = false
  if (searchText.value.trim()) {
    searchStatus.value = searchHits.value.length > 0 ? `已停止, 已找到 ${searchHits.value.length} 条` : '已停止'
  }
}

function handleGlobalKeyDown(event: KeyboardEvent) {
  // 看图和合并转发对话框自己处理按键
  if (isImageViewerOpen.value || forwardMessage.value) {
    return
  }

  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'f') {
    if (!showChatPane.value) {
      return
    }
    event.preventDefault()
    void openSearch()
    return
  }

  if (event.key === 'Escape' && isSearchOpen.value) {
    event.preventDefault()
    closeSearch()
    return
  }

  if (isTextInputActive()) {
    return
  }

  if (event.key === 'Home' || event.key === 'End') {
    event.preventDefault()
    if (event.repeat) {
      return
    }

    if (event.ctrlKey || event.metaKey) {
      void (event.key === 'Home' ? scrollToTimelineStart() : scrollToTimelineEnd())
      return
    }

    if (event.key === 'Home') {
      scrollPageUp()
      return
    }

    scrollPageDown()
  }
}

function handleTimelineWheel(event: WheelEvent) {
  if (!event.altKey) {
    return
  }

  event.preventDefault()
  timelineScrollElement()?.scrollBy({
    top: event.deltaY * 3,
    left: event.deltaX * 3,
    behavior: 'auto',
  })
}

function isTextInputActive() {
  const element = document.activeElement
  return (
    element instanceof HTMLInputElement ||
    element instanceof HTMLTextAreaElement ||
    (element instanceof HTMLElement && element.isContentEditable)
  )
}

function applySearchResults(
  requestId: number,
  query: string,
  hits: SearchHitView[],
  done = true,
  scanned = 0,
  total = 0,
) {
  if (requestId !== searchRequestId || query !== searchText.value.trim()) {
    return
  }

  searchHits.value = hits
  activeSearchIndex.value = hits.length > 0 ? Math.max(0, activeSearchIndex.value) : -1
  isSearching.value = !done
  searchProgress.value = total > 0 ? Math.min(100, (scanned / total) * 100) : 0
  if (!done) {
    searchStatus.value = `正在搜索 ${scanned.toLocaleString('zh-CN')}/${total.toLocaleString('zh-CN')}, 已找到 ${hits.length} 条`
    return
  }

  isSearchEmpty.value = hits.length === 0
  searchStatus.value = hits.length > 0 ? `找到 ${hits.length} 条` : '没有找到'
}

function jumpToSearchHit(index: number) {
  const hit = searchHits.value[index]
  if (!hit) {
    return
  }

  activeSearchIndex.value = index
  searchPanelRef.value?.scrollActiveIntoView(index)
  void jumpToMessageIndex(hit.index, hit.key)
}

async function jumpToReply(reply: ChatExportReply, sourceMessage?: ChatExportMessage) {
  const target = await findReplyTarget(reply, sourceMessage?.raw.conversationKey)
  if (target) {
    await jumpToMessageIndex(target.index, target.message.key, {
      behavior: target.wasLoaded ? 'smooth' : 'auto',
      transientHighlight: true,
    })
  }
}

async function findReplyTarget(reply: ChatExportReply, conversationKey?: string) {
  const chat = activeChat.value
  const total = chat?.messageCount ?? chat?.messages?.length ?? 0
  if (!chat || total <= 0) {
    return null
  }

  const indexedTarget =
    lookupReplyIndex(replyIndexBySeq, conversationKey, reply.messageSeq) ??
    lookupReplyIndex(replyIndexBySeq, conversationKey, reply.alternateMessageSeq) ??
    lookupReplyIndex(replyIndexByMessageId, conversationKey, reply.messageId) ??
    lookupReplyIndex(replyIndexByMessageId, conversationKey, reply.internalMessageId) ??
    lookupReplyIndex(replyIndexByRandom, conversationKey, reply.messageRandom)
  if (indexedTarget) {
    const wasLoaded = !!messageAt(indexedTarget.index)
    await ensureMessageLoaded(indexedTarget.index)
    const message = messageAt(indexedTarget.index)
    return message
      ? { index: indexedTarget.index, message, wasLoaded }
      : { index: indexedTarget.index, message: indexedTarget, wasLoaded }
  }

  for (let index = 0; index < total;) {
    const messages = await loadMessagesForLookup(index)
    const chunk = chat.messageChunks?.find((item) =>
      index >= item.start && index < item.start + item.count,
    )
    const baseIndex = chat.messages ? 0 : chunk?.start ?? index

    for (let offset = Math.max(0, index - baseIndex); offset < messages.length && index < total; offset++, index++) {
      const message = messages[offset]
      if (message && isReplyTarget(message, reply, conversationKey)) {
        return { index, message, wasLoaded: !!messageAt(index) }
      }
    }

    if (messages.length === 0) {
      index++
    }

    await nextFrame()
  }

  return null
}

function lookupReplyIndex(
  map: Map<string, ChatExportMessageIndex>,
  conversationKey: string | undefined,
  value: number,
) {
  if (value === 0) {
    return undefined
  }

  return map.get(replyLookupKey(conversationKey, value)) ?? map.get(replyLookupKey('', value))
}

function isReplyIndexTarget(
  message: Pick<ChatExportMessage, 'messageId' | 'messageRandom' | 'messageSeq'>,
  reply: ChatExportReply,
) {
  return (reply.messageSeq !== 0 && message.messageSeq === reply.messageSeq) ||
    (reply.alternateMessageSeq !== 0 && message.messageSeq === reply.alternateMessageSeq) ||
    (reply.messageId !== 0 && message.messageId === reply.messageId) ||
    (reply.internalMessageId !== 0 && message.messageId === reply.internalMessageId) ||
    (reply.messageRandom !== 0 && message.messageRandom === reply.messageRandom)
}

function isReplyTarget(message: ChatExportMessage, reply: ChatExportReply, conversationKey?: string) {
  return (!conversationKey || message.raw.conversationKey === conversationKey) && isReplyIndexTarget(message, reply)
}

function jumpToPreviousHit() {
  if (searchHits.value.length === 0) {
    return
  }

  const nextIndex = activeSearchIndex.value <= 0 ? searchHits.value.length - 1 : activeSearchIndex.value - 1
  jumpToSearchHit(nextIndex)
}

function jumpToNextHit() {
  if (searchHits.value.length === 0) {
    return
  }

  const nextIndex = activeSearchIndex.value >= searchHits.value.length - 1 ? 0 : activeSearchIndex.value + 1
  jumpToSearchHit(nextIndex)
}

async function jumpToMessage(messageKey: string) {
  const rowIndex = rows.value.findIndex((row) => {
    if (row.kind !== 'message') {
      return false
    }

    return row.key === messageKey || messageAt(row.messageIndex)?.key === messageKey
  })
  if (rowIndex < 0) {
    return
  }

  await scrollToRowIndex(rowIndex, messageKey, 'center', 'auto')
}

async function jumpToMessageIndex(
  messageIndex: number,
  messageKey: string,
  options: { behavior?: ScrollBehavior; transientHighlight?: boolean } = {},
) {
  const rowIndex = messageIndexToRowIndex(messageIndex)
  if (rowIndex < 0) {
    await jumpToMessage(messageKey)
    return
  }

  await scrollToRowIndex(rowIndex, messageKey, 'center', options.behavior ?? 'auto')
  if (options.transientHighlight) {
    showTransientHighlight(messageKey)
  }
}

function scrollPageUp() {
  const element = timelineScrollElement()
  element?.scrollBy({ top: -element.clientHeight * keyScrollStepRatio, behavior: 'auto' })
}

function scrollPageDown() {
  const element = timelineScrollElement()
  element?.scrollBy({ top: element.clientHeight * keyScrollStepRatio, behavior: 'auto' })
}

async function scrollToTimelineStart() {
  if (!isVirtualizationEnabled.value) {
    timelineScrollElement()?.scrollTo({ top: 0, behavior: 'auto' })
    return
  }

  rowVirtualizer.value.scrollToOffset(0, { behavior: 'auto' })
  scheduleVisibleMessagesLoad()
}

async function scrollToTimelineEnd() {
  const element = timelineScrollElement()
  const lastIndex = rows.value.length - 1
  if (!element || lastIndex < 0) {
    return
  }

  if (!isVirtualizationEnabled.value) {
    element.scrollTo({ top: element.scrollHeight, behavior: 'auto' })
    return
  }

  const row = rows.value[lastIndex]
  if (row?.kind === 'message') {
    await ensureMessageLoaded(row.messageIndex)
    ensureMessageRowSize(row.messageIndex)
  }

  rowVirtualizer.value.scrollToIndex(lastIndex, { align: 'end', behavior: 'auto' })
  await nextFrame()
  rowVirtualizer.value.scrollToIndex(lastIndex, { align: 'end', behavior: 'auto' })
  await nextFrame()
  element.scrollTop = element.scrollHeight
  scheduleVisibleMessagesLoad()
}

async function scrollToRowIndex(
  index: number,
  messageKey: string,
  align: 'start' | 'center' | 'end',
  behavior: ScrollBehavior,
) {
  const row = rows.value[index]
  if (row?.kind === 'message') {
    await ensureMessageLoaded(row.messageIndex)
    ensureMessageRowSize(row.messageIndex)
  }

  if (!isVirtualizationEnabled.value) {
    await nextFrame()
    centerRenderedMessage(messageKey, behavior)
    return
  }

  rowVirtualizer.value.scrollToIndex(index, { align, behavior })
  await nextFrame()
  rowVirtualizer.value.scrollToIndex(index, { align, behavior })
  await nextFrame()
  centerRenderedMessage(messageKey, behavior)
}

function centerRenderedMessage(messageKey: string, behavior: ScrollBehavior) {
  const element = timelineRef.value?.querySelector<HTMLElement>(`[data-message-key="${cssEscape(messageKey)}"] .message`)
  if (!element) {
    return
  }

  const scrollElement = timelineScrollElement()
  const rect = element.getBoundingClientRect()
  const containerRect = scrollElement?.getBoundingClientRect()
  if (scrollElement && containerRect) {
    scrollElement.scrollBy({
      top: rect.top + rect.height / 2 - containerRect.top - scrollElement.clientHeight / 2,
      behavior,
    })
    return
  }

  window.scrollBy({ top: rect.top + rect.height / 2 - window.innerHeight / 2, behavior })
}

function showTransientHighlight(messageKey: string) {
  transientHighlightKey.value = messageKey
  window.clearTimeout(transientHighlightTimer)
  transientHighlightTimer = window.setTimeout(() => {
    if (transientHighlightKey.value === messageKey) {
      transientHighlightKey.value = ''
    }
  }, 1500)
}

function timelineScrollElement() {
  return timelineScrollRef.value
}

function nextFrame() {
  return new Promise<void>((resolve) => window.requestAnimationFrame(() => resolve()))
}

function cssEscape(value: string) {
  return typeof CSS !== 'undefined' && typeof CSS.escape === 'function'
    ? CSS.escape(value)
    : value.replace(/["\\]/g, '\\$&')
}

function normalizeSearchText(value: string) {
  return value.normalize('NFKC').toLowerCase().replace(/\s+/g, ' ').trim()
}

function createPreview(text: string, query: string) {
  const source = text.replace(/\s+/g, ' ').trim()
  const lowerSource = source.toLowerCase()
  const lowerQuery = query.toLowerCase()
  const pos = lowerSource.indexOf(lowerQuery)
  const start = Math.max(0, pos < 0 ? 0 : pos - 24)
  const limit = 80
  const preview = source.slice(start, start + limit)
  return `${start > 0 ? '...' : ''}${preview}${start + limit < source.length ? '...' : ''}`
}

function chatAvatarText(conversation: ChatExportConversation) {
  return Array.from(conversation.title.trim())[0] ?? '?'
}

function selectChat(chat: ChatExportChat) {
  narrowScreen.value = 'chat'
  if (chat.key === activeChatKey.value) {
    void nextTick(() => observeTimelineResize())
    return
  }

  isSearchOpen.value = false
  void activateChat(chat.key)
}

function backToConversationList() {
  closeSearch()
  narrowScreen.value = 'list'
}

function handleThemeSelect(key: string) {
  schemeMode.value = key as SchemeMode
}

function handleMoreSelect(key: string) {
  if (key === 'virtualization') {
    void setVirtualization(!isVirtualizationEnabled.value)
  } else if (key === 'top') {
    void scrollToTimelineStart()
  } else if (key === 'bottom') {
    void scrollToTimelineEnd()
  }
}

function openImages(images: ViewerImage[], index: number) {
  viewerImages.value = images
  viewerIndex.value = index
  isImageViewerOpen.value = true
}

function openForward(message: ChatExportMessage) {
  if (message.forwardedMessages.length > 0) {
    forwardMessage.value = message
  }
}

function startConversationListResize(event: PointerEvent) {
  if (event.button !== 0) {
    return
  }

  const rect = conversationListRef.value?.getBoundingClientRect()
  if (!rect) {
    return
  }

  conversationListResizeLeft = rect.left
  conversationListWidthBeforeResize = conversationListWidth.value
  isConversationListResizing.value = true
  setDocumentResizeCursor(true)
  window.addEventListener('pointermove', resizeConversationList)
  window.addEventListener('pointerup', finishConversationListResize)
  window.addEventListener('pointercancel', finishConversationListResize)
  event.preventDefault()
}

function resizeConversationList(event: PointerEvent) {
  if (!isConversationListResizing.value) {
    return
  }

  const rawWidth = event.clientX - conversationListResizeLeft
  if (rawWidth <= collapseConversationListThreshold) {
    collapseConversationList()
    finishConversationListResize()
    return
  }

  isConversationListCollapsed.value = false
  conversationListWidth.value = Math.round(Math.min(maxConversationListWidth, Math.max(minConversationListWidth, rawWidth)))
}

function finishConversationListResize() {
  if (!isConversationListResizing.value) {
    return
  }

  isConversationListResizing.value = false
  if (!isConversationListCollapsed.value) {
    lastExpandedConversationListWidth = conversationListWidth.value
  }
  setDocumentResizeCursor(false)
  window.removeEventListener('pointermove', resizeConversationList)
  window.removeEventListener('pointerup', finishConversationListResize)
  window.removeEventListener('pointercancel', finishConversationListResize)
}

function collapseConversationList() {
  lastExpandedConversationListWidth = Math.max(minConversationListWidth, conversationListWidthBeforeResize)
  isConversationListCollapsed.value = true
}

function expandConversationList() {
  conversationListWidth.value = Math.round(Math.min(maxConversationListWidth, Math.max(minConversationListWidth, lastExpandedConversationListWidth)))
  isConversationListCollapsed.value = false
}

function setDocumentResizeCursor(enabled: boolean) {
  if (enabled) {
    documentResizeCursor = document.body.style.cursor
    documentResizeUserSelect = document.body.style.userSelect
    document.body.style.cursor = 'col-resize'
    document.body.style.userSelect = 'none'
    return
  }

  document.body.style.cursor = documentResizeCursor
  document.body.style.userSelect = documentResizeUserSelect
}
</script>

<template>
  <main
    v-if="documentData"
    class="viewer"
    :class="{
      'viewer--merged': isMergedExport,
      'viewer--narrow': isNarrow,
      'viewer--list-collapsed': isConversationListCollapsed,
      'viewer--resizing': isConversationListResizing,
    }"
    :style="viewerStyle"
  >
    <aside v-if="showConversationList" ref="conversationListRef" class="conversation-pane">
      <template v-if="!isConversationListCollapsed || isNarrow">
        <ConversationList :chats="exportedChats" :active-key="activeChatKey" @select="selectChat" />
        <div
          v-if="!isNarrow"
          class="conversation-resizer"
          role="separator"
          aria-orientation="vertical"
          aria-label="拖动调整聊天列表宽度"
          :aria-valuemin="minConversationListWidth"
          :aria-valuemax="maxConversationListWidth"
          :aria-valuenow="conversationListWidth"
          title="拖动调整宽度"
          @pointerdown="startConversationListResize"
        ></div>
      </template>
      <div v-else class="conversation-rail">
        <MIconButton icon="left_panel_open" label="展开聊天列表" @click="expandConversationList" />
        <button
          v-for="chat in exportedChats"
          :key="chat.key"
          type="button"
          class="conversation-rail-item"
          :class="{ active: chat.key === activeChatKey }"
          :title="chat.conversation.title"
          @click="selectChat(chat)"
        >
          <img
            v-if="localAssetUrl(chat.conversation.avatarPath)"
            :src="localAssetUrl(chat.conversation.avatarPath)"
            loading="lazy"
            decoding="async"
            alt=""
          />
          <span v-else>{{ chatAvatarText(chat.conversation) }}</span>
        </button>
      </div>
    </aside>

    <section v-if="showChatPane" class="chat-pane">
      <header v-if="activeConversation" class="chat-header">
        <MIconButton
          v-if="isMergedExport && isNarrow"
          icon="arrow_back"
          label="聊天列表"
          @click="backToConversationList"
        />
        <span class="chat-header-avatar">
          <img
            v-if="localAssetUrl(activeConversation.avatarPath)"
            :src="localAssetUrl(activeConversation.avatarPath)"
            loading="lazy"
            decoding="async"
            alt=""
          />
          <span v-else>{{ chatAvatarText(activeConversation) }}</span>
        </span>
        <div class="chat-header-text">
          <h1>{{ activeConversation.title }}</h1>
          <p>{{ headerSubtitle }}</p>
        </div>
        <div class="chat-header-actions">
          <MIconButton icon="search" label="搜索 (Ctrl+F)" toggle :selected="isSearchOpen" @click="toggleSearch" />
          <template v-if="!isNarrow">
            <MIconButton icon="vertical_align_top" label="回到最早 (Ctrl+Home)" @click="scrollToTimelineStart" />
            <MIconButton icon="vertical_align_bottom" label="回到最新 (Ctrl+End)" @click="scrollToTimelineEnd" />
          </template>
          <MMenuButton :icon="themeIcon" label="主题" :items="themeMenu" @select="handleThemeSelect" />
          <MMenuButton icon="more_vert" label="更多" :items="moreMenu" @select="handleMoreSelect" />
        </div>
      </header>

      <section ref="timelineRef" class="timeline">
        <div
          ref="timelineScrollRef"
          class="timeline-scroller"
          :class="{ 'timeline-scroller--full': !isVirtualizationEnabled }"
          @wheel="handleTimelineWheel"
        >
          <div
            v-if="isVirtualizationEnabled"
            class="timeline-spacer"
            :style="{ height: `${timelineHeight}px` }"
          >
            <div
              v-for="{ virtualRow, row } in renderedRows"
              :key="row.key"
              class="timeline-row"
              :class="row.kind === 'date' ? 'date-row' : 'message-row'"
              :data-index="virtualRow.index"
              :data-message-key="row.kind === 'message' ? row.message.key : undefined"
              :style="{ height: `${row.size}px`, transform: `translateY(${virtualRow.start}px)` }"
            >
              <div v-if="row.kind === 'date'" class="date-chip-row">
                <span class="date-chip">{{ formatDateLabel(row.label) }}</span>
              </div>
              <MessageItem
                v-else
                :message="row.message"
                :bubble-max="bubbleMax"
                :system-max="systemMax"
                :continuation="continuationAt(row.messageIndex)"
                :show-source="showSourceLabels"
                :source-label="messageSourceLabel(row.message)"
                :highlighted="currentHit?.key === row.message.key || transientHighlightKey === row.message.key"
                @reply-click="jumpToReply"
                @open-image="openImages"
                @open-forward="openForward"
              />
            </div>
          </div>
          <div v-else class="timeline-full-list">
            <div
              v-for="{ rowIndex, row } in fullRows"
              :key="row.key"
              class="timeline-row timeline-row--static"
              :class="row.kind === 'date' ? 'date-row' : 'message-row'"
              :data-index="rowIndex"
              :data-message-key="row.kind === 'message' ? row.message.key : undefined"
            >
              <div v-if="row.kind === 'date'" class="date-chip-row">
                <span class="date-chip">{{ formatDateLabel(row.label) }}</span>
              </div>
              <MessageItem
                v-else
                :message="row.message"
                :bubble-max="bubbleMax"
                :system-max="systemMax"
                :continuation="continuationAt(row.messageIndex)"
                :show-source="showSourceLabels"
                :source-label="messageSourceLabel(row.message)"
                :highlighted="currentHit?.key === row.message.key || transientHighlightKey === row.message.key"
                @reply-click="jumpToReply"
                @open-image="openImages"
                @open-forward="openForward"
              />
            </div>
          </div>
        </div>
        <div v-if="isLoadingAllMessages" class="floating-pill">
          <m3e-circular-progress-indicator class="floating-pill-spinner" indeterminate />
          <span>正在加载全部消息...</span>
        </div>
      </section>

      <SearchPanel
        v-if="isSearchOpen"
        ref="searchPanelRef"
        v-model:query="searchText"
        :hits="searchHits"
        :active-index="activeSearchIndex"
        :status="hasSearch ? searchStatus : ''"
        :searching="isSearching"
        :progress="searchProgress"
        :empty="hasSearch && isSearchEmpty"
        @close="closeSearch"
        @cancel="cancelSearch"
        @previous="jumpToPreviousHit"
        @next="jumpToNextHit"
        @jump="jumpToSearchHit"
      />
    </section>

    <ForwardDialog :message="forwardMessage" @close="forwardMessage = null" @open-image="openImages" />
    <ImageViewer v-model:open="isImageViewerOpen" v-model:index="viewerIndex" :images="viewerImages" />
  </main>

  <main v-else class="viewer-status">
    <div v-if="errorMessage" class="viewer-status-card">
      <span class="viewer-status-icon"><MIcon name="error" :size="32" /></span>
      <h1>没有读取到聊天记录</h1>
      <p>{{ errorMessage }}</p>
      <button type="button" class="filled-button" @click="chooseChatJson">
        <MIcon name="upload_file" :size="18" />
        <span>选择 chat.json</span>
      </button>
      <input
        ref="fileInput"
        type="file"
        accept="application/json,.json"
        @change="loadSelectedChatJson"
      />
    </div>
    <div v-else class="viewer-status-card">
      <m3e-loading-indicator />
      <p>正在加载聊天记录...</p>
    </div>
  </main>
</template>
