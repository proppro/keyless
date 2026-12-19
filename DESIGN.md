---
name: "无键"
description: "Windows 中文听写工具的界面规范"
colors:
  ink: "#232335"
  title: "#232335"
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
  recording: "#DC2626"
  capsule: "#111111"
  capsule-edge: "#2A2A2A"
  live-dot: "#EF4444"
  meter: "#FFFFFF"
typography:
  title:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "24px"
    fontWeight: 600
  keycap:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "12px"
    fontWeight: 600
  transcript:
    fontFamily: "Segoe UI, Microsoft YaHei UI, Microsoft YaHei"
    fontSize: "17px"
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
    backgroundColor: "{colors.accent}"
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

# 无键 0.3.0 Windows 设计规范

## 主窗口

使用 WPF 原生控件。默认尺寸 1000 × 756，最小 760 × 600，尺寸以 Windows 设备无关单位计算。左侧 182 宽的导航栏放置「语音听写」「历史记录」「个人词典」「写作风格」「个人记忆」。状态与偏好设置固定在底部。右上角的在线服务入口持续标明是否开启。

听写页的视觉中心为直径 78 的麦克风按钮。静止声波用蓝、紫、粉渐变绘制，不持续刷新。录音时按钮变为红色停止键，声波跟随麦克风电平变化，保留计时、取消入口和阶段性文本。尊重系统关闭动画的选择，在窗口不可见时跳过声波刷新。

下半区随任务变化。首次进入可切换聊天、邮件与开发示例。听写完成后，上方是只读原话，下方是可编辑的结果。多行文本允许滚动。当前稿的复制、清空、整理和记忆按钮就近放置。切换模式不得覆盖已手改的内容，失败和取消保留上一条预览。

## 外部输入

全局听写沿用黑色悬浮胶囊，位于前台窗口所在屏幕的工作区底部，不抢输入焦点。用户可点击结束，右键或 Esc 取消。没有把握确认原控件、超时、需核对的改口、列表、记忆和在线改写均保留在预览中。程序不模拟回车或自动粘贴。

## 个人数据

整句记忆和历史页分别管理。整句确认框同时显示原话、修改稿和适用场景。历史默认关闭，关闭前提示将清除历史。删除与明文导出前确认，读写错误留在当前页。加密记录不可读时停止写入，提供查找文件和恢复账户的提示。个人词典和场景句号偏好保持独立。

## 验收

使用仓库中的 Windows WPF 界面检查保存正常尺寸、150% 渲染、紧凑窗口、缺少设备、长文本和记忆流程的画面。额外在真实系统上核对缩放、键盘焦点、快捷键冲突、不同语言输入法，以及麦克风插拔和多屏焦点切换。
