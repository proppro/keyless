---
name: "无键"
description: "Windows 中文听写工具的界面规范"
colors:
  ink: "#232335"
  title: "#191A20"
  accent: "#6748EA"
  navigation: "#F8F8FC"
  selection: "#EDE9FF"
  divider: "#E6E6EF"
  muted: "#666B81"
  paper: "#FFFFFF"
  wash: "#F5F5F7"
  stroke: "#EFEFF2"
  window-edge: "#E4E4E8"
  field-edge: "#E2E2E7"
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

# 无键 0.3.1 Windows 设计规范

## 一个窗口，按需显示

主窗口使用 WPF，尺寸 420 × 314，单位均为 Windows 设备无关像素。只显示当前操作需要的信息。标题栏左侧保留 Keyless 标志，右侧提供当前步骤的操作和关闭按钮。

- [首次连接](docs/images/qwen-connection.png)只有千问 API Key、北京地域业务空间 ID 和连接按钮。输入前可查密钥申请说明。告知音频去向、计费和本机保存方式。验证期间禁用重复提交，失败就地提示。
- [待机](docs/images/qwen-ready.png)的视觉中心为直径 76 的深色麦克风按钮。下方只提示按住右 Ctrl。声波在待机时静止。
- [收音](docs/images/qwen-listening.png)时按钮变为红色停止键，声波跟随音量变化。中间结果替换当前句，允许取消。尊重系统关闭动画的选择，在窗口不可见时跳过声波刷新。
- [试说结果](docs/images/qwen-result.png)可编辑和滚动，底部可再次听写、清空或复制。失败和取消保留上一条预览。
- [个人词典](docs/images/qwen-dictionary.png)在设置中按需打开，只管理转写后的词语替换。

## 外部输入

在前台窗口所属屏幕底部使用无焦点黑色浮条。录音时显示红点和音量，处理时显示三个点，成功输入后消失。遇到密码框或不可验证的目标，不发起语音请求。仅预览、超时或输入受限时，保留已获得的有效结果供用户核对。程序不自动粘贴或模拟回车。

## 验收

Windows 界面检查使用模拟输入，覆盖以上状态、取消和密钥错误。跨进程测试在单独启动的测试框中验证右 Ctrl 听写、原光标输入和焦点变化。真实录音、网络及第三方应用另行验证。
