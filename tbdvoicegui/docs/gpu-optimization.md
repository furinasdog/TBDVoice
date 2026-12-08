# GPU 解码优化与 TensorRT 评估

## 已启用的 CUDA 路径

环境为 RTX 5070 Laptop GPU（8 GB）、NVIDIA 驱动 617.14、ONNX Runtime 1.32.0 官方 CUDA 12 构建及随包 CUDA 12.8/cuBLAS。GUI 不调用 Python 或 TensorRT SDK。

- 单个 ASR 会话持有固定分配的 KV slab（112 MiB）和 delta 暂存（112 MiB），不在每个 Token 重建缓存分配。
- 所有 KV 输入、delta 输出与 Token 输出通过 GPU OrtValue / I/O Binding 绑定。delta 由 D2D 复制写入 KV 的对应位置，不经过 CPU。
- 同一 CUDA 流安排推理与复制。取消后同步流，再清除绑定和复用分配，防止仍在执行的 GPU 工作访问已释放内存。
- 词表投影仅计算最后一个隐藏状态，GPU ArgMax 使用首个最大值的规则，与原 CPU 选择保持一致。GPU 同时检查 NaN / Infinity。
- 每步显式下载为 Token 的 8 字节与状态的 4 字节；词表 logits 和 KV 数据不再下载。形状控制节点仍可能涉及小型内部复制，词嵌入仍在 CPU 生成后上传。
- 常驻的是分配；每段新语音、每轮累计预览都清零 KV 内容，避免不正确复用非流式模型的旧状态。

## 本机延迟与正确性

相同音频、相同热词，先热身一次再测三次，记录整个 `TranscribeAsync` 的中位数；不含模型加载，不开启 profiling。

| 音频 | 时长 | 0.5.0 基线 | 常驻 KV + GPU Token | 耗时减少 |
| --- | ---: | ---: | ---: | ---: |
| 布洛妮娅参考音频 | 10.09 s | 1101.8 ms | 679.4 ms | 38.3% |
| 三月七参考音频 | 8.76 s | 807.0 ms | 514.3 ms | 36.3% |

原始测量位于 `artifacts/gpu-optimization/baseline.json` 和 `resident.json`。这是本机小样本结果，不代表其他设备或所有语音的速度。

20 组比较覆盖两份音频的 0.6 / 1.2 / 2.4 / 4.8 秒前缀及完整音频，每种包含空热词与角色热词。常驻缓存与同图主机缓存参考路径的 Token 序列、转写文字完全一致；完整音频文字也与 0.5.0 基线一致。另验证取消、再次转写、分配复用和标量回读大小。记录为 `artifacts/gpu-optimization/accuracy.json`。

这些检查验证本次计算图、缓存和选择实现没有改变样本结果，不等于泛化识别准确率或 INT8 校准质量的证明。

## TensorRT：评估完成，未启用

已检查本机环境，再将 NVIDIA 官方 TensorRT 10.13.3.9 Windows CUDA 12.9 SDK 暂存到 `.work/tensorrt-10.13.3.9`。该版本与当前 ORT 的 `nvinfer_10.dll` 接口匹配，实验在独立进程执行，不修改系统 PATH，也不把 SDK 分发到 GUI 包。

FP16 实验使用 TensorRT 优先、CUDA 回退、512 MiB workspace、引擎缓存、LayerNorm FP32 回退，并将 Softmax、ReduceMean、Pow、Sqrt、Div 等敏感算子留在 CUDA。显式形状 profile 首次因动态子图中间输入缺少 profile 被拒绝；改用自动 profile 后建出了融合引擎，profiling 记录到 196 次 TensorRT 执行事件。但第一份真实语音产生非有限数值，GPU 数值检查阻止了错误转写，`evaluation.json` 中 `accepted=false`。

INT8 则以与现有导出一致的两个最小算子图实测。注册 TensorRT INT8 后，`MatMulInteger` 和 `DynamicQuantizeLinear` 均仍由 CPU 执行；parser 拒绝了动态量化算子。结果保存在 `tensorrt/int8-operators.json`。现有动态量化模型不能靠打开 `trt_int8_enable` 直接得到 TensorRT INT8 加速。

因此正式版不启用 TensorRT FP16，也不将未经校准的 INT8 图加入默认路径。后续要推进，需要适合 TensorRT 的 QDQ / 显式量化导出、明确的混合精度约束，以及覆盖实际语音分布的校准和独立验收数据；不能用这两份参考音频替代校准集。[ORT TensorRT 配置与校准要求](https://onnxruntime.ai/docs/execution-providers/TensorRT-ExecutionProvider.html)

## 复现

```powershell
dotnet run --project tests/TBDVoice.Tests -c Release -- "$PWD" --gpu-accuracy
dotnet run --project tests/TBDVoice.Tests -c Release -- "$PWD" --benchmark artifacts/gpu-optimization/resident.json
dotnet run --project tests/TBDVoice.Tests -c Release -- "$PWD" --cuda
```

TensorRT 测试入口需传入已准备的 TensorRT 10 与 cuDNN 9 DLL 目录：`--tensorrt <trt-dir> <cudnn-dir>`、`--tensorrt-int8 <trt-dir> <cudnn-dir>`。前者将失败的精度门槛保存为拒绝记录，而非悄悄回退后宣称 TensorRT 成功。

参考：[ORT I/O Binding](https://onnxruntime.ai/docs/api/csharp/api/Microsoft.ML.OnnxRuntime.OrtIoBinding.html)、[ORT CUDA 流配置](https://onnxruntime.ai/docs/execution-providers/CUDA-ExecutionProvider.html)。
