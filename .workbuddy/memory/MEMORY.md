# 项目指令

## 构建与发布约定
- 每次运行 `dotnet build FieldCommissioningLog.sln -c Release -p:Platform=x64` 构建成功后，必须同步生成最新便携版：把 `src\FieldCommissioningLog\bin\x64\Release\net48\现场调试台账.exe` 复制为 `publish\现场调试台账.exe`（Costura 单 EXE，无需附带 config/dll），并运行 `publish\现场调试台账.exe --self-test <临时目录>` 确认 STAGE0 RESULT: PASS。
- 测试验证默认只跑与改动相关的目标用例（按用例名过滤），不跑全量（全量约 10 分钟太长）。
