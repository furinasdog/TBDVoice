The two tiny ONNX graphs isolate the operators in the shipped dynamic INT8 decoder.

- `trt-int8-matmul.onnx`: UINT8 activation × constant INT8 weights → `MatMulInteger`.
- `trt-int8-quantize.onnx`: FP32 activation → `DynamicQuantizeLinear`.

They use ONNX opset 17 and static `[1, 32]` inputs. They test execution-provider support, not recognition accuracy or INT8 calibration quality. Generated with the ONNX helper library; no external model weights are included.
