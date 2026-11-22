# Fluent 动效升级 · 2026-11-15

CorpusAnalysis WinUI 在现有原生界面上统一页面、辅助页、结果与状态的过渡。操作与内容即时生效，动画只影响视觉呈现。

## 设计依据

- [Fluent 2 · Motion](https://fluent2.microsoft.design/motion)：动效服务于变化反馈与层级关系；顶层目的地用快速淡入，运动短促自然，提供关闭动画的方式。
- [Motion in Windows](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion)：优先使用 WinUI 原生控件反馈，并让导航动效表达页面关系。
- [Animations in XAML](https://learn.microsoft.com/en-us/windows/apps/develop/motion/xaml-animation)：内容加载、通知和原生控件各自采用适合的呈现反馈。

下面的时长、距离和缩放是本项目的实现参数，不是微软强制规范。

| 场景 | 视觉变化 | 时长 |
| --- | --- | --- |
| 切换左侧工具 | 整页淡入 | 200 ms |
| 打开设置、术语词典 | 淡入，98.5% → 100% 轻微缩放 | 240 ms |
| 返回保留的工作区 | 淡入，101.5% → 100% | 200 ms |
| 新分析结果、显式翻页、设置页签 | 整块淡入，上移 8 px | 160 ms |
| 更换阅读文档、选择操作条首次出现 | 内容淡入，上移 8 px | 160 ms |
| 消息条首次打开 | 淡入，下移 6 px | 160 ms |

统一缓动采用 cubic-bezier(0.1, 0.9, 0.2, 1)，快速起步、柔和停止。按钮、菜单、开关、展开器继续使用 WinUI 原生模板提供的反馈。

## 行为与维护

- `FluentMotion.cs` 管理 Composition 的 Opacity、Translation、Scale；每个元素最多一个动画，可替换、停止和释放。
- `MainWindow.Motion.cs` 统一接入应用及 Windows 动画偏好，监听消息条开启。`DesktopAnimationsEnabled` 继续同时约束应用开关、Windows 动画、无障碍模式和高对比度。
- 关闭动画会立刻停止当前过渡并恢复透明度、位置和缩放；切换页面、隐藏辅助页、卸载元素会清理相应动画。首次加载前即被移除的内容也会在空闲队列清理。
- 使用视觉层属性，不改变尺寸、Margin、滚动位置、输入焦点或任务进度；不等待动画完成才运行、取消或通告状态。
- 设置与词典保留原工作区实例、输入、结果和选择。返回时呈现原有内容。
- 结果列表每页最多 200 行，关闭行容器逐条入场，只动画完整结果区域。筛选、排序、列宽调整和绘图重绘不触发动效。
- 阅读器只在成功换文档后播放；命中导航、搜索和字号更新保持精确定位。后台完成分析但工作区隐藏时不播放结果过渡。

## 验证

完整入口：`eng/Verify.ps1 -SkipRestore -Promote -SmokeTimeoutSeconds 300 -OutputDirectory ./verification/fluent-motion`。运行时设置 `DOTNET_CLI_TELEMETRY_OPTOUT=1`，避免本机受限环境中的 .NET CLI 遥测注册表初始化失败。

`MainWindow.MotionSmoke.cs` 随完整 UI 回归验证：辅助页快速往返保留工作区、分页单块呈现、连续快速导航、五种过渡完成、非 1 透明度恢复、重复替换、禁用和卸载清理、首次布局前移除、应用动画/无障碍/高对比度及当前系统动画门控。

验证结果与本次可运行目录见下方交付记录。隐藏窗口回归不代表帧率实测；系统动画开关的事件订阅保留，未通过测试强制改变用户的 Windows 设置。此轮不生成或发布 Store 包。

## 交付记录

- 2026-11-15 16:32（北京时间）完整验证通过，x64 Release 发布成功。
- Core 271、Diagnostics 48、Application 51，合计 370 项测试通过，失败与跳过均为 0。
- UI 回归报告 `success=true`：78 条记录中 77 条功能断言成功，包含 7 条本轮动效检查；另外 1 条是通知注册可用性记录，本机返回拒绝访问并使用既有降级路径，不代表验证了原生通知投递。
- 验证摘要：`verification/fluent-motion/20261115-163121-c57d7e35/summary.json`。
- UI 证据：`verification/fluent-motion/20261115-163121-c57d7e35/ui/ui-smoke.json`。
- 新版可运行程序：`dist/CorpusAnalysis-WinUI-verified-20261115-163121-c57d7e35/CorpusAnalysis.WinUI.exe`。`eng/Run.ps1` 会选择此版本。
- 已使用独立示例库打开该版本，观察实际窗口的导航、内容和布局显示；示例数据位于 `work/fluent-motion-visual-final-20261115`。未进行连续帧率采样。
- 本轮编辑前的对应文件保留在 `work/fluent-motion-before-20261115`；现有项目未初始化 Git，因此没有创建提交。
