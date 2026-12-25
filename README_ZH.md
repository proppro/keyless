<div align="center">

<p><a href="README.md">English</a> &nbsp;·&nbsp; <strong>简体中文</strong></p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/logo-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/logo-light.svg" />
  <img src="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/logo-light.svg" alt="Keyless" width="60" height="60" />
</picture>

# Keyless

**按住右 `Ctrl` 边说边写，松开自动整理。**

专为 Windows 打造的原生暖纸极简语音听写工具，内置 8 款毛绒伙伴、侧栏多模型切换、实时用量卡片与不抢焦点的悬浮胶囊。

![Windows x64](https://img.shields.io/badge/Windows-x64-18181B?style=flat-square)
![原生 .NET 10 WPF](https://img.shields.io/badge/%E5%8E%9F%E7%94%9F-.NET%2010%20%2F%20WPF-27272A?style=flat-square)
![Version v0.1.19](https://img.shields.io/badge/Release-v0.1.19-18181B?style=flat-square)

<p>
  <a href="https://github.com/proppro/keyless/releases/download/v0.1.19/Keyless.v0.1.19.zip"><strong>下载 v0.1.19（Windows x64 便携包）</strong></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/proppro/keyless/releases">更新日志</a>
  &nbsp;·&nbsp;
  <a href="docs/千问听写使用说明.txt">使用说明</a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-dark.png" />
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-light.png" />
  <img src="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-light.png" alt="Keyless v0.1.19 暖纸与暗黑主界面" width="100%" />
</picture>

<sub>暖纸浅色 / 黑曜石深色 · 随 GitHub 主题自动切换</sub>

</div>

<br />

<details>
<summary>查看浅色 / 深色双主题对比</summary>

<p align="center">
  <img src="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-light.png" width="430" alt="Keyless 浅色主题" />
  <img src="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-dark.png" width="430" alt="Keyless 深色主题" />
</p>

</details>

## 亮点功能

- **实时听写** — 支持定位光标的输入框会逐步显示识别结果，结束时原地整理。已有选区或无法安全更新时，结束后尝试一次写入。双击右 `Ctrl` 可连续听写。
- **8 款毛绒伙伴与 5 种录音胶囊** — 自由搭配伙伴与贝雷帽、花朵、皇冠等配饰，头像、主界面与不抢焦点的悬浮胶囊（`伙伴 / 声纹 / 丝带 / 磨砂 / 超薄`）同步联动。
- **侧栏多模型一键切换** — 语音识别支持 **豆包 Seed-ASR 2.0** 与 **阿里云千问**；文字整理支持 **豆包 Seed**、**ChatGPT** 与 **本地规则**，侧栏直接切换。
- **智能排版与对话式记忆** — `原文 / 智能 / 排版` 三种模式，像聊天一样教会常用术语与标点习惯，并可在「词典」开启 [跨应用近音纠错学习](docs/shared-memory.md)。
- **本机统计与实时用量** — 侧栏陶土热力图 + 年度听写日历，实时同步本机 **Codex 剩余额度** 与可选 **豆包本月账单**。

<p align="center">
  <img src="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-profile.png" width="430" alt="8 款毛绒伙伴与配饰选择" />
  <img src="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-capsule.png" width="430" alt="伙伴与 5 种悬浮录音胶囊" />
</p>

<p align="center">
  <img src="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-models.png" width="430" alt="豆包与千问识别模型配置" />
  <img src="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-usage.png" width="430" alt="Codex 剩余额度与豆包账单" />
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-stats-dark.png" />
    <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-stats.png" />
    <img src="https://raw.githubusercontent.com/proppro/keyless/main/docs/images/preview-stats.png" width="100%" alt="本机听写统计与年度日历" />
  </picture>
</p>

## 快速开始

1. **下载运行** — 获取 [Keyless.v0.1.19.zip](https://github.com/proppro/keyless/releases/download/v0.1.19/Keyless.v0.1.19.zip)（已内置 .NET 运行环境），解压后双击 `Keyless.exe`。*（本版未签名，首次运行可能出现 SmartScreen 提示，详见 [v0.1.19 发行说明](https://github.com/proppro/keyless/releases/tag/v0.1.19) 中的 SHA-256 校验值。）*
2. **连接识别模型** — 在「设置 → 模型 → 识别模型」填入 **豆包 Seed-ASR 2.0**（[火山语音 API Key](https://console.volcengine.com/speech/new/setting/apikeys)）或 **阿里云千问**（[百炼北京地域 API Key](https://help.aliyun.com/zh/model-studio/get-api-key) 与业务空间 ID）。豆包语音密钥验证通过后才会切换。千问使用 `qwen-audio-3.1-asr-flash-streaming`。
3. **可选整理与用量** — 可单独配置 **火山方舟豆包**，或在「ChatGPT」授权已有套餐解锁智能纠错与记忆（无需 OpenAI API Key）；未登录时本地规则照常可用。

<details>
<summary>侧栏缩放与进阶交互提示</summary>

- `Ctrl + B` 切换侧栏，拖动边缘调整宽度（最窄时收起为图标栏），双击恢复自动宽度。
- `Ctrl + ,` 打开独立悬浮设置窗口并自动聚焦搜索框。
- 在「设置 → 麦克风与快捷键」可选择输入设备、本机试音或更换默认按键；点击主界面伙伴或录音按钮即可在窗口内试说，按 `Esc` 取消；点击左下角头像可设置本机名称、伙伴与配饰。

</details>

## 默认快捷键

| 操作 | 说明 |
| :--- | :--- |
| **按住右 `Ctrl`** | 实时听写，松开后整理本次输入 |
| **双击右 `Ctrl`** | 开始 / 结束连续听写（最长 5 分钟） |
| **右 `Ctrl` + `空格`** | 语音改写当前选中的文字（可在设置中开启） |
| **`Esc` / 右键胶囊** | 取消本次听写 |
| **`Ctrl + B` / `Ctrl + ,`** | 切换侧栏 / 打开设置搜索 |

## 隐私与安全

Keyless 在本机核对本次写入的范围。按住右 `Ctrl` 或在使用粘贴的应用中输入时，会临时使用剪贴板。切换输入框或手动改动本次文字后，请到听写页核对完整文稿。

- **不存录音与历史** — 本机不保存录音文件、逐条听写记录或聊天存档。
- **自主控制学习范围** — 自动学习默认关闭；开启后仅在支持的桌面编辑框短时核对本次听写，不采集浏览器与聊天软件中的编辑修改。
- **按需连接云端** — 音频仅发往所选语音服务，开启在线整理后文字才发往所选模型，ChatGPT 记忆训练使用 OpenAI。
- **本机账户加密** — 凭据与个人记忆均使用当前 Windows 账户加密保存；自动拦截密码框，请勿在支付、密钥等敏感场景使用。

<details>
<summary>设备预备、Codex 额度与豆包账单详细说明</summary>

- **设备预备** — 默认预先打开麦克风设备与缓冲区，触发键按下后才开始采集；识别为组合键时丢弃临时音频。若与其他应用冲突，可在「麦克风与快捷键」关闭提前初始化。
- **Codex 额度** — 在本机安装并登录 Codex 后，Keyless 每 5 分钟通过 [Codex app-server](https://github.com/openai/codex/blob/main/codex-rs/app-server/README.md) 的 `account/rateLimits/read` 同步剩余额度和重置时间。额度对应本机 Codex 账户，可能与在 Keyless 内授权的 ChatGPT 账户不同。
- **豆包账单（可选）** — 在「设置 → 用量与费用 → 连接账单」填写仅限 [ListBillOverviewByProd](https://docs.volcengine.com/docs/billing-center/list-bill-overview-by-prod-page-inquiry-bill-overview-product-summary?lang=zh) 权限的火山引擎只读子账户 AK/SK，使用 Windows 当前用户加密保存，每 30 分钟按北京时间当前账期汇总豆包语音与大模型应付金额，不落盘账单明细。

</details>

<details>
<summary>从源码构建（开发者）</summary>

需要 Windows x64、.NET 10 SDK 与 PowerShell 7，在仓库根目录执行：

```powershell
./scripts/Publish.ps1 -VerifyOnly
```

此命令仅验证构建和测试。正式发布要求可信代码签名和时间戳，详见 [签名配置](docs/signing.md)、[随包使用说明](docs/千问听写使用说明.txt) 与 [第三方许可](THIRD-PARTY-NOTICES.md)。

</details>

---

<div align="center">

<sub>
  <a href="https://github.com/proppro/keyless/releases/latest">下载最新版本</a>
  &nbsp;·&nbsp;
  <a href="docs/千问听写使用说明.txt">使用说明</a>
  &nbsp;·&nbsp;
  <a href="docs/signing.md">签名说明</a>
  &nbsp;·&nbsp;
  <a href="THIRD-PARTY-NOTICES.md">第三方许可</a>
</sub>

</div>
