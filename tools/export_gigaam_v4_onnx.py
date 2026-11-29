"""
Export Sber's GigaAM-v4 (ai-sage/GigaAM-v4, MIT) e2e RNN-T head to ONNX for MyASR.

The model ships as PyTorch weights plus a standalone `modeling_gigaam.py`
(trust_remote_code). Its own ONNX exporters do not fit MyASR's runtime: the
full-context dual export bakes the joint's 768->320 encoder projection of both
heads into the encoder graph and decodes with an `advance` graph, and the
per-head export is streaming-only. RnnTGreedyDecoder expects the v3 layout, so we
export three graphs by hand:

    encoder  audio_signal [B, 64, T] float, length [B] int64
             -> encoded [B, 768, T'] float, encoded_len [B] int32   (full context)
    decoder  x [B, 1] int64, h [1, B, 320], c [1, B, 320] -> dec [B, 1, 320], h, c
    joint    enc [B, 768, 1], dec [B, 320, 1] -> joint [B, 1, 1, 1025] (log-probs)

The C# side binds inputs by position, so the input order above is the contract.
Only the `e2e` head (punctuated, normalised text) is exported.

Usage (Python 3.12; ffmpeg must be on PATH for --verify):
    uv venv build/venv-gigaam --python 3.12
    uv pip install --python build/venv-gigaam/Scripts/python.exe -r tools/requirements-gigaam-v4.txt
    build/venv-gigaam/Scripts/python.exe tools/export_gigaam_v4_onnx.py --out build/gigaam-v4 --verify

Produces:
    <out>/fp32/   v4_e2e_rnnt_{encoder,decoder,joint}.onnx, v4_e2e_rnnt_vocab.txt
    <out>/int8/   v4_e2e_rnnt_{encoder,decoder,joint}.int8.onnx, v4_e2e_rnnt_vocab.txt
                  (only the encoder is quantised; decoder and joint are fp32 copies)
    <out>/README.md, <out>/LICENSE   (model card for the HF upload)
and prints a ModelFileEntry list for each precision, ready to paste into ModelCatalog.
"""
import argparse
import copy
import hashlib
import os
import shutil
import sys

import numpy as np
import torch

MODEL_ID = "ai-sage/GigaAM-v4"
# `main` on 2026-11-27: the dual-head (e2e + raw) RNN-T model. The repo also has
# `ctc`, `rnnt` and `ssl` branches; we want main.
REVISION = "180301a192bb45bc2b2ca122e0d4aab24ffe7a96"

HEAD = "e2e"
MAX_SYMBOLS_PER_STEP = 10  # config.json: decodings.e2e.max_symbols_per_step
INT8_CER_LIMIT = 0.02

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)
DEFAULT_AUDIO = os.path.join(REPO, "MyASR.Tests", "Assets", "reference.wav")
MODEL_CARD = os.path.join(HERE, "gigaam-v4-onnx.README.md")

# (GigaAmFiles member, file name in fp32/, file name in int8/)
FILES = [
    ("Encoder", "v4_e2e_rnnt_encoder.onnx", "v4_e2e_rnnt_encoder.int8.onnx"),
    ("Decoder", "v4_e2e_rnnt_decoder.onnx", "v4_e2e_rnnt_decoder.int8.onnx"),
    ("Joint", "v4_e2e_rnnt_joint.onnx", "v4_e2e_rnnt_joint.int8.onnx"),
    ("Vocab", "v4_e2e_rnnt_vocab.txt", "v4_e2e_rnnt_vocab.txt"),
]


def names(precision):
    column = 1 if precision == "fp32" else 2
    return {row[0]: row[column] for row in FILES}


# --- loading ---------------------------------------------------------------

def load_model():
    from transformers import AutoModel
    torch.set_grad_enabled(False)
    model = AutoModel.from_pretrained(MODEL_ID, revision=REVISION, trust_remote_code=True)
    return model.eval()


def remote_module(model):
    """The downloaded modeling_gigaam module (holds onnx_converter, load_audio, ...)."""
    return sys.modules[type(model.model).__module__]


# --- export ----------------------------------------------------------------

def export_fp32(model, out_dir):
    os.makedirs(out_dir, exist_ok=True)
    mod = remote_module(model)
    files = names("fp32")
    asr = copy.deepcopy(model.model).float().eval()
    encoder = asr.encoder
    encoder._onnx_context = None      # full context: chunk_size=-1, no caches
    encoder.export_head = False       # outputs: encoded, encoded_len
    encoder.export_language_dim = 0

    with encoder.onnx_export_mode():
        mod.onnx_converter(
            stem(files["Encoder"]), EncoderExport(asr), out_dir,
            encoder.input_example(batch_size=2, seqlen=96),
            ["audio_signal", "length"], ["encoded", "encoded_len"],
            {
                "audio_signal": {0: "batch_size", 2: "seq_len"},
                "length": {0: "batch_size"},
                "encoded": {0: "batch_size", 2: "frames"},
                "encoded_len": {0: "batch_size"},
            },
            export_dtype=None,
        )

    head = asr.heads[HEAD]
    for member, module in (("Decoder", head.decoder), ("Joint", head.joint)):
        mod.onnx_converter(stem(files[member]), module, out_dir,
                           dynamic_axes=module.dynamic_axes())

    write_vocab(model, os.path.join(out_dir, files["Vocab"]))


class EncoderExport(torch.nn.Module):
    """Full-context encoder; encoded_len as int32 (RnnTGreedyDecoder reads AsTensor<int>)."""

    def __init__(self, asr):
        super().__init__()
        self.asr = asr

    def forward(self, audio_signal, length):
        encoded, encoded_len = self.asr.forward_for_export(audio_signal, length)
        return encoded, encoded_len.to(torch.int32)


def stem(file_name):
    return file_name[: -len(".onnx")]


def write_vocab(model, path):
    """`<piece> <id>` per line for every tokenizer piece, then `<blk> <blank id>`."""
    from sentencepiece import SentencePieceProcessor
    blank = model.model.decodings[HEAD].blank_id
    sp = SentencePieceProcessor(model_file=tokenizer_path(model))
    assert sp.get_piece_size() == blank == 1024, (sp.get_piece_size(), blank)
    lines = [f"{sp.id_to_piece(i)} {i}" for i in range(sp.get_piece_size())]
    lines.append(f"<blk> {blank}")
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + "\n")


def tokenizer_path(model):
    return str(model.model.cfg.decodings[HEAD].model_path)


def quantizable_nodes(path):
    """Weight MatMuls outside the convolutional frontend (`encoder_embed`).

    The frontend's three small projections feed every later layer; keeping them fp32
    costs ~3 MB and stopped the int8 graph from dropping short utterances entirely
    (reference.wav: "Спасибо." -> "").
    """
    import onnx
    graph = onnx.load(path, load_external_data=False).graph
    weights = {i.name for i in graph.initializer}
    return [n.name for n in graph.node
            if n.op_type in ("MatMul", "Gemm") and any(i in weights for i in n.input)
            and "/encoder_embed/" not in n.name]


def quantize_int8(fp32_dir, int8_dir):
    from onnxruntime.quantization import QuantType, quantize_dynamic
    os.makedirs(int8_dir, exist_ok=True)
    src, dst = names("fp32"), names("int8")
    print(f"quantising {src['Encoder']}")
    encoder = os.path.join(fp32_dir, src["Encoder"])
    quantize_dynamic(
        encoder,
        os.path.join(int8_dir, dst["Encoder"]),
        weight_type=QuantType.QInt8,
        # Conv would become ConvInteger, which the CPU execution provider does not
        # implement ("Could not find an implementation for ConvInteger(10)").
        op_types_to_quantize=["MatMul", "Gemm"],
        nodes_to_quantize=quantizable_nodes(encoder),
        # Per-tensor scales lost ~0.7 pt CER on our clips (3.1% -> 2.4% on noisy speech).
        per_channel=True,
    )
    # Decoder and joint are a few MB; quantising them buys nothing and costs accuracy.
    for member in ("Decoder", "Joint", "Vocab"):
        shutil.copy2(os.path.join(fp32_dir, src[member]), os.path.join(int8_dir, dst[member]))


def write_model_card(out_dir):
    from transformers.utils import cached_file
    shutil.copy2(MODEL_CARD, os.path.join(out_dir, "README.md"))
    shutil.copy2(cached_file(MODEL_ID, "LICENSE", revision=REVISION),
                 os.path.join(out_dir, "LICENSE"))


# --- catalog ---------------------------------------------------------------

def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def print_catalog_entries(folder, precision):
    print(f"\n--- ModelCatalog Files for gigaam-v4-e2e-{precision} ---")
    for member, name in names(precision).items():
        path = os.path.join(folder, name)
        if not os.path.exists(path):
            print(f"            // MISSING: {name}")
            continue
        size = os.path.getsize(path)
        print(f'            new(GigaAmFiles.{member}, "{name}", {size:_}, "{sha256(path)}"),')
    extra = sorted(set(os.listdir(folder)) - set(names(precision).values()))
    if extra:
        print(f"            // UNEXPECTED FILES (external data?): {extra}")
    print("--- end ---\n")


# --- verify ----------------------------------------------------------------

class OnnxRnnT:
    """numpy mirror of MyASR.Asr.RnnTGreedyDecoder (inputs bound by position)."""

    def __init__(self, folder, precision, vocab_path, max_symbols):
        import onnxruntime as ort
        files = names(precision)
        create = lambda m: ort.InferenceSession(os.path.join(folder, files[m]),
                                                providers=["CPUExecutionProvider"])
        self.encoder, self.decoder, self.joint = (create(m) for m in ("Encoder", "Decoder", "Joint"))
        self.max_symbols = max_symbols
        with open(vocab_path, encoding="utf-8") as f:
            self.tokens = [line.rstrip("\n").rsplit(" ", 1)[0] for line in f]
        self.blank = len(self.tokens) - 1

    @staticmethod
    def _run(session, *values):
        feed = {i.name: v for i, v in zip(session.get_inputs(), values)}
        return session.run(None, feed)

    def encode(self, mel):
        """mel: [1, 64, T] float32 -> (encoded [1, 768, T'], valid frames)."""
        encoded, encoded_len = self._run(self.encoder, mel, np.array([mel.shape[2]], np.int64))
        assert encoded_len.dtype == np.int32, encoded_len.dtype
        return encoded, min(int(encoded_len[0]), encoded.shape[2])

    def decode(self, encoded, frames):
        h = np.zeros((1, 1, 320), np.float32)
        c = np.zeros((1, 1, 320), np.float32)
        last = self.blank
        out = []
        for t in range(frames):
            enc_t = encoded[:, :, t:t + 1]
            emitted = 0
            while emitted < self.max_symbols:
                pred, nh, nc = self._run(self.decoder, np.array([[last]], np.int64), h, c)
                logits = self._run(self.joint, enc_t, pred.reshape(1, 320, 1))[0].reshape(-1)
                token = int(np.argmax(logits))
                if token == self.blank:
                    break
                out.append(token)
                last, h, c = token, nh, nc
                emitted += 1
        return out

    def text(self, ids):
        """Same as Vocabulary.Decode: drop <unk>, ▁ -> space."""
        return "".join(self.tokens[i].replace("▁", " ") for i in ids
                       if self.tokens[i] != "<unk>").strip()


def edit_distance(a, b):
    row = list(range(len(b) + 1))
    for i, ca in enumerate(a, 1):
        prev, row[0] = row[0], i
        for j, cb in enumerate(b, 1):
            prev, row[j] = row[j], min(row[j] + 1, row[j - 1] + 1, prev + (ca != cb))
    return row[-1]


def verify(model, work, audio_files):
    mod = remote_module(model)
    asr = model.model
    head = asr.heads[HEAD]
    blank = asr.decodings[HEAD].blank_id
    # Torch starts decoding from blank as well; its embedding row is the padding_idx.
    assert torch.count_nonzero(head.decoder.embed.weight[blank]) == 0

    from sentencepiece import SentencePieceProcessor
    sp = SentencePieceProcessor(model_file=tokenizer_path(model))

    references = []
    for path in audio_files:
        wav = mod.load_audio(path).unsqueeze(0)
        length = torch.tensor([wav.shape[-1]])
        mel, mel_len = asr.preprocessor(wav, length)
        assert int(mel_len[0]) == mel.shape[2], (int(mel_len[0]), mel.shape)
        encoded, _ = asr.encoder(mel, mel_len)
        text = model.transcribe(path)[HEAD].text
        references.append((path, mel.numpy().astype(np.float32), encoded.numpy(), text))
        print(f"[torch] {os.path.basename(path)} ({wav.shape[-1] / 16000:.1f}s): {text}")

    ok = True
    for precision in ("fp32", "int8"):
        folder = os.path.join(work, precision)
        runner = OnnxRnnT(folder, precision, os.path.join(folder, names(precision)["Vocab"]),
                          MAX_SYMBOLS_PER_STEP)
        errors = chars = 0
        exact = True
        for path, mel, torch_encoded, want in references:
            encoded, frames = runner.encode(mel)
            diff = float(np.abs(encoded - torch_encoded).max()) if encoded.shape == torch_encoded.shape else float("nan")
            ids = runner.decode(encoded, frames)
            got = sp.decode(ids)
            got_vocab = runner.text(ids)
            if got_vocab != got.strip():
                print(f"  vocab-file decode differs from sentencepiece: {got_vocab!r} vs {got!r}")
                ok = False
            clip_errors = edit_distance(got, want)
            errors += clip_errors
            chars += len(want)
            exact &= got == want
            print(f"[{precision}] {os.path.basename(path)} frames={frames} "
                  f"max|enc-torch|={diff:.2e} edits={clip_errors}/{len(want)}: {got}")
        cer = errors / max(chars, 1)
        if precision == "fp32":
            passed = exact
            print(f"VERIFY fp32 {'OK' if passed else 'FAIL'} (CER={cer:.2%})")
        else:
            passed = cer <= INT8_CER_LIMIT
            print(f"VERIFY int8 {'OK' if passed else 'FAIL'} (CER={cer:.2%})")
        ok &= passed
    return ok


# --- main ------------------------------------------------------------------

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default=os.path.join("build", "gigaam-v4"))
    ap.add_argument("--verify", action="store_true",
                    help="compare PyTorch and ONNX transcripts (needs ffmpeg on PATH)")
    ap.add_argument("--audio", action="append",
                    help=f"clip for --verify, <=30 s, repeatable (default: {DEFAULT_AUDIO})")
    args = ap.parse_args()

    work = os.path.abspath(args.out)
    fp32 = os.path.join(work, "fp32")
    int8 = os.path.join(work, "int8")
    for folder in (fp32, int8):
        shutil.rmtree(folder, ignore_errors=True)

    model = load_model()
    export_fp32(model, fp32)
    quantize_int8(fp32, int8)
    write_model_card(work)

    print(f"Source: {MODEL_ID}@{REVISION}")
    print_catalog_entries(fp32, "fp32")
    print_catalog_entries(int8, "int8")

    if args.verify and not verify(model, work, args.audio or [DEFAULT_AUDIO]):
        sys.exit(1)


if __name__ == "__main__":
    main()
