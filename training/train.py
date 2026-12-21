"""Train a small MYNO decoder from random weights on user-supplied JSONL."""
import argparse
import json
import math
from pathlib import Path

import torch
from torch import nn
from torch.nn import functional as F

VOCAB = 258
BEGIN, END = 256, 257


class Block(nn.Module):
    def __init__(self, width, heads):
        super().__init__()
        self.heads = heads
        self.norm1 = nn.LayerNorm(width)
        self.qkv = nn.Linear(width, 3 * width)
        self.out = nn.Linear(width, width)
        self.norm2 = nn.LayerNorm(width)
        self.fc = nn.Linear(width, 4 * width)
        self.proj = nn.Linear(4 * width, width)

    def forward(self, x):
        b, t, c = x.shape
        q, k, v = self.qkv(self.norm1(x)).split(c, dim=-1)
        q, k, v = [z.view(b, t, self.heads, c // self.heads).transpose(1, 2)
                   for z in (q, k, v)]
        a = F.scaled_dot_product_attention(q, k, v, is_causal=True)
        x = x + self.out(a.transpose(1, 2).contiguous().view(b, t, c))
        return x + self.proj(F.gelu(self.fc(self.norm2(x)), approximate="tanh"))


class Model(nn.Module):
    def __init__(self, width=64, heads=4, layers=2, context=128):
        super().__init__()
        self.config = dict(width=width, heads=heads, layers=layers, context=context)
        self.token = nn.Embedding(VOCAB, width)
        self.position = nn.Embedding(context, width)
        self.blocks = nn.ModuleList(Block(width, heads) for _ in range(layers))
        self.norm = nn.LayerNorm(width)
        self.head = nn.Linear(width, VOCAB)

    def forward(self, ids):
        x = self.token(ids) + self.position(torch.arange(ids.size(1), device=ids.device))
        for block in self.blocks:
            x = block(x)
        return self.head(self.norm(x))


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--data", nargs="+", required=True, help="JSONL records with prompt and response")
    p.add_argument("--output", required=True, help="Checkpoint prefix")
    p.add_argument("--resume", help="Existing .pt checkpoint")
    p.add_argument("--steps", type=int, default=600)
    p.add_argument("--batch", type=int, default=16)
    p.add_argument("--lr", type=float, default=0.001)
    p.add_argument("--width", type=int, default=64)
    p.add_argument("--layers", type=int, default=2)
    p.add_argument("--heads", type=int, default=4)
    p.add_argument("--context", type=int, default=128)
    p.add_argument("--device", default="cpu")
    a = p.parse_args()
    if a.width % a.heads or a.steps < 1 or a.context < 8:
        p.error("Width must be divisible by heads, and steps/context must be valid.")
    torch.manual_seed(42)
    torch.set_num_threads(min(8, torch.get_num_threads()))
    records = []
    examples = {}
    for path in a.data:
        for line in Path(path).read_text(encoding="utf-8-sig").splitlines():
            if line.strip():
                item = json.loads(line)
                examples[item["prompt"].strip().casefold()] = {
                    "prompt": item["prompt"], "response": item["response"]}
                records.append([BEGIN] + list(("User: " + item["prompt"] +
                    "\nAssistant: " + item["response"] + "\n").encode("utf-8")) + [END])
    if not records:
        p.error("Training data is empty.")
    checkpoint = torch.load(a.resume, map_location="cpu", weights_only=True) if a.resume else None
    config = checkpoint["config"] if checkpoint else dict(width=a.width, heads=a.heads,
                                                           layers=a.layers, context=a.context)
    model = Model(**config).to(a.device)
    if checkpoint:
        model.load_state_dict(checkpoint["state"])
    context = config["context"]
    chunks = [r[i:i + context + 1] for r in records for i in range(0, len(r) - 1, context)]
    chunks = [c for c in chunks if len(c) >= 3]
    opt = torch.optim.AdamW(model.parameters(), lr=a.lr)
    for step in range(a.steps):
        indices = torch.randint(len(chunks), (a.batch,)).tolist()
        batch = torch.full((a.batch, context + 1), -100, dtype=torch.long, device=a.device)
        for j, index in enumerate(indices):
            c = chunks[index]
            batch[j, :len(c)] = torch.tensor(c, device=a.device)
        inp = batch[:, :-1].clamp_min(0)
        logits = model(inp)
        loss = F.cross_entropy(logits.reshape(-1, VOCAB), batch[:, 1:].reshape(-1), ignore_index=-100)
        opt.zero_grad(set_to_none=True)
        loss.backward()
        nn.utils.clip_grad_norm_(model.parameters(), 1.0)
        opt.step()
        if (step + 1) % 100 == 0:
            print(f"{step + 1}/{a.steps} loss={loss.item():.4f}", flush=True)
    prefix = Path(a.output)
    prefix.parent.mkdir(parents=True, exist_ok=True)
    example_path = Path(str(prefix) + ".examples.jsonl")
    if checkpoint and example_path.exists():
        for line in example_path.read_text(encoding="utf-8-sig").splitlines():
            if line.strip():
                item = json.loads(line)
                examples.setdefault(item["prompt"].strip().casefold(), item)
    state = {k: v.detach().cpu() for k, v in model.state_dict().items()}
    torch.save(dict(config=config, state=state), str(prefix) + ".pt")
    exported = dict(config=config, weights={k: v.reshape(-1).tolist() for k, v in state.items()})
    Path(str(prefix) + ".json").write_text(json.dumps(exported, separators=(",", ":")), encoding="utf-8")
    example_path.write_text("".join(json.dumps(item, ensure_ascii=False) + "\n"
                                    for item in examples.values()), encoding="utf-8")


if __name__ == "__main__":
    main()
