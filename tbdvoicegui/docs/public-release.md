# 公开发行包

本地开发用的完整包可能含私人参考录音和单独准备的 NVIDIA 运行库，不能直接作为 GitHub 附件。公开版本由干净的 Git 提交构建，保留 GPL 与第三方许可文件，并生成完整校验清单。

- TBDVoice-<版本>-win-x64.zip：对话客户端、.NET 运行时、Visual C++ 运行库、CPU ASR / VAD 模型及角色文字模板。解压后运行 TBDVoice.exe；不需要 Python。没有游戏配音录音，缺少参考音频的角色使用默认音色。
- TBDVoice-CUDA-Model-<版本>.zip：可选的 llm.cuda.onnx。与主包解压到同一父目录，合并同名文件夹。使用 CUDA 还需兼容的 NVIDIA 驱动及 CUDA 12.8+ 的 cudart64_12.dll、cublasLt64_12.dll、cublas64_12.dll，可通过已安装 CUDA 的 bin 路径或应用目录 native/cuda 提供。NVIDIA 运行库不随公开包分发。自动模式在 CUDA 不可用时使用 CPU，设置中可查看实际后端。
- TBDVoice.RoleStudio-<版本>-win-x64.zip：独立角色制作器，已含 .NET，支持创建向导、固定字段 / JSON 源码编辑、Markdown 底部视图 Tab、参考音频与 ZIP 导出。
- tbdvoice-<版本>-py3-none-any.whl：Python CLI，不包含 Python 解释器和第三方依赖。Python 3.11+ 环境可使用 pip 安装；本地 ASR 环境见项目 README。

首次打开对话客户端，在 OOBE 中填写自己的百炼 API Key 和业务空间接口地址。文字对话和语音合成使用云端服务；录音转写在本地执行。需要角色复刻音色时，使用角色制作器加入有权使用的参考录音。

SHA256SUMS.txt 用于检查 Release 附件，应用包内另有逐文件校验清单。模型原始许可与修改记录位于 Licenses/，应用代码对应的源码由同一个 Git tag 提供。

## 构建

先准备已有的模型目录和 x64 Visual C++ app-local 运行库，再从已提交的源码执行：

    pwsh -File tbdvoicegui/tools/Prepare-PublicRelease.ps1 -Python <已有 Python> -ModelDirectory <模型目录> -VcRuntimeDirectory <已准备运行库目录>

脚本从当前 Git HEAD 导出源码，编译、检查模型摘要、生成发行包与校验文件，不推送 GitHub，也不读取账户凭据。Python 仅用于构建 CLI wheel；Windows GUI 的运行不依赖 Python。
