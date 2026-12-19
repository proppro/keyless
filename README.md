<div align="center">

# Keyless · 千问听写

**按住右 Ctrl 说话，松开输入。**

<img src="docs/images/qwen-ready.png" width="420" alt="Keyless 连接后只显示麦克风和右 Ctrl 提示">

[正式版 v0.3.1 Portable](https://github.com/proppro/keyless/releases/download/v0.3.1/Keyless-Qwen-Portable-v0.3.1-win-x64.zip)　·　[正式版 v0.3.1 Mini](https://github.com/proppro/keyless/releases/download/v0.3.1/Keyless-Qwen-Mini-v0.3.1-win-x64.zip)　·　[发行说明与校验值](https://github.com/proppro/keyless/releases/tag/v0.3.1)

</div>

## v0.3.2 测试版

[Windows 构建](https://github.com/proppro/keyless/actions/workflows/verify-windows.yml?query=branch%3Acodex%2Fv0.3.2-personal) · [随包使用说明](docs/千问听写使用说明.txt)

打开最近一次成功的测试，下载 Mini 或 Portable 工件，解压其中的应用 ZIP。上方的 v0.3.1 链接用于回退。

### 输入框兼容

- 保持原窗口和输入框的焦点。对重复的 Windows 焦点通知重新检查实际编辑框。切换窗口会结束收音，已完成的文字可查看或复制。
- 自绘控件无法提供编辑信息时，先转写，再用浮条上的「复制并粘贴」确认一次。仅预览时不会自动输入。密码框会阻止联网听写，明确只读的控件不会自动输入。
- QQ、微信、Codex 等应用若没有接收模拟键入，可在右上角启用「兼容粘贴」，并关闭「仅预览」。该模式对所有应用生效，以 Ctrl+V 代替逐字输入。它和单次粘贴都会覆盖剪贴板，内容可能进入系统剪贴板历史。程序不会模拟回车。
- 控件可能漏报密码状态或焦点。请避免在密码、支付和终端中听写。若权限不同或目标不接受输入，可在主窗口手动复制。

### 教我

从设置打开「教我」，也可编辑转写结果后点击「教我」。在对话中打字，按 Enter 发送，确认后从下一次听写开始生效。

| 想教的内容 | 可以这样说 |
| --- | --- |
| 常用专名 | 我常用 Antigravity 和 Gemini |
| 连续纠正误听 | 听成了吉米妮 → 回复 Gemini → 确认 → 也听成吉米耐 |
| 固定表达 | 我喜欢用咱们代替我们 |
| 标点和间距 | 微信里不要加句号（含 QQ 等聊天软件） · 中英文之间不要空格 |
| 查看或修改记忆 | 查看 · 试试打开吉米妮 · 撤销 · 忘记吉米妮 · 停止共享 |

对话在本机解析，支持短词、替换和标点规则。不会把聊天发给其他模型，不会训练模型权重。撤销可在当前对话回退最近一次保存。个人词典可编辑或移除所有本机词条。

## 开始使用

1. **选一个 Windows x64 包。** Portable 自带运行时。Mini 适合已安装 [.NET 10 桌面运行时 x64](https://dotnet.microsoft.com/download/dotnet/10.0) 的电脑。先从托盘退出旧版，解压到新文件夹，运行 `Keyless.exe`。
2. **连接千问。** 在[阿里云百炼](https://bailian.console.aliyun.com/)北京地域开通语音识别，填写[API Key](https://help.aliyun.com/zh/model-studio/get-api-key) 和同一业务空间的 ID，点击「连接」。程序在不录音的情况下请求启动识别任务，收到确认后加密保存凭据。
3. **试说一句。** 在记事本里按住右 Ctrl，看到浮条后说话，松开结束。也可以点主窗口麦克风试说，再点一次，结果留在窗口中供编辑和复制。

[首次连接](docs/images/qwen-connection.png) · [录音](docs/images/qwen-listening.png) · [转写预览](docs/images/qwen-result.png) · [教我](docs/images/qwen-teaching.png) · [本机词典](docs/images/qwen-dictionary.png)

录音时右键浮条取消，识别时可按 Esc 取消。右上角可管理词典、仅预览或删除连接。连接后关窗收至托盘，右键托盘图标可退出。

## 数据与费用

- 仅使用北京地域的 [Qwen Audio 3.1 ASR Flash Message](https://help.aliyun.com/zh/model-studio/real-time-speech-recognition-user-guide)。音频在录音时实时发送，取消无法撤回已发送的内容。需联网，可能产生[百炼费用](https://help.aliyun.com/zh/model-studio/model-pricing)。其他模型的额度并不保证适用于此模型。
- 使用千问原生的口语整理和中间结果。只有收到完整的最终转写后才会输入，无第二次文字模型请求。请核对专名、时间和金额。
- 在其他应用首次听写时，Keyless 订阅 Windows 焦点变更通知。仅在听写过程中检查当前输入框，空闲时忽略通知，断开或退出时取消订阅。
- 应用不保存音频和听写历史。默认直接键入不写剪贴板。点击复制或使用兼容粘贴时会写入剪贴板。预览保留在窗口内，点击「清空」可移除。
- `%LOCALAPPDATA%\Keyless\qwen.dat` 使用当前 Windows 账户加密。同一账户下的应用可能解密。旧版的 `api.dat`、历史和整句记忆不会读取或删除。词条和偏好沿用本机明文 `settings.json`，请勿输入敏感资料。
- 内置通用热词含 Antigravity 和 Gemini。个人写法默认留在本机。仅勾选「同时发给千问作为热词」并确认的写法随下一次和后续听写发送。输入「停止共享」并确认可撤销全部个人热词授权。

## v0.3.1 下载大小与空闲内存

[Windows 预发布检查](https://github.com/proppro/keyless/actions/runs/50517659981)中，未配置的客户端首次打开约 3 秒后采样一次，单位为十进制 MB。

| Windows x64 | ZIP | 解压后的 EXE | 专用提交内存 | 工作集 |
| --- | ---: | ---: | ---: | ---: |
| Mini | 0.55 | 1.35 | 32.78 | 96.19 |
| Portable | 58.46 | 132.60 | 33.88 | 98.68 |

Mini 借用已安装的运行时。工作集含共享页，不能与专用提交内存相加。另用模拟服务测得已配置的测试进程空闲时专用提交内存约 40.78 MB，双核机器上 6 秒内平均 CPU 占用约 0.26%。实际听写会额外使用音频和网络缓冲区。

## Windows 构建与验证

安装 .NET 10 SDK 和 PowerShell 7，在仓库根目录运行以下命令。

```powershell
./scripts/Publish.ps1
```

脚本仅构建 [Keyless.Cloud](src/Keyless.Cloud) 及其依赖和测试，输出 ZIP、校验值和截图到 `artifacts/cloud`。不下载离线模型。Windows 工作流还会用独立测试窗口检查右 Ctrl、焦点和光标输入。语音服务和录音使用测试替身，实际识别质量、延迟和第三方应用兼容性需在设备上验证。两个程序均未签名。

[组件许可](THIRD-PARTY-NOTICES.md) · [Windows 工作流](https://github.com/proppro/keyless/actions/workflows/verify-windows.yml) · [旧版离线听写 v0.2.6](https://github.com/proppro/keyless/releases/tag/v0.2.6) · [旧版多服务预览](https://github.com/proppro/keyless/tree/codex/v0.3.0-api-only)

仓库保留旧客户端和测试代码，方便维护以前的版本。它们不参与 v0.3.2 客户端打包。
