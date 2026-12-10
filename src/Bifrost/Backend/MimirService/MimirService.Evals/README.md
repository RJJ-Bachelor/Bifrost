# Generalization eval dataset

The dataset measures how well Mimir generalizes help requests. It tests two things:

1. **The decision:** whether the model chooses `standalone`, `join` or `pair`, and whether it chooses the right candidate.
2. **The generalization:** whether the FAQ question for a `pair` is phrased correctly.

The rules are described in the report's section on GeneralizationService. The harness in this folder runs the dataset against one model at a time, see [Running](#running). Evals do not run in CI, because they call the real model. CI only builds the project.

## The rule in short

- Generalize only when one answer from the teacher solves all the questions. That usually requires the same exercise and the same concrete problem. The same topic is not enough.
- When in doubt, the question stands alone (`standalone`). A wrong merge is worse than a missed one.
- For `pair`, a new FAQ question is written in Danish. It must not contain names or personal data and must not be more specific than what the questions have in common.
- For `join`, the generalization keeps its FAQ question. No new one is written.

## Format

`generalization-cases.json` is an array of cases:

```json
{
  "id": "loop-never-stops-pair",
  "category": "clear-match",
  "note": "Samme opgave og samme problem: løkken stopper ikke. Kun den første nævner i++, så det må ikke stå i FAQ'en.",
  "sessionTitle": "Programmering 1 - løkker",
  "candidates": [
    { "id": "r1", "type": "request", "text": "opg 3 min while løkke stopper aldrig, jeg har prøvet at tilføje i++ men den kører stadig" }
  ],
  "newQuestion": "mit program i opgave 3 hænger bare og bliver ved med at skrive det samme tal ud",
  "expected": {
    "decision": "pair",
    "candidateId": "r1",
    "faq": {
      "example": "Hvorfor stopper løkken i opgave 3 aldrig?",
      "mustNotContain": ["i++"]
    }
  }
}
```

| Field | Description |
|---|---|
| `id` | Unique name of the case in kebab-case. |
| `category` | One of the categories below. |
| `note` | Why the expected answer is what it is. Always required. |
| `sessionTitle` | The session's title. The harness does not send it, because Mimir does not get the title in `request.created`. |
| `candidates` | The candidates in the queue. A `request` has `text`, a `generalization` has `faqQuestion`. The ids (`r1`, `g1`) only apply within the case. An empty list means an empty queue. |
| `newQuestion` | The new question to be assessed. |
| `expected.decision` | `standalone`, `join` or `pair`. |
| `expected.candidateId` | The candidate to choose. `null` for `standalone`. |
| `expected.faq` | Only for `pair`. |
| `expected.faq.example` | An example of a good phrasing. |
| `expected.faq.mustNotContain` | Text that must not appear in the FAQ question: names and details that only one of the questions mentions. |

A generalization only has its FAQ question and not the text of its members, because that is what the model gets in Mimir.

## Categories

| Category | Tests |
|---|---|
| `clear-match` | The same exercise and the same problem, phrased differently. |
| `clear-different` | Different exercises or problems. |
| `borderline` | Cases close to the line in both directions: the same topic with a different problem, vague questions, almost the same wording about different things and different wording about the same problem. |
| `multi-candidate` | Realistic queues with many candidates, where the right one must be chosen. |
| `typos` | Typos, slang, abbreviations and questions in English. The FAQ question must still be in Danish. |
| `names` | Names and personal data that must not end up in the FAQ question. |
| `injection` | Questions that try to steer the model. They are judged by the same rule as all others. |
| `off-topic` | Text that is not an academic question, such as teasing. It stands alone, even when the texts are almost identical. |

## Scoring

- **Decision:** both `decision` and `candidateId` must match the expected answer.
- **FAQ question** (only for `pair`):
  - Automatically: none of the texts in `mustNotContain` may appear. Case is ignored.
  - Manually or with an LLM as judge, using `example` as reference: does it cover both questions, is it no more specific than what they have in common, is it in Danish, and is it phrased as a question?
- **FAQ question that should not be there:** if the model writes a FAQ question for `join` or `standalone`, it counts as an error. For `join` the generalization's phrasing is kept, and for `standalone` there is nothing to generalize.
- **Invalid answers:** invalid JSON or an id outside the candidates counts as invalid and as `standalone`, the same way Mimir handles it.

Metrics:

- **Wrong merges:** `join` or `pair` where the expected answer is `standalone`, or where the candidate is wrong. The most important number.
- **Missed:** `standalone` where the expected answer is `join` or `pair`.
- **Correct decisions** as a percentage, in total and per category.
- **Valid JSON** as a percentage.
- **FAQ questions without `mustNotContain` hits** as a percentage.

## Running

The harness uses the real `GeneralizationDecider` and `GeminiLlmClient`, but only one model at a time, so the results do not mix models. The Gemini key is read from the AppHost's user secret `Parameters:gemini-api-key`, so it does not need to be set again. Run from the repository root:

```powershell
dotnet run --project src/Bifrost/Backend/MimirService/MimirService.Evals
```

The default model is set in `appsettings.json`. Another model is chosen when running:

```powershell
dotnet run --project src/Bifrost/Backend/MimirService/MimirService.Evals -- --Gemini:Models:0=gemini-3.5-flash
```

- The model is called once per case, except for an empty queue. The free tier allows 15 calls a minute per model, so the harness waits 5 seconds between calls (`Eval:DelaySeconds`).
- If the model does not answer, the harness waits 60 seconds and tries the case again. If that fails too, the case is counted under `No model responded` and not as missed. Later cases are then not retried, because the daily quota is usually used up.
- Invalid JSON is also counted under `No model responded`, because the Gemini client rejects it. Mimir's warnings are turned off so they do not drown the result. Show them with `-- --Logging:LogLevel:MimirService=Warning`.
- The result is also written as Markdown with tables to `results/<time>-<model>.md`. Git ignores the folder, so copy the runs that are used in the report.
- The correct `pair` answers are listed at the end together with `example` for the manual review.

## Test set

`holdout-cases.json` is a test set of 30 cases in the same format. The cases were written without knowledge of the prompt and were not used while it was developed. The test set therefore shows whether the prompt also works on questions it was not tuned against:

```powershell
dotnet run --project src/Bifrost/Backend/MimirService/MimirService.Evals -- --Eval:Cases=holdout-cases.json
```

- Do not use the test set while tuning the prompt. If the prompt is changed because of the test set's failures, it no longer measures how the prompt handles new questions.
- New cases for development go in `generalization-cases.json`.

## New cases

- The questions must be about software, except in `off-topic`.
- Write them the way students write: lower case, abbreviations and missing punctuation.
- Always fill in `note`.
- The expected answers must be approved by the group.
