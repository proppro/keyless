<div align="center">

<p><strong>English</strong> &nbsp;·&nbsp; <a href="README_ZH.md">简体中文</a></p>

<img src="docs/images/logo.png" alt="Keyless" width="60" height="60" />

# Keyless

**Hold Right `Ctrl` to dictate. Release to format.**

Warm, native Windows voice dictation with plush companions, instant model switching, live quota tracking, and non-intrusive floating capsules.

![Windows x64](https://img.shields.io/badge/Windows-x64-18181B?style=flat-square)
![Native .NET 10 WPF](https://img.shields.io/badge/Native-.NET%2010%20%2F%20WPF-27272A?style=flat-square)
![Release v0.1.22](https://img.shields.io/badge/Release-v0.1.22-18181B?style=flat-square)

<p>
  <a href="https://github.com/proppro/keyless/releases/download/v0.1.22/Keyless.v0.1.22.zip"><strong>Download v0.1.22 (Windows x64)</strong></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/proppro/keyless/releases">Changelog</a>
  &nbsp;·&nbsp;
  <a href="docs/千问听写使用说明.txt">User Guide</a>
</p>

![Keyless Workspace](https://cdn.jsdelivr.net/gh/proppro/keyless@79379a2/docs/images/preview-light.png)

<sub>Warm Paper desktop workspace · Sidebar model switcher, live usage, and plush companion</sub>

</div>

<br />

<details>
<summary>Dark Theme Preview</summary>

![Keyless Dark Theme](https://cdn.jsdelivr.net/gh/proppro/keyless@79379a2/docs/images/preview-dark.png)

</details>

## Highlights

- **Live dictation** — Watch words appear at the cursor as you speak. Keyless revises the text in place when you finish. With a selection or an unsupported editor, Keyless waits until the end to insert the text.
- **8 Plush Companions, 27 Stickers & 5 Floating Capsules** — Pick a companion and pair it with hats or accessories; it lives on your home stage and inside your non-focus-stealing floating capsule (`Companion`, `Voiceprint`, `Ribbon`, `Frosted`, `Slim`).
- **Model toolbar** — Choose **Doubao Seed-ASR 2.0**, **Aliyun Qwen** or **SenseVoice** for recognition. Use **ChatGPT**, **Doubao Seed** or **DeepSeek** for editing. The activity line below the draft shows today’s totals and the last delivery method.
- **Smart Polish & Conversational Memory** — Switch between `Original`, `Smart`, and `Structured` modes, teach preferred terms in chat, or enable opt-in [cross-app vocabulary learning](docs/shared-memory.md) for context-aware name correction.
- **Local Stats & Live Usage** — Yearly dictation heatmap, word count, WPM, hours saved, plus live **Codex** quota and optional **Volcengine** monthly billing overview.

<p align="center">
  <img src="https://cdn.jsdelivr.net/gh/proppro/keyless@79379a2/docs/images/preview-profile.png" width="430" alt="8 Companions and Accessories" />
  <img src="https://cdn.jsdelivr.net/gh/proppro/keyless@79379a2/docs/images/preview-capsule.png" width="430" alt="Floating Voice Capsule Studio" />
</p>

<p align="center">
  <img src="https://cdn.jsdelivr.net/gh/proppro/keyless@79379a2/docs/images/preview-models.png" width="430" alt="Multi-Model Configuration" />
  <img src="https://cdn.jsdelivr.net/gh/proppro/keyless@79379a2/docs/images/preview-usage.png" width="430" alt="Live Codex Quota and Doubao Billing" />
</p>

![Local Dictation Statistics and Yearly Calendar](https://cdn.jsdelivr.net/gh/proppro/keyless@79379a2/docs/images/preview-stats.png)

## Quick Start

1. **Download & Run** — Grab [Keyless.v0.1.22.zip](https://github.com/proppro/keyless/releases/download/v0.1.22/Keyless.v0.1.22.zip) (self-contained .NET runtime included), unzip, and launch `Keyless.exe`. *(Unsigned portable build. See [v0.1.22 Release Notes](https://github.com/proppro/keyless/releases/tag/v0.1.22).)*
2. **Connect Speech (ASR)** — Open **Settings → Models → Speech** and add your **Doubao Seed-ASR 2.0** ([Volcengine Speech API Key](https://console.volcengine.com/speech/new/setting/apikeys)) or **Aliyun Qwen** ([Bailian Beijing API Key](https://help.aliyun.com/zh/model-studio/get-api-key) & Workspace ID). Keyless checks the Doubao speech key before switching. Qwen uses `qwen-audio-3.1-asr-flash-streaming`. For offline recognition, download **SenseVoice** in the same panel and select it. The verified model runs on the CPU and sends phrase updates at pauses.
3. **Optional Polish & Usage** — Configure **Doubao Seed** (Volcengine Ark), authorize an existing **ChatGPT** plan, or connect **DeepSeek** with an API key. Turn online editing off to keep the transcript on the device when using SenseVoice.

<details>
<summary>Workspace &amp; Sidebar Tips</summary>

- Press `Ctrl + B` to toggle the sidebar, drag its edge to resize (or collapse to an icon-only rail), and double-click to reset.
- Press `Ctrl + ,` to open Settings in the current window and focus search. Use `Alt + Left` and `Alt + Right` to travel through recently opened views.
- Customize your trigger key or test your microphone in **Settings → Microphone & Shortcuts**; click your companion or the mic button to test dictation inside the main window, and press `Esc` to cancel.

</details>

## Default Shortcuts

| Shortcut | Action |
| :--- | :--- |
| **Hold Right `Ctrl`** | Dictate live and format on release |
| **Double-tap Right `Ctrl`** | Toggle continuous dictation (up to 5 min) |
| **Right `Ctrl` + `Space`** | Voice-rewrite selected text (opt-in in Settings) |
| **`Esc` / Right-click capsule** | Cancel current dictation |
| **`Ctrl + B` / `Ctrl + ,`** | Toggle sidebar / Open Settings search |

## Privacy & Security

Keyless checks the current dictation span locally. Holding Right `Ctrl` or using a paste-based editor may temporarily use the clipboard. If you change fields or edit that text, check the final draft in Keyless.

- **Zero Audio or History on Disk** — Keyless never saves audio recordings, line-by-line dictation history, or chat logs locally.
- **Opt-in Learning Boundaries** — Auto-learning is off by default and never captures edits inside browsers or chat apps.
- **On-Demand Cloud Routing** — Audio goes only to your selected speech provider; polish text goes to your chosen text model only when enabled.
- **Windows Account Encryption** — Credentials and personal memory are encrypted per Windows user; password fields are automatically blocked.

<details>
<summary>Mic Pre-Warm, Codex Quota &amp; Volcengine Billing Disclosures</summary>

- **Microphone Pre-Warm** — Enabled by default to prepare the audio buffer without losing the first syllable; discarded if recognized as a key combo. Can be disabled in **Microphone & Shortcuts**.
- **Codex Quota Sync** — When local Codex CLI is signed in, Keyless reads remaining limits every 5 minutes via [Codex app-server](https://github.com/openai/codex/blob/main/codex-rs/app-server/README.md) (`account/rateLimits/read`) and checks `account/read` to indicate if the sign-in emails differ. This reflects your local Codex account and may differ from the ChatGPT account authorized inside Keyless.
- **Volcengine Billing (Optional)** — Accepts a read-only IAM sub-account AK/SK scoped strictly to [ListBillOverviewByProd](https://docs.volcengine.com/docs/billing-center/list-bill-overview-by-prod-page-inquiry-bill-overview-product-summary?lang=zh), encrypted per Windows user and queried every 30 minutes to summarize monthly Doubao charges without storing billing line items on disk.

</details>

<details>
<summary>Build from Source (Developers)</summary>

Requires Windows x64, .NET 10 SDK, and PowerShell 7:

```powershell
./scripts/Publish.ps1 -VerifyOnly
```

This verifies build and automated tests without producing a release package. Windows portable ZIPs are unsigned by default. See the [Packaging and signing guide](docs/signing.md), [User Guide](docs/千问听写使用说明.txt), and [Third-Party Notices](THIRD-PARTY-NOTICES.md).

</details>

---

<div align="center">

<sub>
  <a href="https://github.com/proppro/keyless/releases/latest">Latest Release</a>
  &nbsp;·&nbsp;
  <a href="docs/千问听写使用说明.txt">User Guide</a>
  &nbsp;·&nbsp;
  <a href="docs/signing.md">Signing</a>
  &nbsp;·&nbsp;
  <a href="THIRD-PARTY-NOTICES.md">Third-Party Notices</a>
</sub>

</div>
