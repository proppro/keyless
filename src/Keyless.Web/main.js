import { format } from './format.js'
const byId = id => document.getElementById(id)
const [draft, mode, copy, clear, record, cancel, status, offline] =
  ['draft','mode','copy','clear','record','cancel','status','offline'].map(byId)
let worker, recorder, timer, raw = '', edited = false
const say = message => status.textContent = message
function idle(message) {
  clearTimeout(timer)
  recorder = null
  record.classList.remove('live')
  cancel.hidden = true
  record.disabled = draft.readOnly = clear.disabled = mode.disabled = false
  record.textContent = worker ? '开始听写' : '重新准备'
  say(message)
}
function failed() {
  worker?.terminate()
  worker = null
  idle('本地识别失败，请检查模型和浏览器可用内存后重试。')
}
function prepare() {
  record.disabled = true
  try {
    worker = new Worker(new URL('./speech.js', import.meta.url), {type:'module'})
    worker.onerror = failed
    worker.onmessage = ({data}) => {
      if (data.error) return failed()
      if (data.ready) return idle('模型就绪 · 每次最多听写 60 秒')
      if (!data.text) return idle('没听清，请靠近麦克风再试。')
      raw = data.text
      edited = false
      draft.value = format(raw, mode.selectedIndex)
      idle('已整理到预览，可编辑后复制。')
    }
    worker.postMessage(null)
  } catch { failed() }
}
function stop(discard) {
  clearTimeout(timer)
  if (discard) recorder.onstop = null
  if (recorder.state !== 'inactive') recorder.stop()
  recorder.stream.getTracks().forEach(t => t.stop())
  record.disabled = cancel.hidden = true
  record.classList.remove('live')
  if (discard) idle('已取消')
  else say('正在本机识别…')
}
record.onclick = async () => {
  if (!worker) return prepare()
  if (recorder) return stop(false)
  if (draft.value && !confirm('新结果会替换当前文字，继续听写？')) return
  record.disabled = draft.readOnly = clear.disabled = mode.disabled = true
  let stream
  try {
    stream = await navigator.mediaDevices.getUserMedia({audio:true})
    if (document.hidden) {
      stream.getTracks().forEach(t => t.stop())
      return idle('已取消')
    }
    const session = recorder = new MediaRecorder(stream)
    const parts = []
    session.onerror = () => {
      session.onstop = null
      stream.getTracks().forEach(t => t.stop())
      idle('录音中断，请重新听写。')
    }
    session.ondataavailable = e => parts.push(e.data)
    session.onstop = async () => {
      stream.getTracks().forEach(t => t.stop())
      if (session !== recorder) return
      clearTimeout(timer)
      record.disabled = cancel.hidden = true
      try {
        const bytes = await new Blob(parts).arrayBuffer()
        const audio = await new OfflineAudioContext(1,1,16000).decodeAudioData(bytes)
        const samples = audio.getChannelData(0).slice(0, 16000 * 60)
        if (!samples.some(x => Math.abs(x) > .003)) return idle('没有检测到声音。')
        worker.postMessage(samples, [samples.buffer])
      } catch { idle('录音无法读取，请换用新版浏览器重试。') }
    }
    session.start()
    record.disabled = cancel.hidden = false
    record.classList.add('live')
    record.textContent = '结束听写'
    say('正在听 · 60 秒后自动结束')
    timer = setTimeout(() => stop(false), 60000)
  } catch {
    stream?.getTracks().forEach(t => t.stop())
    idle('无法录音，请检查麦克风权限并使用 HTTPS。')
  }
}
cancel.onclick = () => stop(true)
document.onvisibilitychange = () => {
  if (document.hidden && recorder?.state === 'recording') stop(true)
}
draft.oninput = () => { edited = true }
mode.onchange = () => {
  if (!edited) draft.value = format(raw, mode.selectedIndex)
  else say('已保留修改，下次听写使用新风格。')
}
clear.onclick = () => { raw = draft.value = ''; edited = false; say('已清空') }
copy.onclick = async () => {
  if (!draft.value) return say('请先听写。')
  try { await navigator.clipboard.writeText(draft.value); say('已复制') }
  catch { draft.select(); say('已选中，请手动复制。') }
}
async function start() {
  if (import.meta.env.PROD && navigator.serviceWorker) {
    try {
      const registration = await navigator.serviceWorker.register('/sw.js')
      const install = registration.installing
      if (install) await new Promise((resolve, reject) => {
        const check = () => {
          if (install.state === 'redundant') reject()
          if (install.state === 'activated' || install.state === 'installed') resolve()
        }
        install.onstatechange = check
        check()
      })
      await navigator.serviceWorker.ready
      offline.textContent = '离线可用'
    } catch { offline.textContent = '未缓存' }
  }
  prepare()
}
start()
