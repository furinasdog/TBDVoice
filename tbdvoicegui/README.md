# TBDVoice GUI

Windows x64 C# / WPF 纯对话客户端。本地 Fun-ASR Nano 和 Silero VAD 直接使用 ONNX Runtime，云端对话、流式合成与音色复刻使用阿里云百炼。运行软件无需 Python 或 Conda。

项目原创代码采用 [GPL-3.0-or-later](../LICENSE)。公开源码不包含模型权重、原生运行库、游戏参考音频和私有音色替换清单；这些资源在本机构建前按其来源与许可另行准备。角色文字配置和提示词保留为示例，缺少参考音频时 GUI 使用默认音色。旧版真实语音 / CUDA 检查需要开发者自行提供测试录音，CI 使用不依赖模型与真实录音的验证入口。

## 运行

已构建的独立运行版本位于 `artifacts/win-x64/TBDVoice.exe`。保留整个目录，包含本地识别模型与两个自带角色。

首次启动填写 API Key 和业务空间 API 地址，再选择自带角色或导入 ZIP。地址接受 `https://空间ID.cn-beijing.maas.aliyuncs.com`、`https://dashscope.aliyuncs.com` 及其 `/api/v1`、`/compatible-mode/v1` 形式。业务空间 ID 可用于需要 `X-DashScope-WorkSpace` 头的接口。不要填百炼控制台网页地址。

主窗口为滚动对话列表，支持选择复制消息、逐步显示回复和新建对话。输入消息后按 Enter 发送，Shift + Enter 换行。开启麦克风后，实时转写直接显示在主输入框中；约 800 ms 静音后定稿并提交，最长 29 秒切段。手动编辑时停止替换和自动发送，关闭麦克风时保留已识别文字，手动发送后忽略该段迟到的预览和定稿。Fun-ASR Nano 为分段模型，预览通过持续重识别累计音频实现，并非模型原生的有状态流式解码。

语音合成模型、麦克风和扬声器均使用统一样式的下拉菜单；已有的自定义模型名称会保留在选项中。模型列表参考[百炼语音合成模型文档](https://help.aliyun.com/en/model-studio/tts-model/)，实际可用模型取决于业务空间。主对话和设置滚动条固定预留宽度，焦点描边通过叠加绘制，不改变控件尺寸。

输入框隐藏内部滚动条，长消息仍可随光标或滚轮滚动。操作图标统一采用 [Lucide](https://lucide.dev/license)（ISC / 部分 MIT，允许免费商用），原始矢量、固定版本和完整许可保存在 `Assets/Lucide`。按钮状态、菜单展开、消息和窗口入场使用短促的三次 / 四次缓动，只动画透明度与渲染变换，不改变布局尺寸；关闭 Windows 窗口动画后，这些过渡立即完成。

开启麦克风后可插话。有效的早期转写会取消当前对话生成、停止朗读并丢弃已缓冲音频；取消后的回调不会补回旧文字或音频。打断前沿用 CLI 的停止词、附和词及文本回声判定，被打断的上下文会保留到下一轮。忙碌回复期间约 400 ms 音频即可开始预览。建议使用耳机；当前迁移的是文本回声过滤，尚未迁移 CLI 的 PCM 回声抑制。

开启朗读时，启动、切换角色或修改服务设置后会自动检查音色；缺失时自动转换并上传角色包中的参考音频，等待部署完成。音色 ID 一经创建即保存，重启后继续查询和复用，不重复上传。“音色状态”仅显示进度和音色 ID，无需手动上传。角色没有参考音频时使用默认音色，创建失败时仍可继续文字对话。默认对话模型为 `qwen-plus`，合成为 `cosyvoice-v3-flash`，可在设置中改为业务空间支持的模型。

音色记录包含参考内容摘要与修订号，替换参考音频后自动重新创建音色。开发者提供经过校验的参考更新清单时，只替换与旧默认摘要匹配的素材；用户自行修改过的参考音频和提示词会保留。未显式修订的旧音色记录仅迁移一次，之后按参考内容识别变更。公开仓库不附带开发期间使用的游戏参考录音。

API Key 经 Windows DPAPI 加密，仅当前 Windows 账户可解密。设置、用户角色库和按账号/业务空间/模型区分的音色记录位于 `%LOCALAPPDATA%/TBDVoice/`。角色包不包含账号密钥或云端音色 ID。对话记录仅保留在当前进程内。

## 构建与验证

独立角色制作器位于 `src/TBDVoice.RoleStudio`，启动页提供最近角色、创建向导和 ZIP 导入。编辑区使用文件树、标签页与状态栏布局，包含固定字段 / JSON 源码双向编辑、Markdown 高亮、底部「编辑 / 分栏 / 预览」Tab，以及参考音频导入和试听。通过 `tools/Publish-RoleStudio.ps1` 生成带 .NET 运行时的独立程序与便携 ZIP；发布过程运行隔离校验和离屏截图，不访问录音设备或真实账号。制作器不包含 ASR 模型、ONNX Runtime 或 CUDA。

角色包模型与读写逻辑由 `src/TBDVoice.RolePackages` 共享，保留现有 `TBDVoice.Core` 命名空间，使客户端和制作器使用同一份 v2 格式与路径边界校验。`source`、`author` 和 `license` 是可选元数据，自定义 JSON 扩展在读写与导出时保留。

需要本机已有 .NET 10 SDK。项目使用标准解决方案和 MSBuild 工程，不提供启动批处理。

```powershell
dotnet build TBDVoice.slnx -c Release
dotnet run --project tests/TBDVoice.Tests -c Release -- "$PWD"
pwsh -NoProfile -File tools/Prepare-Models.ps1 -CheckOnly
pwsh -NoProfile -File tools/Publish.ps1
```

本机 SDK 的工作负载解析器存在环境问题时，可在当前 PowerShell 会话设置 `$env:MSBuildEnableWorkloadResolver = 'false'`；WPF 项目不依赖额外工作负载。模型缺失时运行 `Prepare-Models.ps1`，先检查现有文件，再按固定来源下载和校验；已有文件校验失败会停止，不覆盖它。

`Publish.ps1` 默认输出包含 .NET 运行时的 x64 版本，`-FrameworkDependent` 可改为依赖系统 .NET Desktop Runtime 的版本。默认优先使用 CUDA 解码；设置中的“识别加速”可选自动、CUDA 或 CPU。开启语音输入后，窗口底部显示实际后端 `ASR · CUDA` / `ASR · CPU`，悬停可查看分工或回退原因。自动模式在 CUDA 不可用或推理失败时回退 CPU；显式选择 CUDA 时会报告失败。

跨电脑分发使用 `tools/Package.ps1`，从独立运行的发布目录生成 `artifacts/packages/TBDVoice-<版本>-win-x64.zip` 和 SHA-256 校验文件。打包前校验模型与原生运行库，完成后逐文件解压读取并比对内容摘要。包内包含运行说明和文件校验清单，不携带本机账号配置。首次准备发布资源还需运行 `Prepare-VcRuntime.ps1 -LibraryDirectory <已有 Visual Studio x64 release CRT 目录> -RedistributionNotice <Redist.txt>`；仅复制现有可再分发运行库，不下载安装工具。

CUDA 解码器使用 `llm.cuda.onnx`：FP16 存储权重、FP32 计算，修正直接使用上游 FP16 图在真实音频上的数值异常。INT8 编码器、词嵌入和 VAD 留在 CPU。当前 INT8 解码器即使注册 CUDA，其 `DynamicQuantizeLinear` / `MatMulInteger` 仍由 CPU 执行，不能用“已注册 CUDA”代替实际加速。GPU 版本与 CPU 版本的识别结果可能有少量标点或用词差异。

KV 缓存与增量输出暂存使用常驻显存分配和 I/O Binding，更新在同一 CUDA 流上通过 D2D 复制完成。词表投影只计算最后一个位置，ArgMax 与非有限数值检查也在 GPU 上执行，每步显式回读仅一个 INT64 Token 和一个 INT32 状态。不同语音和每次累计重识别开始前清零 KV 内容，避免跨轮污染；取消后先同步 GPU 工作，再复用分配。20 组长度/热词组合逐 Token 对照一致，详见 [GPU 优化与 TensorRT 评估](docs/gpu-optimization.md)。TensorRT FP16 未通过数值准确性门槛，现有动态 INT8 导出也未获得 TensorRT 计算，因此正式版保持 CUDA FP32 路径。

构建 CUDA 资源使用 `Prepare-Models.ps1 -IncludeCuda`，在已有 Python / `onnx==1.21.0` 环境中生成计算图并验证 SHA-256；这是离线模型准备步骤，软件运行不需要 Python。`Prepare-Cuda.ps1 -LibraryDirectory <已有 CUDA 12.8+ 运行库目录>` 仅复制本机已有的 `cudart64_12.dll`、`cublasLt64_12.dll`、`cublas64_12.dll` 和许可，生成文件校验清单。`NuGet.Config` 将 Windows GPU 包固定到微软官方 CUDA 12 源；当前解码图不依赖 cuDNN。发布包包含这些原生运行库、CPU 模型与 CUDA 计算图，用户仍需安装兼容的 NVIDIA 驱动。语音推理不调用 Python、PyTorch 或 sherpa-onnx 包装器。

原生 ASR 实测还需在 `.work/asr-bronya.pcm` 与 `.work/asr-march.pcm` 放置 16 kHz 单声道 PCM16 测试音频，然后运行：

```powershell
dotnet run --project tests/TBDVoice.Tests -c Release -- "$PWD" --asr
```

追加 `--export` 可将经过校验的两份角色 ZIP 导出到 `artifacts/role-packs/`，已有同名文件会拒绝覆盖。Windows 专项校验可运行 `TBDVoice.exe --verify-local <隔离输出目录>`，验证 DPAPI、角色安装保留策略、音色账号隔离、自动上传与复用（模拟 HTTP），以及真实参考音频的转写预览和最终结果；不访问真实账号或录音设备。

`dotnet run --project tests/TBDVoice.Tests -c Release -- "$PWD" --cuda` 验证两份真实音频、实际 CUDA 矩阵节点及 INT8 图的执行设备，并在 `artifacts/cuda-checks/` 保存 profiling。`--cpu-fallback` 在独立进程内隐藏 CUDA 设备，验证自动 CPU 回退仍能转写，以及显式 CUDA 不会静默回退。

`--gpu-accuracy` 比较常驻显存与主机缓存参考路径的逐 Token 结果，覆盖不同语音长度、热词及取消后缓存复用。`--benchmark <结果.json>` 在一次热身后测三次延迟。TensorRT 仅有测试入口 `--tensorrt <已有 TensorRT 10 DLL 目录> <已有 cuDNN 9 DLL 目录>` 与 `--tensorrt-int8 ...`，不安装系统组件，也不从 GUI 自动启用。

发布版可运行 `TBDVoice.exe --verify-cuda <隔离输出目录>`，验证与 GUI 相同的本地识别链路、实时转写预览和实际 CUDA 矩阵节点。验证不访问真实账号、麦克风或系统 Python。NuGet 依赖附有锁文件；CI 使用 `dotnet restore --locked-mode`，保证 CUDA 12 包的内容摘要一致。

布局回归可运行 `TBDVoice.exe --verify-ui <输出目录>`：离屏测量按钮与输入控件的焦点前后位置、缓动中间帧、不同窗口宽度下的滚动溢出与麦克风状态布局，验证输入框隐藏滚动条后仍能滚动，并检查下拉选择能正确写回设置，不获取桌面焦点。`--render-preview <输出目录>` 同时生成主窗口、多行输入、窄窗口转写、设置、首次启动和下拉列表截图。

## 结构

| 路径 | 职责 |
| --- | --- |
| `src/TBDVoice.Core` | 业务空间地址、角色包边界、提示词、SSE、TTS 协议、音频特征与 ONNX 推理 |
| `src/TBDVoice.RolePackages` | 共享的 v2 JSON 角色清单、模板、ZIP 导入导出及旧输入一次性迁移 |
| `src/TBDVoice.RoleStudio` | 独立角色制作器、创建向导、结构化配置与 Markdown 编辑器 |
| `src/TBDVoice.Desktop` | WPF 窗口、弹窗、录放音、会话取消与 DPAPI 凭据 |
| `src/TBDVoice.Desktop/Themes/Controls.xaml` | 控件、弹出菜单、焦点和滚动条统一样式 |
| `roles` | 布洛妮娅、三月七的便携角色资源 |
| `models/manifest.json` | 固定模型来源与 SHA-256 |
| `docs/role-format.md` | 角色包格式、兼容性与路径约束 |
| `docs/speech.md` | 语音预览、定稿及自动音色准备流程 |

原 Python CLI 保留在上一级目录，GUI 不修改其配置、角色库或运行环境。
