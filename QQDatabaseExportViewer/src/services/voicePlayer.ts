/**
 * 语音消息共用一个 audio 元素: 播放另一条会停止当前这条.
 * QQ 语音多是浏览器不能解码的 SILK 或 AMR; 这类文件记为播放失败, 消息改为提供文件本身
 */
import { reactive, ref } from 'vue'

export const playingVoiceUrl = ref('')
export const failedVoiceUrls = reactive(new Set<string>())

let audio: HTMLAudioElement | null = null

function player() {
  if (!audio) {
    audio = new Audio()
    audio.preload = 'none'
    audio.addEventListener('ended', () => {
      playingVoiceUrl.value = ''
    })
    audio.addEventListener('pause', () => {
      if (audio && !audio.ended && audio.currentTime > 0) {
        playingVoiceUrl.value = ''
      }
    })
    audio.addEventListener('error', () => {
      if (audio?.src && playingVoiceUrl.value) {
        failedVoiceUrls.add(playingVoiceUrl.value)
      }
      playingVoiceUrl.value = ''
    })
  }

  return audio
}

export function toggleVoice(url: string) {
  if (!url || failedVoiceUrls.has(url)) {
    return
  }

  const element = player()
  if (playingVoiceUrl.value === url) {
    element.pause()
    playingVoiceUrl.value = ''
    return
  }

  element.pause()
  playingVoiceUrl.value = url
  element.src = url
  element.play().catch(() => {
    if (playingVoiceUrl.value === url) {
      failedVoiceUrls.add(url)
      playingVoiceUrl.value = ''
    }
  })
}

export function stopVoice() {
  audio?.pause()
  playingVoiceUrl.value = ''
}
