---
name: "落字"
description: "Windows 中文听写工具的界面规范"
colors:
  ink: "#111111"
  muted: "#71717A"
  paper: "#FFFFFF"
  wash: "#F5F5F7"
  stroke: "#EFEFF2"
  window-edge: "#E4E4E8"
  field-edge: "#E2E2E7"
  success: "#16A34A"
  alert: "#DC2626"
  recording: "#DC2626"
  capsule: "#111111"
  capsule-edge: "#2A2A2A"
  live-dot: "#EF4444"
  meter: "#FFFFFF"
typography:
  title:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "16px"
    fontWeight: 600
  keycap:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "17px"
    fontWeight: 600
  transcript:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "19px"
    fontWeight: 400
    lineHeight: 1.68
  body:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "13.5px"
    fontWeight: 400
  caption:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "12.5px"
    fontWeight: 400
  action:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "14px"
    fontWeight: 600
  timer:
    fontFamily: "Cascadia Mono, Consolas"
    fontSize: "22px"
    fontWeight: 400
rounded:
  field: "9px"
  button: "8px"
  keycap: "9px"
  primary: "20px"
  segment-track: "18px"
  segment: "15px"
  capsule: "17px"
spacing:
  inset: "3px"
  icon: "6px"
  control: "10px"
  columns: "12px"
  dialog: "24px"
components:
  button-primary:
    backgroundColor: "{colors.ink}"
    textColor: "{colors.paper}"
    typography: "{typography.action}"
    rounded: "{rounded.primary}"
    height: "40px"
    padding: "0 20px"
  button-recording:
    backgroundColor: "{colors.recording}"
    textColor: "{colors.paper}"
    typography: "{typography.action}"
    rounded: "{rounded.primary}"
    height: "40px"
    padding: "0 20px"
  button-quiet:
    textColor: "{colors.muted}"
    typography: "{typography.body}"
    height: "32px"
    padding: "0 10px"
    rounded: "{rounded.button}"
  segment-group:
    backgroundColor: "{colors.wash}"
    rounded: "{rounded.segment-track}"
    padding: "{spacing.inset}"
  segment:
    textColor: "{colors.muted}"
    rounded: "{rounded.segment}"
    height: "30px"
    padding: "0 12px"
  segment-selected:
    textColor: "{colors.ink}"
    backgroundColor: "{colors.paper}"
  keycap:
    backgroundColor: "{colors.paper}"
    textColor: "{colors.ink}"
    typography: "{typography.keycap}"
    rounded: "{rounded.keycap}"
    padding: "6px 15px 7px"
  overlay:
    backgroundColor: "{colors.capsule}"
    textColor: "{colors.paper}"
    rounded: "{rounded.capsule}"
    width: "116px"
    height: "34px"
    padding: "0 14px"
---

# 落字设计规范

## Overview

**Creative North Star: "纯白极简 · 01 经典纯声浪胶囊"**

落字采用接近 Typeless 的纯白单色极简视觉：主窗口、设置和个人词典均以纯净白纸面（`#FFFFFF`）承载，以深墨黑（`#111111`）作为主操作与正文色，用极浅中性灰细线（`#EFEFF2`）做克制分层。

在其他窗口听写时，底栏居中浮现 **01 经典纯声浪胶囊**（`116 × 34` 墨黑全圆角药丸，左侧红点 + 11 根对称白色实时声浪，零文字干扰），保留原输入框焦点；进入识别时收束为三颗呼吸白点，落字完成后短暂显示绿色勾选并自动隐退。

**Key Characteristics:**

- 墨黑圆角标志由三笔白色波形和一个白色墨点组成。
- 白色极简键帽随快捷键设置变化，保留微厚底边触感。
- 录音时，对称白色声浪随麦克风实时音量平滑起伏。
- 点击胶囊可直接结束听写，右键或按 `Esc` 取消。

## Layout

- 主窗口默认 `540 × 356`，最小 `468 × 340`。顶栏高 `56`，底栏高 `74`，纯白底面配 `1px` 细线分隔。
- 偏好设置和个人词典共用 `480 × 458` 纯白对话框。
- 01 悬浮胶囊在前台窗口所在屏幕工作区底部居中，距底边 `22`，始终不抢原输入框焦点（`WS_EX_NOACTIVATE`）。
