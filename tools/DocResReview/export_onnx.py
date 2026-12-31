"""Export a 128px DocRes graph and an input/output pair for the C# CPU probe."""

import argparse
from pathlib import Path

import onnx
import torch

from review import CASES, EXPERIMENT, CHECKPOINT_SHA256, UPSTREAM_COMMIT, load_model, prepare_input, read_image, sha256, write_report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)

    torch.set_num_threads(4)
    torch.set_num_interop_threads(1)
    model = load_model(EXPERIMENT / "upstream/models/restormer_arch.py", EXPERIMENT / "weights/docres.pkl")
    source_path = CASES["basic-02"] / "RuntimeOriginalColor.png"
    image = read_image(source_path)
    tensor, _, _ = prepare_input(image, "appearance", 128)
    if tuple(tensor.shape) != (1, 6, 128, 128):
        raise ValueError("Unexpected DocRes export fixture shape")
    with torch.inference_mode():
        expected = model(tensor)

    model_path = output / "docres-128-fp32.onnx"
    torch.onnx.export(
        model, (tensor,), model_path, opset_version=17, dynamo=False,
        input_names=["image_and_prompt"], output_names=["restored"],
    )
    onnx.checker.check_model(model_path)
    (output / "input.f32").write_bytes(tensor.numpy().astype("<f4", copy=False).tobytes())
    (output / "pytorch-output.f32").write_bytes(expected.numpy().astype("<f4", copy=False).tobytes())
    write_report(output / "export.json", {
        "upstreamCommit": UPSTREAM_COMMIT,
        "checkpointSha256": CHECKPOINT_SHA256,
        "onnxSha256": sha256(model_path),
        "onnxBytes": model_path.stat().st_size,
        "opset": 17,
        "inputSize": list(tensor.shape),
        "outputSize": list(expected.shape),
        "fixtureSource": str(source_path),
        "fixtureSourceSha256": sha256(source_path),
        "task": "appearance",
    })
    print(f"Exported and checked {model_path}", flush=True)


if __name__ == "__main__":
    main()
