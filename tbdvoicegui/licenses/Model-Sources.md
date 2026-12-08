# 模型来源与修改记录

这些模型是独立的数据资源，不因随应用提供而改变其原始许可。文件摘要、下载地址及转换参数见 models/manifest.json；可选 CUDA 包使用 models/cuda-manifest.json。

- Fun-ASR-Nano-2512：FunAudioLLM / Tongyi Lab，官方模型卡声明 Apache-2.0。模型卡：https://huggingface.co/FunAudioLLM/Fun-ASR-Nano-2512/tree/272c57b82523ada6fd87095e955f8e29100979ab
- INT8 ONNX 导出：csukuangfj / sherpa-onnx，固定版本 https://huggingface.co/csukuangfj/sherpa-onnx-funasr-nano-int8-2025-12-30/tree/6f16bd378457e13f36ccf3910df9017f96c346fb 。保留原始模型和导出项目的来源；未更改该包的 CPU 权重。
- FP16 ONNX 导出来源：https://huggingface.co/csukuangfj/sherpa-onnx-funasr-nano-fp16-2025-12-30/tree/6674f96e8553f5e33c09997b551dc563d817bc02 。可选 llm.cuda.onnx 由本项目 Prepare-CudaModel.py 转换：保留 FP16 存储，使用 FP32 计算，修改缓存接口及 GPU Token 选择；原始文件和生成文件 SHA-256 均记录在清单中。此为已修改的导出图。
- Qwen3-0.6B tokenizer：Qwen，Apache-2.0，https://huggingface.co/Qwen/Qwen3-0.6B/tree/c1899de289a04d12100db370d81485cdf75e47ca
- Silero VAD：Silero Team，MIT，模型来自 sherpa-onnx 的 asr-models 发布；原始许可 https://github.com/snakers4/silero-vad/blob/446da2ad95fc90d67a3b12e12ea3f5410b9b3ec4/LICENSE 。

Apache-2.0 全文见 Models-Apache-2.0.txt，Silero MIT 全文见 Silero-VAD-MIT.txt。导出格式参考项目 sherpa-onnx 为 Apache-2.0：https://github.com/k2-fsa/sherpa-onnx 。
