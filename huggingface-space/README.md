---
title: MYNO AI Inference API
emoji: 🧠
colorFrom: blue
colorTo: purple
sdk: docker
app_port: 7860
---

# MYNO AI inference backend

This Docker Space exposes an Ollama-compatible API for the MYNO desktop client.
It is the production-serving template. The separate `colab/` notebook remains
the experimental test server for new model candidates.

## Configure the Space

1. Create a Docker Space and upload the contents of this folder.
2. In Space Settings, add a secret named `MYNO_API_TOKEN` with a long random value.
3. Optionally add a variable named `MYNO_MODEL_NAME` (defaults to `gemma3:4b`).
4. Copy the Space URL and token into MYNO's Hugging Face connection settings.

The token is required. Do not put it in this repository or in a public release.
For a public Windows download, a shared token embedded in the EXE is extractable;
before broad distribution, add per-user authentication or other service-side access
control and request limits.

## Model files

This template pulls the selected Ollama model when the Space starts. Set
`MYNO_MODEL_NAME` to a model already available in the Ollama registry. To publish
a trained MYNO model, first export/package it in a format supported by the chosen
runtime, store it in a Hugging Face model repository, then update this Space to
download and register that artifact. MYNO profile names alone are not model weights.

The default CPU hardware can run the service, but a 4B model may respond slowly.
Free CPU Spaces can sleep after inactivity, and model files may need to download
again after a fresh runtime. GPU hardware is a separate paid upgrade.
