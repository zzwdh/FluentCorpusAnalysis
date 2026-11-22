# 应用 Logo

当前软件名称为 **FluentCorpusAnalysis**。本次更名继续使用现有 Logo 母版与资源路径。

2026-11-04 采用蓝色折叠带「W」作为新 Logo，保留原有蓝色与字母识别特征。`LogoMaster.png` 是用户确认的透明底原图，尺寸为 1254 × 1254。

执行 `./eng/GenerateAssets.ps1` 可从这份母版重新生成 `src/WordZ.App/Assets` 中的全部 Logo 资源：

- `Logo44/50/150/256.png`：现有应用与 MSIX 使用的基础资源。
- 125%、150%、200%、400% PNG：高分屏资源。
- 16–256 像素的默认、浅色与深色透明图标，以及包含 10 个尺寸的 `WordZ.ico`：窗口、EXE、任务栏及通知注册使用的资源。

生成过程只缩放原图并转换封装格式，保留透明背景和图形比例。窗口图标、通知注册、EXE 嵌入图标及 MSIX 清单继续使用既有资源路径。历史发布目录和旧安装包不回写；新构建采用新版 Logo。

尺寸与资源命名参考 [Microsoft 应用图标规范](https://learn.microsoft.com/en-us/windows/apps/design/iconography/app-icon-construction)。

2026-11-04 已完成验证并生成新便携程序：`dist/CorpusAnalysis-WinUI-verified-20261104-111528-d0acb8eb/CorpusAnalysis.WinUI.exe`，版本保持 0.7.0。315 项现有测试全部通过，界面自动检查通过；61 张 PNG 和 ICO 均已复制到发布目录，逐文件哈希与源资源一致，EXE 内嵌图标与新 Logo 的 32 像素资源逐像素一致。验证摘要见 `verification/architecture/20261104-111528-d0acb8eb/summary.json`，图标核对与深浅背景预览见 `verification/logo-2026-11-04/`。本次未重建或安装 MSIX，也未上传商店。
