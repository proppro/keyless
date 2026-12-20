---
name: "无键"
description: "Windows 中文听写工具的界面规范"
colors:
  ink: "#232335"
  title: "#182438"
  accent: "#325DD1"
  navigation: "#F8F8FC"
  selection: "#EAF1FF"
  divider: "#E6E6EF"
  muted: "#57677C"
  paper: "#FFFFFF"
  wash: "#F3F6FA"
  stroke: "#E4EAF2"
  window-edge: "#D9E1ED"
  field-edge: "#CFD9E6"
  success: "#16A34A"
  alert: "#DC2626"
  recording: "#E5414F"
  capsule: "#111111"
  capsule-edge: "#2A2A2A"
  live-dot: "#EF4444"
  meter: "#FFFFFF"
typography:
  title:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "17px"
    fontWeight: 600
  keycap:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "12px"
    fontWeight: 600
  transcript:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "18px"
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
  keycap: "6px"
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
    backgroundColor: "{colors.title}"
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
    padding: "2px 8px 3px"
  overlay:
    backgroundColor: "{colors.capsule}"
    textColor: "{colors.paper}"
    rounded: "{rounded.capsule}"
    width: "116px"
    height: "34px"
    padding: "0 14px"
---

# Keyless 0.4.2 Windows

## 主界面

主窗口为 460 × 408 个设备无关像素，左右留白 24。白底、深蓝麦克风、蓝色焦点和浅灰蓝控件背景。运行时资源在 `src/Keyless.Cloud/CloudTheme.xaml`，保留公共 WPF 控件的键盘焦点样式。

- [待机](docs/images/qwen-ready.png)显示快捷键、文字去向和 ChatGPT 连接状态。底部切换原文、自动整理和深度排版。
- [录音](docs/images/qwen-listening.png)使用红色停止键。波形随能量变化，尊重系统动画偏好。识别时可以取消。
- [试说](docs/images/qwen-result.png)提供大字号可编辑正文和底部操作栏。失败或取消保留上一条草稿。

## 设置与账户

[设置](docs/images/qwen-settings.png)在同一窗口内分为三个标签。开关立即生效，保存失败时恢复原值。Esc 和「完成」均返回听写页。自动整理支持独立调整精简、分类和段落规则。

[千问连接](docs/images/qwen-connection.png)只需要密钥和业务空间 ID。[ChatGPT](docs/images/qwen-chatgpt.png)在页内展示授权结果和额度说明。删除密钥和替换记忆等不可轻易恢复的操作保留确认。

## 外部输入

外部听写使用不抢焦点的浮条。输入成功后隐藏，不能输入时短暂提示并保留文字。多行通过一次粘贴写入，禁止模拟回车。选区改写与用户明确开启的预览模式允许打开主窗口。

## 验证

CloudProbe 使用合成转写、账户和记忆样本，由 WPF 直接渲染截图。跨进程测试使用独立输入框，另行检查实际麦克风、网络和第三方编辑器。
