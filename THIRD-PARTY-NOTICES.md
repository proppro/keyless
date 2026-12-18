# 第三方组件

无键的离线包包含以下原项目提供的运行组件和模型。各组件保留原名称与许可，源码仓库通过脚本获取模型。

| 组件 | 来源和作者 | 许可文件 |
| --- | --- | --- |
| 轻量版 SenseVoiceSmall，INT8 ONNX | 阿里巴巴集团、FunAudioLLM 的 [SenseVoiceSmall](https://huggingface.co/FunAudioLLM/SenseVoiceSmall)。[sherpa-onnx](https://k2-fsa.github.io/sherpa/onnx/sense-voice/pretrained.html) 团队提供 2024-07-17 转换版 `model.int8.onnx` 和 `tokens.txt` | [FunASR 模型开源协议 1.1](licenses/FunASR-Model.txt) |
| 热词增强版 Fun-ASR-Nano-2512 INT8 | 阿里巴巴 [FunAudioLLM](https://huggingface.co/FunAudioLLM/Fun-ASR-Nano-2512)，[Wasser1462](https://github.com/Wasser1462/FunASR-nano-onnx) 转换，[sherpa-onnx](https://k2-fsa.github.io/sherpa/onnx/funasr-nano/index.html) 发布 2025-12-30 版，含 Qwen3-0.6B 分词文件。Keyless 在打包时将编码器矩阵权重和零点从 INT8 等值转换为 UINT8，兼容 AVX2 处理器 | [Apache 2.0](licenses/Sherpa-ONNX.txt) |
| CT-Transformer 标点模型 INT8 | 阿里巴巴 [FunASR](https://modelscope.cn/models/iic/punc_ct-transformer_zh-cn-common-vocab272727-pytorch) 的 punc_ct-transformer_zh-cn-common-vocab272727，sherpa-onnx 发布的量化转换版 | [FunASR 模型开源协议 1.1](licenses/FunASR-Model.txt) |
| Silero VAD | [Silero Team](https://github.com/snakers4/silero-vad)，通过 [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models) 获取 `silero_vad.onnx` | [MIT](licenses/Silero-VAD.txt) |
| sherpa-onnx 2.0.4 | [The Next-gen Kaldi team / Xiaomi](https://github.com/k2-fsa/sherpa-onnx/tree/v2.0.4) 的 C# 接口及 Windows x64 库 | [Apache 2.0](licenses/Sherpa-ONNX.txt) |
| ONNX Runtime 1.28.2 | [Microsoft](https://github.com/microsoft/onnxruntime/tree/v1.28.2)，由 sherpa-onnx 的 Windows 运行包提供 | [MIT](licenses/ONNX-Runtime.txt) 和 [第三方声明](licenses/ONNX-Runtime-Notices.txt) |
| NAudio 3.3.0 | [Mark Heath](https://github.com/naudio/NAudio/tree/4f8889e2bd34c3978a25652c6c172fa1502ccba3) 的 Core、Midi 和 WinMM | [MIT](licenses/NAudio.txt) |
| .NET 10、Windows Desktop、System.Numerics.Tensors | [.NET Foundation 及贡献者](https://github.com/dotnet/runtime) | [MIT](licenses/DotNet.txt) 和 [第三方声明](licenses/DotNet-Notices.txt) |

模型来源和 SHA-256 见仓库的 `models.lock.json`。原始许可也可在 [FunASR](https://github.com/modelscope/FunASR/blob/main/MODEL_LICENSE) 及各项目查看。

可选的测试使用 [Google FLEURS](https://huggingface.co/datasets/google/fleurs) 简体中文朗读数据，遵循 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)。数据集与系统语音合成样本均不进入发布包。

语音测试还使用 [BAAI CS-Dialogue](https://huggingface.co/datasets/BAAI/CS-Dialogue) 的少量中英混说片段，仅作非商业评测，采用 [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/)。未分发音频或逐句内容。

可选模型包由用户单独下载安装，来源与 SHA-256 见 `precision.lock.json`。包括 [llama.cpp](https://github.com/ggml-org/llama.cpp/releases/tag/b13435) 的 Windows Vulkan 构建（[MIT](https://github.com/ggml-org/llama.cpp/blob/b13435/LICENSE)）、[Qwen3-ASR-1.7B](https://huggingface.co/ggml-org/Qwen3-ASR-1.7B-GGUF) 及 [Qwen3-4B-Instruct-2507](https://huggingface.co/unsloth/Qwen3-4B-Instruct-2507-GGUF) 的 GGUF 量化文件（[Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0)）。
