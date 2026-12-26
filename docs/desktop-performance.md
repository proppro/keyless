# Keyless Windows 桌面性能验收

> 适用项目为 `src/Keyless.Cloud`。旧版本地推理实验仍保留在 [performance.md](performance.md)。

## 在独立目录复测

使用 Windows x64、PowerShell 7 和仓库指定的 .NET SDK。先关闭高负载程序，保持相同电源模式、分辨率和 DPI。所有命令在仓库根目录执行。输出目录必须是新路径。

```powershell
./scripts/Publish.ps1 -VerifyOnly
./scripts/Measure-Desktop.ps1 -OutputPath ./artifacts/desktop-one -Runs 11 -Screens -StressCycles 500
```

脚本以 Release 模式构建 [CloudProbe](../tools/Keyless.CloudProbe/Program.cs)，使用临时配置、模拟录音和模拟语音服务。不安装系统快捷键，不访问真实账号，不向其他程序发送输入。设置 `KEYLESS_PROBE_1X=1` 后按 1 倍运行，退出时还原环境变量。测试窗口在屏幕外渲染。界面检查与压力测试的耗时都不计入基准。

- `metrics/results.jsonl` 逐进程记录计时、内存、句柄与 CPU 时间。`iteration=0` 为预热。
- `summary.csv` 给出样本数、中位数、P95、最小值和最大值。百分位用相邻秩线性插值。
- `screens/` 与 `ui.log` 保存桌面截图和交互结果。图中的账号、用量、文字和活动记录为夹具。
- `stress.log` 记录异常注入、保留内存、系统资源与窗口释放结果。

## 交替运行两个版本

在两份独立的源码目录生成各自的 Release 探针和 Windows 便携包，解压到不同目录。参考版探针需要支持 `--metric-child`，应使用该版本控件名称编译。当前仓库的测试报告附件提供了基于 `6777c90` 的参考探针源文件，把它们复制到基线副本的 `tools/Keyless.CloudProbe/` 后再构建。不要替换产品源码。运行前确认两个便携包都支持 `--self-test`。

```powershell
$probe = './tools/Keyless.CloudProbe/bin/Release/net10.0-windows/win-x64/Keyless.CloudProbe.exe'
./scripts/Measure-Desktop.ps1 -OutputPath ./artifacts/desktop-pair -Runs 20 `
    -Package ../candidate-unpacked/Keyless.exe `
    -ReferenceProbe (Join-Path ../baseline $probe) `
    -ReferencePackage ../control-unpacked/Keyless.exe
```

[调度器](../tools/Keyless.CloudProbe/Performance.cs) 对每一轮、每个配置交替更换先跑的版本。比较 `pair/control/metrics` 和 `pair/optimized/metrics`。每份配置都会预热一个完整进程，之后每个进程只计入一次。保留所有正式样本。不要把系统文件缓存清空前后的结果混用。

| 指标 | 口径 |
| --- | --- |
| empty / full | 空配置，或 200 条词典规则和 365 天统计数据 |
| renderMs | 父进程启动子进程前到 WPF ContentRendered，检查编辑器可见且可用。含进程启动，不含托盘、全局快捷键、真实麦克风及网络 |
| portableSelfTestMs | 单文件便携包创建隐藏窗口句柄并退出的总时长，单列于 empty 组。该自检不会显示首页 |
| start / used | 首屏后等 1 秒，或完整交互结束后等 300 毫秒。两者均不主动回收 |
| PrivateMiB / WorkingMiB | 进程私有提交量和工作集，分别包含不同类型的内存 |
| retainedMiB | 显式回收后存活的托管堆大小 |
| cycleFirst / cycleWarm | 统计、个人、输入设置、资料、模型、词典、筛选、清空、记忆、主页共 10 步。每步更新布局并让调度器到 ApplicationIdle，不等待视觉动画结束。首次单列，后 8 轮先按进程取中位数，再跨进程汇总 |
| cycleMiBWarm | 每轮新增托管分配量，不能等同于进程内存 |
| formatMs | 200 条规则、5 个样例，预热 250 次后处理 2,000 次。仅测本地整理 |

## 回归范围

[压力检查](../tools/Keyless.CloudProbe/Stress.cs) 包括列表复用、跨账号隔离、日期坐标和键盘、配置损坏、设备异常恢复、下载中断及回滚、模拟听写取消和迟到回调。每批主动回收检查托管堆趋势，再通过弱引用检查关闭窗口。压力检查与正常内存采样分开。

> 正式验收要另存两份原始 JSONL、构建日志、截图和设备环境。云端延迟、真实按键到首字、语音准确率、系统冷开机和长期运行稳定性需要单独的实验。
