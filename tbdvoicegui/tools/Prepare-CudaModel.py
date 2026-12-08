"""Build a numerically safe CUDA graph from the pinned upstream FP16 weights.

Offline asset preparation only. The C# application does not invoke Python.
"""
from __future__ import annotations

import hashlib
import argparse
from pathlib import Path

import onnx
from onnx import TensorProto, helper, numpy_helper

ROOT = Path(__file__).resolve().parents[1]
SOURCE_HASH = "2bb5d74cc735a5f1b23163203b5b9528bfac4285ebb89e2f38db7d1fdb30bb2c"


def sha256(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--replace", action="store_true", help="Replace a previously generated graph atomically")
    args = parser.parse_args()
    source = ROOT / "models/llm.fp16.onnx"
    target = ROOT / "models/llm.cuda.onnx"
    if sha256(source) != SOURCE_HASH:
        raise ValueError("Upstream FP16 model checksum mismatch")
    if target.exists() and not args.replace:
        raise FileExistsError(f"Existing model was not overwritten: {target}")
    model = onnx.load(source)
    # Preserve half-precision storage; ORT folds these constant casts on session creation.
    # Arithmetic and caches use FP32 to avoid FP16 reduction overflow on real audio embeddings.
    replacements = {}
    casts = []
    for tensor in model.graph.initializer:
        if tensor.data_type == TensorProto.FLOAT16:
            name = tensor.name + "__cuda_fp32"
            replacements[tensor.name] = name
            casts.append(helper.make_node("Cast", [tensor.name], [name], name=name, to=TensorProto.FLOAT))
    for value in [*model.graph.input, *model.graph.output, *model.graph.value_info]:
        if value.name not in replacements and value.type.tensor_type.elem_type == TensorProto.FLOAT16:
            value.type.tensor_type.elem_type = TensorProto.FLOAT
    for node in model.graph.node:
        for index, name in enumerate(node.input):
            node.input[index] = replacements.get(name, name)
        for attr in node.attribute:
            if node.op_type == "Cast" and attr.name == "to" and attr.i == TensorProto.FLOAT16:
                attr.i = TensorProto.FLOAT
            if attr.type == onnx.AttributeProto.TENSOR and attr.t.data_type == TensorProto.FLOAT16:
                attr.t.CopyFrom(numpy_helper.from_array(numpy_helper.to_array(attr.t).astype("float32"), attr.t.name))
    nodes = list(model.graph.node)
    del model.graph.node[:]
    model.graph.node.extend([*casts, *nodes])
    # Only the last hidden state contributes to greedy selection. Avoid projecting every prefill position.
    heads = [node for node in model.graph.node if node.op_type == "MatMul" and "lm_head" in node.name]
    if len(heads) != 1:
        raise ValueError("Expected exactly one final vocabulary projection")
    head = heads[0]
    gather = helper.make_node("Gather", [head.input[0], "gpu_last_position"], ["gpu_last_hidden"], name="gpu_last_hidden", axis=1)
    head.input[0] = "gpu_last_hidden"
    index = list(model.graph.node).index(head)
    model.graph.node.insert(index, gather)
    model.graph.initializer.extend([
        helper.make_tensor("gpu_last_position", TensorProto.INT64, [1], [-1]),
        helper.make_tensor("gpu_last_scalar", TensorProto.INT64, [], [-1]),
        helper.make_tensor("gpu_axis_one", TensorProto.INT64, [1], [1]),
    ])
    logits = model.graph.output[0].name
    model.graph.node.extend([
        helper.make_node("Gather", [logits, "gpu_last_scalar"], ["gpu_token_logits"], name="gpu_token_logits", axis=1),
        helper.make_node("ArgMax", ["gpu_token_logits"], ["next_token"], name="gpu_next_token", axis=1, keepdims=0, select_last_index=0),
        helper.make_node("IsNaN", ["gpu_token_logits"], ["gpu_nan"], name="gpu_nan"),
        helper.make_node("IsInf", ["gpu_token_logits"], ["gpu_inf"], name="gpu_inf"),
        helper.make_node("Or", ["gpu_nan", "gpu_inf"], ["gpu_invalid"], name="gpu_invalid"),
        helper.make_node("Cast", ["gpu_invalid"], ["gpu_invalid_float"], name="gpu_invalid_float", to=TensorProto.FLOAT),
        helper.make_node("ArgMax", ["gpu_invalid_float"], ["gpu_bad_index"], name="gpu_bad_index", axis=1, keepdims=1, select_last_index=0),
        helper.make_node("GatherElements", ["gpu_invalid_float", "gpu_bad_index"], ["gpu_bad_value"], name="gpu_bad_value", axis=1),
        helper.make_node("Squeeze", ["gpu_bad_value", "gpu_axis_one"], ["gpu_bad_scalar"], name="gpu_bad_scalar"),
        helper.make_node("Cast", ["gpu_bad_scalar"], ["non_finite"], name="gpu_non_finite", to=TensorProto.INT32),
    ])
    cache_outputs = list(model.graph.output)[1:]
    del model.graph.output[:]
    model.graph.output.extend([
        helper.make_tensor_value_info("next_token", TensorProto.INT64, ["batch"]),
        helper.make_tensor_value_info("non_finite", TensorProto.INT32, ["batch"]),
        *cache_outputs,
    ])
    metadata = {entry.key: entry.value for entry in model.metadata_props}
    metadata.update(cuda_compute="float32", weight_storage="float16", source_sha256=SOURCE_HASH, gpu_token_selection="argmax_first", gpu_cache="resident_delta")
    helper.set_model_props(model, metadata)
    onnx.checker.check_model(model)
    temporary = target.with_suffix(".onnx.tmp")
    try:
        onnx.save(model, temporary)
        temporary.replace(target)
    finally:
        temporary.unlink(missing_ok=True)
    print(f"{target.name} sha256={sha256(target)}")


if __name__ == "__main__":
    main()
