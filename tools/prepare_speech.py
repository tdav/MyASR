"""Deduplicate Podlodka, sample Golos by hash and prepare offline evaluation."""

import hashlib
import re
import subprocess

import imageio_ffmpeg
import pyarrow.parquet as pq
import soundfile as sf
from fetch_eval import BASE, CACHE


def prepare(group, files, limit):
    rows = []
    for source in files:
        for batch in pq.ParquetFile(source).iter_batches(batch_size=128):
            for item in batch.to_pylist():
                audio = item["audio"]["bytes"]
                text = " ".join(
                    (item.get("transcription") or item.get("text") or "").split()
                )
                if not re.search(r"\w", text):
                    continue
                digest = hashlib.sha256(audio).hexdigest()
                rows.append((digest, text, audio))
    folder = BASE / group
    folder.mkdir(parents=True, exist_ok=True)
    seen = set()
    lines = []
    for digest, text, audio in sorted(rows):
        key = re.sub(r"\W+", " ", text.lower()).strip()
        if key in seen or digest in seen:
            continue
        seen.update([key, digest])
        file = folder / (digest + ".wav")
        if not file.exists():
            subprocess.run(
                [
                    imageio_ffmpeg.get_ffmpeg_exe(),
                    "-loglevel",
                    "error",
                    "-i",
                    "pipe:0",
                    "-ar",
                    "16000",
                    "-ac",
                    "1",
                    "-c:a",
                    "pcm_s16le",
                    str(file),
                ],
                input=audio,
                check=True,
            )
        if sf.info(file).duration < 0.3:
            continue
        terms = (
            "|".join(
                dict.fromkeys(
                    re.findall(r"[A-Za-z][A-Za-z0-9+#]*(?:\.[a-zA-Z]+)*", text)
                )
            )
            if group == "pod"
            else ""
        )
        lines.append(f"{file.name}\t{text}\t{terms}\n")
        if len(lines) == limit:
            break
    assert len(lines) >= min(limit, 60)
    (folder / "test.tsv").write_text("".join(lines), encoding="utf8")
    print(group, len(lines), flush=True)


if __name__ == "__main__":
    prepare("pod", sorted((CACHE / "pod/data").glob("*.parquet")), 100)
    for domain in ["crowd", "farfield"]:
        files = sorted((CACHE / "golos" / domain).glob("*.parquet"))
        assert len(files) == (3 if domain == "crowd" else 1)
        prepare(domain, files, 300)
