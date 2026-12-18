# v0.2.5 中英文听写验证

## 用什么样本比较

在同一台 Linux 虚拟机上运行 sherpa-onnx 2.0.4 的 C# 接口，CPU 推理限制为两个线程。用 MeloTTS 中文英文单一合成音色加自定义英文读音，转为 16 kHz 单声道。六条技术短句共出现九次指定术语，另外两条测试普通中文。文本见 [mixed.tsv](../tests/fixtures/mixed.tsv)。没有使用用户的原始录音。样本同时用于排错和调整规则，不能据此推断日常识别率。

第一轮给三个声学模型输入相同 PCM，不经过词典替换、空格整理和标点恢复。英文单词按完整边界匹配，忽略大小写。内置热词按顺序为 Codex、GitHub、API、Keyless、Python。

| 配置 | Codex | GitHub | API | Python | 合计 |
| --- | ---: | ---: | ---: | ---: | ---: |
| SenseVoice Small INT8 中文优先 | 0/3 | 0/4 | 0/1 | 0/1 | 0/9 |
| Fun-ASR-Nano INT8 无热词 | 1/3 | 0/4 | 1/1 | 0/1 | 2/9 |
| Fun-ASR-Nano INT8 有热词 | 3/3 | 1/4 | 1/1 | 1/1 | 6/9 |
| Qwen3-ASR 0.6B INT8 无热词 | 3/3 | 1/4 | 1/1 | 0/1 | 5/9 |
| Qwen3-ASR 0.6B INT8 有热词 | 3/3 | 1/4 | 1/1 | 0/1 | 5/9 |

候选模型取自 [sherpa-onnx 的 ASR 发布页](https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models)，分别使用 2025-12-30 和 2026-03-25 版。Fun-ASR-Nano 作为增强版，采用单模型加载。无依据把两款候选按总体质量排序。

## 成稿对照

第二轮按发布版听写顺序执行人声检测、识别、标点和自然模式成稿。下表仅列出目标术语，保留了未命中的例子。

| 录音 | 轻量版关键文字 | 增强版关键文字 |
|---|---|---|
| 0 | code | Codex |
| 1 | 配财不 | GitHub |
| 2 | Codex、dta、AP | Codex、Data Hub、API |
| 3 | GitHub | data |
| 4 | 贴头 | GitHub |
| 5 | Codex、拍翻 | Codex、Python |
| 指定拼写命中次数 | 3/9 | 7/9 |

增强版四次 GitHub 命中两次。第 5 句仍把「脚本」听成「搅拌」。两个中文反例均未误插技术词。分别在第 0、1 句之间插入 850、1050、1250、1450 毫秒静音，两版最终输出均未出现「然后。你帮我」。音频内容相同，仅停顿时间不同。

六条技术短句的整段处理时间中位数约为轻量版 0.38 秒、增强版 2.53 秒，模型已加载，测试时有其他任务运行。测试进程在这六句完成后分别约 443 MiB、1422 MiB。两版在同一控制台进程先后加载，内存可能受前一次推理缓存影响。不能换算成 Windows 客户端实际占用或从松键到文字出现的延迟。

## 复测与扩展

将有使用授权的 16 kHz 单声道 WAV 按清单命名，在仓库根目录运行以下命令。第二个路径可以换成任意同格式的 UTF-8 TSV，三列依次为文件名、期望句子、按英文逗号分隔的术语。重复出现的术语需要重复列出，无术语写 `-`。请保留独立真人测试集用于验收。

```powershell
dotnet run -c Release --project tools/Keyless.Probe -- --mixed models tests/fixtures/mixed.tsv .local/mixed
dotnet run -c Release --project tools/Keyless.Probe -- --mixed artifacts/Keyless-Enhanced-v0.2.5-win-x64/models tests/fixtures/mixed.tsv .local/mixed
```

工具分别输出识别原文、成稿、原始术语命中、区分大小写的成稿命中、清单词汇的多余命中和全句完全一致数。只在测试终端输出。正式应用没有新增录音和历史记录。尚未完成 1000 条真人与混合场景录音的验收，未验证真实 Windows 麦克风、跨应用写入或耗电。
