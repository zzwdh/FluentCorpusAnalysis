# WordZ 0.3 · 研究工作台重构

这次重构以已有 WinUI 应用为对象，调整任务入口、操作优先级、内容分区和阅读节奏。核心统计与存储口径保持原有实现。

## 截图审查

以下是本轮操作应用取得的截图，均已保存并查看原文件；它们是重构前的证据，不是新版本的效果图。

1. **设置：可用，但信息组织偏弱。** 外观、词表、监控、任务、更新与数据放在同一条长表单；大窗口中内容集中在窄列，标题与表单脱节。屏幕截图只能说明布局，不能证明屏幕阅读器行为。

   [设置页原始截图](<D:/Desktop/WordCopus WinUI/work/uiux-redesign/audit/01-settings.png>)

2. **语料库：操作负担较高。** 两排常驻按钮同时呈现导入、移动、删除、回收站、示例和整理。未选择文本时仍显示批量动作；文件夹、字符数等挤在副标题里，大窗口空间没有形成明确分区。

   [语料库原始截图](<D:/Desktop/WordCopus WinUI/work/uiux-redesign/audit/02-library.png>)

3. **词频结果：数据齐全，阅读与操作层级不足。** 重复参数占据顶部，四种导出直接并排；词条与数字的对齐和分隔不足。导航没有按研究任务分组。

   [词频页原始截图](<D:/Desktop/WordCopus WinUI/work/uiux-redesign/audit/03-frequency.png>)

## 已实现的设计

- **应用框架**：自定义原生标题栏、分组导航、页面类别和语料数量；语料、检索与语境、词汇探索、对比研究形成清晰层级。
- **语料库**：宽屏范围侧栏与结构化文件列表；窄屏切换范围组合框。主操作为导入，低频动作放入新建/更多菜单；选中后出现批量操作栏与分析入口。
- **分析页**：范围与当前任务放进统一参数面板；查询、N值或左右窗口作为主要参数，词形、大小写、停用词与STTR分段收进分析设置。支持 Ctrl+Enter。
- **结果区**：独立结果标题与计数、单个导出菜单、选中后可复制；数值右对齐、交替行、词条强调。频次使用真实数值细条辅助扫读。KWIC 左语境右对齐，命中词居中着色。
- **设置**：外观、分析、监控与任务、数据与更新四个原生标签页；设置行标题左、控件右，窄屏上下排列。默认值即时应用，词表编辑有明确的应用动作。
- **主题与动效**：表面、文字、Plot标记使用动态 ThemeResource；标题栏与正文同步主题。保留系统动画与无障碍偏好。
- **工作连续性**：切换工具时保留参数及近期结果、筛选、排序和分页；语料变化、所选文本变化或停用词内容变化后，相关结果不作为当前结果恢复。

## 实现与验证

Release x64 自包含构建：`../dist/WordZ-0.3.0-final/WordZ.exe`，版本 0.3.0.0。构建记录 `../verification/uiux-final-publish.log`。

核心测试重新执行 **110/110 通过**，结果 `../verification/uiux-core-tests.trx`。

界面内部流程已执行到原文定位，共20个流程节点成功；随后缓存失效断言发现语料变更走另一条刷新入口。已修复该入口、选中文本指纹、停用词指纹及大文本缓存引用，最终构建通过。`../verification/uiux-ui/ui-smoke.json` 保留的是这次发现问题的中途记录，不能解读为完整通过。

用户按下物理 Esc 后停止桌面控制，因此最终版本的截图对比、原生表头拖动、大小窗口和完整键盘路径尚未完成复验。不能据此声称最终视觉和无障碍验收已完成。通知和 Store 的既有验收边界见 `DESKTOP-INTEGRATION.md`。

重构前源文件快照保存在 `D:/Desktop/WordCopus WinUI/work/uiux-redesign/source-before/`。

## 设计依据

原生主次命令与溢出组织参考 [Microsoft CommandBar 指南](https://learn.microsoft.com/en-us/windows/apps/design/controls/command-bar)，导航层级与响应布局参考 [Microsoft NavigationView 指南](https://learn.microsoft.com/en-us/windows/apps/design/controls/navigationview)。本轮按截图证据调整已有产品，没有声称完成WCAG或屏幕阅读器认证。
