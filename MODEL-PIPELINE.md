# MYNO model test and release path

## 1. Test in Colab

In MYNO, type `/myno-dev` in the chat input to toggle Dev mode and reveal the
Colab test-server settings. Open `colab/MYNO-Colab-Server.ipynb` and run the
cells in order. In the model startup cell, set `MYNO_MODEL_NAME` to the Ollama
model tag being evaluated. The notebook reports a temporary URL and token; that
session is for development and testing and stops being reachable when its
runtime disconnects.

## 2. Package an accepted model

An Ollama tag can be tested directly. For a model trained outside Ollama, first
export or convert its weights to a format supported by the selected inference
runtime, and create an Ollama model with a `Modelfile` if using Ollama. Keep the
original checkpoint and training data separately.

The current `training/train.py` checkpoints are tiny custom decoder weights plus
example JSONL. They are experimental, are not Gemma weights, and are not directly
loadable by Ollama or the Hugging Face Space template. A matching inference
implementation or conversion workflow still needs to be built for those files.

## 3. Deploy the production candidate

The `huggingface-space/` folder is a Docker Space template exposing the same
Ollama-compatible `/api/tags` and `/api/chat` endpoints used by MYNO. Deploy it
under the MYNO owner's Hugging Face account, set a private `MYNO_API_TOKEN`
secret, and set `MYNO_MODEL_NAME` to the reviewed Ollama model tag. A Space URL
does not exist until the Space is created.

Do not bake a shared Space token into a public Windows executable: users can
extract it. Broad public distribution needs per-user auth or server-side
request/quota controls first. A private beta can use per-user token entry.

`/myno-dev` only hides or reveals developer settings in the client. It is not an
authentication mechanism and does not protect a remote Space or its token.

## Current service limits

The default Hugging Face CPU Basic runtime has no GPU and may be slow for a 4B
model. Hugging Face documents free CPU Spaces as sleep-capable after inactivity;
GPU hardware costs extra, and their current Spaces overview says Docker/Gradio
compute Spaces require a paid plan to create. Check the current plan before
deploying. The Colab notebook remains the free development path where available.
