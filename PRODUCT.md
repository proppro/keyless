# 无键 · Keyless

<!-- impeccable:product-schema 1 -->

## Platform

v0.3.1 面向 Windows x64，提供使用共享运行时的 Mini 和自带运行时的 Portable。

## Stack

C#、.NET 10 和 WPF。通过 WebSocket 调用阿里云百炼北京地域的千问 Message 3.1 语音转写。两个包均无需下载模型。

## Users

在聊天、笔记和文档中用中文或中英混合语音输入，希望保留自己常用词语写法的人。

## Product Purpose

按住右 Ctrl 说话，松开后将千问最终转写送到原输入框。中间结果只用于显示。个人词典在本机处理专有名词。

## Operating Context

首次填写 API Key 和业务空间 ID。连接后关闭窗口收至托盘。外部听写不抢焦点，主窗口试说供预览和复制。录音或识别过程中可以取消。

## Capabilities and Constraints

音频实时发往千问，需联网和用户自己的百炼额度。连接时不录音，验证通过后由当前 Windows 账户加密保存凭据。个人词典保存在本机。应用不保留音频文件和听写历史。默认由语音模型处理口语停顿与重复，不再发送草稿调用其他文字服务。

## Product Principles

- 只提供千问听写。模型参数和麦克风使用默认配置。
- 不模拟发送。原控件不明确或失去焦点时停止自动输入。
- 在录音前告知数据去向和计费，收音期间显示状态。
- 通过 Windows 实测验证输入体验，分别标明模拟和真实设备结果。
