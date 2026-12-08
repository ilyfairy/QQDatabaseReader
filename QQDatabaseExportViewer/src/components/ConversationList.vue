<script setup lang="ts">
/** 合并导出的聊天列表, 和桌面端会话栏一样放在带色的窗口底色上 */
import { computed, ref } from 'vue'
import MIcon from '@/ui/MIcon.vue'
import { localAssetUrl } from '@/services/safeUrl'
import type { ChatExportChat, ChatExportConversation } from '@/types/chat-export'

const props = defineProps<{ chats: readonly ChatExportChat[]; activeKey: string }>()
const emit = defineEmits<{ select: [chat: ChatExportChat] }>()

const filter = ref('')
const visibleChats = computed(() => {
  const needle = filter.value.trim().toLowerCase()
  return needle
    ? props.chats.filter((chat) =>
      chat.conversation.title.toLowerCase().includes(needle) || chat.conversation.logicalId.includes(needle))
    : props.chats
})

function avatarText(conversation: ChatExportConversation) {
  return Array.from(conversation.title.trim())[0] ?? '?'
}

function subtitle(chat: ChatExportChat) {
  const count = `${(chat.messageCount ?? chat.messages?.length ?? 0).toLocaleString('zh-CN')} 条消息`
  const conversation = chat.conversation
  if (!conversation.logicalId) {
    return count
  }

  const id = conversation.logicalType === 'group'
    ? `群号 ${conversation.logicalId}`
    : conversation.logicalType === 'private'
      ? `QQ ${conversation.logicalId}`
      : conversation.logicalId
  return `${id} · ${count}`
}
</script>

<template>
  <div class="conversation-list">
    <div class="conversation-list-head">
      <h2>聊天记录</h2>
      <span>{{ chats.length }} 个聊天</span>
    </div>
    <label v-if="chats.length > 6" class="pill-field conversation-list-filter">
      <MIcon name="search" :size="20" />
      <input v-model="filter" type="search" placeholder="搜索聊天" aria-label="搜索聊天" autocomplete="off" spellcheck="false" />
    </label>
    <div class="conversation-list-scroll">
      <button
        v-for="chat in visibleChats"
        :key="chat.key"
        type="button"
        class="conversation-item"
        :class="{ active: chat.key === activeKey }"
        :aria-current="chat.key === activeKey ? 'true' : undefined"
        @click="emit('select', chat)"
      >
        <span class="conversation-avatar">
          <img
            v-if="localAssetUrl(chat.conversation.avatarPath)"
            :src="localAssetUrl(chat.conversation.avatarPath)"
            loading="lazy"
            decoding="async"
            alt=""
          />
          <span v-else>{{ avatarText(chat.conversation) }}</span>
        </span>
        <span class="conversation-text">
          <strong>{{ chat.conversation.title }}</strong>
          <small>{{ subtitle(chat) }}</small>
        </span>
      </button>
      <p v-if="visibleChats.length === 0" class="conversation-list-empty">没有匹配的聊天</p>
    </div>
  </div>
</template>
