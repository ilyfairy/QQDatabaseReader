<script setup lang="ts">
/** 图标按钮. label 同时是无障碍名称和悬停提示; toggle 时用 selected 表示按下状态 */
import { nextTick, ref, useId } from 'vue'
import MIcon from './MIcon.vue'

const props = withDefaults(defineProps<{
  icon: string
  label?: string
  variant?: 'standard' | 'filled' | 'tonal' | 'outlined'
  size?: 'xs' | 's' | 'm'
  selected?: boolean
  toggle?: boolean
  disabled?: boolean
}>(), { variant: 'standard', size: 's' })

const sizes = { xs: 'extra-small', s: 'small', m: 'medium' } as const
const id = useId()

// 悬停提示在第一次指向或聚焦时才创建: 每个 m3e 元素都要一次 Lit 渲染, 提前给大量按钮创建会拖慢页面.
// 创建时指针已经在按钮上, 收不到这次进入, 手动显示一次
const tooltipReady = ref(false)
const tooltip = ref<HTMLElement & { show(): Promise<void>; updateComplete?: Promise<unknown> }>()
async function prepareTooltip(event: PointerEvent | FocusEvent) {
  if (tooltipReady.value || !props.label) {
    return
  }
  if ('pointerType' in event && event.pointerType === 'touch') {
    return
  }

  const button = event.currentTarget as HTMLElement
  tooltipReady.value = true
  await nextTick()
  await tooltip.value?.updateComplete
  if (button.matches(':hover') || button.matches(':focus-visible')) {
    void tooltip.value?.show()
  }
}
</script>

<template>
  <m3e-icon-button
    :id="id"
    class="m-icon-button"
    :variant="variant"
    :size="sizes[size]"
    :toggle="toggle"
    :selected="!!selected"
    :disabled="disabled"
    :aria-label="label"
    @pointerenter="prepareTooltip"
    @focusin="prepareTooltip"
  >
    <MIcon :name="icon" :filled="toggle && selected" />
    <m3e-tooltip v-if="tooltipReady && label" ref="tooltip" :for="id">{{ label }}</m3e-tooltip>
  </m3e-icon-button>
</template>

<style scoped>
.m-icon-button {
  flex-shrink: 0;
  vertical-align: middle;
}
</style>
