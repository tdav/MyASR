"""Regenerate the GigaAM-v4 e2e reference fixtures from the PyTorch model.

Writes MyASR.Tests/Assets/gigaam_example.wav (16 kHz mono PCM-16, one FLEURS ru clip,
CC BY 4.0, see gigaam_example.LICENSE.txt) and gigaam_v4_reference.json:
    {"mel_shape": [T, 64], "mel": [first 200 frames x 64], "tokens": [...], "text": "..."}

The model is loaded exactly like tools/export_gigaam_v4_onnx.py does (HF
ai-sage/GigaAM-v4 at a pinned revision, trust_remote_code); the `gigaam` pip package
and its CDN are not used.

Usage (venv with torch 2.9.1, transformers 4.57.1, soundfile):
    python tools/generate_gigaam_v4_reference.py [--source <fleurs wav>]
"""
import argparse
import json
import os
import sys

import numpy as np
import soundfile as sf
import torch

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import export_gigaam_v4_onnx as export  # noqa: E402

ASSETS = os.path.join(os.path.dirname(HERE), "MyASR.Tests", "Assets")
SAMPLE_RATE = 16000
MEL_FRAMES = 200
DEFAULT_SOURCE = os.path.join(os.path.dirname(HERE), ".asr-eval", "fleurs-ru", "dev",
                              "9431768119098910349.wav")


def write_example_wav(source, target):
    data, rate = sf.read(source, dtype="float32", always_2d=True)
    if rate != SAMPLE_RATE:
        raise ValueError(f"{source}: expected {SAMPLE_RATE} Hz, got {rate}")
    mono = data.mean(axis=1)
    sf.write(target, mono, SAMPLE_RATE, subtype="PCM_16")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", default=DEFAULT_SOURCE)
    args = parser.parse_args()

    wav_path = os.path.join(ASSETS, "gigaam_example.wav")
    write_example_wav(args.source, wav_path)

    model = export.load_model()
    mod = export.remote_module(model)
    asr = model.model
    wav = mod.load_audio(wav_path).unsqueeze(0)
    length = torch.tensor([wav.shape[-1]])
    mel, mel_len = asr.preprocessor(wav, length)
    encoded, enc_len = asr.encoder(mel, mel_len)
    text, tokens, _ = asr.decodings[export.HEAD].decode(asr.heads[export.HEAD], encoded, enc_len)[0]
    transcribed = model.transcribe(wav_path)[export.HEAD].text
    if text.strip() != transcribed.strip():
        print(f"warning: decode text {text!r} differs from transcribe {transcribed!r}")

    features = mel[0].T.numpy().astype(np.float32)  # [T, 64]
    reference = {
        "mel_shape": list(features.shape),
        "mel": features[:MEL_FRAMES].tolist(),
        "tokens": [int(t) for t in tokens],
        "text": transcribed,
    }
    with open(os.path.join(ASSETS, "gigaam_v4_reference.json"), "w", encoding="utf-8") as f:
        json.dump(reference, f, ensure_ascii=False)
    print(f"mel {features.shape}, {len(tokens)} tokens: {transcribed}")


if __name__ == "__main__":
    main()
