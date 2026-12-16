import { env, pipeline } from '@huggingface/transformers'
env.allowLocalModels = true
env.allowRemoteModels = false
env.useBrowserCache = false
env.localModelPath = '/models/'
env.backends.onnx.wasm.wasmPaths = location.origin + '/runtime/'
env.backends.onnx.wasm.numThreads = 1
let transcribe
onmessage = async ({data}) => {
  try {
    transcribe ??= await pipeline('automatic-speech-recognition', 'whisper-tiny',
      { device: 'wasm', dtype: 'q8' })
    if (!data) return postMessage({ready:true})
    const {text} = await transcribe(data, {language:'zh', task:'transcribe', chunk_length_s:25, stride_length_s:4})
    postMessage({text:text.trim()})
  } catch (error) {
    postMessage({error:true})
  }
}
