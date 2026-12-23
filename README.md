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
![Version](https://img.shields.io/badge/Version-v0.1.18-18181B?style=flat-square)

<p align="center">
  <a href="https://github.com/proppro/keyless/releases/latest"><strong>下载 Keyless v0.1.18</strong></a>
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
- **四款悬浮录音胶囊** — 提供白 / 黑双色外观，以及「声纹」「丝带」「磨砂」「超薄」四种实时波形，轻巧停靠屏幕下方，不打断当前焦点。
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

1. **下载解压** — 前往 [Releases](https://github.com/proppro/keyless/releases/latest) 下载 `Keyless v0.1.18.zip`，解压后双击 `Keyless.exe`（已内置运行环境，开箱即用）。
2. **连接语音** — 在「设置 → 千问语音」中填入[阿里云百炼（北京地域）API Key](https://help.aliyun.com/zh/model-studio/get-api-key) 与业务空间 ID，完成连接即可听写。
3. **可选增强** — 在「设置 → ChatGPT」授权已有 ChatGPT 套餐，解锁智能纠错、深度排版与个人记忆（无需 OpenAI API Key）。

Ctrl+B 切换侧栏，拖动边缘调整宽度，双击恢复自动宽度。Ctrl+逗号打开设置搜索。在「设置 → 麦克风与快捷键」可以选择输入设备、本机试音或更换默认按键。F8 和鼠标侧键也可能触发其他应用的操作。点声纹试说，点击胶囊结束并返回文稿。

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
- **按需连接云端** — 语音实时发往你配置的阿里云百炼千问服务；仅在授权 ChatGPT 后，将整理所需的文本与相关记忆发往 OpenAI。
- **本机加密与保护** — 凭据与个人记忆均使用当前 Windows 账户加密存储；自动拦截密码框，请勿在支付、密钥等敏感场景使用。

<details>
<summary>从源码构建（开发者）</summary>

<br />

需要 Windows x64、.NET 10 SDK 与 PowerShell 7，在仓库根目录执行：

```powershell
./scripts/Publish.ps1
```

构建产物将输出至 `artifacts/cloud/Keyless v0.1.18.zip`。详细说明见 [随包使用说明](docs/千问听写使用说明.txt) 与 [第三方许可](THIRD-PARTY-NOTICES.md)。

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
