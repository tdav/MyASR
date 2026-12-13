"""Screen alternative engines on dev, never use their hypotheses as ground truth."""

import json
import sys
import time
from pathlib import Path

from fetch_eval import CACHE


def run(which, manifest, out):
    if which == "multi":
        import onnx_asr
        import onnxruntime as ort

        opt = ort.SessionOptions()
        opt.intra_op_num_threads = 3
        engine = onnx_asr.load_model(
            "gigaam-multilingual-v2-e2e-rnnt",
            path=CACHE / "multi",
            quantization="int8",
            sess_options=opt,
            providers=["CPUExecutionProvider"],
        )

        def recognize(file):
            return engine.recognize(str(file), language="ru-en")
    else:
        from faster_whisper import WhisperModel

        engine = WhisperModel(
            str(CACHE / "whisper"),
            device="cpu",
            compute_type="int8",
            cpu_threads=4,
            local_files_only=True,
        )

        def recognize(file):
            parts, _ = engine.transcribe(
                str(file), language="ru", beam_size=3, condition_on_previous_text=False
            )
            return " ".join(p.text for p in parts)

    with out.open("w", encoding="utf8") as writer:
        for line in manifest.read_text(encoding="utf8").splitlines():
            path = line.split("\t")[0]
            start = time.monotonic()
            text = recognize(manifest.parent / path)
            print(
                json.dumps(
                    {"path": path, "text": text, "elapsed": time.monotonic() - start},
                    ensure_ascii=False,
                ),
                file=writer,
                flush=True,
            )


if __name__ == "__main__":
    run(sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3]))
