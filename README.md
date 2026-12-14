# 落字

> 免费的 Windows 语音输入工具。说自己的话，用自己的写法。

这是一个从零构建的本地听写项目。目标是在日常输入框用同一个快捷键开始和结束听写。音频只在本机处理，不需要账号、云端密钥或按时长付费。

## 先试识别引擎

在 Windows 11 x64 安装 .NET 10 SDK 后，在项目根目录运行以下 PowerShell 命令。

```powershell
.\scripts\Get-Models.ps1 -WithSamples
$audio = (Resolve-Path '.local\sherpa-onnx-*-17\test_wavs').Path
dotnet run --project tools/Luozi.Probe -c Release -- models $audio 3
```

脚本从 [sherpa-onnx](https://k2-fsa.github.io/sherpa/onnx/sense-voice/pretrained.html) 获取模型并验证 SHA-256。识别使用 [SenseVoiceSmall](https://huggingface.co/FunAudioLLM/SenseVoiceSmall)（阿里巴巴集团，FunAudioLLM）和 [Silero VAD](https://github.com/snakers4/silero-vad)。模型权重遵循各自许可，包括 [FunASR 模型协议](https://github.com/modelscope/FunASR/blob/main/MODEL_LICENSE)。

模型、音频和本地设置均不提交到仓库。
