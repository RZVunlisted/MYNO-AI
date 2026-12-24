# MYNO experimental models

The Windows app has a model picker, response budget and separate Normal and Code modes. The free profiles 1.1, 1.2 and Code 1.5 use installed Ollama models. Assign them in Settings → MYNO Models. Multiple profiles may use the same underlying model.

The developer mode adds MYNO 1.9 and Code 1.6 and the model-training dialog. In the app, enter `/myno-dev` to open the developer panel and the Colab notebook; its training cell runs on Colab when a GPU is assigned. `/myno-train` opens the optional local trainer. These small decoders start with random weights and train on JSONL examples. They are experimental, have very limited general knowledge and are likely to memorize the bundled examples. They are not comparable to large pretrained assistants. The code model uses a wider network and includes code examples.

The chat currently answers matching questions from the local example file. For other questions it can use an installed Ollama model, with the model name shown below the answer. This fallback can be disabled in settings. The tiny decoder's generated text is withheld because it is not reliable for general conversation. Training updates the checkpoint and saved examples, but those checkpoint weights do not currently power free-form chat responses.

## Local training

For Colab, run the notebook's “MYNO training mode · GPU parameter test” cell after the setup cells. Upload a JSONL file and set profile, steps, width, layers, heads, and context. Checkpoints and exports are saved in Google Drive under `MYNO/Training/models`. Colab GPU access and session duration depend on Google's free runtime.

For local training, install Python 3.12 and PyTorch in a Python environment. In MYNO, enter `/myno-train`. Select the environment's Python executable and a JSONL file. The 1.9 profile defaults to general examples and 1.6 to code examples. Each line contains a prompt and response:

```json
{"prompt":"What is water?","response":"Water is H2O."}
```

Choose 1.9, 1.6 or a new name and mode. Enable continuation to resume from an existing checkpoint. The app reloads the model list when the dialog closes. Models and checkpoints are stored under `%LOCALAPPDATA%\MYNO\models`.

The command-line trainer can also be used independently:

```powershell
python training/train.py --data training/data/general.jsonl --output "$env:LOCALAPPDATA\MYNO\models\1.9" --steps 1000
python training/train.py --data training/data/code.jsonl training/data/general.jsonl --output "$env:LOCALAPPDATA\MYNO\models\1.6" --width 96 --heads 4 --steps 1400
```

Use `--resume path/to/checkpoint.pt` to continue training. Keep the matching .pt file for future training. The JSON export preserves the decoder weights for future inference experiments.
The trainer also saves a matching `.examples.jsonl` file for local example lookup.

## Build

To create the regular build (developer mode can then be enabled with `/myno-dev`):

```powershell
dotnet publish NovaWindowsApp.csproj -c Release -r win-x64 --self-contained true -o publish
```

Developer mode is a local convenience feature, not account-based access control. The trained weights are local and are not included in the repository or release.
