#!/usr/bin/env python3
"""Ask the local LM Studio model a question about one or more files.

Claude Code runs this to hand bulk reading (dumps, decompiled code, logs) to a
local model, so only the short answer lands in Claude's context.

Examples:
  python tools/ask_local.py "Which classes touch the player camera?" work/dumps/ObjectDump.txt
  python tools/ask_local.py --grep Camera "List camera-related functions" work/ilspy/*.cs
  type log.txt | python tools/ask_local.py "Summarize the errors" -

Large inputs are split into chunks; each chunk is answered on its own, then the
partial answers are merged. Standard library only.
"""
import argparse
import glob
import json
import os
import re
import sys
import urllib.error
import urllib.request

BASE_URL = os.environ.get("LOCAL_LLM_URL", "http://localhost:1234/v1")
SYSTEM = (
    "You are a precise assistant helping reverse-engineer two games for a mod. "
    "Answer only from the provided text. Quote exact identifiers (class, function, "
    "field names, offsets) verbatim. If the text does not contain the answer, say "
    "'NOT FOUND'. Be terse: bullet points, no preamble."
)


def post(path, payload, timeout=900):
    req = urllib.request.Request(
        BASE_URL + path,
        data=json.dumps(payload).encode("utf-8"),
        headers={"Content-Type": "application/json"},
    )
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8"))


def loaded_model():
    """Prefer an explicit model, else the first loaded LLM LM Studio reports."""
    if os.environ.get("LOCAL_LLM_MODEL"):
        return os.environ["LOCAL_LLM_MODEL"]
    try:
        with urllib.request.urlopen(BASE_URL.replace("/v1", "/api/v0") + "/models", timeout=10) as r:
            models = json.loads(r.read().decode("utf-8")).get("data", [])
        for m in models:
            if m.get("state") == "loaded" and m.get("type") in ("llm", "vlm"):
                return m["id"]
    except Exception:
        pass
    sys.exit("ask_local: no model loaded. Run: lms load <model>  (or set LOCAL_LLM_MODEL)")


def strip_thinking(text):
    return re.sub(r"<think>.*?</think>", "", text or "", flags=re.S).strip()


THINK = False  # set by --think; reasoning eats max_tokens and is slow on bulk scans


def chat(model, user, max_tokens):
    payload = {
        "model": model,
        "messages": [{"role": "system", "content": SYSTEM}, {"role": "user", "content": user}],
        "temperature": 0.2,
        "max_tokens": max_tokens,
    }
    if not THINK:
        payload["reasoning_effort"] = "none"  # LM Studio: turns off Qwen-style thinking
    out = post("/chat/completions", payload)
    return strip_thinking(out["choices"][0]["message"].get("content"))


def read_inputs(paths, grep, context):
    texts = []
    for p in paths:
        files = [p] if p == "-" else (glob.glob(p, recursive=True) or [p])
        for f in files:
            if f == "-":
                data = sys.stdin.read()
            else:
                with open(f, "r", encoding="utf-8", errors="replace") as fh:
                    data = fh.read()
            if grep:
                lines = data.splitlines()
                rx = re.compile(grep, re.I)
                keep = set()
                for i, line in enumerate(lines):
                    if rx.search(line):
                        keep.update(range(max(0, i - context), min(len(lines), i + context + 1)))
                data = "\n".join(lines[i] for i in sorted(keep))
            if data.strip():
                texts.append(f"===== {f} =====\n{data}")
    return "\n\n".join(texts)


def chunks(text, size):
    lines, cur, n = text.splitlines(keepends=True), [], 0
    for line in lines:
        if n + len(line) > size and cur:
            yield "".join(cur)
            cur, n = [], 0
        cur.append(line[:size])
        n += len(line)
    if cur:
        yield "".join(cur)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("question")
    ap.add_argument("files", nargs="*", help="files or globs; '-' for stdin; none = question only")
    ap.add_argument("--grep", help="regex: keep only matching lines (+context) before sending")
    ap.add_argument("--context", type=int, default=3, help="lines of context around --grep hits")
    ap.add_argument("--chunk-chars", type=int, default=40000,
                    help="chars per chunk (dumps run ~2 chars/token; keep under the loaded context length)")
    ap.add_argument("--max-tokens", type=int, default=1500)
    ap.add_argument("--think", action="store_true", help="let the model reason first (slower, for hard questions)")
    ap.add_argument("--max-chunks", type=int, default=40, help="safety cap on chunks")
    a = ap.parse_args()
    global THINK
    THINK = a.think

    model = loaded_model()
    text = read_inputs(a.files, a.grep, a.context) if a.files else ""
    try:
        if not text:
            print(chat(model, a.question, a.max_tokens))
            return
        parts = list(chunks(text, a.chunk_chars))
        if len(parts) > a.max_chunks:
            sys.exit(f"ask_local: {len(parts)} chunks exceeds --max-chunks {a.max_chunks}; narrow with --grep")
        answers = []
        for i, part in enumerate(parts, 1):
            print(f"[ask_local] {model}: chunk {i}/{len(parts)}", file=sys.stderr)
            ans = chat(model, f"QUESTION: {a.question}\n\nTEXT:\n{part}", a.max_tokens)
            if ans and "NOT FOUND" not in ans[:40]:
                answers.append(ans)
        if not answers:
            print("NOT FOUND")
        elif len(answers) == 1:
            print(answers[0])
        else:
            merged = "\n\n---\n\n".join(answers)
            print(chat(model, f"Merge these partial answers to '{a.question}' into one deduplicated answer. "
                              f"Keep every exact identifier.\n\n{merged}", a.max_tokens))
    except urllib.error.HTTPError as e:
        body = e.read().decode("utf-8", "replace")[:500]
        sys.exit(f"ask_local: server error {e.code}: {body} (If it mentions context length, lower --chunk-chars or narrow with --grep.)")
    except urllib.error.URLError as e:
        sys.exit(f"ask_local: cannot reach {BASE_URL} ({e}). Start it with: lms server start")


if __name__ == "__main__":
    main()
