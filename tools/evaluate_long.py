"""Same dev audio and GigaAM v4 as the desktop. Compare existing quiet boundaries with Silero."""

import json
import subprocess
import sys

import numpy as np
import soundfile as sf
from experiments import score
from faster_whisper.vad import VadOptions, get_speech_timestamps
from fetch_eval import BASE


def evaluate(runner):
    folder = BASE / "fleurs-ru"
    out = BASE / "long"
    out.mkdir(exist_ok=True)
    rows = [
        s.split("\t")
        for s in (folder / "validation.manifest.tsv").read_text().splitlines()
    ]
    refs = []
    lines = []
    # Placeholder references for individual segments. Only whole-recording WER is reported.
    for i in range(0, 48, 4):
        part = rows[i : i + 4]
        refs.append(" ".join(t for _, t in part))
        audio = np.concatenate(
            [
                np.pad(sf.read(folder / path, dtype="float32")[0], (0, 3200))
                for path, _ in part
            ]
        )

        def save(name, clip):
            sf.write(out / name, clip, 16000, subtype="FLOAT")
            lines.append(name + "\tpart\n")

        save(f"{i // 4}-quiet.wav", audio)
        for j, seg in enumerate(
            get_speech_timestamps(
                audio.copy(),
                VadOptions(
                    min_silence_duration_ms=450,
                    max_speech_duration_s=24,
                    speech_pad_ms=200,
                ),
            )
        ):
            save(f"{i // 4}-vad-{j}.wav", audio[seg["start"] : seg["end"]])
    (out / "all.tsv").write_text("".join(lines))
    subprocess.run(
        [
            "dotnet",
            runner,
            out / "all.tsv",
            out / "all.json",
            "--model",
            "gigaam-v4-e2e-rnnt-int8",
            "--language",
            "rubert-tiny",
        ],
        check=True,
        stdout=subprocess.DEVNULL,
    )
    clips = json.loads((out / "all.json").read_text())["clips"]
    result = {}
    for mode in ["quiet", "vad"]:
        hyp = [
            " ".join(
                x["Hypothesis"] for x in clips if x["File"].startswith(f"{i}-{mode}")
            )
            for i in range(len(refs))
        ]
        result[mode] = score(refs, hyp)
    (BASE / "long-v4.json").write_text(json.dumps(result))
    print(result)


if __name__ == "__main__":
    evaluate(sys.argv[1])
