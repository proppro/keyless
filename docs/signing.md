# Windows 发行签名

版本标签会自动触发签名、打包、上传和下载回验。缺少签名配置时工作流失败，不能把仅源码版本标为已交付。

补传当前版本时，在 main 上运行 Release Windows Portable。需为该仓库的 main 分支另行配置受信任的 OIDC 发布身份并保护分支。工作流会检查当前版本的程序源码与对应标签一致，保留原标签并给已有发行版补包。已有同名文件时只做比对，不会覆盖。完成下载回验后才更新发行说明。

`./scripts/Publish.ps1 -VerifyOnly` 用于本地与 CI 测试，不输出发行包。测试运行使用独立临时目录与模拟语音。

## 本地签名

在 Windows 当前用户的个人证书存储中配置具有私钥的受信任代码签名证书，并准备好 Windows SDK 中的 SignTool。使用证书提供方的 RFC 3161 时间戳服务。请勿将私钥或密码放进仓库。

```powershell
./scripts/Publish.ps1 -SigningThumbprint $thumbprint -TimestampUrl $timestampUrl
```

## GitHub 发行

标签工作流通过 [Microsoft Artifact Signing](https://github.com/Azure/artifact-signing-action) 签名。需要完成组织或个人身份验证并建立公开信任证书配置文件。为发布身份配置仅信任本仓库发布标签的 OIDC 联合身份凭据，授予目标证书配置文件的签名权限。配置仓库 Actions 变量如下。

| 变量 | 内容 |
| --- | --- |
| AZURE_CLIENT_ID、AZURE_TENANT_ID、AZURE_SUBSCRIPTION_ID | Azure 登录标识 |
| KEYLESS_SIGNING_ENDPOINT | 签名服务区域端点 |
| KEYLESS_SIGNING_ACCOUNT | 签名账户名 |
| KEYLESS_SIGNING_PROFILE | 公开信任证书配置文件名 |
| KEYLESS_PUBLISHER_SUBJECT | 签名证书的完整 Subject，按 Windows SignerCertificate.Subject 的格式填写 |

签名前只在临时目录生成待签文件。打包前检查运行文件的 Authenticode 状态、签名身份与时间戳，压缩后比对签名文件的哈希。缺少有效签名时不得上传或发布 ZIP。

[Microsoft 的 SmartScreen 说明](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)指出，新签名程序仍可能遇到下载信誉提醒。若要求消除这类提醒，应采用由 Microsoft Store 签名和安装的分发方式。
