---
version: 1
slug: "src-keyless-app-mainwindow-xaml"
primary_target: "src/Keyless.App/MainWindow.xaml"
related_targets: ["src/Keyless.App/OverlayWindow.xaml","src/Keyless.App/SettingsWindow.xaml"]
---

# 无键主窗口与录音浮条

## Direction contract

THESIS  在熟悉的输入框完成听写。主窗口是一处可以试说、检查和复制文字的安静工作区。

OWN-WORLD  借中文词典的蓝墨、冷白纸面和蓝色索引标志。中文使用微软雅黑，数字使用等宽字形。字标的三笔与圆点组成收音波形，录音时按真实音量起伏。整块浅蓝色托住操作区，深蓝留给主按钮与焦点。

STORY  看见离线状态和快捷键，试说一段，核对自己的写法，关闭到托盘。用快捷键时只出现不抢焦点的低矮浮条。需要修正词语时再打开词典。

FIRST VIEWPORT  紧凑单列。上方靠左是无键标志，右侧为词典、设置和窗口操作。白色书写面显示快捷键提示或可选文字。底部是三种成稿风格与主要听写按钮。收音中显示波形、计时、结束和取消。默认无历史，也不填假文字。

FORM  第六项，蓝白中文词典。seed:bde7a8997506738b。按 Windows 桌面工具的操作习惯实现。

FINISH  unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance
