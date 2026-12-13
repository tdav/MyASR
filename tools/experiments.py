"""Development-only experiments. Never train or tune on held-out controls."""

import difflib
import json
import re
from pathlib import Path

import numpy as np
import soundfile as sf
from fetch_eval import BASE


def words(text):
    return re.findall(r"[^\W_]+", text.lower().replace("ё", "е"))


def distance(a, b):
    row = list(range(len(b) + 1))
    for i, x in enumerate(a):
        last = row
        row = [i + 1]
        for j, y in enumerate(b):
            row.append(min(row[-1] + 1, last[j + 1] + 1, last[j] + (x != y)))
    return row[-1]


def score(refs, hyps):
    assert len(refs) == len(hyps)
    return sum(distance(words(a), words(b)) for a, b in zip(refs, hyps)) / sum(
        len(words(a)) for a in refs
    )


def vote(first, second):
    # Two-system ROVER. Higher prior for the lower-WER system, with a bonus for canonical technical spellings.
    vocab = {
        s.split("|")[0].strip().lower()
        for s in Path("MyASR.Core/Assets/terms.builtin.txt")
        .read_text(encoding="utf8")
        .splitlines()
        if s and not s.startswith("#")
    }
    a, b = first.lower().strip(".!? ").split(), second.lower().strip(".!? ").split()
    result = []
    for op, i, j, k, l in difflib.SequenceMatcher(
        None, a, b, autojunk=False
    ).get_opcodes():
        left, right = a[i:j], b[k:l]
        if op == "replace" and len(left) == len(right):
            for x, y in zip(left, right):
                result.append(
                    y if 0.45 + 0.15 * (y in vocab) > 0.55 + 0.15 * (x in vocab) else x
                )
        else:
            result += left
    return " ".join(result)


def ensemble():
    ref = json.loads((BASE / "screen-int8.json").read_text())["clips"]
    refs = [r["Reference"] for r in ref]
    other = {}
    for name in ["multi", "whisper"]:
        data = [
            json.loads(s) for s in (BASE / (name + ".jsonl")).read_text().splitlines()
        ]
        assert [Path(x["path"]).name for x in data] == [r["File"] for r in ref]
        other[name] = [x["text"] for x in data]
    for p in ["screen-int8", "screen-fp32", "results/rubert-tiny"]:
        other[p] = [
            x["Hypothesis"]
            for x in json.loads((BASE / (p + ".json")).read_text())["clips"]
        ]
    scores = {name: score(refs, h) for name, h in other.items()}
    # Use different ASR families for complementary errors.
    main = other["results/rubert-tiny"]
    challenger = min(["multi", "whisper"], key=scores.get)
    scores["vote-" + challenger] = score(
        refs, [vote(a, b) for a, b in zip(main, other[challenger])]
    )
    (BASE / "ensemble.json").write_text(json.dumps(scores, indent=2))
    print(scores, flush=True)


def longform():
    import onnxruntime as ort
    from faster_whisper.vad import VadOptions, get_speech_timestamps
    from onnx_asr import load_model

    # Compare cuts on the same 12 long concatenations from dev. Real output, with a short gap.
    folder = BASE / "fleurs-ru"
    rows = [
        s.split("\t")
        for s in (folder / "validation.manifest.tsv").read_text().splitlines()
    ]
    refs = []
    audio = []
    for i in range(0, 48, 4):
        part = rows[i : i + 4]
        refs.append(" ".join(t for _, t in part))
        audio.append(
            np.concatenate(
                [
                    np.pad(sf.read(folder / path, dtype="float32")[0], (0, 3200))
                    for path, _ in part
                ]
            )
        )
    opt = ort.SessionOptions()
    opt.intra_op_num_threads = 2
    model = load_model(
        "gigaam-multilingual-v2-e2e-rnnt",
        path=BASE / "artifacts/multi",
        quantization="int8",
        sess_options=opt,
        providers=["CPUExecutionProvider"],
    )

    def transcribe(clip):
        return model.recognize(clip, sample_rate=16000, language="ru-en")

    def cuts(clip, mode):
        if mode == "silero":
            for seg in get_speech_timestamps(
                clip,
                VadOptions(
                    min_silence_duration_ms=450,
                    max_speech_duration_s=24,
                    speech_pad_ms=200,
                ),
            ):
                yield clip[seg["start"] : seg["end"]]
            return
        while len(clip) > 400000:
            end = min(400000, len(clip) - 16000)
            stop = (
                min(
                    range(end, end - 80000, -1600),
                    key=lambda i: np.sum(clip[i - 1600 : i] ** 2),
                )
                - 800
            )
            extra = 5600 if mode == "overlap" else 0
            yield clip[: stop + extra]
            clip = clip[stop - extra :]
        yield clip

    scores = {}
    for mode in ["quiet", "silero", "overlap"]:
        hypotheses = []
        for clip in audio:
            joined = []
            for seg in cuts(clip, mode):
                next_words = words(transcribe(seg))
                overlap = 0
                if mode == "overlap":
                    overlap = next(
                        (
                            n
                            for n in range(min(6, len(joined), len(next_words)), 0, -1)
                            if joined[-n:] == next_words[:n]
                        ),
                        0,
                    )
                joined.extend(next_words[overlap:])
            hypotheses.append(" ".join(joined))
        scores[mode] = score(refs, hypotheses)
        print(mode, scores[mode], flush=True)
    (BASE / "longform.json").write_text(json.dumps(scores, indent=2))


if __name__ == "__main__":
    ensemble()
    longform()
