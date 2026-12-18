"""Publish local Release builds. Native AOT (--aot) is built only on the system it targets."""

import platform
import plistlib
import shutil
import subprocess
import sys
from pathlib import Path

from fetch_eval import BASE

MODELS = BASE / "models"
VERSION = "1.3"
# Native AOT не кросс-компилируется: собираем только под систему, на которой запущен скрипт.
HOST = (
    "osx-arm64"
    if sys.platform == "darwin" and platform.machine() == "arm64"
    else "win-x64" if sys.platform == "win32" else None
)


def publish(rid, *, aot=False):
    if aot and rid != HOST:
        raise SystemExit(f"Native AOT for {rid} must be built on that system")
    path = Path("build") / (rid + "-aot" if aot else rid)
    target = path / "MyASR.app/Contents/MacOS" if rid == "osx-arm64" else path / "MyASR"
    if (
        not (MODELS / "context/usage.sqlite").is_file()
        or not (MODELS / "context/rubert-tiny/model.onnx").is_file()
    ):
        raise FileNotFoundError("Run tools/benchmark.py --prepare first")
    subprocess.run(
        [
            "dotnet",
            "publish",
            "MyASR",
            "-r",
            rid,
            "-c",
            "Release",
            "--self-contained",
            "true",
            f"-p:PublishAot={str(aot).lower()}",
            *(
                ["-p:DebugType=None", "-p:StripSymbols=true", f"-p:Version={VERSION}.0"]
                if aot
                else []
            ),
            "-o",
            str(target),
        ],
        check=True,
    )
    for required in (
        "usage.sqlite",
        "NOTICE.txt",
        "rubert-tiny/model.onnx",
        "rubert-tiny/vocab.txt",
    ):
        if not (target / "context" / required).is_file():
            raise FileNotFoundError(required)
    if rid == "osx-arm64":
        # Keep the native debug symbols outside the signed application bundle.
        symbols = target / "MyASR.dSYM"
        if aot and symbols.is_dir():
            shutil.copytree(symbols, path / symbols.name, dirs_exist_ok=True)
            shutil.rmtree(symbols)
        app = target.parent.parent
        info = {
            "CFBundleName": "MyASR",
            "CFBundleDisplayName": "MyASR",
            "CFBundleExecutable": "MyASR",
            "CFBundleIdentifier": "local.myasr.desktop",
            "CFBundlePackageType": "APPL",
            "CFBundleVersion": VERSION,
            "CFBundleShortVersionString": VERSION,
            "NSHighResolutionCapable": True,
            "NSMicrophoneUsageDescription": "MyASR использует микрофон для локального распознавания диктовки.",
            "LSMinimumSystemVersion": "14.0",
        }
        (target.parent / "Info.plist").write_bytes(plistlib.dumps(info))
        subprocess.run(
            ["codesign", "--force", "--deep", "--sign", "-", str(app)], check=True
        )
        subprocess.run(
            ["codesign", "--verify", "--deep", "--strict", str(app)], check=True
        )
        subprocess.run(
            [
                "ditto",
                "-c",
                "-k",
                "--keepParent",
                str(app),
                str(path / "MyASR-macOS-arm64.zip"),
            ],
            check=True,
        )
    else:
        # Отладочные символы Skia и HarfBuzz весят больше самого приложения.
        for symbols in target.glob("*.pdb"):
            symbols.unlink()
        shutil.make_archive(
            str(path / "MyASR-Windows-x64"), "zip", target.parent, target.name
        )


if __name__ == "__main__":
    if sys.argv[1:] in (["--aot"], ["--mac-aot"]):
        publish(HOST, aot=True)
        sys.exit(0)
    for arch in sys.argv[1:] or ["osx-arm64", "win-x64"]:
        if arch not in ["osx-arm64", "win-x64"]:
            raise ValueError(arch)
        publish(arch)
