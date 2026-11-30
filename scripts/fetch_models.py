"""Downloads the models and their licence texts, and records exactly what was downloaded."""
import hashlib, json, os, shutil, sys, urllib.request

out, cache = sys.argv[1], sys.argv[2]
os.makedirs(cache, exist_ok=True)
os.makedirs(os.path.join(out, "models"), exist_ok=True)
os.makedirs(os.path.join(out, "licenses"), exist_ok=True)

def get(url):
    request = urllib.request.Request(url, headers={"User-Agent": "VideoTranslator-build"})
    return urllib.request.urlopen(request, timeout=600)

def repo_info(repo):
    return json.load(get(f"https://huggingface.co/api/models/{repo}?blobs=true"))

rows = ["| File | Source | Revision | Size (bytes) | SHA-256 | License tag |", "|---|---|---|---|---|---|"]

def fetch(repo, pick, local):
    info = repo_info(repo)
    matches = [f for f in info["siblings"] if pick(f["rfilename"])]
    if len(matches) != 1:
        sys.exit(f"{repo}: expected one file, found {[f['rfilename'] for f in matches]}; "
                 f"all files: {[f['rfilename'] for f in info['siblings']]}")
    name, expected = matches[0]["rfilename"], (matches[0].get("lfs") or {}).get("sha256")
    cached = os.path.join(cache, local)
    def digest():
        h = hashlib.sha256()
        with open(cached, "rb") as f:
            while block := f.read(1 << 20):
                h.update(block)
        return h.hexdigest()
    if not os.path.exists(cached) or (expected and digest() != expected):
        with get(f"https://huggingface.co/{repo}/resolve/{info['sha']}/{name}") as r, open(cached, "wb") as f:
            shutil.copyfileobj(r, f, 1 << 20)
    actual = digest()
    if expected and actual != expected:
        sys.exit(f"{name}: checksum mismatch")
    shutil.copy(cached, os.path.join(out, "models", local))
    tag = (info.get("cardData") or {}).get("license", "not stated")
    rows.append(f"| {local} | {repo}/{name} | {info['sha']} | {os.path.getsize(cached)} | {actual} | {tag} |")
    return info, tag

fetch("ggerganov/whisper.cpp", lambda n: n == "ggml-large-v3-turbo-q5_0.bin", "ggml-large-v3-turbo-q5_0.bin")
fetch("ggerganov/whisper.cpp", lambda n: n == "ggml-small-q5_1.bin", "ggml-small-q5_1.bin")
fetch("ggml-org/whisper-vad", lambda n: n == "ggml-silero-v5.1.2.bin", "ggml-silero-v5.1.2.bin")

repo = "tencent/Hy-MT3-1.8B-GGUF"
info, tag = fetch(repo, lambda n: n.lower().endswith(".gguf") and "q4_k_m" in n.lower(), "translation.gguf")

# The translation model must really be Apache 2.0. Read the licence file, not just the tag.
licence_files = [f["rfilename"] for f in info["siblings"]
                 if os.path.basename(f["rfilename"]).lower().startswith(("license", "licence", "notice"))]
texts = {}
for name in licence_files:
    texts[name] = get(f"https://huggingface.co/{repo}/resolve/{info['sha']}/{name}").read().decode("utf-8", "replace")
    with open(os.path.join(out, "licenses", "Hy-MT3-" + os.path.basename(name)), "w", encoding="utf-8") as f:
        f.write(texts[name])

report = "# Models\n\n" + "\n".join(rows) + f"\n\nHy-MT3 licence files: {licence_files}\n"
for name, text in texts.items():
    report += f"\n## {name} ({len(text)} chars)\n```\n{text}\n```\n"
with open("model-report.md", "w", encoding="utf-8") as f:
    f.write(report)

joined = "\n".join(texts.values())
if tag != "apache-2.0" or "Apache License" not in joined or "Version 2.0" not in joined:
    sys.exit("Translation model licence could not be confirmed as Apache 2.0. Stopping the build.")
for word in ("Territory", "European Union", "monthly active users", "non-commercial", "NonCommercial\" means"):
    if word in joined:
        sys.exit(f"Translation model licence contains a possible extra restriction: {word}")
