# MYNO AI

MYNO AI is a Windows desktop assistant with a WebView2 interface, optional voice features, a scoped project workspace, and local image-generation support.

**Developer:** Rezov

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
