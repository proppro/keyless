<div align="center">

# Keyless · 千问听写

**按住右 Ctrl 说话，松开输入。**

<img src="docs/images/qwen-ready.png" width="420" alt="Keyless 全新液态瓷光界面，支持白天黑夜主题、3D 右 Ctrl 按键与悬浮录音胶囊">

[正式版 v0.5.1 Portable](https://github.com/proppro/keyless/releases/download/v0.5.1/Keyless-Qwen-Portable-v0.5.1-win-x64.zip)　·　[正式版 v0.5.1 Mini](https://github.com/proppro/keyless/releases/download/v0.5.1/Keyless-Qwen-Mini-v0.5.1-win-x64.zip)　·　[发行说明与校验值](https://github.com/proppro/keyless/releases/tag/v0.5.1)

</div>

## v0.5.1 Windows x64 正式版

> 推荐下载 Portable，自带运行时。已安装 .NET 10 桌面运行时 x64 的用户可选 Mini。

[随包使用说明](docs/千问听写使用说明.txt) · [v0.5.1 发行说明](https://github.com/proppro/keyless/releases/tag/v0.5.1)

1. 退出旧版，解压后运行 `Keyless.exe`。Portable 自带运行时，Mini 需要 [.NET 10 桌面运行时 x64](https://dotnet.microsoft.com/download/dotnet/10.0)。
2. 沿用旧版千问连接，或填写[阿里云百炼北京地域密钥](https://help.aliyun.com/zh/model-studio/get-api-key)和同一空间 ID。语音只交给千问。
3. 从右上角打开 ChatGPT，在系统浏览器里授权套餐用量。模型列表来自你的账户。未登录时可继续基础听写。
4. 在「设置 → 连接与记忆 → 个人记忆」打开对话，聊聊常用的项目、专名和表达偏好。确认建议后，Keyless 会按聊天、开发和文档场景应用记忆。可编辑、删除、撤销或用密码备份。

按住右 Ctrl 听写，松开输入。快速双击右 Ctrl 开始或结束连续听写。主界面可在原文、自动整理和深度排版间切换。默认轻量精简聊天，按明确的序号、步骤、并列任务和主题分组，长文自动分段。未连接 ChatGPT 也能使用本地规则。可在「整理规则」单独开关这三项功能。主窗口麦克风用于试说。语音改写选区需单独开启，结果保留预览。

### 服务与隐私

- [千问 ASR](https://help.aliyun.com/zh/model-studio/real-time-speech-recognition-user-guide) 使用北京地域 `qwen-audio-3.1-asr-flash-message`，实时上传音频，费用由百炼单独计算。取消无法撤回已发数据。词典中主动共享的热词会发给千问。
- [Sign in with ChatGPT](https://developers.openai.com/siwc/token-sharing-open-source/) 仍在预览。账户、地区、工作区和[套餐用量](https://chatgpt.com/settings/usage)影响可用性。授权后智能处理将相关文字和适用记忆发送给 OpenAI，消耗套餐额度或点数。没有 OpenAI API Key 付费回退，也不读取 Codex 凭据。
- 聊天保留当前窗口最多 6 轮截短上下文。可从「＋」手动载入兼容样本，检查后再发送。长期记忆须用户确认，不训练模型权重。应用不保存录音或逐条听写、聊天历史。
- Windows 当前用户加密保护千问凭据、订阅凭据和分账户记忆。同一用户下的其他程序可能解密。原有个人词典及偏好沿用本机明文 `settings.json`。请勿处理敏感信息。

### 输入框兼容

- 保持原窗口和输入框的焦点。对重复的 Windows 焦点通知重新检查实际编辑框。切换窗口会结束收音，已完成的文字可查看或复制。
- 在「设置 → 听写与输入」开启「直接输入到光标处」。旧版关闭过的选项会沿用。焦点变化、只读或无法验证时保留草稿，显示短提示。密码框阻止联网听写。
- 多行、长文本和部分聊天应用使用一次临时粘贴，不模拟回车。可在设置中切换为始终使用兼容粘贴。程序会尝试恢复剪贴板，不覆盖期间新复制的数据。第三方剪贴板工具可能记录内容。无法暂存时可能按单行键入或留在主窗口。
- 控件可能漏报密码状态或焦点。请避免在密码、支付和终端中听写。若权限不同或目标不接受输入，可在主窗口手动复制。

## Windows 构建与验证

安装 .NET 10 SDK 和 PowerShell 7，在仓库根目录运行以下命令。

```powershell
./scripts/Publish.ps1
```

脚本仅构建 [Keyless.Cloud](src/Keyless.Cloud) 及其依赖和测试，输出 ZIP、校验值和截图到 `artifacts/cloud`。不下载离线模型。Windows 工作流还会用独立测试窗口检查右 Ctrl、焦点和光标输入。订阅、语音服务和录音使用测试替身，实际识别质量、延迟和第三方应用兼容性需在设备上验证。本地包默认不签名。

如需签名，使用 Windows SDK 的 SignTool，并向脚本传入 `-SigningThumbprint` 和 `-TimestampUrl`。使用当前用户证书库内的可信代码签名证书及签名服务商的 RFC 3161 地址。脚本会在计算 ZIP 校验值前验证签名、证书指纹与时间戳。即使签名，新版本也可能出现 [SmartScreen 提醒](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation)。

[组件许可](THIRD-PARTY-NOTICES.md) · [Windows 工作流](https://github.com/proppro/keyless/actions/workflows/verify-windows.yml) · [旧版离线听写 v0.2.6](https://github.com/proppro/keyless/releases/tag/v0.2.6) · [旧版多服务预览](https://github.com/proppro/keyless/tree/codex/v0.3.0-api-only)

仓库保留旧客户端和测试代码，方便维护以前的版本。它们不参与 v0.5.1 客户端打包。
