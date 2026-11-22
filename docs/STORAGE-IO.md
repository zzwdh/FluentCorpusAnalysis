# 语料存储与文件进出

本文说明当前 C# 实现的接口和边界。源码位于 `src/WordZ.Core/Storage` 与 `src/WordZ.Core/IO`，不依赖 Node 或旧 Electron 用户目录。

## 语料库

`CorpusRepository(databasePath)` 接收调用方选定的数据库绝对路径。`InitializeAsync` 创建或校验库；当前 schema 为 1，使用独立的 WordZ `application_id` 标识。无法识别的数据库和较新版本不会按空库初始化。

正文只保存一份。文件夹保存单一归属关系，可建立父子层级；语料集通过多对多关联表选取文本，同一文本加入多个集合不会复制正文。文本信息包括名称、来源路径、文件夹、导入时间、UTF-16 字符数和 UTF-8 字节数。来源路径仅作为记录保存，导入器不改动或移动原文件。

| 接口 | 行为 |
| --- | --- |
| `ListDocumentsAsync(folderId, setId, cancellationToken)` | 列出未删除文本信息；`folderId=null` 为全部，`0` 为未分类，正数为指定文件夹；`setId` 可叠加筛选。库接口不自动展开子文件夹。 |
| `LoadDocumentAsync(id, cancellationToken)` | 加载一篇正文；不存在返回 `null`。回收站文本仍可读取，`DeletedAt` 标识其状态。 |
| `ImportDocumentAsync(name, text, sourcePath, folderId, cancellationToken)` | 事务写入正文及信息，返回 `CorpusDocumentInfo`。导入同一文件两次会生成两篇记录。 |
| `ListFoldersAsync` / `CreateFolderAsync` / `RenameFolderAsync` | 列出、建立和重命名文件夹；建立时可指定父文件夹。 |
| `ListSetsAsync` / `CreateSetAsync` / `RenameSetAsync` | 管理命名语料集；集合计数不包含回收站文本。 |
| `ListSetMembershipAsync` / `SetDocumentMembershipAsync` | 查询或增删文本与语料集的关联。 |
| `MoveDocumentAsync` | 更改文件夹归属；`null` 或 `0` 表示未分类。 |
| `DeleteDocumentAsync` | 软删除，保留正文和语料集关联。 |
| `ListDeletedDocumentsAsync` / `RestoreDocumentAsync` | 查看回收站并恢复；恢复后原集合关联仍有效。 |

仓库按实例串行执行数据库操作，在工作线程上处理 SQLite 调用；连接不使用池，启用外键检查、WAL 和完整同步。单次操作的串行化不等于整批导入和恢复之间的操作隔离，界面层需要协调这类长流程。

## 备份与恢复

`BackupAsync(destinationPath)` 使用 SQLite backup API 生成一致快照，包含已经提交但仍处于 WAL 的内容。先写同目录临时文件，校验应用标记、版本、schema、`quick_check` 和外键关联，再替换目标备份；失败或取消时清理临时文件。目标不得等于当前库，存在 WAL/SHM 的活动目标也会拒绝覆盖。

`RestoreAsync(sourcePath)` 在改变当前库之前校验备份，并把当前库保留为同目录的 `library.before-restore-<时间>-<随机ID>.db`。随后使用 SQLite backup API 恢复当前数据库，避免直接替换主文件而混入旧 WAL。正常返回值是恢复前快照的路径。恢复失败时尝试从该快照回滚；快照保留供再次恢复。如果自动回滚也失败，异常会同时报告失败原因和快照位置。

备份包含数据库内的正文、文件夹、语料集和回收站，不包含来源文件、应用界面设置或系统凭据。恢复是整库替换，不合并两个语料库，也不读取旧 Electron 或 Mac 数据格式。

## TXT、DOCX 与 PDF

`CorpusFileImporter.ReadAsync(path, cancellationToken)` 返回 `ImportedText(Name, Text, SourcePath, EncodingName)`。也可使用 `ReadAsync(path, encodingName, cancellationToken)` 为 TXT 显式指定编码。

- TXT 优先识别 Unicode BOM，支持 UTF-8、UTF-16 和 UTF-32；无 BOM 时检查 UTF-16 零字节分布及严格 UTF-8 解码，必要时尝试 GB18030。`big5` 等编码可通过显式参数读取。无 BOM 的旧编码并不能可靠地完全自动区分，显式编码入口目前是核心 API，界面是否提供选择器以应用页面实现为准。
- DOCX 读取 `word/document.xml` 的正文文字，保留段落换行、制表符和手动换行。表格中的正文可读取；页眉页脚、脚注、文本框与其他独立 XML 部件没有完整抽取流程。XML 禁止 DTD 和外部实体解析。
- PDF 使用 PdfPig 0.1.16 的 `ContentOrderTextExtractor` 读取文本，分页间插入换页分隔。它不执行 OCR，也不恢复原 PDF 的版式坐标。扫描件、加密或复杂排版文件可能失败或出现提取顺序差异；定位针对提取后的正文。

单文件及提取后 UTF-8 正文上限为 200 MiB，XML 解压大小另有保护。这个输入保护不代表 200 MiB 的所有分析路径都已完成性能验收。空正文、零字节及明显二进制控制字符会产生导入错误。200 MB 单次分析的合计范围由调用方根据 `Utf8ByteCount` 检查。

## 表格导出

`TabularExporter.ExportCsvAsync` 与 `ExportXlsxAsync` 接收目标路径、列名列表和 `IEnumerable<IReadOnlyList<object?>>` 行。调用方应提供导出开始时的结果快照，保留数字类型，不要先按页面显示精度转成字符串。

- CSV 使用带 BOM 的 UTF-8，按 CSV 规则转义逗号、引号和换行。可能被 Excel 识别为公式的文本添加单引号保护；真正的负数仍输出为数字。
- XLSX 使用标准 Open XML ZIP 包，数字写入数值单元格，文本写入显式字符串单元格，不产生公式节点。保留数字的往返字符串表示；Excel 自身的数值精度上限仍适用。`NaN`、正负无穷及 `null` 导出为空单元格。
- XLSX 固定首行并添加自动筛选。超过单元格 32,767 字符、16,384 列或 1,048,576 行时明确失败，不静默截断。
- 两种格式都先写同目录临时文件。取消、行列不匹配或写入失败不会覆盖已有目标文件。

Plot 不提供导出入口。

## 元数据 CSV 与注释

元数据导出使用 `MetadataCsvExporter.ExportAsync`，在原有 DocumentId、DocumentName、Field、Value 后增加 `CorpusAnalysisMetadataFormat` 列，当前标记为 `formula-safe-v1`。带公式风险或原本以单引号开头的文本采用可逆单引号转义。导入只对有此标记的规范编码反向解码，保证反复导入导出不累积单引号。没有标记的外部或旧版 CSV 保持字面内容；未知版本、重复标记列或不规范编码会拒绝整批写入。旧版文件已经丢失的转义来源无法自动推断。

通用 CSV/TSV 读取器从第一条有效记录判断分隔符，跳过空行和明确注释。未加引号的单独 `#` 或以 `#` 加空白开头的行是注释；`#hashtag` 是数据。实际文件名或字段以 `# ` 开头时须按 CSV 规则加引号，本软件的元数据导出会自动处理。引号内的多行内容和 `#` 均保留。

动态子语料计数直接执行与成员查询共用条件的 SQL `COUNT(*)`，不加载或排序全部文档。按 ID 读取子语料仅加载指定条目；数值范围通过现有元数据索引生成成员 ID，避免逐文档重复扫描范围。

## 验证范围

`tests/WordZ.Core.Tests/StorageIoTests.cs` 把独立 smoke 中的存储和导入导出场景转为 xUnit 测试，涵盖多集合、回收站、备份/恢复保护、编码、DOCX/PDF、数值类型、公式安全和取消保护。测试只清理自己创建的 GUID 临时目录，删除前校验绝对路径位于测试专用父目录内。

这些测试用于本地实现验证，不代表 MSIX 已完成安装验收、商店审核或发布。
