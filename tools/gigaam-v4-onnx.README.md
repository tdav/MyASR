---
license: mit
language:
- ru
pipeline_tag: automatic-speech-recognition
base_model: ai-sage/GigaAM-v4
tags:
- onnx
- rnnt
- gigaam
---

# GigaAM-v4 e2e RNN-T — ONNX

ONNX export of the `e2e` head (punctuated, normalised Russian text) of
[ai-sage/GigaAM-v4](https://huggingface.co/ai-sage/GigaAM-v4) for the
[MyASR](https://github.com/tdav/MyASR) dictation app. The weights are unchanged; this
is a format conversion only.

- **Source:** `ai-sage/GigaAM-v4`, revision `180301a192bb45bc2b2ca122e0d4aab24ffe7a96`
  (`main`, 2026-11-27 — the dual-head e2e + raw RNN-T model; the repo's `ctc`, `rnnt`
  and `ssl` branches were not used).
- **License:** MIT, same as the original model (see `LICENSE`, copied from the source
  repository). Copyright belongs to the GigaAM authors.
- **Exported with:** `tools/export_gigaam_v4_onnx.py` in the MyASR repository.

## Files

| Folder | File | Notes |
|---|---|---|
| `fp32/` | `v4_e2e_rnnt_encoder.onnx` | Zapformer encoder, full context |
| `fp32/` | `v4_e2e_rnnt_decoder.onnx` | prediction network (1-layer LSTM, 320) |
| `fp32/` | `v4_e2e_rnnt_joint.onnx` | joint network, 1025 log-probs |
| `fp32/` | `v4_e2e_rnnt_vocab.txt` | `<piece> <id>` per line, 1024 pieces + `<blk> 1024` |
| `int8/` | `v4_e2e_rnnt_encoder.int8.onnx` | encoder, dynamic int8 (`quantize_dynamic`, QInt8, per-channel; MatMul weights only, convolutional frontend kept fp32) |
| `int8/` | `v4_e2e_rnnt_decoder.int8.onnx` | fp32 copy of the decoder (name kept for symmetry) |
| `int8/` | `v4_e2e_rnnt_joint.int8.onnx` | fp32 copy of the joint |
| `int8/` | `v4_e2e_rnnt_vocab.txt` | same vocabulary |

The source checkpoint stores most encoder weights in fp16; the fp32 graphs are those
weights upcast.

## Graphs

Inputs are listed in order (MyASR binds them by position).

| Graph | Inputs | Outputs |
|---|---|---|
| encoder | `audio_signal` [B, 64, T] float — log-mel; `length` [B] int64 | `encoded` [B, 768, T/4] float; `encoded_len` [B] int32 |
| decoder | `x` [B, 1] int64 — previous token; `hi`, `ci` [1, B, 320] float | `dec` [B, 1, 320]; `ho`, `co` [1, B, 320] |
| joint | `enc` [B, 768, 1]; `dec` [B, 320, 1] | `joint` [B, 1, 1, 1025] log-probs |

Features: 16 kHz, 64 mel bins (HTK), `n_fft = win_length = 320`, `hop_length = 160`,
`center = False`, log-mel as in the original `FeatureExtractor`. Decoding is greedy
RNN-T: start from the blank token (1024) with zero LSTM state, emit up to 10 symbols
per encoder frame, advance the state only on non-blank tokens.

## Verification

On export, both precisions were decoded with the greedy loop above and compared with
the PyTorch model's `transcribe(...)["e2e"]` output on 16 clips (12 FLEURS ru dev
utterances, a short test clip, three 25 s clips of spontaneous speech): fp32 matched
exactly (max |encoder diff| < 1e-5); int8 differed by 1.36 % CER overall (0.5 % on
FLEURS, 2.4 % on the spontaneous clips).

## Upload (maintainer)

```
hf upload tdavron/gigaam-v4-onnx build/gigaam-v4 . --repo-type model
```
