<script setup lang="ts">
/**
 * 带菜单的图标按钮. 菜单项: 普通, 单选 (checked) 或复选; { type: 'divider' } 是分隔线.
 * 菜单第一次打开时才创建, m3e 元素有创建开销
 */
import { nextTick, ref } from 'vue'
import MIcon from './MIcon.vue'
import MIconButton from './MIconButton.vue'

export interface MenuEntry {
  key: string
  label?: string
  icon?: string
  type?: 'item' | 'radio' | 'checkbox' | 'divider'
  checked?: boolean
  disabled?: boolean
}

defineProps<{ icon: string; label: string; items: readonly MenuEntry[] }>()
const emit = defineEmits<{ select: [key: string] }>()

const anchor = ref<HTMLElement>()
const menu = ref<HTMLElement & { toggle(trigger: HTMLElement): Promise<void>; hide(): void; updateComplete?: Promise<unknown> }>()
const rendered = ref(false)

async function openMenu() {
  if (!rendered.value) {
    rendered.value = true
    await nextTick()
    await menu.value?.updateComplete
  }
  if (anchor.value && menu.value) {
    void menu.value.toggle(anchor.value)
  }
}

function choose(key: string) {
  menu.value?.hide()
  emit('select', key)
}
</script>

<template>
  <span ref="anchor" class="m-menu-button">
    <MIconButton :icon="icon" :label="label" @click="openMenu" />
    <m3e-menu v-if="rendered" ref="menu" class="m-menu" @click.stop>
      <template v-for="item in items" :key="item.key">
        <m3e-divider v-if="item.type === 'divider'" />
        <m3e-menu-item-radio v-else-if="item.type === 'radio'" :checked="!!item.checked" :disabled="!!item.disabled" @click="choose(item.key)">
          <MIcon v-if="item.icon" slot="icon" :name="item.icon" />
          {{ item.label }}
        </m3e-menu-item-radio>
        <m3e-menu-item-checkbox v-else-if="item.type === 'checkbox'" :checked="!!item.checked" :disabled="!!item.disabled" @click="choose(item.key)">
          {{ item.label }}
        </m3e-menu-item-checkbox>
        <m3e-menu-item v-else :disabled="!!item.disabled" @click="choose(item.key)">
          <MIcon v-if="item.icon" slot="icon" :name="item.icon" />
          {{ item.label }}
        </m3e-menu-item>
      </template>
    </m3e-menu>
  </span>
</template>

<style scoped>
.m-menu-button {
  display: inline-flex;
  vertical-align: middle;
}
</style>
