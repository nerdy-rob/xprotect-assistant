# Training the built-in model

The built-in model (Qwen3-1.7B) can be fine-tuned on XProtect Assistant examples so it writes better
MilestonePSTools scripts. Fine-tuning teaches it how the commands work, not your system: camera names still come from
live lookups, and the approval step and safety checks stay.

## What is here

| File | Purpose |
|---|---|
| `examples/*.ps1x` | One written example for each of the 291 MilestonePSTools commands: a question, the explanation and the script a good answer gives, and whether it changes anything. They go beyond the official examples (pipelines across commands, checks before changes, reading values back, CSV, charts and images). |
| `examples/extra-*.ps1x` | More examples for commands that need them (camera groups). Only trained on, so the held-out questions stay the same. |
| `examples.py` | Checks every example against the real syntax in `data/` (commands and parameters exist). Run it after editing. |
| `properties.py`, `properties.json` | Finds made-up properties (`$_.DeviceGroup`): PowerShell gives an empty value for those, so the script runs and shows a wrong answer. Used on the examples and on a model's replies. `test_properties.py` tests it. |
| `parse_examples.ps1` | Checks that every example script is valid PowerShell. |
| `build_dataset.py` | Builds the question list: the written examples plus the official examples that suit a non-interactive script. Every 10th written example is kept out of training to measure the result. |
| `reports.py` | Questions that teach the model to choose a built-in report or action before it writes a script (`data/report_chooser.txt` is what it is told). Checked by the build. The fixed test set, `tests/eval/reports.csv`, is never trained on. |
| `score_reports.py` | Scores a model on choosing a report. |
| `run-after.ps1` | Starts `train-on-windows.ps1` unattended once another job on the same card has finished. |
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

Examples are checked against the command syntax, and against Milestone's own library for the properties of the most
common objects (cameras, groups, hardware, roles and so on), but have not been run against a VMS. Property names of
other objects are best guesses where the docs don't list them.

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

## Choosing a report

When no known wording matches, a model trained for it is first asked which report or action fits, and writes a script
only when it answers `none`. A report runs at once; an action only opens its form. The app asks only a model whose
folder holds `chooses_reports.txt`, which `train-on-windows.ps1` writes, so models trained before this are not asked.
A model shipped by `build.yml` needs that file too: `tools/build_model.sh` has to write it once such a model is chosen.
