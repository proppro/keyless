# Windows 打包与签名

## Microsoft Store 渠道

若需要避免 SmartScreen 下载信誉提示，请使用 [Microsoft Store 分发的 MSIX](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)。该渠道与 GitHub 签名 ZIP 独立，不能用商店提交文件替代便携包。

使用 Windows、PowerShell 7.4 或更新版本、项目指定的 .NET SDK 和 Windows SDK 的 MakeAppx.exe。以下命令只验证包结构并清除临时文件。

```powershell
./scripts/New-StoreSubmission.ps1 -CheckOnly -MakeAppx $sdkPath
```

在 [Partner Center](https://partner.microsoft.com/dashboard) 完成开发者注册和应用名称预留后，从产品标识页获取 Identity Name、Publisher 和 PublisherDisplayName。生成的 .msixupload 仅交给 Partner Center，不能直接安装或发布给用户。

```powershell
./scripts/New-StoreSubmission.ps1 -IdentityName $name -Publisher $publisher -PublisherDisplayName $displayName -MakeAppx $sdkPath
```

提交前按[商店检查清单](https://learn.microsoft.com/en-us/windows/apps/publish/store-readiness-checklist)准备隐私政策、麦克风与云端处理说明，以及 WPF 桌面进程使用 runFullTrust 的理由。先通过商店测试分发验证麦克风、全局快捷键、跨应用插入、配置迁移和更新。SDK 打包成功不代表已获商店批准。

## GitHub 便携包

默认发布未签名的 Windows x64 便携 ZIP。Windows SmartScreen 可能在首次启动时显示提示。发行页提供 ZIP 的 SHA-256，方便核对下载内容。

1. 更新 `Directory.Build.props` 版本、使用说明和 `docs/releases/v版本号.md`，提交并推送到 main。
2. 推送同版本的 `v` 标签。Release Windows Portable 会运行测试，构建自包含程序，核对未签名状态，启动自检并验证 ZIP 中每个文件。
3. 工作流上传便携 ZIP，重新下载并逐字节比对，通过后才公开发布。已有同名附件时只核对，不覆盖。
4. 发布后更新中英文 README 的版本和下载链接。补传时可从 main 手动运行 Release Windows Portable，程序源码必须与标签一致。

本地运行 `./scripts/Publish.ps1` 或 `./scripts/Publish.ps1 -Unsigned` 打包。仅测试使用 `./scripts/Publish.ps1 -VerifyOnly`。常规测试使用临时配置与模拟语音。

## 本地签名

在 Windows 当前用户的个人证书存储中配置具有私钥的受信任代码签名证书，并准备好 Windows SDK 中的 SignTool。使用证书提供方的 RFC 3161 时间戳服务。请勿将私钥或密码放进仓库。

```powershell
./scripts/Publish.ps1 -SigningThumbprint $thumbprint -TimestampUrl $timestampUrl
```

## 可选的 GitHub 签名

仅在明确需要签名时，从 main 手动运行 Release Windows Portable 并勾选 Microsoft Artifact Signing。该模式通过 [Microsoft Artifact Signing](https://github.com/Azure/artifact-signing-action) 签名。需要完成组织或个人身份验证并建立公开信任证书配置文件。为发布身份配置仅信任本仓库发布标签的 OIDC 联合身份凭据，授予目标证书配置文件的签名权限。配置仓库 Actions 变量如下。

| 变量 | 内容 |
| --- | --- |
| AZURE_CLIENT_ID、AZURE_TENANT_ID、AZURE_SUBSCRIPTION_ID | Azure 登录标识 |
| KEYLESS_SIGNING_ENDPOINT | 签名服务区域端点 |
| KEYLESS_SIGNING_ACCOUNT | 签名账户名 |
| KEYLESS_SIGNING_PROFILE | 公开信任证书配置文件名 |
| KEYLESS_PUBLISHER_SUBJECT | 签名证书的完整 Subject，按 Windows SignerCertificate.Subject 的格式填写 |

签名前只在临时目录生成待签文件。打包前检查运行文件的 Authenticode 状态、签名身份与时间戳，压缩后比对签名文件的哈希。选择签名模式后，验证失败会终止发布，不会自动改发未签名包。

[Microsoft 的 SmartScreen 说明](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)指出，新签名程序仍可能遇到下载信誉提醒。若要求消除这类提醒，应采用由 Microsoft Store 签名和安装的分发方式。
