# 现场调试台账

**FieldLog（现场调试台账）** 是一个面向工业现场的轻量级 Windows 离线记录工具，用于调试、设备切换、产品换型、软件更新和问题整改过程留痕。

项目目标是：**一个小工具、一个 EXE、一个本地数据目录；Excel 作为任务清单入口，Excel 可辅助统计复用，PDF 作为正式归档出口。**

## 界面预览

开发机 1440×900 / 100% 缩放下的真实运行界面（示例数据来自 `--seed-ui`，全部读自真实 SQLite 数据库与服务层，非静态假图）。完整截图与说明见 **[docs/screenshots](docs/screenshots/README.md)**。

| 登录 | 检查清单 |
|---|---|
| ![登录](docs/screenshots/01-login.png) | ![检查清单](docs/screenshots/02-checklist-list.png) |

| 检查项详情（居中弹框） | 问题整改 |
|---|---|
| ![检查项详情](docs/screenshots/03-checklist-detail.png) | ![问题整改](docs/screenshots/04-issues-list.png) |

| 软件更新 | 报告 |
|---|---|
| ![软件更新](docs/screenshots/06-updates-list.png) | ![报告](docs/screenshots/10-reports-list.png) |

![图标各尺寸](docs/screenshots/00-logo-sizes.png)

## 项目状态（V1.0）

V1.0 已实现并可运行，仓库内包含：

| 内容 | 位置 |
|---|---|
| WPF 主程序（C# / .NET Framework 4.8 / x64） | `src/FieldCommissioningLog/` |
| 自动化测试（56 项，控制台程序） | `tests/FieldCommissioningLog.Tests/` |
| 单 EXE 便携版（x64） | `publish/FieldCommissioningLog.exe` |
| 依赖清单与许可证 | `docs/依赖清单与许可证.md` |
| 构建、测试与发布说明 | `docs/构建与发布说明.md` |

已验证（开发机，命令行构建）：

- Debug / Release x64 构建通过，0 警告 0 错误；
- 自动化测试 Debug、Release 各跑一遍：**56 / 56 通过**（`TOTAL: PASS=56 FAIL=0`）；
- `publish/FieldCommissioningLog.exe` 单独放入空目录：`--self-test` 自检 PASS（SQLite 外键/WAL/事务/备份、ClosedXML 中文 XLSX、PDFsharp 中文/水印/页码/SHA-256）；首次启动自动创建 `FieldLog_Data/`（`fieldlog.db`、`Attachments/`、`Reports/`、`Backups/`、`Logs/`）；
- 界面冒烟（开发机自动化操作 + 截图核对，100% 缩放）：登录页、任务工作台、7 个任务页签与详情抽屉、设置页、主要弹窗在 1440×900 与 1200×720 下无裁切、无重叠。

**尚未验证：** 真实 **Windows 10 x64 离线目标电脑**上的现场验收（含 125% / 150% DPI、目标机字体与 PDF 输出、缺 .NET 4.8 提示等）。请按 `docs/验收清单.md` 在目标机逐项人工确认；在此之前不得把相关条目表述为“已现场通过”。

## 核心使用流程

1. 部门准备 Excel 任务清单，并将清单与便携程序交给现场人员。
2. 现场人员首次使用时自行注册个人账号，之后登录。
3. 导入 Excel 创建任务；也可以在已有任务中追加导入或替换清单。
4. 执行人员逐项记录结果，并可随时手动新增现场临时检查项。
5. 多名人员在同一台电脑上轮流登录，所有记录关联人员和时间。
6. 需要复用或统计时可导出 XLSX；任务结束后导出完整任务 PDF，交由部门正式归档。

## 已实现的功能

- **账号与会话**：本地开放注册（姓名、工号、部门/岗位、密码；同机工号唯一），密码统一为**恰好 6 位数字**，PBKDF2-HMAC-SHA256 + 独立随机盐 + 常量时间比较，不明文存储、不写日志；连续失败按真实状态节流，登录/解锁界面显示**实际剩余等待秒数倒计时**，重开窗口不能绕过；空闲自动锁屏（默认 5 分钟，可设置 1–120）与最长会话（默认 60 分钟，可设置 5–720），**最长会话用 Stopwatch 单调时钟**，系统时间前拨/回拨均不影响；休眠唤醒后重新评估空闲与最长会话。未提交的检查项草稿按 `user_id` 隔离。
- **数据目录与 SQLite**：默认程序同级 `FieldLog_Data/`（`fieldlog.db`、`Attachments/`、`Reports/`、`Backups/`、`Logs/`）；目录不可写时引导选择并记住位置；EXE 升级不覆盖数据目录。每个连接执行 `PRAGMA foreign_keys = ON;`，全量参数化 SQL，启用 WAL；数据库版本由 `PRAGMA user_version` 管理迁移；业务表写入与 `audit_events` 在同一事务提交，失败完整回滚。
- **任务与 Excel 导入**：`新建任务` / `新增导入` / `替换清单` 三种模式；导入前预览校验（字段错误、文件内重复、与现有清单的差异、移除项、自动生成的临时编号），确认后单事务提交并记录导入批次。替换清单时旧条目保留并标记失效，相同检查编号的新条目使用新的系统 UUID，历史互不串联。
- **现场执行**：完成 / 未完成 / 异常 / 不适用四态记录与备注；补做/补录标记；手动新增检查项（自动编号 `MAN-xxx`）；编辑条目生成新版本与“条目修改”事件（保留旧值、新值、原因、操作人、时间）；撤销条目为逻辑撤销并保留历史；“执行完成”与“验收复核”（通过/不通过）分离记录；变更历史按时间倒序展示事件与复核记录，选中行可展开详情。
- **软件更新履历**：版本、原/新型号、安装路径、备份路径、操作人、结果；选择或拖入文件自动计算文件名、大小与 SHA-256；详情中可打开目录、复制路径/哈希。
- **问题整改**：发现 → 处理 → 附件 → 复测 → 关闭 的闭环日志，按任务记录并可关联检查项。
- **附件**：JPG / PNG / TXT / LOG / CSV 拷贝入 `Attachments/`，记录相对路径与 SHA-256；文件缺失时提示并可打开所在目录，记录保留不丢失。
- **完整任务 PDF（V1.0 核心归档报告）**：任务信息、来源/导入批次、参与人员、有效及已撤销条目、完整变更历史、复核记录、软件更新、问题整改、附件索引、补录标记、时间异常标记、导出人/时间、归档编号、页码/总页数、报告 SHA-256；每页斜向浅色中文水印（姓名、工号、日期、任务编号）。报告保存到数据目录 `Reports/`，同目录生成 `.sha256` 校验文件。
- **备份与恢复**：SQLite 一致性备份（不是直接复制活动数据库文件）；恢复前先对当前库做保护性备份并校验完整性，非法备份文件被拒绝且不影响当前数据。
- **XLSX 导出**：`导出当前清单 / 模板`（导出当前有效清单，可再次导入复用）与 `导出执行明细`（任务信息、当前状态、备注、复核、版本、状态变更历史、复核记录、导入批次）。
- **时间回拨检测**：启动时与写入关键事件前比对最近事件 UTC；检测到时间倒退时标记“时间异常”，不阻断现场操作，并在界面提示条、列表标记与 PDF 中体现。
- **专用归档 `.fclogx`**：ZIP 容器 + 格式版本，内含 `manifest.json` / `task.json` / `checklist.json` / `history.json` / `members.json` / `updates.json` / `issues.json` / `attachments/` / `report.pdf` / `signature/` / `integrity.json`。导出时生成确定性排序的文件清单与 SHA-256，打开时逐项校验缺失、额外、重复、路径穿越、大小与哈希。**双层能力**：基础哈希完整性始终可用；配置公司证书时另行验证可信数字签名（受信任/不受信任/过期/签名篡改/清单摘要不一致分别提示，离线状态标注“吊销状态未在线检查”）。私钥不进入 EXE、源码或归档包。提供只读归档查看器；需要继续执行时导入为**新任务副本**，不改变原件。
- **报告预览与手写签名**：选择导出 → 基于真实数据生成预览 → 分页浏览 → 末页手写签名 → 确认生成最终 PDF 与 `.fclogx`。预览绑定数据快照，数据变更后提示刷新，避免签署与导出内容不一致的版本；签名支持鼠标/触摸/手写笔、清除与重签，关联登录用户、任务、数据摘要、签署时间与报告版本，每次重新生成形成新版本记录，不覆盖旧记录。
- **公司加密 Excel 导入**：普通 XLSX 由 ClosedXML 读取；公司加密 Excel 走当前用户已授权的 Excel COM 只读通道（不绕过 DRM/权限、不执行宏、不刷新外部链接、不改原文件，COM 实例生命周期受控并区分未安装/启动失败/无解密权限），两条通道进入同一套字段与差异校验，复用三种导入模式。
- **导入原始内容保护**：导入形成的初始内容为来源基线，保留原始值、来源文件/批次与导入时间；后续补充以**新增个人变更记录**表达，不覆盖来源快照。个人新增条目记录创建者，仅本人可修改/撤销，他人越权被拒绝；替换清单时旧批次与原始快照一并保留。
- **统一弹窗体系**：所有提示、确认、错误、成功反馈统一经 `DialogService` + `MessageDialog`，不再直接调用原始 `MessageBox`；仅系统文件打开/保存选择器保留 Windows 原生样式。
- **界面**：按 `docs/UI设计规范.md` 统一重设计——顶部应用栏 + 左侧 232 px 导航/任务区 + 右侧工作区；任务内二级页签为 检查清单 / 变更历史 / 软件更新 / 问题整改 / 附件 / 报告 / 导出；数据目录、备份恢复、会话策略收拢在“设置”页。全应用滚动条为极细样式，鼠标离开后恢复高透明度但保留可拖动命中区域。设计 Token 与控件样式见 `Resources/Tokens.xaml`、`Resources/Controls.xaml`、`Resources/Components.xaml`；应用图标为 `assets/FieldCommissioningLog.ico`（16/20/24/32/40/48/64/128/256 九档，小尺寸自动简化）。

### 明确不做

严格不做且未实现：邀请码/白名单注册、快捷/严格执行模式、二次输密校验、云服务、多电脑同步、U 盘事件合并、OA 审批、复杂角色权限、插件平台或统计大屏。运行时不联网、不写注册表、不要求管理员权限（`app.manifest` 为 `asInvoker`）。

## 技术基线与第三方依赖

- Windows 10 x64（目标平台）/ C# / WPF / .NET Framework 4.8 / x64
- SQLite：`System.Data.SQLite.Core` 1.0.119（Public Domain），x64 原生 `SQLite.Interop.dll` 内嵌于 EXE
- Excel：`ClosedXML` 0.102.3（MIT），读取与生成 `.xlsx`
- PDF：`PDFsharp` 6.2.4（MIT），中文表格、斜向水印、页码/总页数
- 单 EXE：`Costura.Fody` 6.0.0（MIT，仅构建期）
- 未使用 iTextSharp（其 5.x 为 AGPL / 商业双许可，不能标注为 LGPL），未使用任何在线字体、CDN、WebView 或网络请求。

完整清单（含传递依赖、许可证核实方法）见 **`docs/依赖清单与许可证.md`**。

**字体版权：** 仓库与发布包**不包含**任何字体文件（无 `msyh.ttc` / `*.ttf`）。PDF 生成时仅在运行时读取目标机 `C:\Windows\Fonts\`：优先微软雅黑 `msyh.ttc`（粗体 `msyhbd.ttc`），其次 `simhei.ttf` / `simsun.ttc`；均不存在时给出明确错误提示。

## 数据保存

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

- 默认数据目录在 EXE 同级；若目录不可写，会提示选择可写位置，选择结果（以及锁屏/会话策略）保存在当前用户 `%LOCALAPPDATA%\FieldCommissioningLog\settings.ini`（普通文件，非注册表）。
- 升级或替换 EXE 不会覆盖数据目录。
- `.NET Framework 4.8` 不是自包含运行时：目标电脑必须已安装/启用 .NET Framework 4.8。所谓“单 EXE”指应用及托管依赖、`SQLite.Interop.dll` 均内嵌在 `FieldCommissioningLog.exe` 内（由 Costura 在运行时释放到当前用户临时目录并加载），`publish/` 中无需附带 `exe.config` 或 `x64\SQLite.Interop.dll`。

## 关键数据规则

- 每次 Excel 导入都记录导入批次、来源、模式、人员和时间。
- 新增导入只追加新条目，不覆盖旧条目和执行记录。
- 替换导入保留旧条目、版本和执行事件；新版本条目使用新的系统 UUID。
- Excel 只需维护业务可读的检查编号；数据库主键由系统生成，不要求人工填写。
- 手动新增条目与 Excel 条目同等对待，进入状态管理、事件历史和最终 PDF。
- 现场人员可按实际情况选择状态并自由填写备注；软件忠实记录每次操作，不以繁琐校验阻断现场记录。
- 已执行条目不得静默覆盖；纠错必须留下旧值、新值、原因（如有）、人员和时间。
- 业务变更与审计事件必须在同一 SQLite 事务中提交。
- 锁屏后的草稿绑定原用户，其他用户不得读取或提交。
- 执行完成与验收通过是不同概念；需要复核时独立记录。
- 检测到系统时间倒退时标记“时间异常”，不强制阻断现场操作。
- 报告 SHA-256 用于检测文件变化，不代表能抵御本机管理员伪造数据。

## 构建、测试与发布

```powershell
# Release x64 构建（解决方案：主程序 + 测试）
dotnet build FieldCommissioningLog.sln -c Release -p:Platform=x64

# 运行自动化测试（每个用例独立子进程隔离）
tests\FieldCommissioningLog.Tests\bin\x64\Release\net48\FieldCommissioningLog.Tests.exe
# 期望输出：TOTAL: PASS=56 FAIL=0

# 发布：把 Release 输出中的单个 EXE 复制到 publish/
copy src\FieldCommissioningLog\bin\x64\Release\net48\FieldCommissioningLog.exe publish\FieldCommissioningLog.exe

# 单 EXE 自检（任意空目录）
publish\FieldCommissioningLog.exe --self-test %TEMP%\stage0.txt
# 期望：STAGE0 RESULT: PASS
```

环境要求、构建细节、静默参数与清理说明见 **`docs/构建与发布说明.md`**。

## 验证记录（本轮）

| 项 | 结果 |
|---|---|
| Debug x64 构建 + 测试 | 0 错误，56 / 56 通过 |
| Release x64 构建 + 测试 | 0 警告 0 错误，56 / 56 通过 |
| 发布包单 EXE（publish/FieldCommissioningLog.exe，6,388,736 字节） | 空目录 `--self-test` PASS；首次启动自动创建 `FieldLog_Data/` 五项内容 |
| 界面冒烟（开发机，100% 缩放） | 1440×900 与 1200×720：登录、任务工作台、7 个页签及详情抽屉、设置页、手动新增/新增软件更新/登记问题弹窗，无裁切/重叠 |
| **待目标 Win10 离线机人工验证** | 见 `docs/验收清单.md`：重点为缺 .NET 4.8 提示、125%/150% DPI、目标机字体与 PDF 输出、断网启动、长时间运行与异常断电恢复、U 盘拷出 PDF 等 |

## 文档

- [产品需求与范围](docs/产品需求与范围.md)
- [技术方案与单 EXE 发布](docs/技术方案与单EXE发布.md)
- [Excel 模板与导入规则](docs/Excel模板与导入规则.md)
- [开发计划](docs/开发计划.md)
- [验收清单](docs/验收清单.md)
- [V1.0 发布前整改任务书](docs/V1.0发布前整改任务书.md)
- [开发约定](docs/开发约定.md)
- [UI 设计规范](docs/UI设计规范.md)
- [UI 设计参考与长期规范](docs/UI设计参考与长期规范.md)：Fluent 2、WPF 控件库、桌面设计案例及现场工具视觉验收要求。
- [界面截图](docs/screenshots/README.md)：登录、工作台、5 个页签列表与居中详情弹框的实际运行截图。
- [依赖清单与许可证](docs/依赖清单与许可证.md)
- [构建与发布说明](docs/构建与发布说明.md)

`docs/` 下的两份 `*.xlsx` 为现场提供的参考清单（MP 视觉调试确认清单、MPMES 调试确认清单），仅作格式参考，程序运行不依赖它们。

## 许可

仓库当前未指定开源许可证。公开仓库不等于自动授予他人复制、修改或分发代码的许可。第三方依赖的许可证见 `docs/依赖清单与许可证.md`。


### 本轮新增整改要求

- 登录/解锁失败等待时显示真实剩余倒计时及提示。
- 全应用滚动条改为极细样式；鼠标离开后恢复高透明度，弱化视觉干扰，同时保留可操作性。
- 文档/Excel 导入的初始内容作为不可覆盖、不可物理删除的来源基线；个人新增内容允许由创建者本人维护，所有变更保留审计记录。
- 软件更新履历在同一台电脑的所有本地账号间共享可见，并保留实际操作人和时间；不扩展为多机同步。
