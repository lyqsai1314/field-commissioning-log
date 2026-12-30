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
| Excel | ClosedXML，读取 XLSX |
| PDF | 通过 PoC 选定兼容 .NET Framework 4.8 的库 |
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

使用 ClosedXML 读取 .xlsx。导入先解析为内存中的预览模型，完成字段校验、重复编号和差异比较；用户确认后再开启数据库事务提交。不得在解析阶段直接修改当前任务。

模板规范见《Excel模板与导入规则.md》。

## 9. PDF 依赖选择 PoC

不要未经验证就锁定 PDF NuGet 包。先建立最小验证程序，证明：
1. 中文表格可正确输出。
2. 能加载 Windows 微软雅黑字体（如 msyh.ttc），或使用许可证允许随包分发的中文字体。
3. 中文斜向水印正确。
4. 页眉、页脚和总页数正确。
5. 多页表格分页正确。
6. PDF 导出后能计算 SHA-256。
7. 在干净的 Windows 10 x64 环境离线运行。

检查 PDF 库和字体的许可证。不要把 iTextSharp 5 简单标注为 LGPL；其许可通常涉及 AGPL 或商业授权，必须按实际版本核实。优先选择许可证清晰、兼容目标框架的方案。

## 10. 可靠性和错误处理

- 先写入临时文件，完成后再原子替换正式输出（适用时）。
- 附件复制失败不能留下看似成功的业务记录。
- PDF 失败不能标记导出成功。
- 数据库事务失败必须回滚。
- 启动时检测数据目录、数据库和原生依赖。
- 日志不得记录密码或敏感凭证。
- 提供清晰错误信息和可恢复操作，不静默吞异常。
