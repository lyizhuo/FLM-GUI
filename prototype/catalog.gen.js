// Generated from src/model_list.json of FastFlowLM v1.0.14 (real catalog data)
// stream: verified against src/server/rest_handler.cpp (Qwen3_ASR only)
// lab: upstream vendor; tag prefix wins when an engine is shared
window.FLM_CATALOG = [
  {
    "tag": "whisper-v3:turbo",
    "name": "Whisper-V3-Turbo-NPU2",
    "type": "asr",
    "params": "1B",
    "sizeGb": 1.0,
    "ctx": 448,
    "family": "whisper-v3",
    "quant": "Q4_1",
    "think": false,
    "labels": [
      "audio",
      "realtime-transcription",
      "transcription"
    ],
    "asr": true,
    "vlm": false,
    "backend": "flm",
    "installed": true,
    "minVer": "0.9.14",
    "footprint": 0.61,
    "files": [
      "config.json",
      "tokenizer.json",
      "tokenizer_config.json",
      "model.q4nx"
    ],
    "url": "https://huggingface.co/FastFlowLM/Whisper-V3-Turbo-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "streamNote": "catalog label says realtime-transcription, but the server only streams for r2t2",
    "lab": "OpenAI"
  },
  {
    "tag": "r2t2:1.7b",
    "name": "Confucius4-R2T2-NPU2",
    "type": "asr",
    "params": "2B",
    "sizeGb": 3.92,
    "ctx": 2048,
    "family": "r2t2",
    "quant": "Q8_0 / Q4_1",
    "think": false,
    "labels": [
      "audio",
      "transcription"
    ],
    "asr": true,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "1.0.14",
    "footprint": 3.6,
    "files": [
      "config.json",
      "model.q4nx",
      "audio_weight.q4nx",
      "npu_q41.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "chat_template.jinja",
      "MODEL_LICENSE"
    ],
    "url": "https://huggingface.co/FastFlowLM/Confucius4-R2T2-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": true,
    "lab": "NetEase Youdao"
  },
  {
    "tag": "embed-gemma:300m",
    "name": "Embedding-Gemma-300M-NPU2",
    "type": "embed",
    "params": "300M",
    "sizeGb": 0.3,
    "ctx": 2048,
    "family": "embed-gemma",
    "quant": "none",
    "think": false,
    "labels": [
      "embeddings"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": true,
    "minVer": "0.9.15",
    "footprint": 0.61,
    "files": [
      "config.json",
      "tokenizer.json",
      "tokenizer_config.json",
      "model.q4nx"
    ],
    "url": "https://huggingface.co/FastFlowLM/Embedding-Gemma-300M-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Google"
  },
  {
    "tag": "llama3.2:1b",
    "name": "Llama-3.2-1B-NPU2",
    "type": "llm",
    "params": "1B",
    "sizeGb": 1.0,
    "ctx": 131072,
    "family": "llama3",
    "quant": "Q4_1",
    "think": false,
    "labels": [],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": true,
    "minVer": "0.9.21",
    "footprint": 1.2,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json"
    ],
    "url": "https://huggingface.co/FastFlowLM/Llama-3.2-1B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Meta"
  },
  {
    "tag": "llama3.2:3b",
    "name": "Llama-3.2-3B-NPU2",
    "type": "llm",
    "params": "3B",
    "sizeGb": 3.0,
    "ctx": 65536,
    "family": "llama3",
    "quant": "Q4_1",
    "think": false,
    "labels": [],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "0.9.21",
    "footprint": 2.6,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json"
    ],
    "url": "https://huggingface.co/FastFlowLM/Llama-3.2-3B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Meta"
  },
  {
    "tag": "llama3.1:8b",
    "name": "Llama-3.1-8B-NPU2",
    "type": "llm",
    "params": "8B",
    "sizeGb": 8.0,
    "ctx": 16384,
    "family": "llama3",
    "quant": "Q4_1",
    "think": false,
    "labels": [],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "0.9.21",
    "footprint": 5.4,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json"
    ],
    "url": "https://huggingface.co/FastFlowLM/Llama-3.1-8B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Meta"
  },
  {
    "tag": "qwen3:0.6b",
    "name": "Qwen3-0.6B-NPU2",
    "type": "llm",
    "params": "0.6B",
    "sizeGb": 0.6,
    "ctx": 32768,
    "family": "qwen3",
    "quant": "Q4_1",
    "think": false,
    "labels": [
      "reasoning"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "0.9.22",
    "footprint": 0.65,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json"
    ],
    "url": "https://huggingface.co/FastFlowLM/Qwen3-0.6B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Alibaba"
  },
  {
    "tag": "qwen3:4b",
    "name": "Qwen3-4B-NPU2",
    "type": "llm",
    "params": "4B",
    "sizeGb": 4.0,
    "ctx": 32768,
    "family": "qwen3",
    "quant": "Q4_1",
    "think": true,
    "labels": [
      "reasoning",
      "tool-calling"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": true,
    "minVer": "0.9.22",
    "footprint": 3.1,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json"
    ],
    "url": "https://huggingface.co/FastFlowLM/Qwen3-4B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Alibaba"
  },
  {
    "tag": "qwen3:8b",
    "name": "Qwen3-8B-NPU2",
    "type": "llm",
    "params": "8B",
    "sizeGb": 8.0,
    "ctx": 16384,
    "family": "qwen3",
    "quant": "Q4_1",
    "think": true,
    "labels": [
      "reasoning",
      "tool-calling"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "0.9.22",
    "footprint": 5.6,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json"
    ],
    "url": "https://huggingface.co/FastFlowLM/Qwen3-8B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Alibaba"
  },
  {
    "tag": "qwen3.5:4b",
    "name": "Qwen3.5-4B-NPU2",
    "type": "vlm",
    "params": "4B",
    "sizeGb": 4.0,
    "ctx": 32768,
    "family": "qwen3.5",
    "quant": "Q4_K",
    "think": true,
    "labels": [
      "vision",
      "reasoning",
      "tool-calling"
    ],
    "asr": false,
    "vlm": true,
    "backend": "flm",
    "installed": false,
    "minVer": "1.0.3",
    "footprint": 3.2,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "vision_weight.q4nx",
      "chat_template.jinja"
    ],
    "url": "https://huggingface.co/FastFlowLM/Qwen3.5-4B-NPU2/resolve/flm_q4k_high_precision",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Alibaba"
  },
  {
    "tag": "qwen3.5:9b",
    "name": "Qwen3.5-9B-NPU2",
    "type": "vlm",
    "params": "9B",
    "sizeGb": 9.0,
    "ctx": 32768,
    "family": "qwen3.5",
    "quant": "Q4_K",
    "think": true,
    "labels": [
      "vision",
      "reasoning",
      "tool-calling"
    ],
    "asr": false,
    "vlm": true,
    "backend": "flm",
    "installed": false,
    "minVer": "1.0.3",
    "footprint": 7.6,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "vision_weight.q4nx",
      "chat_template.jinja"
    ],
    "url": "https://huggingface.co/FastFlowLM/Qwen3.5-9B-NPU2/resolve/flm_q4k_high_precision",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Alibaba"
  },
  {
    "tag": "qwen3.6-moe:35b-a3b",
    "name": "Qwen3.6-35B-A3B-NPU2",
    "type": "vlm",
    "params": "35B",
    "sizeGb": 35.0,
    "ctx": 32768,
    "family": "qwen3.6-moe",
    "quant": "Q4_K",
    "think": true,
    "labels": [
      "vision",
      "reasoning",
      "tool-calling"
    ],
    "asr": false,
    "vlm": true,
    "backend": "flm",
    "installed": false,
    "minVer": "1.0.3",
    "footprint": 20.6,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "vision_weight.q4nx",
      "chat_template.jinja"
    ],
    "url": "https://huggingface.co/FastFlowLM/Qwen3.6-35B-A3B-NPU2/resolve/flm_q4k_high_precision",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Alibaba"
  },
  {
    "tag": "gemma3:4b",
    "name": "Gemma3-4B-NPU2",
    "type": "vlm",
    "params": "4B",
    "sizeGb": 4.0,
    "ctx": 65536,
    "family": "gemma3",
    "quant": "Q4_1",
    "think": false,
    "labels": [
      "vision"
    ],
    "asr": false,
    "vlm": true,
    "backend": "flm",
    "installed": true,
    "minVer": "1.0.15",
    "footprint": 4.4,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "vision_weight.q4nx"
    ],
    "url": "https://huggingface.co/FastFlowLM/Gemma3-4B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Google"
  },
  {
    "tag": "gemma4-it:e4b",
    "name": "Gemma4-E4B-IT-NPU2",
    "type": "vlm",
    "params": "8B",
    "sizeGb": 4.0,
    "ctx": 32768,
    "family": "gemma4e",
    "quant": "Q4_1",
    "think": true,
    "labels": [
      "audio",
      "vision",
      "reasoning",
      "tool-calling",
      "chat-transcription"
    ],
    "asr": true,
    "vlm": true,
    "backend": "flm",
    "installed": false,
    "minVer": "0.9.43",
    "footprint": 8.5,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "vision_weight.q4nx",
      "audio_weight.q4nx",
      "chat_template.jinja"
    ],
    "url": "https://huggingface.co/FastFlowLM/Gemma4-E4B-IT-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Google"
  },
  {
    "tag": "gpt-oss:20b",
    "name": "GPT-OSS-20B-NPU2",
    "type": "llm",
    "params": "20B",
    "sizeGb": 20.0,
    "ctx": 8192,
    "family": "gpt-oss",
    "quant": "Q4_1",
    "think": true,
    "labels": [
      "reasoning"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "0.9.20",
    "footprint": 13.5,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json"
    ],
    "url": "https://huggingface.co/FastFlowLM/GPT-OSS-20B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "OpenAI"
  },
  {
    "tag": "phi4-mini-it:4b",
    "name": "Phi4-mini-Instruct-NPU2",
    "type": "llm",
    "params": "4B",
    "sizeGb": 4.0,
    "ctx": 32768,
    "family": "phi4",
    "quant": "Q4_1",
    "think": false,
    "labels": [],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "0.9.25",
    "footprint": 3.4,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json"
    ],
    "url": "https://huggingface.co/FastFlowLM/Phi4-mini-Instruct-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Microsoft"
  },
  {
    "tag": "lfm2:1.2b",
    "name": "LFM2-1.2B-NPU2",
    "type": "llm",
    "params": "1.2B",
    "sizeGb": 1.2,
    "ctx": 32768,
    "family": "lfm2",
    "quant": "Q4_0",
    "think": false,
    "labels": [],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "0.9.24",
    "footprint": 0.94,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json"
    ],
    "url": "https://huggingface.co/FastFlowLM/LFM2-1.2B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Liquid AI"
  },
  {
    "tag": "deepseek-r1:8b",
    "name": "Deepseek-R1-Distill-Llama-8B-NPU2",
    "type": "llm",
    "params": "8B",
    "sizeGb": 8.0,
    "ctx": 16384,
    "family": "deepseek-r1",
    "quant": "Q4_1",
    "think": true,
    "labels": [
      "reasoning"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "0.9.43",
    "footprint": 5.4,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json"
    ],
    "url": "https://huggingface.co/FastFlowLM/Deepseek-R1-Distill-Llama-8B-NPU2/resolve/main",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "DeepSeek"
  },
  {
    "tag": "qwen3vl-it:4b",
    "name": "Qwen3-VL-4B-Instruct-NPU2",
    "type": "vlm",
    "params": "4B",
    "sizeGb": 4.0,
    "ctx": 32768,
    "family": "qwen3vl",
    "quant": "Q4_1",
    "think": false,
    "labels": [
      "vision",
      "tool-calling"
    ],
    "asr": false,
    "vlm": true,
    "backend": "flm",
    "installed": false,
    "minVer": "0.9.22",
    "footprint": 3.9,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "vision_weight.q4nx"
    ],
    "url": "https://huggingface.co/FastFlowLM/Qwen3-VL-4B-Instruct-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Alibaba"
  },
  {
    "tag": "d3:mini",
    "name": "D3-Mini-NPU2",
    "type": "decision",
    "params": "4B",
    "sizeGb": 3.43,
    "ctx": 32768,
    "family": "d3",
    "quant": "Q4_K",
    "think": false,
    "labels": [
      "decision"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "1.0.11",
    "footprint": 3.2,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "chat_template.jinja",
      "decision_config.json",
      "readout.safetensors",
      "vision_weight.q4nx"
    ],
    "url": "https://huggingface.co/FastFlowLM/D3-Mini-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "FastFlowLM"
  },
  {
    "tag": "d3:lite",
    "name": "D3-Lite-NPU2",
    "type": "decision",
    "params": "0.8B",
    "sizeGb": 0.8,
    "ctx": 32768,
    "family": "d3",
    "quant": "Q4_K",
    "think": false,
    "labels": [
      "decision"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "1.0.11",
    "footprint": 0.72,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "chat_template.jinja",
      "decision_config.json",
      "readout.safetensors",
      "vision_weight.q4nx"
    ],
    "url": "https://huggingface.co/FastFlowLM/D3-Lite-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "FastFlowLM"
  },
  {
    "tag": "inkling-2:mini",
    "name": "Inkling-2-Mini-NPU2",
    "type": "vlm",
    "params": "26B-A3B",
    "sizeGb": 17.27,
    "ctx": 65536,
    "family": "inkling-2",
    "quant": "Q4_K",
    "think": true,
    "labels": [
      "vision",
      "reasoning",
      "tool-calling"
    ],
    "asr": false,
    "vlm": true,
    "backend": "flm",
    "installed": false,
    "minVer": "1.0.14",
    "footprint": 20.0,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "chat_template.jinja",
      "vision_weight.q4nx"
    ],
    "url": "https://huggingface.co/FastFlowLM/Inkling-2-Mini-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "FastFlowLM"
  },
  {
    "tag": "qwen3.6-moe-core:35b-a3b",
    "name": "Qwen3.6-35B-A3B",
    "type": "llm",
    "params": "35B",
    "sizeGb": 21.31,
    "ctx": 262144,
    "family": "qwen3.6-moe",
    "quant": "Q4_G32",
    "think": true,
    "labels": [
      "reasoning",
      "tool-calling"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": false,
    "minVer": "1.0.6",
    "footprint": 21.3,
    "files": [
      "Qwen3.6-35B-A3B-Q4_G32.gguf",
      "tokenizer.json",
      "tokenizer_config.json",
      "config.json",
      "chat_template.jinja"
    ],
    "url": "https://huggingface.co/amd/Qwen3.6-35B-A3B-Q4_G32-GGUF/resolve/53a2155ba4237f4bffc3914b2f63cbb0bc68585b",
    "base": null,
    "platforms": [
      "dev04"
    ],
    "stream": false,
    "lab": "Alibaba"
  },
  {
    "tag": "nemotron3.5-bolt:e4b",
    "name": "Nemotron-3.5-Bolt-E4B-NPU2",
    "type": "vlm",
    "params": "8B",
    "sizeGb": 4.0,
    "ctx": 32768,
    "family": "gemma4e",
    "quant": "Q4_1",
    "think": true,
    "labels": [
      "audio",
      "vision",
      "reasoning",
      "tool-calling",
      "chat-transcription"
    ],
    "asr": true,
    "vlm": true,
    "backend": "flm",
    "installed": false,
    "minVer": "1.0.11",
    "footprint": 8.5,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "vision_weight.q4nx",
      "audio_weight.q4nx",
      "chat_template.jinja"
    ],
    "url": "https://huggingface.co/FastFlowLM/Nemotron-3.5-Bolt-E4B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "NVIDIA"
  },
  {
    "tag": "hy-mt2-flash:1.8b",
    "name": "Hy-MT2-1.8B-NPU2",
    "type": "llm",
    "params": "1.8B",
    "sizeGb": 1.8,
    "ctx": 1024,
    "family": "hunyuan",
    "quant": "Q4_0",
    "think": false,
    "labels": [
      "translation",
      "single-turn"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": true,
    "minVer": "1.0.13",
    "footprint": 1.4,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "chat_template.jinja"
    ],
    "url": "https://huggingface.co/FastFlowLM/Hy-MT2-1.8B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Tencent"
  },
  {
    "tag": "hy-mt3-flash:1.8b",
    "name": "Hy-MT3-1.8B-NPU2",
    "type": "llm",
    "params": "1.8B",
    "sizeGb": 1.8,
    "ctx": 8192,
    "family": "hunyuan",
    "quant": "Q4_K",
    "think": false,
    "labels": [
      "translation",
      "single-turn"
    ],
    "asr": false,
    "vlm": false,
    "backend": "flm",
    "installed": true,
    "minVer": "1.0.14",
    "footprint": 1.4,
    "files": [
      "config.json",
      "model.q4nx",
      "tokenizer.json",
      "tokenizer_config.json",
      "chat_template.jinja"
    ],
    "url": "https://huggingface.co/FastFlowLM/Hy-MT3-1.8B-NPU2",
    "base": null,
    "platforms": [
      "aie2p"
    ],
    "stream": false,
    "lab": "Tencent"
  }
];
