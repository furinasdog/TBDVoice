# TBDVoice

本地语音识别、千问对话与流式语音合成。

包含 Python CLI、C# / WPF 对话客户端，以及独立的角色制作器。三者共用 v2 JSON 角色格式，支持流式对话、语音输入、朗读和对话打断。

| 入口 | 适用场景 | 文档 |
| --- | --- | --- |
| Python CLI | 终端语音对话与音色管理 | 下方说明与 [语音链路](docs/voice-pipeline.md) |
| Windows 对话客户端 | 首次设置、文字聊天、实时转写与自动音色准备 | [GUI 文档](tbdvoicegui/README.md) |
| Role Studio | 创建角色、编辑 JSON / Markdown、参考音频与角色 ZIP | [角色制作器文档](tbdvoicegui/src/TBDVoice.RoleStudio/README.md) |

源码仓库不附带 API Key、模型权重、第三方运行库、游戏参考语音或个人数据。角色文字模板可直接用于编辑与格式演示；需要复刻音色时自行提供有权使用的参考录音。Windows GUI 在没有参考音频时使用默认音色。模型准备与构建步骤见对应文档。

## 许可

原创代码与文档按 **GPL-3.0-or-later** 开源，完整条款见 [LICENSE](LICENSE)，项目声明见 [NOTICE](NOTICE)。第三方依赖、图标、人物设定及商标继续受各自权利与许可约束，详见 [第三方清单](THIRD_PARTY_NOTICES.md)。

参与开发与测试见 [CONTRIBUTING.md](CONTRIBUTING.md)，安全问题见 [SECURITY.md](SECURITY.md)。

## 文档

- [语音链路与本地配置](docs/voice-pipeline.md) · 启动所需资源、停句与打断行为、模块入口。
- [延迟基线与回归验证](docs/voice-benchmarks.md) · 测量口径、复测方法、已知问题和优化顺序。
- [公开对话研究笔记](docs/voice-conversation-research.md) · 《Whispers from the Star》的公开参考和设计依据。

## Conda 环境

当前环境定义使用 Windows、CUDA 12.8 版 PyTorch 和 Conda。在项目根目录创建环境，再按[本地配置](docs/voice-pipeline.md#本地配置)准备 Fun-ASR、Silero VAD 权重和千问 API Key。

```powershell
conda env create --prefix .\.conda --file environment.yml
conda run --no-capture-output --prefix .\.conda tbdvoice --timings
```

已有 `.conda` 时可用 `conda activate .\.conda` 后直接运行 `tbdvoice`。运行 `tbdvoice devices` 可查看麦克风和扬声器的编号。

CLI 启动时通过 tqdm 显示 Fun-ASR 的当前预热阶段和累计耗时。进度条在运行环境加载、模型加载、GPU 预热完成时推进，显示「已就绪」后才开始监听麦克风。标准错误输出被重定向时，每个阶段记录一行。

收音时显示本地转写，停句后自动提交。播放回复时可以插话，`--timings` 显示每轮用时及估计的打断延迟。当前停句规则、短语气词行为和外放限制见[会话行为](docs/voice-pipeline.md#会话行为)。

模型判断对话结束时会输出 `<exit>`。CLI 收到回复末尾的标记后，会播完已有告别语再关闭会话。口语提示词参考了公开实机对话中按情境调整句长、直接接话和自然收尾的做法。[公开对话研究笔记](docs/voice-conversation-research.md)

默认对话模型为 `qwen4-35b-a3b`，默认流式合成为 `qwen-audio-3.1-tts-flash`。`--llm-model` 和 `--tts-model` 可覆盖对应模型。对白在送往字幕和语音合成前会按流过滤 emoji。

## 角色

默认角色是成年布洛妮娅，ID 为 `bronya`。首次打开角色库时，如果 `roles/bronya/` 缺失，程序会复制内置模板。之后可以直接编辑这份角色，程序会保留已有的目录和修改。

```powershell
tbdvoice role list
tbdvoice role create
tbdvoice --role 伙伴
tbdvoice role export 伙伴 .\伙伴.zip
tbdvoice role import .\收到的角色.zip
```

`role create` 询问名称，在 `roles/<角色 ID>/` 生成 `role.json`、`prompt.md` 和 `references/`，并用 VS Code 或文件资源管理器打开目录。CLI、GUI 和角色制作器统一使用 v2 JSON 清单及相同的字段名。角色包 ZIP 包含配置、提示词和参考音频；媒体引用、来源说明和扩展元数据会保留，账号音色 ID 不导出。导入也写入 `roles/`。导出示例假设目标 ZIP 尚不存在。

旧 TOML 仅作为一次性迁移输入：打开旧角色库或导入旧 ZIP 后转换为 `role.json`，不再并行读取两种配置。本地迁移原件保存在角色目录的 `.role-migration/*.bak`，随后移除活动的 `role.toml`；已有 JSON 内容优先保留。也可执行 `tbdvoice role migrate roles` 显式迁移旧目录。

所有角色统一从 `roles/` 加载，`--role` 接受目录 ID 或显示名称。用 `tbdvoice role list` 查看当前工作区已有的角色。若已安装三月七，可用 `tbdvoice --role march-7th` 启动，或用 `tbdvoice role export march-7th .\march-7th.zip` 导出供其他工作区导入。

角色的 `prompt.md` 可以用「身边人的近况」记录剧中同伴的去向、来往和角色掌握的消息。布洛妮娅以《后崩坏书》第二章为角色背景，采用主线第四十二章尾声交代的人物近况作为闲聊参考。

### 合成音色

每个角色在每个合成模型下保存一个音色。用 `--tts-model` 切换模型时，CLI 会查找该模型的音色。首次使用没有音色的模型时，CLI 询问是否把 `references/` 中的参考音频上传到阿里云。目录为空时可输入文件路径。阿里云返回音色 ID 后立即保存，下次启动可以继续查询尚在部署的音色。已有的单音色 JSON 可直接读取，保存新音色时会更新为多模型格式。

```powershell
tbdvoice --role 三月七 --tts-model cosyvoice-v3-flash
tbdvoice enroll --role 三月七 --tts-model cosyvoice-v3-flash
```

角色音色统一保存在 `.tbdvoice/voice.json`，按角色 ID 和合成模型区分。每个角色的参考音频放在其目录下的 `references/`。导出的角色 ZIP 包含提示词和参考音频，账号音色 ID 保存在本机。云服务读取 `DASHSCOPE_API_KEY` 或项目根目录的 `key.txt`。

### 提示词模板

软件内置「对话方式」和「输出」提示词。`prompt.md` 用于写角色性格、背景和人物近况。角色配置统一在 `role.json` 编辑，例如：

```json
{
  "formatVersion": 2,
  "id": "example",
  "name": "示例角色",
  "prompt": "prompt.md",
  "promptTemplate": "jinja2",
  "parameters": { "scene": "星穹列车" },
  "promptOverrides": {
    "dialogue": "在 {{ scene }} 用平静的语气接话。通常一句就够。",
    "output": "只说可以直接朗读的粤语对白。"
  }
}
```

会话协议独立处理 `<exit>` 标记和 emoji 过滤。

`promptOverrides` 每项完整替换对应的一段，省略时使用默认值。v2 JSON 默认启用模板，也可显式设置 `promptTemplate` 为 `"jinja2"`；设为 `null` 时保留纯文本，且不设置 `parameters`。`prompt.md` 与对话规则均支持 `{{ date }}`、`{{ time }}` 和 `{{ scene }}`。跨 CLI / GUI 使用的角色建议采用这类简单变量；CLI 的 Jinja2 控制流和过滤器不在 GUI 支持范围内。会话启动时从电脑读取本地日期和时间，用可重复的 `--param NAME=VALUE` 覆盖自定义参数，例如聊天场景。完整格式见 [角色包规范](tbdvoicegui/docs/role-format.md)。

```powershell
tbdvoice --role 三月七 --param scene=观景车厢
tbdvoice --prompt .\prompt.md --prompt-template jinja2
```

## 本地测试

测试将在本地使用测试夹具覆盖 CLI、角色包、提示词、识别进程协议和会话行为。

```powershell
conda run --no-capture-output --prefix .\.conda python -m unittest discover -s tests
```
