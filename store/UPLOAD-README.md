# FluentCorpusAnalysis · Store 提交说明

## 当前候选版本 26.11.28

本次 x64 候选包名为 `FluentCorpusAnalysis_26.11.28.0_x64.msix`，包含自包含桌面应用和 Rust 分析引擎。包身份及 MakeAppx 的检查结果见同目录 `package-verification.json`。商店更新说明使用同目录中文版与英文版 `release-notes` 文件。

## 历史记录

2026-11-15 起软件名称改为 FluentCorpusAnalysis。新构建使用 `FluentCorpusAnalysis.exe`，新包文件名为 `FluentCorpusAnalysis_<四段版本>_x64.msix`。Store 包身份保持不变；商店产品页名称需在 Partner Center 中同步。

以下保留 0.8.0 历史候选包的构建与验证记录，不代表改名后的新包已生成或通过商店验收。

历史候选包：`CorpusAnalysis-WinUI_0.8.0.0_x64.msix`（106.76 MiB）。输出目录为 `artifacts/store/0.8.0`，旧版 `artifacts/store/0.7.0` 保留。

- 应用版本：0.8.0；MSIX 版本：0.8.0.0。
- 架构：x64；最低系统：Windows 11（10.0.22000.0）。
- Package Name：`zzwdh.CorpusAnalysisWinUI`。
- Publisher：`CN=B07EB5A4-EC7F-428F-8829-9FB109CE5A74`。
- PublisherDisplayName：`zzwdh`。
- 内置简体中文与 English，专业术语保持英文。

包身份沿用 `packaging/store-identity.json` 中的现有产品标识。版本从 `Directory.Build.props` 读取，并补成四段。此包采用 .NET 与 Windows App SDK 自包含部署，包含 Win2D、运行依赖及许可证；保留现有文件打开、网络访问、通知与完整信任声明。

## 本次更新

0.8.0 完成本轮选定的阅读与图表优化 1–7：三主题配色、阅读字号与密度、选中和命中状态、图表辨识、尺度与位置提示、集中样式设置、分析操作整理与偏好保存。完整功能入口和使用说明见 `docs/READING-CHARTS-2026-11-04.md`；发布记录见 `docs/RELEASE-0.8.0.md`。既有 SVG、CSV、Excel 导出继续保留，本轮未加入导出编辑工作台。

## 验证与签名边界

包的实际构建信息以同目录 `package-verification.json` 为准，文件校验值以本轮生成的 `SHA256SUMS.txt` 为准。完整应用验证、包内容与解包回归应使用本轮报告，不能引用 0.7.0 的通过数或验收结果。MakeAppx 语义校验、静态内容检查和解包程序运行均不等同于 Store 安装升级验收。

本次已通过 325/325 自动测试、60 项 WinUI 功能检查（另 1 项通知注册兼容回退）；包的 637 个载荷文件、4567 个 SHA-256 数据块和静态依赖检查通过，MSIX 解包程序再次通过相同功能回归。证据位于 `verification/release-0.8.0/20261105-100159-7d1a6fee` 与 `verification/msix-0.8.0`。

本地 MSIX 为未签名的 Store 提交候选包，未附本机测试证书或第三方 CA 签名；不能作为已签名的旁加载包直接安装。本次不执行 Store 上传或发布，也不表示 Microsoft Store 已接受该版本。干净设备安装、商店升级、真实通知点击、Narrator、多显示器与 WACK 等项目需相应环境另行验收。

## 重新构建与提交

先完整验证，再把同一次验证的发布目录交给打包脚本，避免误用同版本号的旧程序：

```powershell
$verified = ./eng/Verify.ps1 -SkipRestore -Promote
./eng/BuildStoreMsix.ps1 -SkipPublish -PublishDirectory $verified.PublishDirectory -OutputDirectory ./artifacts/store/0.8.0
```

在 Partner Center 对应产品的“程序包”页上传本轮 MSIX。中文介绍使用 `description.zh-CN.txt`，英文介绍使用 `description.en-US.txt`，两个 `release-notes` 文件用于对应语言的本次更新说明。上传与发布由用户另行执行。
