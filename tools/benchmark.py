"""Reproduce the RU/EN experiments from the repository root with Python 3.11."""

import argparse
import json
import os
import re
import subprocess
import sys
from pathlib import Path

BASE = Path(".asr-eval")
RESULTS = BASE / "results"
RUNNER = BASE / "runner/AsrEval.dll"
CONTROL = {
    "pod": "pod/test.tsv",
    "synthetic": "synthetic/test.tsv",
    "fleurs-ru": "fleurs-ru/test.manifest.tsv",
    "crowd": "crowd/test.tsv",
    "farfield": "farfield/test.tsv",
}
V3 = "gigaam-v3-e2e-rnnt-int8"
V4 = "gigaam-v4-e2e-rnnt-int8"
CONTEXT = ["--language", "rubert-tiny"]


def run(*args):
    print("+", *args, flush=True)
    subprocess.run(args, check=True)


def tool(name, *args):
    run(sys.executable, "tools/" + name + ".py", *args)


def evaluate(manifest, report, *args, model=V4):
    run("dotnet", RUNNER, BASE / manifest, BASE / report, "--model", model, *args)


def develop():
    dev = "synthetic/dev.tsv"
    sample = "synthetic/screen.tsv"
    (BASE / sample).write_text(
        "".join((BASE / dev).read_text(encoding="utf8").splitlines(True)[::25]),
        encoding="utf8",
    )
    for name in ["multi", "whisper"]:
        tool("compare_external", name, BASE / sample, BASE / (name + ".jsonl"))
    for precision in ["int8", "fp32"]:
        evaluate(
            sample,
            "screen-" + precision + ".json",
            "--terms",
            "none",
            model=V4.replace("int8", precision),
        )
    for width in [4, 8, 16]:
        evaluate(sample, f"b{width}.json", "--beam", str(width), "--boost", "0.45")
    evaluate(sample, "results/screen.json", "--context")
    for lm in ["rubert-tiny", "rubert-tiny2"]:
        evaluate(
            sample,
            "results/" + lm + ".json",
            "--language",
            lm,
            "--replay",
            RESULTS / "screen.json",
        )
    evaluate(dev, "results/v3-dev.json", model=V3)
    evaluate(dev, "results/v4-dev.json")
    evaluate(dev, "results/c-dev.json", "--context")
    tool("experiments")
    tool("evaluate_long", RUNNER)


def mismatches(rows, pattern):
    def tokens(text):
        return re.findall(pattern, text.lower())

    return sum(tokens(row["Reference"]) != tokens(row["Hypothesis"]) for row in rows)


def summarize():
    report = {}
    for group in CONTROL:
        data = {}
        keys = None
        for variant in ["v3", "v4", "sql", "ctx"]:
            source = json.loads(
                (RESULTS / f"{variant}-{group}.json").read_text(encoding="utf8")
            )
            rows = source["clips"]
            order = [(r["File"], r["Reference"]) for r in rows]
            if keys is not None and keys != order:
                raise ValueError("Mismatched control " + group)
            keys = order
            s = source["summary"]
            result = {
                k: s[k]
                for k in (
                    "count",
                    "words",
                    "wordErrors",
                    "wer",
                    "cer",
                    "termsExpected",
                    "termsFound",
                    "termRecall",
                    "falseTerms",
                    "precision",
                    "f1",
                    "fixes",
                    "regressions",
                    "audioSeconds",
                )
            }
            result["digitMismatchClips"] = mismatches(rows, r"\d+")
            result["negationMismatchClips"] = mismatches(
                rows, r"\b(?:не|нет|ни|нельзя|без|никогда)\b"
            )
            result["falseOnNegative"] = sum(
                r["FalseTerms"] for r in rows if not r["TermsExpected"]
            )
            if not s.get("replay"):
                result.update({k: s[k] for k in ("rtf", "p95", "peakMiB") if s.get(k)})
            data[variant] = result
        report[group] = data
        print(group, *(f"{v}: {s['wer']:.2%}" for v, s in data.items()))
    (RESULTS / "summary.json").write_text(
        json.dumps(report, indent=2) + "\n", encoding="utf8"
    )
    base, final = report["synthetic"]["v3"], report["synthetic"]["ctx"]
    if (
        final["wer"] > base["wer"] * 0.8
        or final["termRecall"] < base["termRecall"] + 0.1
        or any(
            data["ctx"]["wer"] > data["v3"]["wer"] + 0.002
            or data["ctx"]["falseTerms"] > data["ctx"]["count"] * 0.01
            for key, data in report.items()
            if key not in ["synthetic", "pod"]
        )
    ):
        raise SystemExit("Quality regression. Inspect results/summary.json")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument(
        "--prepare",
        action="store_true",
        help="Only build the context pack and fetch GigaAM v4 int8",
    )
    mode.add_argument(
        "--summarize",
        action="store_true",
        help="Check saved control reports without downloads",
    )
    mode.add_argument(
        "--control",
        action="store_true",
        help="Rerun only held-out controls with existing inputs",
    )
    args = parser.parse_args()
    if args.summarize:
        summarize()
        return
    os.environ["MYASR_MODELS_DIR"] = str((BASE / "models").resolve())
    os.environ.setdefault("DOTNET_PROCESSOR_COUNT", "4")
    RESULTS.mkdir(exist_ok=True, parents=True)
    if not args.control:
        if args.prepare:
            tool("fetch_eval", "v4", "rubert-tiny")
        else:
            tool("fetch_eval")
        tool("prepare_context")
        tool("export_context", *(["rubert-tiny"] if args.prepare else []))
        if args.prepare:
            return
        tool("prepare_fleurs_ru", "--count", "150")
        tool("prepare_speech")
        tool("prepare_synthetic")
    run("dotnet", "build", "tools/AsrEval", "-c", "Release", "-o", RUNNER.parent)
    if not args.control:
        develop()
    for name, manifest in CONTROL.items():
        evaluate(manifest, f"results/v3-{name}.json", model=V3)
        evaluate(manifest, f"results/v4-{name}.json")
        evaluate(manifest, f"results/sql-{name}.json", "--context")
        evaluate(manifest, f"results/ctx-{name}.json", *CONTEXT)
    summarize()


if __name__ == "__main__":
    main()
