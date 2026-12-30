# 技术方案与单 EXE 发布

## 1. 设计原则

本项目是单机离线小工具。采用一个 WPF 应用工程、少量职责清晰的代码目录和 SQLite 本地数据，不建设服务端、微服务、插件框架或复杂依赖注入体系。

## 2. 技术基线

| 项目 | 选择 |
|---|---|
| OS | Windows 10 x64 |
| 语言 | C# |
| UI | WPF |
| Framework | .NET Framework 4.8 |
| 平台目标 | x64 |
| 数据库 | SQLite |
| Excel | ClosedXML，读取、导入、导出和生成 XLSX |
| PDF | PDFsharp 6.2.4（MIT），已通过 Stage 0 自检验证中文、斜向水印、页码/总页数与 SHA-256 |
| 哈希 | .NET SHA-256 |
| 密码 | PBKDF2-HMAC-SHA256 |
| 发布 | 便携式单 EXE 优先 |

不要为追求“单文件”而更换既定运行时或引入复杂打包技术。先验证，再决定。

## 3. 单 EXE 的真实边界

.NET Framework 4.8 不是自包含运行时。目标电脑必须已经安装/启用 .NET Framework 4.8；不能把它描述为运行时也被完整打包进 EXE。

发布目标：
- WPF 主程序是一个 EXE。
- 托管依赖尽可能合并/嵌入。
- SQLite 原生 x64 组件优先作为资源随 EXE 携带，在启动时释放到受控临时目录并加载；必须验证加载路径、权限、重复启动和升级情形。
- 如果原生依赖无法可靠内嵌，允许发布目录保留一个必要 DLL，但不得要求用户安装或手动配置。
- 不要求管理员权限，不写注册表作为运行前提。
- 不从网络下载依赖。
- 目标机缺少 .NET Framework 4.8 时，清楚提示并退出；不要尝试联网安装。

“一个 EXE”是优先发布目标，不应以牺牲可靠性为代价。验收时记录最终文件清单和实际运行依赖。

## 4. 建议工程布局

保持一个解决方案、一个主要 WPF 项目：

```text
FieldCommissioningLog/
├─ FieldCommissioningLog.sln
├─ src/
│  └─ FieldCommissioningLog/
│     ├─ App.xaml
│     ├─ MainWindow.xaml
│     ├─ Views/
│     ├─ ViewModels/
│     ├─ Models/
│     ├─ Services/
│     ├─ Data/
│     ├─ Helpers/
│     └─ Resources/
├─ tests/
├─ docs/
└─ publish/
```

如果后续确有编译或测试隔离需要，可增加测试项目；不应预先拆成大量 class library。

## 5. 本地数据布局

```text
FieldCommissioningLog/
├─ FieldCommissioningLog.exe
└─ FieldLog_Data/
   ├─ fieldlog.db
   ├─ Attachments/
   ├─ Reports/
   ├─ Backups/
   └─ Logs/
```

默认优先使用 EXE 同级数据目录。若目录不可写，提示用户选择可写目录，并将所选位置保存为用户级配置。绝不把用户数据写进 EXE、安装目录中的只读资源或临时目录。

替换/升级 EXE 不得删除、初始化覆盖或迁移丢失 FieldLog_Data。数据库迁移必须可回滚或先备份。

## 6. SQLite 注意事项

- 使用稳定、兼容 .NET Framework 4.8 的 SQLite ADO.NET 提供程序。
- 若采用 System.Data.SQLite，必须验证 x64 的 SQLite.Interop.dll 发布和加载方式。
- 每个连接打开后执行 `PRAGMA foreign_keys=ON;`。
- 采用参数化 SQL。
- 业务状态变更、业务事件和 audit_events 必须在同一数据库事务提交。
- WAL 可在 PoC 后启用；设计正常关闭、备份、恢复和异常断电测试。
- 备份使用 SQLite 受支持的备份方式或在正确处理 WAL 的前提下执行，不能只盲目复制主 db 文件。
- 时间存 UTC，同时保存本地偏移/时区信息；界面显示现场本地时间。
- 不使用跨电脑事件链或多机序号合并机制。

## 7. 密码和会话

.NET Framework 4.8 的 Rfc2898DeriveBytes 不要使用默认构造函数。显式采用 PBKDF2-HMAC-SHA256，独立随机盐，保存算法参数、盐和派生结果；参数应可升级。

空闲检测使用 Win32 GetLastInputInfo。TickCount 差值使用无符号回绕安全算法：
`unchecked((uint)Environment.TickCount - lastInput.dwTime)`。
监听系统电源状态变化，休眠唤醒时重新计算会话超时。锁屏不等于结束任务；草稿按 user_id 隔离。

## 8. Excel

使用 ClosedXML 读取、导入、导出和生成 `.xlsx`。导入先解析为内存中的预览模型，完成字段校验、重复编号和差异比较；用户确认后再开启数据库事务提交。导出用于当前清单/模板复用和执行明细统计，不替代正式归档 PDF。不得在解析阶段直接修改当前任务。

模板规范见《Excel模板与导入规则.md》。

## 9. PDF 依赖选择 PoC

不要未经验证就锁定 PDF NuGet 包。先建立最小验证程序，证明：
1. 中文表格可正确输出。
2. 能在运行时从目标 Windows 系统字体目录读取微软雅黑（msyh.ttc），或使用许可证允许随包分发的开源中文字体。
3. 中文斜向水印正确。
4. 页眉、页脚和总页数正确。
5. 多页表格分页正确。
6. PDF 导出后能计算 SHA-256。
7. 在干净的 Windows 10 x64 环境离线运行。

**中文字体版权要求：** 微软雅黑（msyh.ttc）受 Windows 版权保护，严禁将该字体复制进发布包、安装目录、仓库或随程序分发；仅允许运行时读取目标电脑的 `C:\Windows\Fonts\`。若需要随包分发中文字体，必须选择许可证允许再分发的开源字体，例如 Noto Sans SC / 思源黑体，并保留对应许可证文件。

检查 PDF 库和字体的许可证。不要把 iTextSharp 5 简单标注为 LGPL；其许可通常涉及 AGPL 或商业授权，必须按实际版本核实。优先选择许可证清晰、兼容目标框架的方案。

## 10. Excel 条目身份与版本替换

Excel 不要求人工填写数据库主键。人工只维护业务可读的“检查编号”（例如 SW-001）；检查编号可留空，软件在导入预览阶段按行序生成临时编号供用户确认。

- 数据库每条任务检查项使用系统自动生成的 UUID 作为主键 `task_item_id`。
- 不对 `(task_id, 检查编号)` 设置唯一约束；检查编号是业务识别字段，不是数据库记录身份。
- 执行记录和状态事件必须关联 `task_item_id`，不能只关联检查编号。
- 执行“替换清单”时，旧清单条目保留并标记 `is_active=0`；新 Excel 中即使出现相同检查编号，也插入新的 UUID 记录并标记 `is_active=1`。
- 新旧 UUID 各自关联对应执行历史，确保相同编号的不同清单版本不会发生历史串联或覆盖。
- 手动新增条目默认不随 Excel 替换撤销。

## 11. 系统时间回拨检测

数据库事件时间统一保存 UTC，并保留本地偏移/时区信息。启动时以及写入关键事件前，读取数据库最近一条事件的 UTC 时间，与当前 UTC 时间比较。

- 若当前 UTC 早于最近事件 UTC，判定为检测到系统时间倒退。
- 不强制阻断登录、检查、更新或问题记录等现场操作。
- 对检测到异常的关键事件写入明确的时间异常标记；后续导出完整任务 PDF 时，对相关事件和时间异常情况显示“时间异常”。
- 时间回拨检测用于提示和追溯，不是可信授时、防篡改或身份认证机制。
- 比较和事件写入应在一致的时间读取策略下执行，避免同一操作内时间状态不一致。

## 12. 可靠性和错误处理

- 先写入临时文件，完成后再原子替换正式输出（适用时）。
- 附件复制失败不能留下看似成功的业务记录。
- PDF 失败不能标记导出成功。
- 数据库事务失败必须回滚。
- 启动时检测数据目录、数据库和原生依赖。
- 日志不得记录密码或敏感凭证。
- 提供清晰错误信息和可恢复操作，不静默吞异常。

## 13. V1.0 落地记录（实际实现，2026-12-30）

| 项 | 落地结果 |
|---|---|
| 工程 | 单一解决方案 `FieldCommissioningLog.sln`：`src/FieldCommissioningLog`（WPF 主程序，Views/ViewModels/Models/Services/Data/Helpers/Resources/Diagnostics）+ `tests/FieldCommissioningLog.Tests`（控制台测试，29 项） |
| SQLite | `System.Data.SQLite.Core` 1.0.119；每连接 `PRAGMA foreign_keys = ON;`；PoC 通过后启用 WAL；schema 版本用 `PRAGMA user_version` 管理迁移（`Data/Schema.cs`）；业务写入与 `audit_events` 同事务提交 |
| Excel | `ClosedXML` 0.102.3（MIT）；导入在内存预览阶段完成校验/差异/重复/移除项判断，确认后单事务提交；两类 XLSX 导出（清单模板、执行明细） |
| PDF | 选定 `PDFsharp` 6.2.4（MIT）；`Services/Reporting/SystemFontResolver.cs` 在运行时读取目标机 `C:\Windows\Fonts\`（优先 `msyh.ttc`/`msyhbd.ttc`，其次 `simhei.ttf`/`simsun.ttc`），并直接解析 TTC 字体面；不随包分发任何字体文件 |
| 单 EXE | `Costura.Fody` 6.0.0（MIT，构建期）合并托管依赖，x64 `SQLite.Interop.dll` 以 `costura_win_x64.SQLite.Interop.dll` 资源内嵌；`publish/FieldCommissioningLog.exe` 单文件即可运行（无需 `.exe.config` 与 `x64\SQLite.Interop.dll`） |
| 运行时边界 | `app.manifest`：`asInvoker`（不要求管理员），`dpiAware / PerMonitorV2`；应用代码无网络请求、无注册表读写；锁屏/会话策略等用户设置写入 `%LOCALAPPDATA%\FieldCommissioningLog\settings.ini` |
| 自检入口 | `FieldCommissioningLog.exe --self-test <输出文件>`（`Diagnostics/Stage0SelfTest.cs`）：SQLite 外键/WAL/事务/备份、ClosedXML 中文 XLSX、PDFsharp 中文/水印/页码/SHA-256 |
| 验证状态 | 开发机：Debug/Release x64 构建通过、29/29 测试通过、空目录 `--self-test` PASS、空目录首次启动创建 `FieldLog_Data/`；**真实 Windows 10 x64 离线目标机的现场验收尚未执行**，见《验收清单.md》 |

依赖名称、版本与许可证详见《依赖清单与许可证.md》；构建、测试与发布步骤详见《构建与发布说明.md》。
