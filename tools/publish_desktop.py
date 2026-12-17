"""Publish local Release builds. Run on Apple Silicon with the .NET 11 SDK and Xcode command line tools."""

import platform
import plistlib
import shutil
import subprocess
import sys
from pathlib import Path

from fetch_eval import BASE

MODELS = BASE / "models"
VERSION = "1.2"


def publish(rid, *, mac_aot=False):
    if mac_aot and (
        rid != "osx-arm64" or sys.platform != "darwin" or platform.machine() != "arm64"
    ):
        raise SystemExit("Run --mac-aot on Apple Silicon")
    path = Path("build") / (rid + "-aot" if mac_aot else rid)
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
            f"-p:PublishAot={str(mac_aot).lower()}",
            *(
                ["-p:DebugType=None", "-p:StripSymbols=true", f"-p:Version={VERSION}.0"]
                if mac_aot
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
        if mac_aot and symbols.is_dir():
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
        shutil.make_archive(
            str(path / "MyASR-Windows-x64"), "zip", target.parent, target.name
        )


if __name__ == "__main__":
    if sys.argv[1:] == ["--mac-aot"]:
        publish("osx-arm64", mac_aot=True)
        sys.exit(0)
    for arch in sys.argv[1:] or ["osx-arm64", "win-x64"]:
        if arch not in ["osx-arm64", "win-x64"]:
            raise ValueError(arch)
        publish(arch)
