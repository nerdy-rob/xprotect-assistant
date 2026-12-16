# Training the built-in model

The built-in model (Qwen3-1.7B) can be fine-tuned on XProtect Assistant examples so it writes better
MilestonePSTools scripts. Fine-tuning teaches it how the commands work, not your system: camera names still come from
live lookups, and the approval step and safety checks stay.

## What is here

| File | Purpose |
|---|---|
| `examples/*.ps1x` | One written example for each of the 291 MilestonePSTools commands: a question, the explanation and the script a good answer gives, and whether it changes anything. They go beyond the official examples (pipelines across commands, checks before changes, reading values back, CSV, charts and images). |
| `examples.py` | Checks every example against the real syntax in `data/` (commands and parameters exist). Run it after editing. |
| `parse_examples.ps1` | Checks that every example script is valid PowerShell. |
| `build_dataset.py` | Builds the question list: the written examples plus the official examples that suit a non-interactive script. Every 10th written example is kept out of training to measure the result. |
| `train_lora.py` | Trains a LoRA adapter on a GPU and merges it into a full model. |
| `score.py` | Asks a model the held-out questions with the app's prompt and scores the replies. |
| `train_colab.ipynb` | The whole run in Google Colab on a free T4 GPU: score, train, score again, upload. |
| `upload-model.ps1` | Uploads the trained model from `train-on-windows.ps1` to Hugging Face with a model card (asks for a Write token the first time). |
| `train-on-windows.ps1` | The whole run on a Windows machine with an NVIDIA GPU (such as the lab's Tesla T4), with a private copy of Python; ends with the trained model converted for the app. |

The build checks the examples on every push (`examples.py`, `parse_examples.ps1`, and tests that every example
labelled as a change is also caught by the app's safety check).

## Example format

```
### <Command> | <yes|no: changes anything> | <question>
### EXPLAIN <what the script does, as the app would explain it>
<script, without the Import-Module/Connect-Vms line; leave empty when the right answer is a question back>
```

Examples are checked against the command syntax but have not been run against a VMS. Property names in them (for
example `RecordingEnabled`) are best guesses where the docs don't list them; running the read-only ones in the lab
is the next check.

## Running a training round

1. In GitHub: **Actions > Training data > Run workflow**, tick **publish**. It adds the app's exact prompt to each
   question (`XProtectAssistant.exe --prompts`) and puts `train.jsonl` and `eval.jsonl` on the *training-data*
   pre-release. (Pre-releases never replace the latest app release.)
2. Open `training/train_colab.ipynb` in Google Colab (File > Open notebook > GitHub, `nerdy-rob/xprotect-assistant`),
   choose a T4 GPU and run the cells in order. Steps 1 and 3 print the score before and after training.
3. If the score improved, the last cells upload the model to Hugging Face. Then set `MODEL_ID` in
   `.github/workflows/build.yml` to the uploaded model and change `MODEL_CACHE_KEY`; the next build converts it and
   ships it in the installer.

Scores from `score.py` run without the app's JSON guidance, so they are a little lower than the app would get; use
them to compare models, not as absolute numbers.
