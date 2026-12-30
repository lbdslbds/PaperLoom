"""Private stdio protocol. One OpenVINO pipeline serves all local term requests."""
import json
import re
import sys
import openvino_genai as genai

limit = 3072
pipe = genai.LLMPipeline(sys.argv[1], "NPU", MAX_PROMPT_LEN=limit, MIN_RESPONSE_LEN=768,
                         CACHE_DIR="../compiled-2026.5.1")
tokenizer = pipe.get_tokenizer()
languages = {"en": "English", "zh": "Simplified Chinese", "zh-TW": "Traditional Chinese",
             "ja": "Japanese", "ko": "Korean", "de": "German", "fr": "French",
             "es": "Spanish", "it": "Italian", "pt": "Portuguese", "ru": "Russian"}


def extract(text, target, retry=False):
    # Use the non-thinking form of the pinned MiniCPM5 chat template.
    text = text.replace("<|im_", "< im_")
    lang = languages.get(target, target)
    task = (f"Create a bilingual glossary for the paper excerpt. Identify the technical terms and give their standard {lang} translations. "
            "Output one pair per line: original term | translation. No explanation.\n\n")
    if retry:
        task = (f"提取以下论文中的专业术语并翻译为 {lang}。每行只写一对，格式为：原文术语 | 译名。"
                "原文术语必须在材料中出现，没有术语请返回 []。\n\n")
    prompt = "<|im_start|>user\n" + task + text + "<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n"
    if tokenizer.encode(prompt).input_ids.shape[1] > limit - 4:
        mid = len(text) // 2
        return extract(text[:mid], target) + extract(text[mid:], target)
    raw = str(pipe.generate(prompt, max_new_tokens=768, do_sample=False, apply_chat_template=False))
    pairs = []
    source = text.casefold()
    seen = set()
    for row in raw.splitlines():
        row = re.sub(r"^(?:\d+[.)]\s+|[*-]\s+)", "", row.strip().strip("|")).replace("**", "")
        fields = re.split(r"\s*[|｜]\s*", row.strip())
        if len(fields) != 2:
            continue
        src, tgt = fields
        if src.casefold() not in source and tgt.casefold() in source:
            src, tgt = tgt, src
        if (0 < len(src) < 100 and 0 < len(tgt) <= 200 and src.casefold() in source
                and src.casefold() not in seen and any(c.isalpha() for c in src)
                and not re.search(r"[\x00-\x1f]", src + tgt)):
            seen.add(src.casefold())
            pairs.append({"src": src, "tgt": tgt})
    if not pairs and raw.strip() != "[]" and not retry:
        return extract(text, target, True)
    return pairs


print("PL:READY", flush=True)
for line in sys.stdin:
    try:
        job = json.loads(line)
        # Strip BabelDOC's instructions, examples and reference terms from the source text.
        text = job["Prompt"].partition("Input Text:\n" + chr(96) * 3 + "\n")[2]
        text = text.rpartition("\n" + chr(96) * 3)[0] or job["Prompt"]
        terms = extract(text, job["Target"])
        print("PL:" + json.dumps(terms, ensure_ascii=True), flush=True)
    except Exception:
        print("PL:ERROR", flush=True)
