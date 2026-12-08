# 角色包格式 v2

CLI、GUI 和角色制作器统一使用 `role.json`，字段名采用下列 v2 JSON 结构。ZIP 根目录包含一份 `role.json`，也支持单层目录包装。示例：

```json
{
  "formatVersion": 2,
  "id": "example",
  "name": "角色名",
  "description": "角色介绍",
  "source": "角色所属作品或原创世界观",
  "author": "角色包制作者",
  "license": "素材许可或使用说明",
  "prompt": "prompt.md",
  "accent": "#62548B",
  "greeting": "你好。",
  "hotwords": ["角色名"],
  "voiceRevision": "reference-v1",
  "promptTemplate": "jinja2",
  "parameters": { "scene": "休息室" },
  "promptOverrides": {}
}
```

提示词与 `promptOverrides` 中的对话规则均支持 `{{ date }}`、`{{ time }}` 和 `parameters` 中的字符串变量。`promptOverrides.dialogue`、`promptOverrides.output` 分别覆盖默认对话方式与输出规则。`promptTemplate` 默认是 `"jinja2"`，显式设置为 `null` 时关闭模板并保持纯文本；关闭模板时不能设置参数。GUI 只支持简单变量，其他 Jinja 语法会明确报错，CLI 仍支持受限沙箱中的控制流和过滤器。

`source`、`author`、`license` 为可选来源元数据。CLI 可额外使用 `ttsModel` 指定角色合成模型，字段会在 GUI / 制作器读写和导出时保留。自定义扩展字段同样保留。账号本地的 `voice` / `voiceState` 不进入导出包。

当前界面仅展示对话，不读取或展示角色头像、立绘、场景和视频。旧包中的媒体字段可保留以兼容导入导出；自带包不包含这些媒体。参考音频放在 `references/*.wav`，开启朗读后自动转换为 24 kHz 单声道 PCM16 WAV，并自动上传创建音色，总长限制为 5–60 秒。

`voiceRevision` 为可选的参考音频修订号（0–64 个字母、数字、点、下划线或连字符）。音色缓存同时包含参考 WAV 的内容摘要、修订号与转换版本；修改同名 WAV 也会创建新的音色。显式更新修订号后不会沿用旧版未带摘要的音色 ID。自带素材更新通过 `roles/reference-updates.json` 按旧文件 SHA-256 匹配，仅升级仍使用已知默认参考音频的角色，并保留用户修改过的提示词与音频。

TOML 仅用于一次性迁移旧输入，不作为活动配置格式。打开旧角色库、制作器打开旧目录或导入旧 ZIP 时，转换为 `role.json` 后才读取。旧目录原件备份为 `.role-migration/*.bak`，移除活动 `role.toml`；已有 JSON 字段优先，缺失的旧扩展配置会保留。CLI 也提供 `tbdvoice role migrate <目录>`。所有新建、保存及导出均只有 JSON。角色 ID 冲突会拒绝导入，不覆盖已有角色。

导出只包含清单、提示词、清单引用的媒体、WAV 参考音频及 `CREDITS.md`。账号配置始终留在用户目录。导入限制 1 GiB、4096 项，拒绝目录穿越、绝对路径、Windows 设备名、文件链接和重复路径；暂存校验成功后才发布到角色库。
