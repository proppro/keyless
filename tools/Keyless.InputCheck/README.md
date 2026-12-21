# Keyless InputCheck 0.1.2

Windows x64 独立诊断工具，依赖 .NET Framework 4.8。解压到同一目录，运行 Keyless.InputCheck.exe。无需启动 Keyless、配置 API 或使用管理员权限。

## 测试方法

1. 准备一个空白、可丢弃的草稿框，选择应用和样本。点击「复制样本并开始」会覆盖剪贴板。
2. 在目标框粘贴一次，光标放到整段末尾，按界面提示的快捷键。优先 Ctrl + Alt + F9，被占用时自动尝试另外五组。
3. 保持原窗口和输入框，只修改目标词，使全文与蓝色样本一致。每步将光标移到整段末尾，再按同一快捷键。不要发送。每轮限时 150 秒。
4. 点击「复制本次报告」，保存结果后再开始下一轮。删除草稿。

| 样本 | 要检查的变化 |
| --- | --- |
| 英文纠错 | A[key less]B → A[Keyless]B，末尾偏移应为 12 → 11 |
| 中文专名 | 吉米妮 → Gemini，保留中文引号和前后文 |
| 连续增删 | Key → Keyless → Keyles → Keyless，四步分别检查 |
| 已有前后文 | 只改「这次用」和「开发。」之间的 key less，前面的 Keyless 保持不变 |

## 如何判断

- QQ、微信先选英文纠错。密码属性为 True 时跳过，未知时只检查结构。缺少 TextPattern 时记录 ValuePattern、父级类型和最多六个直属子控件的统计。若提示焦点可能在容器，直接点击样本文字处，重新开始。工具不会改读其他控件。
- Codex、Edge、Chrome 建议再测已有前后文。「文字锚点」表示固定样本两侧标记唯一。「UIA 重定位」表示能用两侧标记重建目标范围。「原范围跟随」单独验证第一次的范围是否仍准确。光标不在末尾不会阻止检查锚点。
- 23 个应用选项仅用于匹配前台进程。Antigravity、VS Code、Cursor 等应在实际聊天框测试。Gemini 网页 / PWA 适用于 Chrome、Edge、Firefox 和 Brave，不检查网址。Gemini 桌面仅匹配 gemini.exe。版本取自进程文件、产品和可用的包信息，可能与界面显示不同。

仅在按快捷键时通过 Windows UI Automation 检查当前焦点。对符合条件的文本框，最多取开头 64 个字符与固定样本核对，勿在私人草稿或敏感页面使用。报告只含诊断信息和固定样本差异。工具不上传、不记录键盘、不保存规则。「模拟复用」仅在内存中演示固定词对替换。

## 构建与验证

在仓库根目录按 global.json 安装 SDK，进入 tools/Keyless.InputCheck 执行 `dotnet restore --locked-mode` 和 `dotnet build -c Release --no-restore -warnaserror`。在 Windows 交互桌面使用 `--self-test` 检查 WPF 控件。[Windows 构建](https://github.com/proppro/keyless/actions/workflows/input-check.yml) 还在临时浏览器配置中检查本地测试页。具体应用和网站需分别实测。
