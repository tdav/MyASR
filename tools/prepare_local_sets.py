"""Cut two LOCAL (private, git-ignored) audio sets into clips for AsrEval.

Inputs  (never committed): sample2/*.m4a, sample/Comedy_Club.mp3 + sample/Comedy_Club.ref.md
Outputs (git-ignored):     .asr-eval/local/{sample2,comedy}/...
Requires Python 3.11+ and ffmpeg/ffprobe on PATH; run from anywhere:

    python tools/prepare_local_sets.py cut
    python tools/prepare_local_sets.py hints <report.json> <v3|v4>
    python tools/prepare_local_sets.py build

cut    sample2: split by pauses into 2-20 s clips + review.md (existing review.md edits are kept,
       merged by clip id); comedy: cut by the block boundaries of Comedy_Club.ref.md.
hints  write hypotheses from an AsrEval report into the "- <label>:" lines of sample2/review.md and
       pre-fill still-unedited ЭТАЛОН lines (v4 wins over v3).
build  sample2/dev.tsv, sample2/test.tsv, comedy/all.tsv: path<TAB>reference<TAB>terms ("a|b", may be empty).
       Blocks whose ЭТАЛОН is "???" (or empty) are skipped.
"""

import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parent.parent
SAMPLE2 = ROOT / "sample2"
COMEDY_AUDIO = ROOT / "sample" / "Comedy_Club.mp3"
COMEDY_REF = ROOT / "sample" / "Comedy_Club.ref.md"
OUT = ROOT / ".asr-eval" / "local"

NOISE_DB = -35
MIN_PAUSE = 0.4
MIN_CLIP = 2.0
MAX_CLIP = 20.0
TARGET_CLIP = 8.0      # keep merging neighbouring phrases until a clip is at least this long
PAD = 0.15             # seconds of silence kept around speech
DEV_FRACTION = 0.6
UNKNOWN = "???"

HEADER = re.compile(r"^## (\S+) \[([^\]]*)\] SPLIT=(dev|test)\s*$")
REF_HEADER = re.compile(r"^## (\d+) \[([\d:.]+)[–-]([\d:.]+)\]")


def run(command):
    result = subprocess.run(command, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if result.returncode != 0:
        raise RuntimeError(f"{command[0]} failed ({result.returncode}): {result.stderr[-500:]}")
    return result


def duration_of(path):
    return float(run(["ffprobe", "-v", "error", "-show_entries", "format=duration",
                      "-of", "csv=p=0", str(path)]).stdout.strip())


def cut_wav(source, start, end, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    run(["ffmpeg", "-v", "error", "-y", "-ss", f"{start:.3f}", "-i", str(source),
         "-t", f"{end - start:.3f}", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", str(destination)])


def silences(path, total):
    result = run(["ffmpeg", "-hide_banner", "-nostats", "-i", str(path),
                  "-af", f"silencedetect=noise={NOISE_DB}dB:d={MIN_PAUSE}", "-f", "null", "-"])
    found, start = [], None
    for line in result.stderr.splitlines():
        match = re.search(r"silence_start: (-?[\d.]+)", line)
        if match:
            start = max(0.0, float(match.group(1)))
            continue
        match = re.search(r"silence_end: ([\d.]+)", line)
        if match and start is not None:
            found.append((start, float(match.group(1))))
            start = None
    if start is not None:
        found.append((start, total))
    return found


def speech_pieces(path, total):
    pieces, cursor = [], 0.0
    for begin, end in silences(path, total):
        if begin > cursor:
            pieces.append((cursor, begin))
        cursor = end
    if cursor < total:
        pieces.append((cursor, total))
    padded = [(max(0.0, a - PAD), min(total, b + PAD)) for a, b in pieces]
    # padding of neighbours must not overlap
    return [(a, b) for a, b in padded if b - a > 0.2]


def plan_clips(path, total):
    clips, current = [], None
    for piece in speech_pieces(path, total):
        if current is None:
            current = piece
        elif current[1] - current[0] < TARGET_CLIP and piece[1] - current[0] <= MAX_CLIP:
            current = (current[0], piece[1])
        else:
            clips.append(current)
            current = piece
    if current is not None:
        clips.append(current)
    # a too-short clip joins its predecessor when that still fits; otherwise it is dropped
    merged = []
    for clip in clips:
        if clip[1] - clip[0] < MIN_CLIP and merged and clip[1] - merged[-1][0] <= MAX_CLIP:
            merged[-1] = (merged[-1][0], clip[1])
        else:
            merged.append(clip)
    result = []
    for begin, end in merged:
        length = end - begin
        if length < MIN_CLIP:
            continue
        parts = int(length // MAX_CLIP) + (1 if length % MAX_CLIP else 0)
        step = length / parts
        result.extend((begin + i * step, begin + (i + 1) * step) for i in range(parts))
    return result


def slug(text):
    return re.sub(r"[^a-z0-9]+", "_", text.lower()).strip("_")


def stamp(seconds):
    whole = int(seconds)
    return f"{whole // 60:02d}:{whole % 60:02d}"


def parse_time(text):
    seconds = 0.0
    for part in text.split(":"):
        seconds = seconds * 60 + float(part)
    return seconds


# ---------- review.md ----------

def read_blocks(path):
    blocks = {}
    if not path.exists():
        return blocks
    current = None
    for line in path.read_text(encoding="utf-8-sig").splitlines():
        match = HEADER.match(line)
        if match:
            current = {"id": match.group(1), "span": match.group(2), "split": match.group(3),
                       "reference": UNKNOWN, "terms": "", "checked": "нет", "v3": "", "v4": ""}
            blocks[current["id"]] = current
        elif current is not None:
            for key, prefix in (("reference", "ЭТАЛОН:"), ("terms", "ТЕРМИНЫ:"),
                                ("checked", "ПРОВЕРЕНО:"),
                                ("v3", "- v3:"), ("v4", "- v4:")):
                if line.startswith(prefix):
                    current[key] = line[len(prefix):].strip()
    return blocks


def write_blocks(path, blocks):
    lines = ["# sample2 — разметка на слух", "",
             "Правьте ТОЛЬКО строки `ЭТАЛОН:` и `ТЕРМИНЫ:` (термины через `|`). `???` — блок пропускается при build.",
             "Когда блок выверен на слух, поставьте `ПРОВЕРЕНО: да` — build берёт ТОЛЬКО такие блоки, hints их не меняет.",
             "Строки `- v3:` / `- v4:` — подсказки моделей, их не трогать. Повторный `cut` сохраняет правки.", ""]
    for block in blocks:
        lines += [f"## {block['id']} [{block['span']}] SPLIT={block['split']}",
                  f"ЭТАЛОН: {block['reference']}", f"ТЕРМИНЫ: {block['terms']}",
                  f"ПРОВЕРЕНО: {block['checked']}",
                  f"- v3: {block['v3']}", f"- v4: {block['v4']}", ""]
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def flat(text):
    return " ".join(str(text).split())


# ---------- commands ----------

def cut_sample2():
    review = OUT / "sample2" / "review.md"
    existing = read_blocks(review)
    blocks = {}
    for audio in sorted(SAMPLE2.glob("*.m4a")):
        name = slug(audio.stem)
        total = duration_of(audio)
        clips = plan_clips(audio, total)
        for begin, end in clips:
            clip_id = f"{name}_{int(round(begin * 1000))}"
            destination = OUT / "sample2" / "clips" / f"{clip_id}.wav"
            if not destination.exists():
                cut_wav(audio, begin, end, destination)
            if clip_id in existing:
                blocks[clip_id] = existing[clip_id]
            else:
                blocks[clip_id] = {"id": clip_id, "span": f"{stamp(begin)}–{stamp(end)}",
                                   "split": "dev" if begin < DEV_FRACTION * total else "test",
                                   "reference": UNKNOWN, "terms": "", "checked": "нет",
                                   "v3": "", "v4": ""}
        print(f"{name}: {len(clips)} clips")
    orphans = [key for key in existing if key not in blocks]
    for key in orphans:  # never drop already-edited blocks
        blocks[key] = existing[key]
    write_blocks(review, list(blocks.values()))
    print(f"review.md: {len(blocks)} blocks ({len(orphans)} kept from an earlier run)")


def cut_comedy():
    total = duration_of(COMEDY_AUDIO)
    count = 0
    for line in COMEDY_REF.read_text(encoding="utf-8-sig").splitlines():
        match = REF_HEADER.match(line)
        if not match:
            continue
        begin, end = parse_time(match.group(2)), min(parse_time(match.group(3)), total)
        destination = OUT / "comedy" / "clips" / f"cc_{match.group(1)}.wav"
        if end - begin > 0.2 and not destination.exists():
            cut_wav(COMEDY_AUDIO, begin, end, destination)
        count += 1
    print(f"comedy: {count} blocks")


def cut(_):
    cut_sample2()
    cut_comedy()


def hints(arguments):
    label = arguments.label
    review = OUT / "sample2" / "review.md"
    blocks = read_blocks(review)
    if not blocks:
        sys.exit("review.md not found or empty; run 'cut' first")
    report = json.loads(Path(arguments.report).read_text(encoding="utf-8-sig"))
    applied = 0
    for clip in report["clips"]:
        block = blocks.get(Path(clip["File"]).stem)
        if block is None:
            continue
        text = flat(clip["Hypothesis"])
        unedited = not is_verified(block) and block["reference"] in (UNKNOWN, "", block["v3"], block["v4"])
        block[label] = text
        applied += 1
        if unedited and (label == "v4" or not block["v4"]):
            block["reference"] = text or UNKNOWN
    write_blocks(review, list(blocks.values()))
    print(f"{label}: {applied} of {len(blocks)} blocks updated")


def manifest_row(relative, reference, terms):
    return f"{relative}\t{flat(reference)}\t{terms}"


def write_manifest(path, rows):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("".join(row + "\n" for row in rows), encoding="utf-8", newline="\n")
    print(f"{path.relative_to(ROOT)}: {len(rows)} rows")


def is_verified(block):
    return block["checked"].strip().lower() == "да"


def comedy_blocks():
    """Yield (number, reference, verified) per block of Comedy_Club.ref.md; the file is only read."""
    current = None
    for line in COMEDY_REF.read_text(encoding="utf-8-sig").splitlines():
        match = REF_HEADER.match(line)
        if match:
            if current:
                yield current
            current = [match.group(1), "", False]
        elif current is not None:
            if line.startswith("ЭТАЛОН:"):
                current[1] = flat(line[len("ЭТАЛОН:"):])
            elif line.startswith("ПРОВЕРЕНО:"):
                current[2] = line[len("ПРОВЕРЕНО:"):].strip().lower() == "да"
    if current:
        yield current


def build(_):
    rows = {"dev": [], "test": []}
    skipped, empty = 0, []
    for block in read_blocks(OUT / "sample2" / "review.md").values():
        reference = flat(block["reference"])
        if reference in ("", UNKNOWN) or "???" in reference or not is_verified(block):
            skipped += 1
            continue
        terms = "|".join(t for t in (flat(p) for p in block["terms"].split("|")) if t)
        rows[block["split"]].append(manifest_row(f"clips/{block['id']}.wav", reference, terms))
    write_manifest(OUT / "sample2" / "dev.tsv", rows["dev"])
    write_manifest(OUT / "sample2" / "test.tsv", rows["test"])
    print(f"sample2: {len(rows['dev']) + len(rows['test'])} included, {skipped} skipped (unverified or ???)")
    empty += [name for name in ("dev", "test") if not rows[name]]

    comedy, skipped = [], 0
    for number, reference, verified in comedy_blocks():
        clip = f"cc_{number}.wav"
        if verified and reference and "???" not in reference and (OUT / "comedy" / "clips" / clip).exists():
            comedy.append(manifest_row(f"clips/{clip}", reference, ""))
        else:
            skipped += 1
    write_manifest(OUT / "comedy" / "all.tsv", comedy)
    print(f"comedy: {len(comedy)} included, {skipped} skipped (unverified or ???)")
    if not comedy:
        empty.append("comedy")
    if empty:
        print(f"NOTE: empty manifest(s) {', '.join(empty)}: nothing verified yet (set 'ПРОВЕРЕНО: да').")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("cut").set_defaults(run=cut)
    hint = commands.add_parser("hints")
    hint.add_argument("report")
    hint.add_argument("label", choices=["v3", "v4"])
    hint.set_defaults(run=hints)
    commands.add_parser("build").set_defaults(run=build)
    arguments = parser.parse_args()
    arguments.run(arguments)


if __name__ == "__main__":
    main()
