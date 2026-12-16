# Keyless v0.2.2 候选版性能与体积

> 对照版本为 [v0.2.1](https://github.com/proppro/keyless/tree/v0.2.1)。语音识别模型、分段阈值、采样率、快捷键、成稿规则和输入保护保持一致。局部计算和更新流量可以有百倍量级的改善，完整识别与完整安装包未达到 100 倍。

## 说完之后要等多久

使用同一台 Windows 11 x64 电脑，Intel Core i7-10750H，6 核 12 线程，.NET 10 Release，本地 CPU 推理。新版本将默认识别线程数从逻辑处理器数的三分之一改为三分之二，上限从 4 调到 8。这里实际从 4 变为 8。不同电脑收益会变化，解码时的 CPU 并发会升高。没有测电池续航。

[20 句合成普通话](../tests/fixtures/mandarin.txt)按真实语速回放。每个版本两轮，顺序为新版、旧版、旧版、新版。每轮重新加载模型，模型加载时间不计入延迟。计时从最后一包音频送入开始，直到返回完整文字。分位数按合并样本的最近秩计算。

| 版本 | 两轮 P50 | 合并 P50 | 合并 P95 | 无输出 |
| --- | --- | ---: | ---: | ---: |
| v0.2.1 | 121.8 / 116.3 ms | 121.8 ms | 175.8 ms | 0 / 40 |
| v0.2.2 | 86.2 / 88.3 ms | 88.3 ms | 125.8 ms | 0 / 40 |

P50 等待时间缩短 27.5%，相当于 1.38 倍速度。P95 缩短 28.4%。没有录制用户麦克风。实际按键、设备驱动、输入框校验和插入耗时还需另测。旧报告的 103 ms 只对应当时那轮测试。

## 识别一致性

在 [Google FLEURS 普通话测试集](https://huggingface.co/datasets/google/fleurs/tree/main/data/cmn_hans_cn) 的全部 945 段录音上，两个版本均得到 35,655 个参考字符、2,965 次编辑、字错率 **8.316%**、321 段规范化后完全一致、0 段空输出。使用中文优先模式，按 TSV 顺序将每条原始输出和一个换行符编码为 UTF-8，汇总 SHA-256。两次均为 `E780208866C743F602950A79CC47324A2E343548A44AE0EF0FFEA50C31617FC7`，标点和空格也参加校验。计算字错率时则按[原有规则](verification.md)去除标点和空格。

| 约 3 小时 4 分钟的朗读语音 | 总处理时间 | 整段 P50 | 整段 P95 |
| --- | ---: | ---: | ---: |
| v0.2.1 | 629.63 秒 | 619 ms | 1,183 ms |
| v0.2.2 | 541.97 秒 | 540 ms | 979 ms |

每个版本各跑一遍，旧版在前。整段文件直接送入识别引擎，未按实际语速等待。测试期间有构建与压缩任务，负载不完全一致。耗时仅记录这次运行，无法据此精确推断别的设备或口音的效果。

另有 20 条合成普通话、4 条长句或噪声等变体，以及自动模式的中、英、日、韩、粤各一条样本，原始输出均与旧版一致。自动模式的 5 个样本只做功能检查。53 项单元测试通过，WPF 录音回放、取消、手工编辑保留、词典和设备错误提示检查通过。没有操作真实聊天输入框。

## 词典和分配

[Performance.cs](../tools/Keyless.Probe/Performance.cs) 对每个场景预热约 200 ms，之后测 7 轮并取中位数。单位为一次调用的微秒。除最后一行外，两版都只测构造完毕的词典执行 `Format`。应用本身也改为保留词典索引，保存新词典后更新。200 条测试词由 198 个带编号的客户词和两个产品名组成。只有两项无命中场景超过 100 倍，实际用词分布会影响速度。

| 场景 | v0.2.1 | v0.2.2 | 速度倍数 |
| --- | ---: | ---: | ---: |
| 无词典的普通短句 | 1.181 | 0.017 | 69.5 |
| 10 条词，短句未命中 | 7.794 | 0.363 | 21.5 |
| 200 条词，短句未命中 | 103.106 | 0.353 | 292.4 |
| 200 条词，长段未命中 | 2,705.363 | 7.549 | 358.4 |
| 200 条词，语气词和两处替换 | 2,875.191 | 30.641 | 93.8 |
| 200 条词，密集替换 | 320.256 | 8.241 | 38.9 |
| 重建 200 条词典并处理短句 | 155.097 | 104.433 | 1.49 |

词典处理只占听写的一小部分。普通短句用 200 条词典时，未命中的格式化耗时约从 0.103 毫秒降到 0.00035 毫秒。高倍数不能直接换算成用户等待时间。

20 条合成 WAV 各跑 3 次，模型预热后，按进程累计的托管内存分配量从平均每条 1,937,791 字节降到 529,138 字节，减少 **72.7%**。这包括回放工具的分帧开销，未计入原生推理分配，也不能代表峰值内存。

界面继续按 40 毫秒采样波形。计时文本和浮条提示仅在秒数变化时更新。录音输入队列在消费完成之后清零并复用一帧，短帧按真实长度处理。每个引擎常驻一份约 1.34 MiB 的音频环形缓冲区，结束、取消和出错都清空已写部分。

[录音队列测试](../tests/Keyless.Tests/PcmQueueTests.cs)直接循环送入 7,500 帧，每帧 640 个样本，相当于 5 分钟 16 kHz 单声道音频。生产者在读者持有上一帧时送入下一帧。旧实现每帧新建一个数组，按代码计算共 7,500 个。新版用引用相等性实测共 2 个，读取每帧的序号后核对，最后检查两个数组都已清零。此测试没有实际等待 5 分钟。真实设备发生积压、帧长度变化时，仍会分配更多数组。

## 下载量与磁盘占用

| 内容 | 字节 | 条件 |
| --- | ---: | --- |
| v0.2.1 正式 ZIP | 229,849,162 | 从 GitHub Release 下载，校验服务端 SHA-256 |
| v0.2.2 完整 ZIP | 229,590,204 | 全部离线组件，较原包减少 0.11% |
| v0.2.2 完整 7z | 225,771,081 | 同样 15 个文件，较原 ZIP 减少 1.77% |
| v0.2.1 到本次候选版的增量 ZIP | 153,206 | 约 149.6 KiB，需要原版文件，约为新完整 ZIP 的 1/1499 |

新版解压后文件的逻辑总长度为 319,590,979 字节，比原版增加 3,441 字节。对程序和模型启用 Windows 自带的 [NTFS LZX 文件压缩](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/compact) 后，`compact.exe` 报告便携目录占用 238,867,435 字节，节省约 77 MiB。此口径只计便携目录，未计 .NET 的本机库解压缓存及开发工具。压缩会增加读取时的解压工作。两轮未压缩自检耗时 6.501 / 6.729 秒，压缩后为 6.701 / 6.586 秒。这是含进程退出的完整自检，样本不足以判断冷启动差异。

本机候选构建的 ZIP、7z、增量还原目录和压缩后的本机目录均核对了全部 15 个文件的 SHA-256，内容一致。更新脚本的单独测试在 Windows PowerShell 5.1 和 PowerShell 7.7 通过。校验值仅适用于这次构建。

| 本次产物 | SHA-256 |
| --- | --- |
| 完整 ZIP | `d90c37ae5d6c4e5e91023ae73a9ef77c198247abffd4fc9d0211aae21e9775d0` |
| 完整 7z | `6dd122b9198037dcb63f5f22eb6df31d583e18bb445d29e3b480102564810d04` |
| 增量 ZIP | `9d2e75949b5c9e01d83ddd0d345e7138913d808be2d7ee5b830ae490bf9667ed` |

### 两种安装路径

- 全新使用请解压完整 ZIP 或 7z。压缩包包含模型和运行时。首次使用不需要联网。
- 如果保留了 GitHub v0.2.1 正式包的解压目录，可以用增量 ZIP。先核对下载文件的 SHA-256，再单独解压增量包。在解压的更新目录下用 PowerShell 执行以下命令。示例假设旧版在相邻目录，目标必须是新目录。只保留新版时可自行归档旧版。

```powershell
.\Expand-KeylessUpdate.ps1 -Previous ..\Keyless-v0.2.1-win-x64 -Destination ..\Keyless-v0.2.2-win-x64
```

旧版程序的 SHA-256 必须是 `6a5b4ef40fc03b27079395bfbf230a0a742852f89a03b90d1b090df8852aba87`。本地重新编译的同版本可能不匹配，遇到校验错误请用完整包。脚本从旧版复制相同的模型，按块合并程序文件，验证内容后才生成新的 Keyless.exe。它不覆盖旧版，不修改设置。新旧目录并存需要额外磁盘空间。哈希校验只用于检查内容一致性，候选版尚未签名。

从仓库根目录可以对已解压的独立便携目录单独启用压缩。先退出 Keyless，命令只处理指定目录的主程序和识别模型。加 `-Undo` 可还原。普通 ZIP 或 7z 解压不会自动启用 NTFS 压缩。

```powershell
.\scripts\Optimize-Storage.ps1 -Bundle .\artifacts\Keyless-v0.2.2-win-x64
```

## 复现

使用 [原测试说明](verification.md) 准备模型、普通话 SAPI 样本和可选的 Google FLEURS 数据。要对照旧版，可在 v0.2.1 的独立工作目录中仅覆盖 `tools/Keyless.Probe` 下的 `Program.cs`、`Performance.cs`、`Corpus.cs`，保留该版原有的应用与引擎。两边使用相同的样本、模型、SDK 和测试程序。

```powershell
dotnet restore Keyless.slnx --locked-mode
dotnet build Keyless.slnx -c Release --no-restore -warnaserror
dotnet test tests/Keyless.Tests -c Release --no-build
$probe = '.\tools\Keyless.Probe\bin\Release\net10.0-windows\win-x64\Keyless.Probe.exe'
& $probe --latency models .local\speech-0
& $probe --perf models .local\speech-0
& $probe --fleurs models .local\fleurs test zh
& $probe --ui .local\speech-0\09.wav .local\keyless-ui
```

生成完整 ZIP 和可选增量包。旧版目录应取自正式发布的原包。主程序、版本、SDK 或编译路径变化都可能改变更新包大小。用 `scripts/Test-KeylessUpdate.ps1` 可以离线测试更新文件还原、错版拒绝、损坏检测以及目标目录保护。

```powershell
.\scripts\Publish.ps1
.\scripts\New-KeylessUpdate.ps1 -Previous .\previous -Current .\artifacts\Keyless-v0.2.2-win-x64 -OutputZip .\artifacts\update.zip
tar.exe --format 7zip -cf .\artifacts\Keyless-v0.2.2-win-x64.7z -C .\artifacts\Keyless-v0.2.2-win-x64 Keyless.exe models.lock.json THIRD-PARTY-NOTICES.md 快速开始.txt licenses models
```

标准 ZIP 使用分文件压缩。实测将同一份 INT8 模型从 Optimal 调到 SmallestSize 后，压缩长度反而由 155,757,481 增至 163,965,235 字节，因此保留模型的 Optimal 档。7z 示例需要带 7zip 写入支持的 Windows tar。
