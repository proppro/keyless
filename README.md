<div align="center">

<br />

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/logo-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/images/logo-light.svg" />
  <img src="docs/images/logo-light.svg" alt="Keyless" width="68" height="68" />
</picture>

# Keyless

**按住右 `Ctrl` 说话，松开即输入。**

专为 Windows 打造的极简语音听写与智能整理工具。

<br />

![Windows x64](https://img.shields.io/badge/Windows-x64-18181B?style=flat-square)
&nbsp;
![Version](https://img.shields.io/badge/Version-v0.1.19-18181B?style=flat-square)

<p align="center">
  <a href="https://github.com/proppro/keyless/releases/download/v0.1.19/Keyless.v0.1.19.zip"><strong>下载 Keyless v0.1.19 · Windows x64 ZIP</strong></a>
  &nbsp;&nbsp;·&nbsp;&nbsp;
  <a href="https://github.com/proppro/keyless/releases">更新日志</a>
  &nbsp;&nbsp;·&nbsp;&nbsp;
  <a href="docs/千问听写使用说明.txt">使用说明</a>
</p>

<br />

<p align="center">
  <img src="docs/images/preview-light.png" width="350" alt="Keyless 白天主题" />
  &nbsp;&nbsp;&nbsp;
  <img src="docs/images/preview-dark.png" width="350" alt="Keyless 黑夜主题" />
</p>

<sub>白天 / 黑夜双主题 · 动态声纹与可展开文稿框</sub>

</div>

<br />

## 亮点功能

- **一按即说，松开落字** — 在任意输入框按住右 `Ctrl` 说话，松开自动写入当前光标；双击右 `Ctrl` 进入连续听写，窗口最小化也能稳定唤起。
- **自动整理与排版** — 支持「原文」「智能」「排版」三种模式，自动精简口语、归类步骤清单与长文分段；未登录 ChatGPT 时本地规则照常可用。
- **本机听写统计** — 查看字数、时长、平均语速和年度热力图，在「设置 → 数据与隐私」可暂停记录。
- **伙伴与录音胶囊** — 在个人资料中选择 8 个伙伴、搭配帽子等配饰。「录音胶囊」可选伙伴、声纹、丝带、磨砂或超薄样式。
- **[跨应用学习与近音纠错](docs/shared-memory.md)** — 「智能」和「排版」会根据语境纠正专名。可在「词典」开启「自动学习」，让常用写法在相似的应用和项目间复用。
- **对话式个人记忆** — 像聊天一样告诉 Keyless 常用术语、纠错写法与标点偏好，支持随时编辑、撤销与加密备份，越用越顺手。

<br />

<p align="center">
  <img src="docs/images/preview-capsule.png" width="350" alt="Keyless 悬浮录音胶囊工坊" />
  &nbsp;&nbsp;&nbsp;
  <img src="docs/images/preview-memory.png" width="350" alt="Keyless 对话训练与词库记忆" />
</p>

<br />

## 快速开始

1. **获取程序** — 下载 [Keyless.v0.1.19.zip](https://github.com/proppro/keyless/releases/download/v0.1.19/Keyless.v0.1.19.zip)，解压后运行 `Keyless.exe`。本版与 v0.1.18 一样未签名，可能出现 SmartScreen 提示。[发行说明](https://github.com/proppro/keyless/releases/tag/v0.1.19)提供 ZIP 的 SHA-256 校验值。
2. **连接语音** — 在「设置 → 模型 → 识别模型 → 豆包」填写[语音 API Key](https://console.volcengine.com/speech/new/setting/apikeys)，开通 Seed-ASR 2.0 小时版。保存后优先使用豆包，已有千问配置也可保留。使用千问时，在「设置 → 模型 → 识别模型 → 千问」中填入[阿里云百炼（北京地域）API Key](https://help.aliyun.com/zh/model-studio/get-api-key) 与业务空间 ID，完成连接即可听写。
3. **可选增强** — 可单独在「设置 → 模型 → 整理模型 → 豆包」配置火山方舟 API Key 和文字模型 ID。侧栏的「识别」「整理」两行可分别切换服务，也支持仅用本地规则整理。
4. **ChatGPT** — 在「设置 → 模型 → 整理模型 → ChatGPT」授权已有 ChatGPT 套餐，解锁智能纠错、深度排版与个人记忆（无需 OpenAI API Key）。

Ctrl+B 切换侧栏，拖动边缘调整宽度，双击恢复自动宽度。Ctrl+逗号打开独立设置窗口并聚焦搜索框。在「设置 → 麦克风与快捷键」可以选择输入设备、本机试音或更换默认按键。F8 和鼠标侧键也可能触发其他应用的操作。点伙伴或录音按钮在主窗口试说，点击「结束试说」完成，按 Esc 取消。侧栏拖至最窄时只显示图标，展开后可点击底部头像设置本机名称、伙伴和配饰。

![听写统计（演示数据）](docs/images/preview-stats.png)

## 默认快捷键

| 操作 | 说明 |
| :--- | :--- |
| **按住右 `Ctrl`** | 开始听写，松开后直接输入到光标处 |
| **双击右 `Ctrl`** | 开始 / 结束连续听写（最长 5 分钟） |
| **`Esc` / 右键胶囊** | 取消本次听写 |
| **`右 Ctrl + 空格`** | 语音改写当前选中的文字（可在设置中开启） |

## 隐私与安全

- **不存录音与历史** — 本机不保存录音文件、逐条听写记录或聊天存档。
- **自主控制学习范围** — 自动学习默认关闭。开启后，仅在支持的桌面编辑框短时核对本次听写。聊天软件和浏览器不采集修改。「提供给千问」单独控制自动词条的热词共享。
- **按需连接云端** — 音频发往选定的语音服务。启用在线整理后，文字发给选定的文字服务。ChatGPT 记忆训练使用 OpenAI。
- **设备预备** — 默认预先打开设备、准备缓冲区，触发键按下后才开始采集。识别为组合键时丢弃临时音频。若与其他应用冲突，可在「麦克风与快捷键」关闭提前初始化。
- **Codex 额度** — 在本机安装并登录 Codex 后，Keyless 每 5 分钟通过 [Codex app-server](https://github.com/openai/codex/blob/main/codex-rs/app-server/README.md) 的 `account/rateLimits/read` 同步剩余额度和重置时间。额度对应本机 Codex 账户，可能与在 Keyless 内授权的 ChatGPT 账户不同。Keyless 直接请求 ChatGPT 时，如果响应附有可用额度，会单列最近一次返回值。
- **豆包账单** — 在「设置 → 用量与费用 → 连接账单」一次性填写只允许 [ListBillOverviewByProd](https://docs.volcengine.com/docs/billing-center/list-bill-overview-by-prod-page-inquiry-bill-overview-product-summary?lang=zh) 的火山引擎子账户 AK/SK。听写和整理用的 API Key 不能代替账单授权。验证成功后使用 Windows 当前用户加密保存，随时可断开。每 30 分钟按北京时间的当前账期分页查询，汇总可见账户中匹配豆包语音、豆包大模型产品的人民币应付金额。该金额可能包含其他应用，未出账费用和无法匹配的产品不计入。只保存本机调用计数，不落盘账单明细。
- **本机加密与保护** — 凭据与个人记忆均使用当前 Windows 账户加密存储；自动拦截密码框，请勿在支付、密钥等敏感场景使用。

<details>
<summary>从源码构建（开发者）</summary>

<br />

需要 Windows x64、.NET 10 SDK 与 PowerShell 7，在仓库根目录执行：

```powershell
./scripts/Publish.ps1 -VerifyOnly
```

此命令只验证构建和测试。发布要求可信代码签名和时间戳，见 [签名配置](docs/signing.md)。详细说明见 [随包使用说明](docs/千问听写使用说明.txt) 与 [第三方许可](THIRD-PARTY-NOTICES.md)。

</details>

<br />

<div align="center">

<sub>
  <a href="https://github.com/proppro/keyless/releases/latest">下载最新版本</a>
  &nbsp;·&nbsp;
  <a href="docs/千问听写使用说明.txt">使用说明</a>
  &nbsp;·&nbsp;
  <a href="THIRD-PARTY-NOTICES.md">第三方许可</a>
</sub>

</div>
