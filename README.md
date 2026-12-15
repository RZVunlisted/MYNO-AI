# MYNO AI

MYNO AI is a Windows desktop assistant that uses local Ollama models. The app includes a WebView2 interface, optional voice features, a scoped project workspace, and a local image-service connection.

**Developer:** Jean Nicklas Laydorff

## Build on Windows

Install the .NET 10 SDK and the Microsoft Edge WebView2 Runtime, then run:

```powershell
dotnet publish NovaWindowsApp.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

The app executable is written to `publish/MYNOAI.exe`.

## Local services

- Ollama is optional and runs locally on the PC.
- The image-generation connection expects a local ComfyUI service.
- Supertonic voice assets are installed separately and are not stored in this repository.

## Releases

Tag a version as `vMAJOR.MINOR.PATCH` (for example `v1.0.0`). The GitHub Actions workflow builds the Windows executable and attaches it to a GitHub Release.

This repository is private. The app's Update button opens this repository's Releases page; GitHub requires you to sign in before viewing or downloading private releases.

