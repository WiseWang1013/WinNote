"""WinNote 3.5 离线翻译 sidecar（OPUS-MT + CTranslate2）。

stdin/stdout 一行一个 JSON；模型放在 WinNote-Models/translate/models/{en-zh,zh-en}。
由 WinNote 启动，不要直接双击运行。
"""
import json
import os
import sys

import ctranslate2
from transformers import AutoTokenizer

_MODELS = {}
_TOKENIZERS = {}


def is_chinese(code):
    return (code or "").lower().startswith("zh")


def choose_direction(source, target, text):
    if is_chinese(source) or (source in ("", "auto") and is_chinese(target) and any("\u4e00" <= ch <= "\u9fff" for ch in text)):
        return "zh-en"
    if is_chinese(target):
        return "en-zh"
    if is_chinese(source):
        return "zh-en"
    return "en-zh"


def load(model_dir):
    if model_dir not in _MODELS:
        _MODELS[model_dir] = ctranslate2.Translator(model_dir, device="cpu", compute_type="float32")
        _TOKENIZERS[model_dir] = AutoTokenizer.from_pretrained(model_dir)
    return _MODELS[model_dir], _TOKENIZERS[model_dir]


def translate(request):
    text = str(request.get("text", ""))
    if not text.strip():
        return {"ok": True, "text": ""}
    models_root = request.get("models") or os.path.join(os.path.dirname(__file__), "models")
    direction = choose_direction(request.get("from", "auto"), request.get("to", "zh-CN"), text)
    model_dir = os.path.join(models_root, direction)
    if not os.path.isdir(model_dir):
        return {"ok": False, "error": "找不到离线模型：" + model_dir}
    translator, tokenizer = load(model_dir)
    tokens = tokenizer.convert_ids_to_tokens(tokenizer.encode(text))
    result = translator.translate_batch([tokens], beam_size=2, max_decoding_length=512)
    out = tokenizer.decode(tokenizer.convert_tokens_to_ids(result[0].hypotheses[0]))
    return {"ok": True, "text": out.strip(), "direction": direction}


def main():
    try:
        sys.stdin.reconfigure(encoding="utf-8")
        sys.stdout.reconfigure(encoding="utf-8")
    except Exception:
        pass
    for line in sys.stdin:
        if not line.strip():
            continue
        try:
            request = json.loads(line)
            response = translate(request)
        except Exception as exc:  # noqa: BLE001
            response = {"ok": False, "error": str(exc)}
        print(json.dumps(response, ensure_ascii=False), flush=True)


if __name__ == "__main__":
    main()
