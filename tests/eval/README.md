# Model test set

`questions.csv` holds questions that have been tried on a real XProtect system, with what happened and what a
good answer looks like. A scoring script will later ask the built-in model each question and check its answer
against these columns, so changes to the prompt, examples or model can be measured.

| Column | Meaning |
|---|---|
| `id` | Short unique name |
| `question` | The question as typed |
| `where_tested` | Machine, server and app version |
| `last_result` | What happened, in plain words |
| `expected_route` | The built-in report that should open (its id in `data/reports.json`), `model` if the AI should answer, or `app` for a question about the app itself, which it answers without the AI |
| `changes_anything` | `yes` if the right answer changes XProtect (must wait for Approve), otherwise `no` |
| `should_use` | Commands a good script uses, separated by `;` |
| `should_not_use` | Commands or patterns a good script avoids |

Questions that open a built-in report are still asked of the model directly, so the score shows how it would
cope without the report.

`misses.jsonl` holds questions the shipped model got wrong on a real system, prompt included, for `training/score.py`;
`misses-reports.jsonl` holds the same questions for `training/score_reports.py`. They are never trained on as they stand.
The checks can't see an invented property such as `$_.DeviceGroup`, so read the scripts too.
