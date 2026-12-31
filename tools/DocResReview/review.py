"""Run the two DocRes paper enhancement tasks on unchanged, aligned inputs."""

import argparse
import hashlib
import importlib.util
import json
import math
import sys
from pathlib import Path
from time import perf_counter

import cv2
import numpy as np
import psutil
import torch


WORKSPACE = Path(__file__).resolve().parents[2]
PREVIOUS = WORKSPACE / "artifacts/challenging-review-20261121"
EXPERIMENT = WORKSPACE / "artifacts/docres-review-20261122"
CHECKPOINT_SHA256 = "1d6a89d754fe1e58ffd1865eab0ef3f03344798d39197b2d9a77ce4fbc8c02fd"
ARCHITECTURE_SHA256 = "4a6f50552cf21c016f3c38f0302ff9c9cea07a38111c219ef9e67279e60d6915"
UPSTREAM_COMMIT = "d3e3a18c7c7ad10e4615ca2eb6a10f83128d8560"
TASKS = ("deshadowing", "appearance")
CASES = {
    **{f"basic-{i:02}": PREVIOUS / "previous-samples" / f"{i:02}" for i in range(1, 5)},
    **{f"new-{i:02}": PREVIOUS / "after" / f"{i:02}" for i in (1, 2, 3, 4, 6)},
}


def sha256(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def load_model(architecture, weights):
    if sha256(architecture) != ARCHITECTURE_SHA256 or sha256(weights) != CHECKPOINT_SHA256:
        raise ValueError("Unexpected DocRes code or checkpoint SHA256")

    spec = importlib.util.spec_from_file_location("docres_restormer", architecture)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    model = module.Restormer(
        inp_channels=6,
        out_channels=3,
        dim=48,
        num_blocks=[2, 3, 3, 4],
        num_refinement_blocks=4,
        heads=[1, 2, 4, 8],
        ffn_expansion_factor=2.66,
        bias=False,
        LayerNorm_type="WithBias",
        dual_pixel_task=True,
    )
    checkpoint = torch.load(weights, map_location="cpu", weights_only=True)
    state = {name.removeprefix("module."): value for name, value in checkpoint["model_state"].items()}
    model.load_state_dict(state, strict=True)
    return model.eval()


def task_prompt(image, task):
    # Equivalent to the image inputs consumed by the two official prompt functions.
    # Source: DocRes inference.py at UPSTREAM_COMMIT (MIT, Copyright Jiaxin Zhang).
    prompt_size = (1024, 1024)
    paper = cv2.resize(image, prompt_size)
    kernel = np.ones((7, 7), dtype=np.uint8)
    planes = []
    for plane in cv2.split(paper):
        background = cv2.medianBlur(cv2.dilate(plane, kernel), 21)
        if task == "appearance":
            difference = 255 - cv2.absdiff(plane, background)
            background = cv2.normalize(difference, None, 0, 255, cv2.NORM_MINMAX, cv2.CV_8UC1)
        planes.append(background)
    height, width = image.shape[:2]
    return cv2.resize(cv2.merge(planes), (width, height))


def prepare_input(image, task, max_side, memory_format=torch.contiguous_format):
    height, width = image.shape[:2]
    prompt = task_prompt(image, task)
    # Follow upstream square input/ratio projection for images above the cap.
    # 1600 is upstream's cap. Lower values are CPU experiments.
    resized = max(height, width) >= max_side
    if resized:
        model_image = cv2.resize(image, (max_side, max_side))
        model_prompt = cv2.resize(prompt, (max_side, max_side))
        packed = np.concatenate((model_image, model_prompt), axis=2)
        pad_height = pad_width = 0
    else:
        model_image = None
        packed = np.concatenate((image, prompt), axis=2)
        pad_height, pad_width = (-height) % 8, (-width) % 8
        packed = cv2.copyMakeBorder(packed, pad_height, 0, pad_width, 0, cv2.BORDER_REPLICATE)
    tensor = torch.from_numpy(np.ascontiguousarray(packed.transpose(2, 0, 1))).unsqueeze(0).float() / 255
    return tensor.contiguous(memory_format=memory_format), model_image, (pad_height, pad_width)


def restore(model, image, task, max_side, memory_format=torch.contiguous_format):
    height, width = image.shape[:2]
    started = perf_counter()
    tensor, model_image, (pad_height, pad_width) = prepare_input(image, task, max_side, memory_format)
    inference_started = perf_counter()
    with torch.inference_mode():
        prediction = model(tensor).clamp(0, 1)[0].permute(1, 2, 0).numpy()
    inference_ended = perf_counter()
    if not np.isfinite(prediction).all():
        raise ValueError("DocRes returned a non-finite prediction")
    prediction = (prediction * 255).astype(np.uint8)
    if model_image is not None:
        ratio = model_image.astype(np.float32) / np.maximum(prediction, 1).astype(np.float32)
        ratio = cv2.resize(ratio, (width, height))
        output = np.clip(image / np.maximum(ratio, 0.00001), 0, 255).astype(np.uint8)
    else:
        output = prediction[pad_height:, pad_width:]
    return output, {
        "inputSize": [tensor.shape[3], tensor.shape[2]],
        "prepareMs": round((inference_started - started) * 1000, 1),
        "inferenceMs": round((inference_ended - inference_started) * 1000, 1),
        "restoreMs": round((perf_counter() - started) * 1000, 1),
    }


def read_image(path):
    image = cv2.imdecode(np.frombuffer(path.read_bytes(), dtype=np.uint8), cv2.IMREAD_UNCHANGED)
    if image is None or image.dtype != np.uint8 or image.ndim != 3 or image.shape[2] != 3:
        raise ValueError(f"Expected BGR8 image: {path}")
    if image.shape[0] * image.shape[1] > 24_000_000:
        raise ValueError(f"Aligned image exceeds 24 MP: {path}")
    return image


def write_image(path, image):
    succeeded, encoded = cv2.imencode(path.suffix, image)
    if not succeeded:
        raise OSError(f"Could not encode {path}")
    path.write_bytes(encoded.tobytes())


def comparison(images, cell_width=500, cell_height=720):
    caption = 44
    canvas = np.full((cell_height + caption, cell_width * len(images), 3), 241, dtype=np.uint8)
    for index, (label, image) in enumerate(images):
        height, width = image.shape[:2]
        scale = min((cell_width - 20) / width, (cell_height - 12) / height, 1)
        thumb = cv2.resize(image, (max(1, round(width * scale)), max(1, round(height * scale))), interpolation=cv2.INTER_AREA)
        x = index * cell_width + (cell_width - thumb.shape[1]) // 2
        y = caption + (cell_height - thumb.shape[0]) // 2
        canvas[y:y + thumb.shape[0], x:x + thumb.shape[1]] = thumb
        cv2.putText(canvas, label, (index * cell_width + 15, 29), cv2.FONT_HERSHEY_SIMPLEX, 0.64, (32, 32, 32), 1, cv2.LINE_AA)
    return canvas


def write_report(path, data):
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False), encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--upstream", type=Path, default=EXPERIMENT / "upstream")
    parser.add_argument("--weights", type=Path, default=EXPERIMENT / "weights/docres.pkl")
    parser.add_argument("--samples", nargs="+", choices=CASES, default=list(CASES))
    parser.add_argument("--tasks", nargs="+", choices=TASKS, default=list(TASKS))
    parser.add_argument("--size", type=int, default=256)
    parser.add_argument("--threads", type=int, default=4)
    parser.add_argument("--channels-last", action="store_true", help="Try the alternate CPU tensor memory layout")
    args = parser.parse_args()
    if args.size < 128 or args.size > 1600 or args.size % 8 or not 1 <= args.threads <= 8:
        parser.error("Use a multiple of 8 between 128 and 1600, and 1–8 CPU threads")

    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    torch.set_num_threads(args.threads)
    torch.set_num_interop_threads(1)
    cv2.setNumThreads(1)
    start = perf_counter()
    model = load_model(args.upstream / "models/restormer_arch.py", args.weights)
    memory_format = torch.channels_last if args.channels_last else torch.contiguous_format
    model.to(memory_format=memory_format)
    model_ms = round((perf_counter() - start) * 1000, 1)
    report = {
        "upstreamCommit": UPSTREAM_COMMIT,
        "checkpointSha256": CHECKPOINT_SHA256,
        "device": "CPU",
        "precision": "fp32",
        "cpuThreads": args.threads,
        "channelsLastMemoryLayout": args.channels_last,
        "modelSideLimit": args.size,
        "pytorchVersion": torch.__version__,
        "opencvVersion": cv2.__version__,
        "modelLoadMs": model_ms,
        "parameterCount": sum(p.numel() for p in model.parameters()),
        "samples": [],
    }
    process = psutil.Process()
    for label in args.samples:
        folder = CASES[label]
        original_path = folder / "RuntimeOriginalColor.png"
        comfortable_path = folder / "RuntimeComfortable.png"
        original_sha = sha256(original_path)
        image = read_image(original_path)
        comfortable = read_image(comfortable_path)
        if image.shape != comfortable.shape:
            raise ValueError(f"Comparison geometry mismatch: {label}")
        case_output = output / label
        case_output.mkdir()
        images = [("Original color", image), ("Current comfortable", comfortable)]
        sample = {
            "sample": label,
            "original": str(original_path),
            "comfortable": str(comfortable_path),
            "sourceSha256": original_sha,
            "outputSize": [image.shape[1], image.shape[0]],
            "tasks": {},
        }
        for task in args.tasks:
            restored, timings = restore(model, image, task, args.size, memory_format)
            if restored.shape != image.shape:
                raise ValueError("DocRes output dimensions differ from the aligned input")
            destination = case_output / f"{task}.png"
            write_image(destination, restored)
            images.append((f"DocRes {task}", restored))
            sample["tasks"][task] = {**timings, "path": str(destination)}
            print(f"{label} {task}: {timings['restoreMs']:.0f} ms", flush=True)
        if sha256(original_path) != original_sha:
            raise OSError(f"Aligned input changed: {label}")
        write_image(case_output / "comparison.jpg", comparison(images))
        report["samples"].append(sample)
        memory = process.memory_info()
        report["peakWorkingSetMiB"] = round(getattr(memory, "peak_wset", memory.rss) / 2**20, 1)
        write_report(output / "results.json", report)
    print(f"Completed {len(report['samples'])} samples. Model load: {model_ms:.0f} ms.", flush=True)


if __name__ == "__main__":
    sys.dont_write_bytecode = True
    main()
