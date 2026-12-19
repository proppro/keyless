# Keyless · v0.3.0 多服务预览版

本页记录[历史分支](https://github.com/proppro/keyless/tree/codex/v0.3.0-api-only)。当前千问听写的下载与配置见[主页](../README.md)。

## 从旧版切换

从系统托盘退出正在运行的无键，再把新 ZIP 解压到独立目录，运行 Keyless.exe。API 版和原版共用单实例，旧版仍在运行时会唤回它。两个包均为未签名的 Windows x64 预览版。

| 包 | 适用情况 |
| --- | --- |
| Mini | 已安装 [.NET 10 桌面运行时 x64](https://dotnet.microsoft.com/download/dotnet/10.0)，或电脑上的其他软件已经安装它 |
| Portable | 不确定电脑环境，想解压直接运行。随包附带 .NET 桌面运行时 |

两个包的界面、识别方式与隐私选项相同。只需下载一个。GitHub Actions 的下载文件包含应用 ZIP 和 SHA-256 校验文件，使用前再解压里面的应用 ZIP。旧版解压目录仍占磁盘空间。新版本不会清理旧目录，也不读取其中的模型。

## 开始

1. 点击中心麦克风或「连接语音服务」。选择 OpenAI 填 API 密钥，或选择千问实时并填北京地域的业务空间 ID 和密钥。点击完成只校验配置格式，首次听写才请求服务。需要服务商单独开通并付费。
2. 在普通文本框中按住键盘右侧 Ctrl，看到浮条后说话，松开结束。录音时右键浮条可取消，识别时可按 Esc 取消。主窗口中点麦克风也能开始，再点结束，结果只在窗口内显示。
3. 保留上一条时可继续按右 Ctrl 开始输入。点「…」核对原话、记住这句、手动整理或清空。关闭窗口收至托盘，彻底退出使用右上角菜单或托盘菜单。

[连接服务](images/api-connection.png) · [待机](images/api-ready.png) · [听写中](images/api-listening.png) · [修改结果](images/api-result.png) · [管理记忆](images/api-library.png)

## 哪些内容会发送

| 选择 | 时机 | 发给谁 |
| --- | --- | --- |
| [OpenAI 语音](https://developers.openai.com/api/docs/guides/speech-to-text/) | 结束时将内存 WAV 上传一次 | OpenAI 的 gpt-transcribe |
| [千问实时语音](https://help.aliyun.com/zh/model-studio/qwen-asr-message-websocket-api) | 录音中实时发送单声道 16 kHz PCM | 千问北京地域业务空间 |
| 手动文字整理 | 在结果菜单确认发送当前草稿 | 选定的 DeepSeek 或 GPT |
| 自动文字整理 | 单独勾选后，发送符合条件的听写初稿 | 选定的 DeepSeek 或 GPT |

使用语音服务时只选一家。未启用文字整理时不会请求文字模型。选择 OpenAI 语音和 GPT 文字可以共用密钥。请核对改写结果。个人词典和整句记忆不会作为识别词表上传，手动整理的草稿可能含记忆中的写法。自动整理会跳过原话模式、记忆建议、明确的改口或列表以及常规短答。取消无法撤回已发出的音频或文字。请勿在敏感场景下使用。

## 本地内容

- 不附带语音、断句或语言模型，不下载模型，无离线推理和跨服务重试。录音仅使用内存，外部输入框无法验证时不启动语音请求。切换焦点会尝试取消。焦点报告依赖应用实现，自动输入不可靠时可选「只在这里预览」。
- 连接信息仅在本次进程内保留。勾选「用 Windows 账户加密保存密钥」后，使用 Windows DPAPI 保存到 `%LOCALAPPDATA%\Keyless\api.dat`。取消勾选并完成，或「断开并清除密钥」可移除本机副本。同一用户下的其他应用可能解密此文件。
- 复用已有词典、写作风格、个人记忆和历史开关。个人记忆只保存确认过的写法。听写历史默认关闭，开启后最多保存 50 条。两者都由当前 Windows 账户加密，保存在 `%LOCALAPPDATA%\Keyless\settings.personal.dat`。导出的 JSONL 样本为明文。右 Ctrl 是该版本专属默认键，不修改旧版的热键配置。

## 构建与检查

Windows x64 上安装 .NET 10 SDK 和 PowerShell 7，在仓库根目录运行 `./scripts/Publish-Cloud.ps1`。只还原 API 客户端、核心库和测试项目，无需执行下载模型的脚本。输出位于 `artifacts/cloud`。

Windows 检查使用模拟音频与服务返回，覆盖首次连接、录音、纠错、取消、记忆、密钥加密读回及离线依赖排除。独立的输入测试在自建窗口中执行。检查不需要个人 API 密钥，不会向收费接口发起请求。物理麦克风、网络耗时以及具体应用的兼容性需在对应设备上验证。

## 体积与内存

下表来自[这次 Windows 构建](https://github.com/proppro/keyless/actions/runs/50506943085)。每个包均启动一次，首次打开主窗口并空闲约 3 秒后读取进程指标。未连接 API，未录音。单位为十进制 MB。

| 版本 | ZIP 下载 | 解压后 EXE | 专用提交内存 | 工作集 |
| --- | ---: | ---: | ---: | ---: |
| Mini | 0.58 | 1.40 | 44.22 | 119.83 |
| Portable | 66.87 | 157.27 | 44.83 | 122.39 |

专用提交内存由进程独占，工作集包含驻留在物理内存中的共享页，两者不能相加。以上是单次待机快照，实际听写时还要分配音频和网络缓冲。Mini 复用已安装的桌面运行时，该运行时占用的磁盘空间没有计入应用包。Portable 包含运行时，首次启动还会提取部分组件。

上一个 Windows 本机模型预览包为 290.75 MB，其中模型与词表压缩后占 217.47 MB。两个 API 包都移除了这些文件以及离线识别引擎。旧目录仍会保留，切换版本不会删除任何个人数据。

### SHA-256

```text
51bf8436cd27a3db736905b912b13357dad35161e822ed53aebdd59625a713b5  Keyless-API-Mini-v0.3.0-win-x64.zip
b8a83b18849f405fd93f8baf09d8583f6f9d5caebe8cc2996e22ad0cc0c0c263  Keyless-API-Portable-v0.3.0-win-x64.zip
```
