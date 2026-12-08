# 第三方组件与资源

原创项目代码采用根目录的 GPL-3.0-or-later。下列第三方组件继续使用原始许可。模型权重、CUDA / Visual C++ 二进制和游戏参考录音不纳入公开源码仓库；本地构建脚本对这些外部资源的引用不改变其许可。

| 组件 | 用途 | 许可 / 来源 |
| --- | --- | --- |
| .NET / WPF | Windows 桌面运行时与控件 | Microsoft，MIT，https://github.com/dotnet/wpf |
| ONNX Runtime | 原生模型推理 | Microsoft，MIT，https://github.com/microsoft/onnxruntime |
| Visual C++ Runtime | Windows 原生组件依赖 | Microsoft 可再分发 x64 release CRT，来自本机 Visual Studio 的 `VC/Redist/MSVC`，原始再分发说明与文件摘要保存在 `native/vcruntime/` |
| NVIDIA CUDA Runtime / cuBLAS | ASR 解码器 GPU 执行 | NVIDIA 专有可再分发运行库，适用 CUDA 12.8 EULA；许可副本与文件 SHA-256 随程序保存于 `native/cuda/`。驱动由系统提供。https://docs.nvidia.com/cuda/archive/12.8.1/eula/index.html |
| NAudio | Windows 录音、播放和重采样 | MIT，https://github.com/naudio/NAudio |
| Tomlyn | 原 CLI TOML 角色兼容 | BSD-2-Clause，https://github.com/xoofx/Tomlyn |
| Lucide | 统一线性矢量图标 | ISC；部分源自 Feather 的图标为 MIT，https://lucide.dev/license 。完整许可随程序分发于 `Assets/Lucide/LICENSE`，固定版本见同目录 `manifest.json` |
| Fun-ASR Nano / Qwen3-0.6B | 本地语音识别模型 | 各模型原始许可，https://huggingface.co/FunAudioLLM/Fun-ASR-Nano-2512 |
| sherpa-onnx 模型发布 | ONNX 导出格式参考与已导出权重 | https://github.com/k2-fsa/sherpa-onnx ，导出权重来源与摘要见 models/manifest.json |
| Silero VAD | 本地语音活动检测 | MIT，https://github.com/snakers4/silero-vad |

角色、贴图、模型、动作和语音的权利归相应素材作者与 HoYoverse / miHoYo；各角色包附有独立 `CREDITS.md`。自带角色包仅含角色配置、提示词和参考语音，不附带图像、视频或三维模型。现有角色包用于本机开发和使用，公开发布前需单独核对素材许可。

ONNX 模型参数和调用约定参考导出项目，C# 音频特征、分词与推理调度在本工程实现。运行时未链接 sherpa-onnx 原生库。
