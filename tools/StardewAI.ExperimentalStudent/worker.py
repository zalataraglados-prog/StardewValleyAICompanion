"""Local JSONL adapter for a pinned Qwen GGUF + hybrid scoring head. No text decoding."""
import hashlib
import json
import math
import os
from pathlib import Path
import sys

os.environ["OPENBLAS_NUM_THREADS"] = "1"
import numpy as np

FIELDS = ("ticks", "energy", "friendship", "xp", "fishCollection", "shipping", "giftCost", "castBefore")


def project(goal, action):
    option = action["option"]
    values = action["features"]
    if set(values) != set(FIELDS):
        raise ValueError("Unexpected feature schema")
    row = {"goal/" + goal: 1., "action/" + option: 1.}
    tokens = [option]
    for field in FIELDS:
        value = round(values[field], 6)
        if not math.isfinite(value):
            raise ValueError("Non-finite feature")
        if field == "castBefore" and (option != "fishing.catch_fish" or value <= 0):
            continue
        if field == "ticks" or value:
            number = f"{value:g}"
            tokens.append(f"{field}={number}")
            row[field] = float(number)
    return " ".join(tokens), row


def verify(path, digest):
    with open(path, "rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != digest:
            raise ValueError("Wrong model or head digest")


class Hybrid:
    def __init__(self, config):
        verify(config["head"], config["headSha256"])
        with np.load(config["head"], allow_pickle=False) as data:
            self.columns = data["columns"].tolist()
            self.hscale = float(data["hscale"])
            self.nscale = data["nscale"]
            self.weights = data["hybrid"]
        if (len(set(self.columns)) != len(self.columns)
                or self.nscale.shape != (len(self.columns),)
                or not math.isfinite(self.hscale) or self.hscale <= 0
                or not np.all(np.isfinite(self.nscale) & (self.nscale > 0))
                or not np.isfinite(self.weights).all()):
            raise ValueError("Invalid hybrid head")

    def score(self, engine, goal, actions):
        rows = [project(goal, action) for action in actions]
        if any(set(row).difference(self.columns) for _, row in rows):
            return None
        # Fixed batch order independent of the upstream rank. Restore original slots afterwards.
        order = sorted(range(len(rows)), key=lambda i: rows[i][0])
        hidden = engine.rank(goal, [rows[i][0] for i in order])
        raw = np.array([[rows[i][1].get(key, 0.) for key in self.columns] for i in order])
        inputs = np.concatenate([np.stack(hidden).astype(float) / self.hscale, raw / self.nscale], axis=1)
        if self.weights.shape != (inputs.shape[1],):
            raise ValueError("Head dimension mismatch")
        values = inputs @ self.weights
        return [dict(index=i, value=float(v)) for i, v in zip(order, values, strict=True)]


def main(path):
    config = json.loads(Path(path).read_bytes())
    for directory in config.get("pythonPaths", []):
        sys.path.insert(0, directory)
    dlls = [os.add_dll_directory(p) for p in config.get("dllPaths", [])]
    if dlls:
        os.environ["PATH"] = os.pathsep.join(config["dllPaths"] + [os.environ["PATH"]])
    if config["layers"] == 0:
        os.environ["CUDA_VISIBLE_DEVICES"] = "-1"
    from qwen_embeddings import Engine

    head = Hybrid(config)
    verify(config["model"], config["modelSha256"])
    with Engine(config["model"], config["layers"], config["architecture"]) as engine:
        for line in sys.stdin:
            data = json.loads(line)
            if data["engine"] != config["id"] or data["version"] != config["version"]:
                raise ValueError("Unbound profile")
            scores = head.score(engine, data["goal"], data["actions"])
            result = dict(request=data["request"], engine=config["id"], version=config["version"])
            if scores is None:
                result["error"] = "unsupported"
            else:
                result["scores"] = scores
            print(json.dumps(result, allow_nan=False), flush=True)


if __name__ == "__main__":
    main(sys.argv[1])
