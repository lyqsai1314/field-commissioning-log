# 界面截图

以下截图为开发机 1440×900、100% 缩放下的真实运行界面，数据来自 `tests/FieldCommissioningLog.Tests --seed-ui` 写入的示例数据目录（非演示假图，界面全部来自真实数据库与服务层）。

> 截图仅代表开发机 100% 缩放效果；125% / 150% DPI 与目标 Windows 10 x64 离线机的验收仍需人工确认，见 [验收清单](../验收清单.md)。

## 图标

| 文件 | 说明 |
|---|---|
| [00-logo-sizes.png](00-logo-sizes.png) | 应用图标 16 / 24 / 32 / 48 / 64 / 128 / 256 px 八档渲染（小尺寸自动简化，保证 16px 可辨识） |

## 登录与工作台

| 文件 | 说明 |
|---|---|
| [01-login.png](01-login.png) | 登录页：应用名称「现场调试台账」、图标、6 位数字密码提示 |
| [02-checklist-list.png](02-checklist-list.png) | 工作台 · 检查清单：顶部应用栏 + 左侧任务区 + 右侧表格，状态筛选与搜索 |
| [03-checklist-detail.png](03-checklist-detail.png) | 检查项详情（居中弹框）：键值行布局、四态记录、备注、复核/编辑/撤销入口 |

## 问题整改

| 文件 | 说明 |
|---|---|
| [04-issues-list.png](04-issues-list.png) | 问题整改列表：发现 → 处理 → 复测 → 关闭 的闭环记录 |
| [05-issue-detail.png](05-issue-detail.png) | 问题详情（居中弹框）：问题描述、处理过程、闭环日志时间线 |

## 软件更新

| 文件 | 说明 |
|---|---|
| [06-updates-list.png](06-updates-list.png) | 软件更新履历：本机共享的更新条目（含操作人与时间） |
| [07-update-detail.png](07-update-detail.png) | 更新详情（居中弹框）：版本/型号变化、路径、SHA-256、修改与补充历史 |

## 附件与报告

| 文件 | 说明 |
|---|---|
| [08-attachments-list.png](08-attachments-list.png) | 附件列表：类型、大小、关联对象、添加人、存在状态 |
| [09-attachment-detail.png](09-attachment-detail.png) | 附件详情（居中弹框）：关联对象、相对路径、SHA-256 与校验入口 |
| [10-reports-list.png](10-reports-list.png) | 报告页：报告生成记录与导入批次 |
| [11-report-detail.png](11-report-detail.png) | 报告详情（居中弹框）：归档编号、导出人、PDF 与内容 SHA-256、签名状态与校验 |

## 详情弹框交互

5 个页签的详情均为居中弹框：

- 点击弹框外的遮罩区域或按 `Esc` 关闭；点击弹框内部不关闭。
- 内容超出时在弹框内滚动，滚动条贴近卡片右边缘，正文与滚动条之间保留间距。
- 卡片最大高度随可用内容区自适应，窄窗口下不会被裁切。
