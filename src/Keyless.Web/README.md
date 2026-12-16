# 无键浏览器体验版

面向 macOS、Android、iOS 的本机听写预览。需要支持 WebAssembly SIMD、MediaRecorder 和模块 Worker 的新版浏览器。使用量化多语言 Whisper Tiny（中文转写），首次加载约 63 MB。出现「离线可用」后可断网重开。浏览器可能在空间不足时清理缓存。请先用不敏感的短句试说，核对姓名、数字和否定词。

点「开始听写」，首次允许麦克风，点「结束听写」后编辑并复制。单次最多 60 秒，切到后台会取消录音。原话不做术语替换。不会跨应用自动输入。移动浏览器的内存和音频格式支持可能影响可用性。

## 从源码构建

在此目录使用 Node.js 22.12+、Bash、curl 和 sha256sum。准备脚本会从固定版本下载模型并校验。代码和模型都由同一站点提供。

```sh
npm ci --ignore-scripts
bash prepare.sh
npm test
npm run build
python3 -m http.server 8081 --bind 127.0.0.1 --directory dist
```

打开 http://127.0.0.1:8081/ 。使用已构建的 ZIP 时只需在解压目录执行最后一行。手机使用独立 HTTPS 站点的根目录部署 dist 内文件，确保 .mjs 返回 JavaScript，.wasm 返回 application/wasm。不要直接双击 HTML。Safari 可通过分享菜单添加到主屏幕。静态站点只需提供文件，无需接收录音。使用独立域名以隔离根路径的 Service Worker。

## 验证记录

Linux Chromium，375 × 710 视口，允许模拟麦克风，使用 sherpa-onnx 的 zh.wav 样本。缓存后断网刷新，录音、结束、预览通过。小模型曾把「至下午」识别成「去下」，也可能输出繁体。尚未在三种目标系统实机验证。

依赖包括 [Whisper Tiny ONNX](https://huggingface.co/Xenova/whisper-tiny)、[Transformers.js](https://github.com/huggingface/transformers.js)、Hugging Face Jinja 和 ONNX Runtime Web。许可文件随构建放入 licenses 目录。
