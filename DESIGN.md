---
name: "落字"
description: "Windows 中文听写工具的界面规范"
colors:
  blue: "#2451D8"
  deep-blue: "#183EBB"
  ink: "#15244B"
  muted: "#536384"
  paper: "#FFFFFF"
  wash: "#EDF3FF"
  stroke: "#D9E2F3"
  field-edge: "#BBCBE6"
  focus: "#527FF6"
  mode-track: "#DDE7FA"
  disabled: "#6B80B1"
  success: "#117855"
  alert: "#AC3B25"
  recording: "#C33645"
  strip: "#122755"
  meter: "#A1DDFF"
typography:
  title:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "19px"
    fontWeight: 600
  keycap:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "20px"
    fontWeight: 600
  transcript:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "20px"
    fontWeight: 400
    lineHeight: 1.65
  body:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "14px"
    fontWeight: 400
  caption:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "13px"
    fontWeight: 400
  action:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "15px"
    fontWeight: 600
  timer:
    fontFamily: "Cascadia Mono, Consolas"
    fontSize: "24px"
    fontWeight: 400
  strip-timer:
    fontFamily: "Cascadia Mono, Consolas"
    fontSize: "15px"
    fontWeight: 400
rounded:
  field: "7px"
  button: "8px"
  keycap: "9px"
  primary: "10px"
  strip: "17px"
spacing:
  inset: "3px"
  icon: "6px"
  control: "10px"
  columns: "14px"
  dialog: "24px"
components:
  button-primary:
    backgroundColor: "{colors.blue}"
    textColor: "{colors.paper}"
    typography: "{typography.action}"
    rounded: "{rounded.primary}"
    height: "44px"
    padding: "0 20px"
  button-recording:
    backgroundColor: "{colors.recording}"
    textColor: "{colors.paper}"
    typography: "{typography.action}"
    rounded: "{rounded.primary}"
    height: "44px"
    padding: "0 20px"
  button-primary-disabled:
    backgroundColor: "{colors.disabled}"
  button-save:
    backgroundColor: "{colors.blue}"
    textColor: "{colors.paper}"
    typography: "{typography.action}"
    rounded: "{rounded.primary}"
    height: "38px"
    padding: "0 20px"
    width: "90px"
  button-quiet:
    textColor: "{colors.muted}"
    typography: "{typography.body}"
    height: "34px"
    padding: "0 9px"
    rounded: "{rounded.button}"
  button-add:
    backgroundColor: "{colors.wash}"
    textColor: "{colors.deep-blue}"
    typography: "{typography.body}"
    height: "38px"
    padding: "0 9px"
    rounded: "{rounded.button}"
  segment-group:
    backgroundColor: "{colors.mode-track}"
    rounded: "{rounded.primary}"
    padding: "{spacing.inset}"
  segment:
    textColor: "{colors.muted}"
    rounded: "{rounded.field}"
    height: "34px"
    padding: "0 11px"
  segment-selected:
    textColor: "{colors.deep-blue}"
    backgroundColor: "{colors.paper}"
  word-input:
    textColor: "{colors.ink}"
    typography: "{typography.body}"
    rounded: "{rounded.field}"
    height: "38px"
    padding: "6px 10px"
  select:
    backgroundColor: "{colors.paper}"
    textColor: "{colors.ink}"
    typography: "{typography.body}"
    rounded: "{rounded.field}"
    height: "36px"
    padding: "0 32px 0 12px"
  keycap:
    backgroundColor: "{colors.wash}"
    textColor: "{colors.deep-blue}"
    typography: "{typography.keycap}"
    rounded: "{rounded.keycap}"
    padding: "7px 17px 8px"
  editor:
    textColor: "{colors.ink}"
    typography: "{typography.transcript}"
    padding: "4px 0"
  overlay:
    backgroundColor: "{colors.strip}"
    textColor: "{colors.paper}"
    rounded: "{rounded.strip}"
    width: "274px"
    height: "54px"
    padding: "0 13px"
---

# 落字设计规范

## Overview

**Creative North Star: "蓝白中文词典"**

落字把听写文字放在白色纸面上。标题和正文用墨蓝色，辅助信息用灰蓝色。浅蓝底栏把操作和文字分开。

在其他窗口听写时，深蓝浮条显示收音状态和时长。它留在屏幕下方，保留原输入框的焦点。

**Key Characteristics:**

- 蓝底标志由三笔白色波形和一个浅青圆点组成。
- 键帽随快捷键设置变化，底边略厚。
- 录音时，波形随麦克风音量起伏。

## Colors

- **主色**　听写蓝用于开始按钮、光标和主窗口波形。选中蓝用于键帽、选中的成稿风格和词典中的目标写法。
- **状态色**　绿色表示就绪，录音红标记收音与结束操作。警示红用于异常状态和错误说明。
- **中性色**　纸白承载正文，浅蓝色承载操作。灰蓝色用于次要按钮和说明，细线分隔底栏。

> 实际用色见 `src/Luozi.App/Theme.xaml` 和各窗口的 XAML。`.impeccable/design.json` 中的八级色阶由这些颜色推算，仅供预览。

**状态提示。** 主窗口的状态点旁总有文字。录音时，麦克风图标换成停止方块，按钮文字换成「结束听写」。

## Typography

西文优先用 Segoe UI，中文依次使用 Microsoft YaHei UI 和 Microsoft YaHei。标题、键帽和主按钮用半粗体。成稿用常规字重，行高为 33 个布局单位。

**等宽计时。** 两处计时都用等宽数字，读秒时冒号位置保持不变。

## Layout

> 下列尺寸采用 WPF 设备无关单位（DIP）。文件头和组件预览用同数值的 CSS px 表示，实际显示随系统缩放。

- 主窗口默认 552 × 364，最小 476 × 348。顶栏高 60，底栏高 84。中间区域随窗口伸缩，消息在底栏上方换行。
- 偏好设置和个人词典共用 486 × 466 的对话框。左右各留 24，底栏高 70。设置标签列宽 128，词典的两列输入框等宽。
- 录音浮条在前台窗口所在屏幕的工作区底部居中，距底边 30。

## Elevation & Depth

窗口内用底色和单线分层。键帽边线三边宽 1，底边宽 3。浮条用深蓝底和浅色描边与桌面区分。

## Shapes

输入框与分段选项共用小圆角。主按钮和分段底板的圆角稍大。图标使用圆头、圆角连接的线条，波形用圆头竖线。

## Components

- **主按钮**　悬停时不透明度为 90%，按下为 78%。键盘聚焦时，按钮和分段选项外显示 2 单位宽的蓝色焦点框。
- **成稿风格**　「原话」「自然」「聊天」三选一，选中项用白底和半粗体。收音期间，原位显示「取消」。
- **表单**　输入框聚焦时边线变蓝。下拉框悬停或聚焦时也变蓝。错误说明留在当前窗口。
- **录音浮条**　从左到右依次显示录音点、31 根音量条、计时、结束和取消。显示通知时，整条换成可点击的单行提示。

## Do's and Don'ts

### 建议

- 让长段成稿在编辑区内换行、滚动，保留底部操作。
- 给图标按钮配工具提示和可访问名称。

### 避免

- 不要用示例成稿填充空白编辑区。
- 不要让录音浮条抢走原输入框的焦点。
