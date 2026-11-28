# 源程序目录清理记录（2026-11-15）

本次清理覆盖 `D:\Desktop\WordCopus WinUI` 工作区，主源程序仍位于 `outputs/WordZ`。删除 73 个可重建或重复的目标，共 24,915 个文件、10,777,372,388 字节（约 **10.04 GiB**）。产品源码和功能没有改动。

## 清理内容

| 类别 | 目标数 | 大小（MiB） |
| --- | ---: | ---: |
| 当前工程、历史源码快照和验证工具中的 `bin/obj` | 44 | 3,757.82 |
| 临时 MSIX 打包载荷 | 9 | 2,312.93 |
| 临时商店发布目录 | 4 | 1,033.27 |
| 已保留原始 MSIX 的解包副本 | 2 | 518.28 |
| 与保留的 `dist` 完全一致的验证 `publish` 副本 | 10 | 2,593.48 |
| 早期 NuGet HTTP 下载缓存 | 1 | 62.32 |
| 空日志 | 3 | 0 |

10 份验证副本在删除前逐文件比对了相对路径、大小与 SHA256。历史验证摘要中的 `publishDirectory`、包检查结果中的 `payloadDirectory` 是当时的位置；临时副本清理后，这些历史记录不改写，保留副本位置见下方对照清单。

## 保留与整理

- 保留全部产品源码、自动测试、基准工具、词典数据、图片与 ICO、Logo 母版、构建和打包配置。
- 保留历史源码快照中的源码、审查和性能记录；仅清理其编译缓存。
- 保留验证 JSON、TRX、日志和截图，以及未确认重复的程序输出。
- 保留 `dist` 中 20 个历史程序目录和 `artifacts` 中 5 个 MSIX 候选包及商店资料；本次不评定候选包是否适合提交。
- 保留两个 `work/nuget/` 缓存。外层缓存仍提供当前项目所需且用户全局缓存中缺少的依赖。
- 新增工作区根目录说明；源程序 README 补充目录用途与清理说明，`.gitignore` 补充根目录下的 `dist/`、`work/`。

## 核对结果

清理后核对了 1,590 个保留文件的 SHA256，全部与清理前一致；检查了 23 个解决方案和工程输入引用，均存在。`eng/Run.ps1 -PrintPath` 仍解析到现有完整的 `FluentCorpusAnalysis.exe`，其同目录 DLL 和 PRI 均保留。

本次未重新编译、运行应用或重跑功能测试，避免仅为目录清理重新生成缓存。现有便携程序 DLL 的产品版本为 `0.8.0`，当前 `Directory.Build.props` 为 `0.9.0`；两者均保持原状，本次核对不构成新版运行验收。

后续重新构建时使用正常还原流程，不传 `-SkipRestore`。`CollectLicenses.ps1` 需要先由正常还原或构建重新生成 `obj/project.assets.json`。

## 详细清单

- [清理摘要](../verification/maintenance/cleanup-20261115/summary.json)
- [缓存及打包临时文件删除清单](../verification/maintenance/cleanup-20261115/deleted-targets.json)
- [重复验证程序删除清单](../verification/maintenance/cleanup-20261115/deleted-duplicate-targets.json)
- [逐文件校验及保留位置对照](../verification/maintenance/duplicate-publish-audit-20261115.json)
- [保留文件清理前 SHA256](../verification/maintenance/cleanup-20261115/protected-files-before.json)
