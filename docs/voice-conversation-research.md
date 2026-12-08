# 《Whispers from the Star》公开对话参考

实际运行行为见[语音链路](voice-pipeline.md)，测量口径和后续验证见[延迟基线](voice-benchmarks.md)。

## 公开资料里能核对的表现

- Anuttacon 把开放式语音对话作为玩法。官网描述了随玩家措辞与语气变化的角色反应，Steam 页面说明配音表现曾与演员合作制作。官方发布的实机预览提供了正片片段，可参考角色怎样回应玩家和当下情境。[游戏官网](https://wfts.anuttacon.com/) · [Steam 商店页](https://store.steampowered.com/app/3730100/Whispers_from_the_Star/) · [官方实时对话预览](https://www.youtube.com/watch?v=3MGE0WVS0m0)
- 可读的公开录像转写中，角色收到明确建议时会直接回应，有顾虑时说明当下的具体原因。寒暄和决定有时只用一小句，被问到处境时会说得更长。会话结束前也有一句与情境有关的告别。转写来自发布者上传的实机片段，可以用来比较措辞和句长，无法据此精确测量语音间隔。[公开实机片段及转写](https://www.linkedin.com/posts/tencentrtc_conversationalai-gameinnovation-tencentrtc-activity-7370798564056354816-CDyJ)
- 开发者公告中的暂停与恢复指关闭应用后续接视频通话。这些公开资料没有提供角色说话时插话的触发条件、回声抑制方式或可复核的打断延迟。[开发者更新公告](https://steamcommunity.com/app/3730100/allnews/)

## 在 TBDVoice 里如何应用

- 先接住用户刚说的具体内容。闲聊、确认和告别通常说一到两句，复杂问题按需多说。选择日常口语，句子读到一半也应容易听懂。追问应取决于情境，情绪可以靠措辞和轻重传达。可以用“你昨晚没睡啊，难怪这么累。先歇会儿吧”这种原创台词做验收，检查回复是否贴住用户提到的细节。
- 用户在一句话中犹豫或停顿时，结合声音和已识别内容判断是否仍在说。输出期间继续收音，验收时分别测试短附和、扬声器回声、明确插话和听不清的发言。真正接过话时停止旧回复，并把之后说完的内容用于下一轮。相关研究把句中停顿与说完、短附和与抢到话轮视为不同现象，这些论文提供独立依据。[自然停句研究](https://www.isca-archive.org/interspeech_2022/chang22_interspeech.html) · [重叠语音与话轮研究](https://www.isca-archive.org/interspeech_2023/ekstedt23b_interspeech.html)
- 分别测量用户说完到首个有声音频，以及用户插话到旧音频停止。使用普通闲聊、半句停顿、短纠正和自然告别回归，用真实麦克风与扬声器确认外放表现。人类自然会话研究支持缩短空白并减少不必要的重叠，具体阈值由本项目实测决定。[十种语言的自然话轮研究](https://pmc.ncbi.nlm.nih.gov/articles/PMC2705608/)
