# 第三方组件与资源

TBDVoice 的原创代码和文档采用 GPL-3.0-or-later。依赖和随附的第三方文件继续使用各自许可，GPL 声明不会替代其原始声明。

| 组件 | 用途 | 许可 / 原始来源 |
| --- | --- | --- |
| .NET / WPF | Windows 桌面客户端 | MIT，[dotnet/wpf](https://github.com/dotnet/wpf) |
| ONNX Runtime / sherpa-onnx | C# 原生推理 / CLI 模型接口 | MIT / Apache-2.0，[ONNX Runtime](https://github.com/microsoft/onnxruntime)、[sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) |
| Click / Jinja2 | CLI 与受限提示词模板 | BSD-3-Clause，[Click](https://github.com/pallets/click)、[Jinja](https://github.com/pallets/jinja) |
| HTTPX / NumPy / regex / sounddevice / tqdm / websockets | HTTP、音频与流式处理 | 各发行包原始许可，依赖名称与版本范围见 pyproject.toml |
| AvalonEdit / Markdig / NAudio / Tomlyn | 角色制作器、音频处理与旧格式迁移 | MIT / BSD-2-Clause，完整声明见角色制作器 Licenses 目录 |
| Lucide | 界面图标 | ISC / 部分 MIT，原始 SVG、固定提交和许可保留在 tbdvoicegui/src/TBDVoice.Desktop/Assets/Lucide |

ONNX 模型、CUDA / Visual C++ 运行库只通过来源清单和准备脚本引用，不作为源码仓库文件分发；使用和分发这些组件时按其原始许可处理。C# 依赖说明见 [GUI 组件清单](tbdvoicegui/THIRD_PARTY_NOTICES.md)。

角色文本是项目中的设定模板。角色名称、作品设定与商标的权利仍归相应权利人；仓库不附带游戏语音、立绘、场景、视频或三维模型。用户自行导入的角色资料不因放入程序而变为 GPL 授权素材。
