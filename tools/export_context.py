"""Export only masked-position logits. No text generation or remote model code."""

import shutil
import sys

import numpy as np
import onnxruntime as ort
import torch
from fetch_eval import CACHE, MODELS
from transformers import AutoModelForMaskedLM


class Masked(torch.nn.Module):
    def __init__(self, path):
        super().__init__()
        self.lm = AutoModelForMaskedLM.from_pretrained(
            path, local_files_only=True, attn_implementation="eager"
        ).eval()

    def forward(self, ids, positions):
        states = self.lm.bert(
            input_ids=ids, attention_mask=torch.ones_like(ids)
        ).last_hidden_state
        return self.lm.cls(states[torch.arange(ids.shape[0]), positions])


def main():
    torch.set_num_threads(2)
    for name in sys.argv[1:] or ["rubert-tiny", "rubert-tiny2"]:
        path = CACHE / name
        out = MODELS / "context" / name
        out.mkdir(exist_ok=True, parents=True)
        model = Masked(path).eval()
        ids = torch.tensor([[2, 5, 4, 7, 3], [2, 4, 6, 7, 3]])
        positions = torch.tensor([2, 1])
        dst = out / "model.onnx"
        torch.onnx.export(
            model,
            (ids, positions),
            dst,
            dynamo=False,
            opset_version=17,
            input_names=["ids", "positions"],
            output_names=["logits"],
            dynamic_axes={
                "ids": {0: "batch", 1: "length"},
                "positions": {0: "batch"},
                "logits": {0: "batch"},
            },
        )
        session = ort.InferenceSession(str(dst))
        actual = session.run(
            None, {"ids": ids.numpy(), "positions": positions.numpy()}
        )[0]
        np.testing.assert_allclose(
            actual, model(ids, positions).detach().numpy(), atol=0.001
        )
        shutil.copyfile(path / "vocab.txt", out / "vocab.txt")
        print(name, actual.shape, flush=True)


if __name__ == "__main__":
    main()
