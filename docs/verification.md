# 无键 v0.2.0 验证记录

> 在一台 Windows 11 x64 电脑上，945 段普通话测试录音的字错率为 **8.32%**。20 句合成短语的停止后等待时间 P50 为 **103 毫秒**。两项测试使用不同数据。

## 真人普通话

使用 [Google FLEURS 简体中文数据](https://huggingface.co/datasets/google/fleurs/tree/main/data/cmn_hans_cn) 的完整开发集和测试集。数据许可为 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)。不随无键分发录音或参考文本。

| 数据 | 模式 | 录音 | 参考字符 | 编辑次数 | 字错率 | 无文字输出 |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 开发集 | 中文优先 | 409 | 14,729 | 1,125 | 7.64% | 0 |
| 开发集 | 自动识别 | 409 | 14,729 | 1,140 | 7.74% | 0 |
| 测试集 | 中文优先 | 945 | 35,655 | 2,965 | **8.32%** | 0 |

测试集共 11,065.18 秒，约 3 小时 4 分钟。按文件连续处理耗时 508.04 秒，约为录音时长的 4.59%。每段从输入整段数据到转写完成，P50 为 498 毫秒，P95 为 927 毫秒。模型首次加载、文件读取和界面操作单独计算。测试期间有其他构建任务，速度会有波动。

计算使用 TSV 的原始文本列与引擎原文。两边统一为 Unicode NFKC 并转为小写，只保留字母和数字。分别计算每条的插入、删除、替换总数，再除以全部参考字符数。321 条规范化后完全匹配。中文数字和阿拉伯数字未统一，英文按字母计。未计标点和空格，也没有套用个人词典。

这组数据是多人朗读。它不能覆盖每种口音、嘈杂环境、专有名词或自然聊天。字错率也不表示一整句完全正确的概率。

## 停止后的等待时间

Intel Core i7-10750H，CPU 4 线程，SenseVoiceSmall INT8，中文优先，Release 构建。模型保持加载，不使用独立显卡。

使用 Windows 自带的 Microsoft Huihui 合成 [20 句中文](../tests/fixtures/mandarin.txt)，语速设为 0。去掉多余尾音静默，保留最后一次振幅达到 0.005 后的 80 毫秒。按每包 40 毫秒、16 kHz 单声道实时送入。统计从送完最后一包到识别完成的时间，包含排队和末段解码。采用最近秩分位数。

| 样本 | P50 | P95 | 最慢 | 空结果 |
| --- | ---: | ---: | ---: | ---: |
| 20 句，0.50–3.85 秒 | 102.9 ms | 166.4 ms | 198.8 ms | 0 |

这些数字不包含麦克风启动、按键释放、目标输入框校验和文字插入。检测到停顿时模型会提前处理，所以完整保留合成语音的长尾静默会低估实际等待时间。

## 其他验证

- 从 GitHub 重新克隆工程，按锁文件恢复依赖，构建结果为 0 条警告、0 个错误。模型自带的中文、英文、日文、韩文和粤语样本均得到转写，静音测试通过。这五个样本只检查能否运行。
- 42 项单元测试通过，覆盖词典的优先级、边界和重复词，三种风格、自动输入的文本限制、音频缓冲区及设置文件恢复。
- 用录音回放验证了主窗口、开始、停止、取消、错误恢复、空词典、重复词条、长文本、紧凑布局与 150% 渲染。界面截图来自 WPF 实际渲染，示例词条和音频仅用于测试。
- 桌面验证仅向测试程序自己的文本框输入固定的中英文和数字。浮条没有抢走焦点，换输入框和密码框时均未写入。默认快捷键、重复注册冲突和 Esc 注册通过。
- 20 段合成语音串联成 60.80 秒后，所有句子均有返回。单独输入静音、白噪声、60 Hz 嗡声时没有文字。
- 解压便携包后逐一比对 15 个文件，在带中文和空格的路径下运行自检。对另一个副本故意损坏词表，自检正确返回错误码 2。
- 未录制用户的麦克风，也没有对所有聊天应用和浏览器进行兼容性验证。部分界面只支持手动复制。此试用包未签名。

## 复现步骤

在 Windows x64 上安装 .NET 10 SDK，使用 PowerShell 从仓库根目录运行。测试不需要上传音频。

```powershell
.\scripts\Get-Models.ps1 -WithSamples
dotnet restore Keyless.slnx --locked-mode
dotnet build Keyless.slnx -c Release --no-restore -warnaserror
dotnet test tests/Keyless.Tests -c Release --no-build

$probe = '.\tools\Keyless.Probe\bin\Release\net10.0-windows\win-x64\Keyless.Probe.exe'
$wav = (Resolve-Path '.local\sherpa-onnx-*-17\test_wavs').Path
& $probe models $wav 3
```

以下语音合成步骤需要已安装普通话 SAPI 声音。桌面输入测试需要交互式桌面，并在无键退出后单独运行。测试窗口没有获得焦点时，检查会中止。

```powershell
.\scripts\New-TestSpeech.ps1 -Rate 0
& $probe --latency models .local\speech-0
& $probe --ui .local\speech-0\09.wav .impeccable\review
& $probe --input
```

真人测试脚本会按需下载开发集或测试集，两个压缩包共约 743 MB。校验 SHA-256 后解压到被 Git 忽略的 `.local\fleurs`。评测过程会占用 CPU。

```powershell
.\scripts\Test-Corpus.ps1 -Split dev -Language zh
.\scripts\Test-Corpus.ps1 -Split dev -Language auto
.\scripts\Test-Corpus.ps1 -Split test -Language zh
```

`scripts\Publish.ps1` 会重新跑构建、单元测试和便携包自检。对解压后的程序也可单独执行自检。自检不打开麦克风，不注册快捷键，不读写个人设置。

```powershell
$p = Start-Process .\Keyless.exe -ArgumentList '--self-test' -WindowStyle Hidden -PassThru -Wait
$p.ExitCode
```

退出码 0 表示界面资源与模型都能加载。2 表示模型或语音库加载失败，其他非零值表示启动异常。
