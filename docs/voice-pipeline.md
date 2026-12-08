# 语音链路与本地配置

## 本地配置

从项目根目录启动 CLI。下表列出默认运行位置。安装 Conda 环境后，另行准备对应的本地模型权重和按量付费千问 AI 平台 API Key。

| 路径或变量 | 用途 |
| --- | --- |
| `.conda/` | Python、CUDA 版 PyTorch、Fun-ASR、FFmpeg 和 CLI 的项目环境 |
| `.tbdvoice/models/Fun-ASR-Nano-2512/` | 本机语音识别权重。保留完整模型目录，包括 `model.pt`、`config.yaml`、`configuration.json` 和 `Qwen3-0.6B/` |
| `.tbdvoice/models/silero_vad.onnx` | 本机语音活动检测权重。可通过 `--vad-model` 指定其他文件 |
| `.tbdvoice/asr-refiner.json` | 指定本机 Fun-ASR 权重和可选的 Python 解释器。可通过 `--asr-profile` 指定其他文件 |
| `.tbdvoice/voice.json` | 按角色和合成模型保存云端音色 ID、角色默认合成模型和待部署状态 |
| `.tbdvoice/voice.json.lock` | 音色注册和配置更新时使用的进程间锁文件 |
| `roles/` | 本地角色库，包括角色配置、提示词和参考音频。默认角色缺失时会从软件内置模板复制 |
| `DASHSCOPE_API_KEY` 或 `key.txt` | 云端凭据。优先读取非空环境变量，然后读取 `--key-file` 指定的文件，默认是当前目录下的 `key.txt` |

`.tbdvoice/asr-refiner.json` 使用以下内容时，权重从该 JSON 所在目录下的 `models/Fun-ASR-Nano-2512/` 加载，解释器使用启动 CLI 的 Python。

```json
{
  "model_dir": "models/Fun-ASR-Nano-2512"
}
```

`model_dir` 和可选的 `python` 字段支持绝对路径或相对于该 JSON 的路径。项目内配置使用上面的相对模型路径即可随工作区移动。模型初始化需要可用的 CUDA 设备。

已注册的音色按 `角色 ID + TTS 模型` 查找。切换到未注册模型时，CLI 会询问是否上传角色的参考音频。音色已分配但仍在部署时，下一次启动会继续查询原音色。操作见 [README 的合成音色说明](../README.md#合成音色)。

## 会话行为

```mermaid
flowchart LR
    Mic[麦克风] --> Echo[本机回声抑制]
    Echo --> Vad[本机 Silero VAD]
    Vad --> Asr[本机 Fun-ASR]
    Asr -->|识别预览| Captions[实时字幕]
    Asr -->|定稿文本| Llm[千问 LLM]
    Llm -->|回复文本增量| Out[对白处理]
    Out --> Captions
    Out --> Tts[千问流式 TTS]
    Tts --> Speaker[设备播放]
    Speaker -->|播放参考 PCM| Echo
```

Fun-ASR 完成预热后才打开麦克风。预览会用本地工作进程反复识别当轮累计音频。LLM 接收定稿文本、会话提示词和最近对话。TTS 接收要朗读的文本增量。麦克风 PCM 和识别预览在本机处理。应用在开口时尝试预备 TTS 任务和复用聊天连接，回复时按增量送入合成。

### 停句

Silero VAD 找到声学边界，识别预览帮助判断要等多久。`--silence-ms` 是等待下限，默认 400 ms。较短等待只适用于预览已覆盖完整候选音频且本轮没有检测到明显续说的情况。

| 输入类型 | 当前默认静音等待 |
| --- | ---: |
| 识别为词表中的简短回应，如「收到」「再见」 | 400 ms |
| 特定短问候，如「你好」 | 800 ms |
| 符合规则的短问句 | 800 ms |
| 其余输入，包括检测到明显续说的输入 | 1,200 ms |

在停止发声之后，定稿还可能等待录音帧、VAD 和最后一次解码。实际等待以测量结果为准。

### 打断和结束

- 角色播放时持续收音。检测到插话后，会话取消原轮的 LLM 和 TTS 任务、清空待播 PCM，再等插话定稿。已经交给设备的样本由设备播放完毕。
- 如果用户只在角色播放时短短说一声「嗯」，系统通常判为附和并继续播放。外放时，系统还用播放参考 PCM 和转写相似度识别回声。明确停词遇到相同的回复文字时可能被误判，见[已知限制与优化顺序](voice-benchmarks.md#已知限制与优化顺序)。
- 角色的正式回复从用户输入定稿后开始。「用户说到一半，角色主动轻声附和」列在优化计划里。
- 模型在回复末尾发出 `<exit>` 时，已有告别语会先播完，再关闭会话。emoji 和控制标记经过流式处理后，字幕和合成收到对白文本。

## 代码入口

| 模块 | 职责 |
| --- | --- |
| [`tbdvoice/cli.py`](../tbdvoice/cli.py)、[`tbdvoice/_cli_runtime.py`](../tbdvoice/_cli_runtime.py) | Click 命令、运行参数、角色与音色选择、终端字幕和计时显示 |
| [`tbdvoice/core/session.py`](../tbdvoice/core/session.py) | 连接录音、识别、回复和播放，处理打断与会话退出 |
| [`tbdvoice/core/conversation.py`](../tbdvoice/core/conversation.py) | 提示词组合、对话历史、文本流、会话控制标记和 TTS 协调 |
| [`tbdvoice/speech/recognition.py`](../tbdvoice/speech/recognition.py)、[`funasr.py`](../tbdvoice/speech/funasr.py) | 停句、预览与定稿策略，和本地 Fun-ASR 进程通信 |
| [`tbdvoice/speech/audio.py`](../tbdvoice/speech/audio.py)、[`echo.py`](../tbdvoice/speech/echo.py) | PCM 录放、设备时钟、有声起点和回声抑制 |
| [`tbdvoice/providers/qwen/`](../tbdvoice/providers/qwen/) | 千问聊天、流式合成、音色注册与就绪查询 |
| [`tbdvoice/roles/`](../tbdvoice/roles/) | 角色提示词和模板、角色包导入导出以及本机音色记录 |
