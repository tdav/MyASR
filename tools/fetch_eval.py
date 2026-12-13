"""Fetch reproducible local evaluation inputs. Large files stay outside git."""

import concurrent.futures
import hashlib
import json
import os
import subprocess
import sys
from pathlib import Path

BASE = Path(".asr-eval")
CACHE = BASE / "artifacts"
MODELS = Path(os.getenv("MYASR_MODELS_DIR", BASE / "models"))


def fetch(url, dest, sha=None):
    dest.parent.mkdir(parents=True, exist_ok=True)

    def valid(p):
        if not p.exists():
            return False
        with p.open("rb") as stream:
            return (
                sha is None or hashlib.file_digest(stream, "sha256").hexdigest() == sha
            )

    if valid(dest):
        return dest
    tmp = dest.with_suffix(dest.suffix + ".partial")
    print("Fetching", dest, flush=True)
    subprocess.run(["curl", "-fsSL", "--retry", "4", "-o", str(tmp), url], check=True)
    if not valid(tmp):
        tmp.unlink()
        raise ValueError(f"Wrong checksum {dest}")
    tmp.replace(dest)
    return dest


def hf(repo, revision, folder, select):
    api = "datasets/" if repo.startswith("datasets/") else "models/"
    name = repo.removeprefix("datasets/")
    meta = json.loads(
        subprocess.check_output(
            [
                "curl",
                "-fsSL",
                "--retry",
                "3",
                f"https://huggingface.co/api/{api}{name}/revision/{revision}?blobs=true",
            ]
        )
    )
    for f in meta["siblings"]:
        src = f["rfilename"]
        dst = select(src)
        if dst:
            fetch(
                f"https://huggingface.co/{repo}/resolve/{meta['sha']}/{src}",
                folder / dst,
                f.get("lfs", {}).get("sha256"),
            )


def giga(ver, prec):
    repo, rev = (
        ("tdavron/gigaam-v4-onnx", "f3593533d23224e61377f6ad33664f02f6eccd73")
        if ver == 4
        else ("istupakov/gigaam-v3-onnx", "10c3e23e28ad3133d4edc1f42c29f654b7f8d73b")
    )
    src = ("" if ver == 3 else prec + "/") + f"v{ver}_e2e_rnnt_"
    files = {
        src + k + (".int8" if prec == "int8" else "") + ".onnx": f"v3_rnnt_{k}.onnx"
        for k in ["decoder", "joint", "encoder"]
    }
    files[src + "vocab.txt"] = "v3_vocab.txt"
    hf(repo, rev, MODELS / f"gigaam-v{ver}-e2e-{prec}", files.get)


def main():
    jobs = {
        "v3": lambda: giga(3, "int8"),
        "v4": lambda: giga(4, "int8"),
        "fp32": lambda: giga(4, "fp32"),
        "pod": lambda: hf(
            "datasets/bond005/podlodka_speech",
            "4a9161485a70ea849ccaa54a72faa9bfc0a60627",
            CACHE / "pod",
            lambda p: p if p.endswith("parquet") else None,
        ),
        "golos": lambda: hf(
            "datasets/bonlime/golos-test",
            "ce3c06f0b17979a1d8295a1cbc73396b8e9b0040",
            CACHE / "golos",
            lambda p: p if p.endswith("parquet") else None,
        ),
        "multi": lambda: hf(
            "istupakov/gigaam-multilingual-v2-onnx",
            "6ed3a093cb491cbd74c6f5e7a2ee2481607a9b61",
            CACHE / "multi",
            lambda p: (
                p
                if "e2e_vocab" in p
                or p == "config.json"
                or ("int8" in p and ("encoder" in p or "e2e" in p))
                else None
            ),
        ),
        "whisper": lambda: hf(
            "coriollon/whisper-large-v3-turbo-russian-codeswitch",
            "bf64d2a976a268e35041f74233f889f951f0f676",
            CACHE / "whisper",
            lambda p: p.split("/")[-1] if p.startswith("ct2_int8_float16/") else None,
        ),
    }
    revisions = {
        "rubert-tiny": "5441c5ea8026d4f6d7505ec004845409f1259fb1",
        "rubert-tiny2": "e8ed3b0c8bbf4fb6984c3de043bf7d2f4e5969ae",
    }
    for name in revisions:
        jobs[name] = lambda n=name: hf(
            "cointegrated/" + n,
            revisions[n],
            CACHE / n,
            lambda p: (
                p
                if p
                in [
                    "config.json",
                    "model.safetensors",
                    "vocab.txt",
                    "tokenizer_config.json",
                    "tokenizer.json",
                    "special_tokens_map.json",
                ]
                else None
            ),
        )
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        tasks = {pool.submit(jobs[key]): key for key in sys.argv[1:] or jobs}
        failed = []
        for t in concurrent.futures.as_completed(tasks):
            if t.exception():
                print(tasks[t], t.exception(), flush=True)
                failed.append(tasks[t])
    if failed:
        raise SystemExit(f"Failed: {failed}")


if __name__ == "__main__":
    main()
