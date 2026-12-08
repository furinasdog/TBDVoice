# TBDVoice 便携版

适用于 Windows 10 / 11 x64。完整解压后运行 `TBDVoice.exe`，保留同目录的文件和子目录。程序及资源约占 3.4 GiB，建议预留至少 5 GB 空间。

已包含 .NET 桌面运行时、Visual C++ 运行库、本地 ASR / VAD 模型、CUDA 运行库，以及布洛妮娅和三月七角色。无需安装 Python、Conda、.NET SDK 或 CUDA Toolkit。

首次运行填写百炼 API Key 和业务空间 API 地址。云端对话、语音合成及音色创建需要联网和可用的百炼服务。新电脑启用角色朗读后自动上传参考音频并创建音色。

语音识别默认自动选择 CUDA；需要兼容的 NVIDIA 显卡和驱动。CUDA 不可用时自动回退 CPU，也可在设置中选择 CPU。NVIDIA 驱动由系统提供。

设置、用户角色和音色记录保存在 `%LOCALAPPDATA%/TBDVoice/`。API Key 使用当前 Windows 账户加密，便携包不包含原电脑的账号、设置或音色 ID；新电脑需要重新配置。

`SHA256SUMS.txt` 是包内文件校验清单。第三方组件说明见 `THIRD_PARTY_NOTICES.md`，角色资源来源见各角色目录中的 `CREDITS.md`。
