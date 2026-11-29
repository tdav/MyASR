# Task 5 report
Status: DONE_WITH_CONCERNS
- Added MyASR/Terms/TermMatcher.cs (internal IsBoundary/Normalize, longest-wins non-overlapping, text order) + 8 tests.
- AsrEval: --model/--terms/--boost/--beam, legacy 3rd positional model id kept, manifest 2 or 3 columns, summary fields termsExpected/termsFound/termRecall (null when no expected)/falseTerms plus terms/boost/beam; per-clip term counts.
- Tests: 183 total, 182 pass, 1 skip.
- FLEURS: local test.manifest.tsv has only 12 clips (235 words), not the 48 of the doc. WER 5.53 % with v3 e2e int8, identical to the pre-change AsrEval on the same manifest (verified via stash), so no regression. 2.87 % is not reproducible locally (48-clip set absent).
