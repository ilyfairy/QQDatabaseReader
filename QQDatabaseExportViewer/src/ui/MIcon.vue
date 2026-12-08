<script setup lang="ts">
/** Material Symbols 圆角图标. 新名称要先在 icons.ts 注册, 没注册的会显示成文字 */
import { computed } from 'vue'

const props = defineProps<{ name: string; size?: number; filled?: boolean }>()
const style = computed(() => props.size == null ? undefined : { '--m3e-icon-size': `${props.size}px` })
</script>

<template>
  <m3e-icon class="m-icon" variant="rounded" :name="name" :filled="!!filled" :style="style" aria-hidden="true" />
</template>

<style scoped>
.m-icon {
  flex-shrink: 0;
  vertical-align: middle;
}
</style>
