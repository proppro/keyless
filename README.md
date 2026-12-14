# 落字 · Luozi

> Windows 离线语音输入。保留你的语气，写对你常用的词。

[**下载 Windows x64 试用版**](https://github.com/proppro/luozi/releases/download/v0.1.0/Luozi-v0.1.0-win-x64.zip)　·　[版本说明与校验文件](https://github.com/proppro/luozi/releases/tag/v0.1.0)　·　[实测与复现](docs/verification.md)

仓库目前为私有，下载时需要登录有权限的 GitHub 账号。完整解压 ZIP 后双击 **Luozi.exe**，保留旁边的 `models` 文件夹。包内自带识别模型和 .NET 运行时。运行时无需登录、联网或付费 API。当前版本尚未做代码签名。

本机实测，945 段普通话朗读的字错率为 **8.32%**。另用 20 句合成短语测试，送完最后一包音频后，引擎返回文字的时间中位数约 **103 毫秒**。详见[测试条件和完整数据](docs/verification.md)。

![落字主窗口，离线就绪后可以在输入框按 Ctrl、Alt 和空格开始听写](docs/images/main.png)

## 在输入框听写

1. 等待「离线就绪」，在聊天框、笔记或文档里点一下。
2. 按 **Ctrl + Alt + 空格**，看到浮条后开始说话。
3. 再按一次结束。文字会输入到原来的输入框。**Esc** 可取消，也可以点浮条右侧的取消按钮。

<img src="docs/images/voice-bar.png" width="274" alt="录音浮条，显示音量、时长、停止和取消按钮">

点主窗口的「开始听写」可以试说，结果只在落字中预览。设置里可以换快捷键、按住说话、选择麦克风、切换识别语言，或始终先预览。关窗口会收至托盘，右键托盘图标可以彻底退出。

## 写成自己的话

| 风格 | 示例成稿 |
| --- | --- |
| 原话 | 嗯，我把代码放到吉特哈布了。 |
| 自然 | 我把代码放到GitHub了。 |
| 聊天 | 我把代码放到GitHub了 |

示例假设你为「吉特哈布」添加了「GitHub」写法。英文词两侧的间距取决于识别结果。**原话**保留模型给出的数字与标点。**自然**去掉有明确分隔的「嗯」「呃」，再应用词典。**聊天**还会省略最后一个中文句号。三种模式都不会替你续写或发送消息。

在「词典」里添加人名、产品名和常用简称。词典只做识别后的字面替换，长词优先，不递归改写。切换风格可以对比上一条结果。改过的文字会保留到清空或下一次成功听写。

<details>
<summary>查看个人词典</summary>

![用户可以指定识别词的正确写法](docs/images/dictionary.png)

</details>

## 数据和边界

- 音频只在本机内存中处理，不保存录音文件或历史记录。主窗口暂存最近一次结果。设置与词典保存在 `%LOCALAPPDATA%\Luozi\settings.json`。
- 自动输入不会改写剪贴板，不模拟回车。输入焦点改变、密码框、无法确认的控件或过长的文本都交给你手动复制。部分自绘编辑器、管理员权限窗口可能无法自动输入。
- 每次最长 5 分钟，默认中文优先。自动模式也可用于英语、日语、韩语和粤语。专名、口音和嘈杂环境仍可能导致错误。
- [快速开始与常见问题](docs/快速开始.txt) · [第三方模型和组件许可](THIRD-PARTY-NOTICES.md)

## 从源码运行

在 Windows x64 上使用 .NET 10 SDK 和 PowerShell。首次构建需要联网获取 NuGet 依赖和模型。模型下载脚本会核对 [SHA-256 清单](models.lock.json)。

```powershell
.\scripts\Get-Models.ps1
dotnet restore Luozi.slnx --locked-mode
dotnet run --project src/Luozi.App -c Release
```

```powershell
dotnet test tests/Luozi.Tests -c Release
.\scripts\Publish.ps1
```

打包产物位于 `artifacts\`。界面和 Windows 接口在 `src/Luozi.App`，语音分段和识别在 `src/Luozi.Speech`，文字处理和设置在 `src/Luozi.Core`。项目使用 [SenseVoiceSmall](https://huggingface.co/FunAudioLLM/SenseVoiceSmall)、[Silero VAD](https://github.com/snakers4/silero-vad) 和 [sherpa-onnx](https://k2-fsa.github.io/sherpa/onnx/sense-voice/pretrained.html)。
