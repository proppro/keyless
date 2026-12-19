<div align="center">

# Keyless · 纯 API 版

**按住右 Ctrl 说话，松开输入。**

<img src="docs/images/api-ready.png" width="476" alt="Keyless 准备听写，按住右 Ctrl 说话">

[Windows x64 预览构建](https://github.com/proppro/keyless/actions/workflows/verify-windows.yml?query=branch%3Acodex%2Fv0.3.0-api-only) · [使用说明与隐私](docs/api-only.md) · [离线版](https://github.com/proppro/keyless/tree/codex/v0.3.0-personal-dictation)

</div>

## 试用 v0.3.0

1. 在上方预览构建中打开最近一次成功的运行，在 Artifacts 选一个包。已安装 **.NET 10 桌面运行时 x64** 选 **Mini**，想直接解压运行选 **Portable**。两者都不附带、不下载本地模型。
2. 从托盘退出旧版。解压下载文件及其中的应用 ZIP，在新文件夹中运行 `Keyless.exe`。点「连接语音服务」，选择 OpenAI 或千问实时，填写自己的 API 凭据。
3. 在输入框中按住 **右 Ctrl**，浮条出现后开始说话。松开结束。录音时右键浮条可取消，识别时可按 **Esc** 取消。点主窗口的麦克风可以只在窗口内试说。

语音会发给所选服务商，可能产生费用。文字整理默认关闭，可展开选择 DeepSeek 或 GPT。词典与个人记忆保留在本机。修改听写结果后点「… → 记住这句」，下次命中时先核对。

## 只构建 API 版

在 Windows x64 上安装 .NET 10 SDK 和 PowerShell 7，运行以下脚本。也可在本分支的 **Verify Windows dictation** 工作流中选中 `cloud_only`，在 Windows 上构建并验证。

```powershell
./scripts/Publish-Cloud.ps1
```

客户端位于 [src/Keyless.Cloud](src/Keyless.Cloud)，预览包和截图输出到 `artifacts/cloud`。构建过程无需下载模型。更多细节见[构建与检查](docs/api-only.md#构建与检查)。

---

<details>
<summary>其他版本 · 本地模型版 v0.3.0 与 v0.2.6 的说明和构建方法</summary>

<div align="center">

# 无键 · Keyless

**默认离线的 Windows 语音输入工具。保留你的表达习惯，光标在哪，字就落在哪。**

[v0.2.6 正式版](https://github.com/proppro/keyless/releases/tag/v0.2.6) ·
[全部发行版](https://github.com/proppro/keyless/releases) ·
[性能实测](docs/performance.md) ·
[设计规范](DESIGN.md) ·
[产品对比与规划](docs/positioning.md)

<br/>

<img src="docs/images/main.png" width="820" alt="无键 0.3.0 Windows 听写工作区">

</div>

---

## v0.3.0 · Windows 开发预览

这个分支包含原生 WPF 新界面、按住空格试说、原话与成稿对照、文字试用、分场景写作风格和个人记忆。修改结果后选择「记住这句」，下次遇到相同原话、场景和模式时先核对再复制。历史记录默认关闭。

[预览包与试用说明](docs/v0.3.0-preview.md) · [隐私与数据管理](docs/v0.3.0-preview.md#谁能看到数据) · [回到正式版代码](https://github.com/proppro/keyless/tree/v0.2.6)

[个人记忆截图](docs/images/memory.png) · [命中后的原话对照](docs/images/recalled.png) · [写作风格](docs/images/writing.png) · [听写历史](docs/images/history.png)

## v0.2.6 · 可选在线听写

Windows 主窗口新增「在线」入口。可以单独开启千问实时语音识别、DeepSeek 或 OpenAI 草稿整理，也可以继续全程离线。在线接口按服务商规则计费，配置仅在本次运行有效。请先看[试用步骤和数据去向](docs/online-pilot.md)。

## 正式版 v0.2.6 下载 · Windows x64

在同一窗口中快速切换输入框又切回时，v0.2.6 有继续写入原输入框的风险。需要切换时请先按 Esc 取消，或将「听写结束后」设为「只在无键中预览」。预览版已补充[控件焦点检查](docs/v0.3.0-preview.md#输入焦点保护)。

- **[增强版 ZIP · 938 MB](https://github.com/proppro/keyless/releases/download/v0.2.6/Keyless-Enhanced-v0.2.6-win-x64.zip)**　经常中英混说、口述代码或项目名，推荐选这个。
- **[轻量版 ZIP · 291 MB](https://github.com/proppro/keyless/releases/download/v0.2.6/Keyless-v0.2.6-win-x64.zip)**　主要说中文，或希望响应更快、内存占用更低。

首次安装和升级都用同一个 ZIP。升级前请从托盘退出旧版，解压到新目录，双击 `Keyless.exe`。两版共用个人词典和偏好。

## 保留的本机听写能力

- 增强版在识别前加入内置技术热词和最近确认的个人写法。自然和聊天模式会结合上下文整理术语，遇到有歧义的写法可在预览里选择纠错。
- 两版都能在本机恢复标点，减少短暂停顿造成的错误断句。停止听写后若等待达到 10 秒，结果留在预览里，避免输入到其他窗口。

[发行说明](docs/releases/v0.2.6.md) · [识别对照](docs/recognition-v025.md) · [问题与解决清单](docs/quality-v025.md)

## 日常听写

- **改一次，记住写法。** 点听写完成后的胶囊即可修改预览。选中错词再改，有助于准确识别中文词界。确认「记住」或「更新」后才写入个人词典，句号偏好按场景分别记忆。确认后可撤销。
- **可选跨应用纠错。** 开启后，在原输入框选中改好的整句，按 `Ctrl + Alt + K`，确认建议即可。只在用户按键时读取选区，限本次自动输入后两分钟内、同一可验证控件、最多 256 个字符。不监听剪贴板，不读取整篇文档。控件不支持时可在无键里直接修订。
- **中英混说。** 补充常见术语、技术缩写和分开读的英文名。确认过的 FlyCloud 等个人名称可匹配 flycloud 和 fly cloud。规则作用于转写结果，未重新训练语音模型。
- **自然口语。** 自动精简「帮我帮我」等重复。明确的日期改口、连续编号的口述列表先生成预览，核对后复制，不向外部应用模拟回车。关闭「口语整理」可退出新增处理。
- **少做设置。** 新安装默认识别聊天、文档、代码编辑器，升级时保留已有选择。主页提供快捷键冲突修复。麦克风断开可切到系统默认。右键托盘可选择登录后启动。

详见[快速开始](docs/快速开始.txt)。托盘启动需手动开启，程序目录改变后请重新设置。

## 从语音到文字

Silero VAD 找出有人声的片段，轻量版使用 SenseVoiceSmall，增强版使用 Fun-ASR-Nano。两版通过 sherpa-onnx 在本机 CPU 上把语音转为文字，需要补标点时再加载 CT-Transformer。模型文件的校验值见 [models.lock.json](models.lock.json)。

「原话」保留识别输出。「自然」和「聊天」用本地规则处理重复、术语和标点。记住的词对和句号偏好保存在本机设置中，语音模型的权重保持不变。

默认离线时，日常听写和基础整理无需另装语言模型。仅当点击「本地 AI 润色」时，草稿才会发给本机 `127.0.0.1:8080` 的服务。使用此项需自行启动可信的 llama-server 并加载模型。详见[功能说明与验证边界](docs/positioning.md)和[浏览器体验版说明](src/Keyless.Web/README.md)。

## 离线模式的核心特性

- **纯本地离线**：内置语音和标点模型与 .NET 运行时，解压即用，无需注册、联网或填写 API 密钥。
- **01 经典纯声浪胶囊**：按下快捷键在屏幕底栏居中无焦点浮出，说完直接写入原输入框光标处，用完即隐。
- **保留你的表达习惯**：提供「原话」「自然」「聊天」三种轻量成稿风格，不做过度改写；支持个人词典准确输出人名、项目名与英文术语。
- **隐私与安全边界**：音频仅在本机内存中实时处理，不保存录音文件，历史记录默认关闭，自动输入不改写剪贴板、不模拟回车。

## 界面预览

### 01 经典纯声浪悬浮胶囊

录音时仅展示红点与 11 根实时对称声浪，零文字干扰；点击胶囊可直接结束听写，右键或按 `Esc` 取消。识别中自动收束为三颗呼吸白点，输入完成后短暂提示并隐退。

<img src="docs/images/voice-bar.png" width="148" alt="01 经典纯声浪悬浮胶囊">

### 偏好设置与个人词典

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/images/preferences.png" width="380" alt="偏好设置窗口"><br/>
      <sub>偏好设置：自定义快捷键、按住说话、麦克风与语言</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/images/dictionary.png" width="380" alt="个人词典窗口"><br/>
      <sub>个人词典：指定专有名词与常用简称的准确写法</sub>
    </td>
  </tr>
</table>

## 快速开始

1. 前往 [v0.2.6 发行页](https://github.com/proppro/keyless/releases/tag/v0.2.6) 下载增强版或轻量版完整包，完整解压并保留同级 `models` 文件夹，双击运行 **Keyless.exe**。
2. 等待状态显示「离线就绪」或「增强版就绪」后，在微信、编辑器、浏览器等任意输入框内点击定位光标。
3. 按 **Ctrl + Alt + 空格**，看到纯声浪悬浮胶囊后开始说话；再按一次（或点击胶囊）文字即落入光标处，按 **Esc** 或右键胶囊可取消。

> 关闭主窗口默认收至系统托盘，快捷键持续生效；右键托盘图标可彻底退出。在「偏好设置」中也可切换为「按住说话，松开结束」或「仅在无键中预览」。

## 成稿风格与词典

| 风格 | 处理方式 | 示例输出 |
| --- | --- | --- |
| **原话** | 保留识别原文、数字与标点，不套用词典 | `嗯，我把代码放到吉特哈布了。` |
| **自然** | 去掉独立口水词「嗯」「呃」，并应用个人词典 | `我把代码放到 GitHub 了。` |
| **聊天** | 在「自然」基础上省略末尾中文句号，更适合即时沟通 | `我把代码放到 GitHub 了` |

<sub>* 「自然」和「聊天」默认启用常用术语规范，个人词典可覆盖同名规则。文字替换时长词优先，不递归改写。增强版另选最多 8 个符合条件的个人写法参与识别。「编辑器原话」开启时，VS Code、Cursor 等编辑器会跳过热词和纠错。</sub>

## 实测表现与数据说明

- [原版测试](docs/verification.md)使用 945 段普通话朗读录音，字错率为 **8.32%**。在同机交替回放合成短句的[v0.2.2 对比测试](docs/performance.md)中，送完最后一包音频后的引擎等待时间 P50 从 121.8 ms 降至 88.3 ms。
- **本地存储**  偏好与词典仍在 `%LOCALAPPDATA%\Keyless\settings.json`。预览版另用当前 Windows 用户加密保存确认的整句和手动开启的历史，详见[数据说明](docs/v0.3.0-preview.md#谁能看到数据)。
- **边界提示**：单次最长录音 5 分钟，默认中文优先。自动语言模式下增强版支持中、英、日，轻量版另支持韩语和粤语。焦点切换、密码框或部分自绘/管理员权限窗口会自动退回主窗口供手动复制。当前版本未做代码签名。

更多使用说明见 [docs/快速开始.txt](docs/快速开始.txt)，第三方模型与组件许可见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 从源码构建

需要 Windows x64、[.NET 10 SDK](https://dotnet.microsoft.com/) 与 PowerShell。首次构建会下载并按 [models.lock.json](models.lock.json) 校验 SHA-256。

```powershell
# 1. 下载离线语音模型并校验
.\scripts\Get-Models.ps1

# 2. 还原依赖并运行客户端
dotnet restore Keyless.slnx --locked-mode
dotnet run --project src/Keyless.App -c Release

# 3. 运行测试与打包便携版（输出至 artifacts\）
dotnet test tests/Keyless.Tests -c Release
.\scripts\Publish.ps1
# 如需增强版，运行以下命令
.\scripts\Publish.ps1 -Enhanced
```

### 目录结构

- `src/Keyless.App`：WPF 桌面客户端、01 悬浮胶囊与 Windows 全局热键 / 光标输入适配
- `src/Keyless.Speech`：基于 [sherpa-onnx](https://k2-fsa.github.io/sherpa/onnx/sense-voice/pretrained.html)、[SenseVoiceSmall](https://huggingface.co/FunAudioLLM/SenseVoiceSmall)、[Fun-ASR-Nano](https://huggingface.co/FunAudioLLM/Fun-ASR-Nano-2512) 与 [Silero VAD](https://github.com/snakers4/silero-vad) 的本地语音引擎
- `src/Keyless.Core`：成稿风格整理、个人词典替换与配置持久化
- `tests/Keyless.Tests` & `tools/Keyless.Probe`：单元测试、延迟/准确率评测与 WPF 界面自检

</details>
