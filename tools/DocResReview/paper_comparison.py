"""Compare DocRes appearance output with a paper illumination transfer."""

import argparse
import json
from pathlib import Path
from time import perf_counter

import cv2
import numpy as np

from review import comparison, read_image, sha256, write_image, write_report


def paper_level(image, size):
    # Estimate a low-resolution paper surface, filling dark strokes before smoothing.
    thumb = cv2.resize(image, size, interpolation=cv2.INTER_AREA)
    gray = cv2.cvtColor(thumb, cv2.COLOR_BGR2GRAY)
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9, 9))
    surface = cv2.morphologyEx(gray, cv2.MORPH_CLOSE, kernel)
    return cv2.GaussianBlur(surface.astype(np.float32), (0, 0), 2.5)


def transfer_paper_light(source, restored):
    """Transfer the smooth brightness change to the original pixels."""
    height, width = source.shape[:2]
    scale = min(1, 256 / max(height, width))
    size = (max(1, round(width * scale)), max(1, round(height * scale)))
    paper_before = paper_level(source, size)
    paper_after = np.minimum(paper_level(restored, size), 244)
    gain = np.clip(paper_after / np.maximum(paper_before, 80), 0.9, 1.6)
    gain = cv2.resize(gain, (width, height))
    # One gain for all channels preserves the original hues up to 8-bit rounding.
    np.minimum(gain, 250 / np.maximum(source.max(axis=2), 1).astype(np.float32), out=gain)
    scaled = source * gain[:, :, None]
    return np.rint(scaled, out=scaled).astype(np.uint8)


def center_stats(image):
    height, width = image.shape[:2]
    inner = image[height // 20:height - height // 20, width // 20:width - width // 20]
    luma = cv2.cvtColor(inner, cv2.COLOR_BGR2GRAY)
    return {
        "medianLuma": int(np.median(luma)),
        "nearWhitePercent": round(float(100 * (inner.min(axis=2) >= 252).mean()), 2),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reports", type=Path, nargs="+", required=True)
    parser.add_argument("--current-clean", type=Path, help="Directory holding current Clean baselines by sample label")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=False)
    cv2.setNumThreads(1)
    data = {"paperLumaCap": 244, "gainBounds": [0.9, 1.6], "samples": []}
    rows = {}
    detail_rows = {}
    details = {
        "basic-02": (0.06, 0.54, 0.92, 0.71),
        "new-02": (0.11, 0.085, 0.89, 0.26),
        "new-04": (0.12, 0.23, 0.91, 0.43),
    }
    for report_path in args.reports:
        report = json.loads(report_path.read_text(encoding="utf-8"))
        for sample in report["samples"]:
            if "appearance" not in sample["tasks"]:
                continue
            label = sample["sample"]
            case_output = args.output / label
            case_output.mkdir()
            if sha256(Path(sample["original"])) != sample["sourceSha256"]:
                raise ValueError(f"Input was changed since the DocRes run: {label}")
            source = read_image(Path(sample["original"]))
            baseline_path = args.current_clean / label / "Clean.png" if args.current_clean else None
            has_clean = baseline_path is not None and baseline_path.is_file()
            baseline = read_image(baseline_path if has_clean else Path(sample["comfortable"]))
            appearance = read_image(Path(sample["tasks"]["appearance"]["path"]))
            if source.shape != baseline.shape or source.shape != appearance.shape:
                raise ValueError(f"Image dimensions differ: {label}")

            started = perf_counter()
            guided = transfer_paper_light(source, appearance)
            projection_ms = (perf_counter() - started) * 1000
            write_image(case_output / "guided.png", guided)
            images = [
                ("Original color", source),
                ("Current clean" if has_clean else "Current comfortable", baseline),
                ("DocRes appearance", appearance),
                ("DocRes paper light", guided),
            ]
            write_image(case_output / "comparison.jpg", comparison(images))
            if label in details:
                left, top, right, bottom = details[label]
                height, width = source.shape[:2]
                x1, y1, x2, y2 = round(left * width), round(top * height), round(right * width), round(bottom * height)
                cropped = [(name, image[y1:y2, x1:x2]) for name, image in images]
                detail_rows[label] = comparison(cropped, cell_height=190)
                rows[label] = comparison(images, cell_width=405, cell_height=525)
                write_image(case_output / "detail.jpg", detail_rows[label])
            data["samples"].append({
                "sample": label,
                "sourceSha256": sample["sourceSha256"],
                "baseline": "clean" if has_clean else "comfortable",
                "projectionMs": round(projection_ms, 1),
                "interiorStats": {name: center_stats(image) for name, image in images},
            })
    if rows:
        write_image(args.output / "representative-pages.jpg", cv2.vconcat([rows[label] for label in details if label in rows]))
        write_image(args.output / "representative-details.jpg", cv2.vconcat([detail_rows[label] for label in details if label in detail_rows]))
    write_report(args.output / "comparison.json", data)
    print(f"Compared {len(data['samples'])} DocRes results.", flush=True)


if __name__ == "__main__":
    main()
