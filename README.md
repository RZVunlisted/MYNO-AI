# MYNO AI

MYNO AI is a Windows desktop assistant with a WebView2 interface, optional voice features, a scoped project workspace, and local image-generation support.

**Developer:** Rezov

## Production and test servers

- `colab/MYNO-Colab-Server.ipynb` is the development/test server. It keeps the
  selected candidate model in Colab and prints a temporary URL and token.
- `huggingface-space/` is the production Docker Space template. A Hugging Face
  Space must be created and configured before the regular app can auto-connect.
  The current template requires the private `MYNO_API_TOKEN` Space secret.
- The desktop app can still use local Ollama when no remote server is configured.
- Colab controls are hidden in normal mode. Type `/myno-dev` in the chat input
  to toggle the temporary Dev mode and show the Colab test-server settings.

The small experimental checkpoints produced by `training/train.py` are not
Ollama/Gemma model weights and cannot yet be deployed as Hugging Face inference
models. They require a compatible inference implementation or conversion step.

## Models

MYNO includes Normal and Code modes, a model picker and an adjustable response effort. See [training](training/README.md) for the experimental local model trainer and owner-preview build.

## Build on Windows

Install the .NET 10 SDK and the Microsoft Edge WebView2 Runtime, then run:

```powershell
dotnet publish NovaWindowsApp.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

The app executable is written to `publish/MYNOAI.exe`.

## Updates and downloads

Every push to `main` builds the Windows executable, publishes it as the latest GitHub release, then removes the previous releases. The app's **Update** button opens the latest release page. **Download latest version** opens the current `MYNOAI.exe` directly.

The repository is private, so GitHub requires you to sign in and have access before downloading. The permanent download address is `https://github.com/RZVunlisted/MYNO-AI/releases/latest/download/MYNOAI.exe`.
