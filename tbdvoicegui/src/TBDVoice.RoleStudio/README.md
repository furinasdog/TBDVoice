# TBDVoice 角色制作器

Windows x64 独立桌面程序。完整解压后运行 TBDVoice.RoleStudio.exe。便携发行版已包含 .NET 桌面运行时，无需 Python、CUDA 或对话客户端。

开始页可打开最近编辑过的角色、打开角色文件夹，或导入角色 ZIP。创建向导依次填写角色信息、Markdown 设定、参考音频和保存位置；角色会保存到独立目录。

与 CLI、GUI 统一使用 v2 role.json。旧 TOML 只在首次打开时迁移，原件备份为 .role-migration/*.bak，随后只读取 JSON，不再保留两份活动配置。

编辑区采用资源管理器、文件标签和状态栏布局：

- role.json：默认按固定字段编辑，也可切换到 JSON 源码。两种视图同步，保留自定义扩展字段和旧媒体配置。
- 提示词与 CREDITS.md：Markdown 编辑，带行号、语法高亮、撤销和查找。底部「编辑 / 分栏 / 预览」Tab 切换视图，不清空文档和编辑历史。
- references：导入、试听、移除参考音频；导入时只重采样为 24 kHz 单声道 PCM WAV，不变调、不修改源文件。提供参考音频时总长应为 5–60 秒；不提供时客户端使用默认音色。

Ctrl+S 保存全部文件，Ctrl+F 在文本编辑器中查找，Ctrl+N 创建角色，Ctrl+O 打开角色目录，Ctrl+Shift+E 导出 ZIP。底部校验状态可展开问题列表。修改未保存时，离开编辑区会弹窗询问；保存时发现外部修改会停止，防止覆盖。

导出前校验角色结构、提示词变量和音频时长。导出的 ZIP 可直接导入 TBDVoice 对话客户端，由客户端按其百炼账号自动准备音色。

最近记录位于 %LOCALAPPDATA%/TBDVoice.RoleStudio/recent.json，移除记录不会删除角色。角色文件保存于创建时所选目录。
