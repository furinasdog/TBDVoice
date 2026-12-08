# 参与开发

提交问题时请附上使用的客户端、版本、操作系统、复现步骤和经过脱敏的错误信息。语音相关问题请注明 CPU / CUDA 后端，不要上传 API Key、业务账号配置或无权公开的录音。

Python CLI 使用 Python 3.11+，常用开发环境为 3.12。Windows GUI / Role Studio 使用 .NET 10 与 WPF。依赖工具已存在时复用现有环境。

```powershell
python -m pip install -e ".[dev]"
python -m unittest discover -s tests
ruff check tbdvoice tests
```

```powershell
dotnet restore tbdvoicegui/TBDVoice.slnx --locked-mode
dotnet build tbdvoicegui/TBDVoice.slnx -c Release --no-restore
dotnet run --project tbdvoicegui/tests/TBDVoice.Tests -c Release --no-build -- tbdvoicegui --without-models
dotnet run --project tbdvoicegui/src/TBDVoice.RoleStudio -c Release --no-build -- --verify tbdvoicegui/artifacts/studio-checks
```

上述验证使用临时目录与模拟服务，不需要真实账号或麦克风。真实 ASR / CUDA 检查需要自行准备模型和有权使用的音频，入口见 tbdvoicegui/README.md。

请使提交围绕一个明确改动，说明行为变化和验证结果。不要提交模型权重、编译输出、音频样本、账号数据或机器专用路径配置。第三方代码和图标须保留原始许可及来源。提交原创贡献时，以项目的 GPL-3.0-or-later 许可提供该贡献。
