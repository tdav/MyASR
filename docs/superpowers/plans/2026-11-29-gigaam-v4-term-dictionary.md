# GigaAM‑v4 и словарь терминов — план реализации

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Перевести MyASR на GigaAM‑v4 (ONNX) и добавить словарь терминов (встроенный SWIFT + IT и личный), который помогает декодеру и исправляет точные искажения, а каждый шаг замерить.

**Architecture:** Экспорт v4 в ONNX делает Python‑скрипт в `tools/`; рантайм остаётся прежним (`GigaAmRnnTEngine` → `MelSpectrogramExtractor` → RNN‑T). Новое пространство имён `MyASR.Terms` держит словарь, точные замены и контекстный граф. Beam‑декодер работает поверх выделенного интерфейса сети `IRnnTNetwork` и включается только для финального текста моделей с `SupportsTermBiasing`.

**Tech Stack:** .NET 11 (`net11.0-windows`), WPF, Native AOT, Microsoft.ML.OnnxRuntime 1.31.1, TUnit 1.43; Python 3.14 + torch + `gigaam` + onnxruntime только в `tools/`; ffmpeg для нарезки локальных записей.

**Spec:** `docs/superpowers/specs/2026-11-29-gigaam-v4-term-dictionary-design.md`

## Global Constraints

- Всё в `MyASR/` — AOT‑совместимо: JSON только через `MyAsrJsonContext`, без рефлексии.
- Частные поля C# — camelCase без `_` (`private readonly IRnnTNetwork network;`); при совпадении с параметром — `this.`.
- Без Python во время работы программы.
- `sample/` и `sample2/` — не коммитить, никуда не выгружать, не отправлять во внешние сервисы. Отчёты и нарезки — только в `.asr-eval/` (в `.gitignore`).
- Признаки v4: 64 mel, HTK, n_fft = win = 320, hop 160, center = False, 16 кГц (тот же `MelSpectrogramExtractor`).
- v4: `max_symbols_per_step = 10`, BPE‑1024 + blank = 1025 классов, decoder LSTM 320, joint enc 768.
- Источник v4 — `ai-sage/GigaAM-v4` на зафиксированной ревизии; публикация — `https://huggingface.co/tdavron/gigaam-v4-onnx/resolve/main/` (загружает пользователь).
- Ворота: WER v4 ≤ WER v3 + 0,2 п. п. на FLEURS; biasing — term recall выше, ложных терминов не больше, чем без словаря (≤ 1 на 100 фраз), WER FLEURS не хуже чем на 0,2 п. п., время финального распознавания ≤ 1,5× жадного.
- Модели v3 и CrisperWhisper и их тесты не ломаются.
- Сборка/тесты: `$env:DOTNET_PROCESSOR_COUNT='4'; dotnet test MyASR.Tests` из корня `C:\Works\MyASR`.

## Review Focus

1. Личный `terms.txt` правят, пока программа работает: BOM, CRLF, битые строки, файл заблокирован редактором — программа не падает, остаётся прежний словарь. → Task 7, тест `Store_LockedOrBrokenFile_KeepsPreviousDictionary`.
2. Словарь выключен или пуст — вывод побайтно как раньше (жадный декодер, без замен). → Task 12, тест `Final_TermsDisabled_UsesGreedyAndSameText`.
3. Замена не трогает части слов: алиас «докер» не меняет «докерный»; ё = е; регистр. → Task 9, тест `Apply_AliasInsideLongerWord_IsNotReplaced`.
4. Длинная запись режется на куски и склеивается (`TranscribeRecording`, `CommittedText` в предпросмотре) — замена применяется к итогу и идемпотентна. → Task 9, тест `Apply_IsIdempotent`.
5. Смена модели при включённом словаре: Whisper и v3 — только замены, без beam. → Task 12, тест `Final_ModelWithoutBiasingSupport_UsesGreedy`.

---

## Часть A. GigaAM‑v4 в ONNX

### Task 1: Скрипт экспорта v4

**Files:**
- Create: `tools/export_gigaam_v4_onnx.py`, `tools/requirements-gigaam-v4.txt`, `tools/gigaam-v4-onnx.README.md` (карточка модели для HF)

**Interfaces:**
- Produces: каталог `<out>/fp32/` и `<out>/int8/`, в каждом `v4_e2e_rnnt_encoder[.int8].onnx`, `v4_e2e_rnnt_decoder[.int8].onnx`, `v4_e2e_rnnt_joint[.int8].onnx`, `v4_e2e_rnnt_vocab.txt`; печать строк `new(GigaAmFiles.X, "<имя>", <размер>, "<sha256>"),` для обеих точностей.
- Контракт графов — как у v3 (см. `RnnTGreedyDecoder`): encoder вход `[1, 64, T]` float + длина `[1]` int64 → выход `[1, 768, T']`; decoder вход token `[1, 1]` int64, h `[1, 1, 320]`, c `[1, 1, 320]` → `(pred [1, 320, 1], h, c)`; joint вход enc `[1, 768, 1]`, pred `[1, 320, 1]` → логиты 1025. Порядок входов важен: C# берёт имена по позиции.
- Словарь: строка `"<piece> <id>"` на каждый из 1024 кусков `e2e_tokenizer.model` по id, последней — `<blk> 1024` (формат `Vocabulary.Load`).

- [ ] **Step 1:** Зафиксировать ревизию: `MODEL_ID = "ai-sage/GigaAM-v4"`, `REVISION = "<commit hash с HF на дату экспорта>"`; `requirements-gigaam-v4.txt` — torch, onnx, onnxruntime, sentencepiece, huggingface_hub, пакет `gigaam` из `git+https://github.com/salute-developers/GigaAM` (ревизия с поддержкой v4).
- [ ] **Step 2:** Реализовать экспорт: энкодер в режиме полного контекста (`chunk_size=-1`), только голова `e2e`; если в пакете `gigaam` есть штатный ONNX‑экспорт — взять его и привести входы к контракту выше, иначе `torch.onnx.export` по подмодулям. int8 — `quantize_dynamic` только для энкодера; decoder и joint копируются fp32 (они маленькие).
- [ ] **Step 3:** Добавить `--verify`: прогнать `gigaam.utils.download_short_audio()` через PyTorch (`transcribe(...)["e2e"].text`) и через полученные ONNX (жадный цикл на numpy, тот же алгоритм, что в `RnnTGreedyDecoder`, `max_symbols=10`). Ожидается: fp32 — текст совпадает точно; int8 — CER ≤ 2 %.
- [ ] **Step 4:** Запустить: `python tools/export_gigaam_v4_onnx.py --out build/gigaam-v4 --verify`. Ожидается: `VERIFY fp32 OK`, `VERIFY int8 OK (CER=…)`, напечатаны две группы строк каталога.
- [ ] **Step 5:** В `tools/gigaam-v4-onnx.README.md` — лицензия MIT, источник и ревизия, состав файлов, команда загрузки для пользователя: `hf upload tdavron/gigaam-v4-onnx build/gigaam-v4 . --repo-type model`.
- [ ] **Step 6:** Commit `feat(tools): export GigaAM-v4 e2e RNN-T to ONNX`.

> **Пользователь:** создаёт репозиторий `tdavron/gigaam-v4-onnx` и загружает `build/gigaam-v4` командой из README. До этого Task 3 можно делать, но загрузка из сети в Task 3 не проверяется.

### Task 2: Эталоны v4 и тесты совпадения

**Files:**
- Create: `tools/generate_gigaam_v4_reference.py`, `MyASR.Tests/Assets/gigaam_example.wav`, `MyASR.Tests/Assets/gigaam_v4_reference.json`, `MyASR.Tests/Asr/GigaAmV4ReferenceTests.cs`

**Interfaces:**
- Consumes: файлы Task 1 в `ModelRoot.Resolve()/gigaam-v4-e2e-int8|fp32` (кладутся вручную или загрузкой); `ModelCatalog.GigaAmV4E2eInt8/Fp32` из Task 3.
- Produces: JSON `{ "mel_shape": [T, 64], "mel": [...первые 200 кадров...], "tokens": [...], "text": "..." }` от PyTorch‑модели для `gigaam_example.wav` (16 кГц моно PCM‑16).

- [ ] **Step 1:** Скрипт сохраняет пример (`download_short_audio`, перекодировать в 16 кГц моно) и JSON из препроцессора и `transcribe` v4 e2e.
- [ ] **Step 2:** Написать тесты (пропуск через `Skip.Test`, если файлов модели нет, как в `RnnTGreedyDecoderTests`):

```csharp
[Test] public async Task Mel_MatchesTorchPreprocessor()
// max |C# - torch| по первым 200 кадрам ≤ 1e-3
[Test] public async Task Fp32_TokensMatchTorch()
// токены жадного ONNX-декода == reference.tokens
[Test] public async Task Int8_TextCloseToTorch()
// CER(hyp, reference.text) ≤ 0.02
```

- [ ] **Step 3:** `dotnet test MyASR.Tests --treenode-filter "/*/*/GigaAmV4ReferenceTests/*"` → FAIL (нет каталога/модели).
- [ ] **Step 4:** После Task 3 → PASS (или Skip, если модели нет локально; перед мержем прогнать с моделью).
- [ ] **Step 5:** Commit `test(asr): pin GigaAM-v4 ONNX output to the PyTorch reference`.

### Task 3: v4 в каталоге и `MaxSymbolsPerStep` из описания модели

**Files:**
- Modify: `MyASR/Models/ModelDescriptor.cs`, `MyASR/Models/ModelCatalog.cs`, `MyASR/Asr/RnnTGreedyDecoder.cs:13,21,52`, `MyASR/Asr/GigaAmRnnTEngine.cs:12`
- Test: `MyASR.Tests/Models/ModelCatalogTests.cs`

**Interfaces:**
- Produces: в `ModelDescriptor` новые необязательные параметры в конце записи: `int MaxSymbolsPerStep = 5`, `bool SupportsTermBiasing = false`. `ModelCatalog.GigaAmV4E2eInt8` (Id `gigaam-v4-e2e-rnnt-int8`, папка `gigaam-v4-e2e-int8`) и `GigaAmV4E2eFp32` (Id `gigaam-v4-e2e-rnnt-fp32`, папка `gigaam-v4-e2e-fp32`), оба `MaxSymbolsPerStep: 10, SupportsTermBiasing: true`, `DefaultBaseUri` = `https://huggingface.co/tdavron/gigaam-v4-onnx/resolve/main/`, `SourceRelativePath` = `int8/…` / `fp32/…`, Sha256 из вывода Task 1. Названия: «GigaAM v4 e2e (RU/EN, RNN‑T, int8 — с пунктуацией)» и «… fp32 …». `RnnTGreedyDecoder(..., Vocabulary vocab, int maxSymbolsPerStep)`.
- `Default` пока остаётся v3 (меняется в Task 6).

- [ ] **Step 1:** Тесты:

```csharp
[Test] public async Task V4Models_AreListedWithBiasingAndTenSymbols()
// оба id есть в All; MaxSymbolsPerStep == 10; SupportsTermBiasing == true
[Test] public async Task V4Models_EveryFileHasDigest()
// все Files.Sha256 не null, длина 64
[Test] public async Task V3Models_KeepFiveSymbolsAndNoBiasing()
```

- [ ] **Step 2:** Запуск → FAIL (нет полей/моделей).
- [ ] **Step 3:** Реализовать; `GigaAmRnnTEngine.Create` передаёт `paths.Model.MaxSymbolsPerStep`.
- [ ] **Step 4:** Все тесты → PASS.
- [ ] **Step 5:** Commit `feat(models): add GigaAM-v4 e2e int8/fp32 to the catalogue`.

## Часть B. Замер

### Task 4: Локальные наборы `sample2` и Comedy Club

**Files:**
- Create: `tools/prepare_local_sets.py`

**Interfaces:**
- Produces (всё в `.asr-eval/local/`):
  - `sample2/clips/<запись>_<начало-мс>.wav` (16 кГц моно, 2–20 с, нарезка по паузам `ffmpeg silencedetect`, порог −35 дБ, пауза ≥ 0,4 с);
  - `sample2/review.md` — блок на фрагмент: `## <id> [мм:сс–мм:сс] SPLIT=dev|test`, строки `ЭТАЛОН:` (предзаполнено гипотезой v4, если отчёт есть, иначе v3), `ТЕРМИНЫ:` (пусто; через `|`), `- v3:` и `- v4:` подсказки;
  - `comedy/clips/*.wav` по границам блоков `sample/Comedy_Club.ref.md`;
  - по команде `build` — манифесты `sample2/dev.tsv`, `sample2/test.tsv`, `comedy/all.tsv`: `путь\tэталон\tтермины` (третье поле — канонические термины через `|`, может быть пустым).
- SPLIT: в каждой записи первые 60 % времени — `dev`, остальное — `test` (фиксируется при первом запуске, повторный запуск не меняет разметку уже выверенных блоков).
- Подкоманды: `cut` (нарезка + review.md без гипотез), `hints <report.json> <label>` (вписать гипотезы из отчёта AsrEval), `build` (манифесты из review.md; блоки с `ЭТАЛОН: ???` пропускаются).

- [ ] **Step 1:** Реализовать скрипт.
- [ ] **Step 2:** Проверка: `python tools/prepare_local_sets.py cut` → в `.asr-eval/local/sample2/clips` > 100 файлов, длительности 2–20 с; `review.md` содержит `SPLIT=dev` и `SPLIT=test`; `git status` не показывает новых файлов из `.asr-eval`.
- [ ] **Step 3:** Commit `feat(tools): cut local sample sets for evaluation`.

### Task 5: Метрики терминов в AsrEval

**Files:**
- Create: `MyASR/Terms/TermMatcher.cs`, `MyASR.Tests/Terms/TermMatcherTests.cs`
- Modify: `tools/AsrEval/Program.cs`

**Interfaces:**
- Produces: `public static class TermMatcher { public static IReadOnlyList<string> Find(string text, IReadOnlyCollection<string> canonicalTerms); }` — возвращает канонические написания, найденные в тексте: без учёта регистра, ё = е, термин окружён границами (начало/конец строки или символ, не являющийся буквой/цифрой); символы `# + . /` внутри термина — его часть. Каждое вхождение — отдельный элемент.
- AsrEval: `AsrEval <manifest.tsv> <report.json> [--model <id>] [--terms <path>|none] [--boost <float>] [--beam <int>]`. Третий столбец манифеста необязателен. В summary добавить: `termsExpected`, `termsFound`, `termRecall`, `falseTerms` (термины словаря из `--terms` в гипотезе сверх эталона, по мультимножеству), `recognitionSeconds` уже есть. Без `--terms` поля терминов считаются по столбцу манифеста, ложные — 0. `--boost`/`--beam` начинают действовать после Task 12.

- [ ] **Step 1:** Тесты `TermMatcher`:

```csharp
Find("Шлём pacs.008 и MT103", ["pacs.008","MT103"])       → ["pacs.008","MT103"]
Find("пишу на C и на C#", ["C#"])                          → ["C#"]
Find("Node.js-сервис", ["Node.js"])                        → ["Node.js"]
Find("клоб-поле", ["CLOB"])                                → []
Find("mt103", ["MT103"])                                   → ["MT103"]
Find("MT1030", ["MT103"])                                  → []
```

- [ ] **Step 2:** Запуск → FAIL; реализовать; → PASS.
- [ ] **Step 3:** Расширить AsrEval; проверка: старый вызов `dotnet tools/AsrEval/bin/Release/net11.0-windows/AsrEval.dll .asr-eval/fleurs-ru/test.manifest.tsv .asr-eval/t.json` даёт тот же WER, что в `docs/asr-quality-ru.md` (2,87 %).
- [ ] **Step 4:** Commit `feat(eval): measure term recall and false terms`.

### Task 6: Замер v3 против v4 и решение о модели по умолчанию

**Files:**
- Modify: `docs/asr-quality-ru.md`, при положительном решении `MyASR/Models/ModelCatalog.cs` (`Default`) и `MyASR.Tests/Models/ModelCatalogTests.cs`

> **Пользователь:** выверяет на слух `.asr-eval/local/sample2/review.md` (строки `ЭТАЛОН:` и `ТЕРМИНЫ:`) и `sample/Comedy_Club.ref.md`. Пока этого нет, задача ждёт; Части C и D делаются параллельно.

- [ ] **Step 1:** Прогнать `AsrEval` для `gigaam-v3-e2e-rnnt-int8` и `gigaam-v4-e2e-rnnt-int8` на FLEURS test, `sample2/test.tsv`, `comedy/all.tsv`.
- [ ] **Step 2:** Решение по правилу спеки: WER_FLEURS(v4) ≤ WER_FLEURS(v3) + 0,2 п. п. **и** termRecall_sample2(v4) > termRecall_sample2(v3) → `Default => GigaAmV4E2eInt8`; тест `Default_IsGigaAmV4Int8`. Иначе `Default` не трогаем и пишем причину.
- [ ] **Step 3:** Дописать раздел в `docs/asr-quality-ru.md`: таблица (модель × набор: WER, CER, term recall, время), без текстов из `sample2`.
- [ ] **Step 4:** Commit `docs(quality): measure GigaAM-v4 against v3`.

## Часть C. Словарь и точные замены

### Task 7: Словарь терминов: формат, слияние, хранилище

**Files:**
- Create: `MyASR/Terms/TermEntry.cs`, `MyASR/Terms/TermDictionary.cs`, `MyASR/Terms/TermDictionaryStore.cs`, `MyASR.Tests/Terms/TermDictionaryTests.cs`, `MyASR.Tests/Terms/TermDictionaryStoreTests.cs`
- Modify: `MyASR/Settings.cs` (`public bool TermsEnabled { get; set; } = true;`)

**Interfaces:**
- `public sealed record TermEntry(string Canonical, IReadOnlyList<string> Aliases);`
- `public sealed class TermDictionary { public static TermDictionary Empty; public IReadOnlyList<TermEntry> Entries; public static TermDictionary Parse(string text, ICollection<string>? warnings = null); public static TermDictionary Merge(TermDictionary builtin, TermDictionary user); }`
  - строка: `канон [| алиас, алиас…]`; `#` — комментарий; пустые строки пропускаются; BOM и CRLF допустимы; пробелы по краям обрезаются; алиас, равный канону без учёта регистра, отбрасывается; строка без канона (`| x`) → предупреждение `строка N: …` и пропуск.
  - Merge: ключ — канон без учёта регистра; запись из `user` заменяет встроенную целиком.
- `public sealed class TermDictionaryStore { public TermDictionaryStore(Func<string> builtinText, string userPath, ILogger? logger = null); public static string DefaultUserPath; /* %LocalAppData%\MyASR\terms.txt */ public TermDictionary Current { get; } }`
  - при создании: если `userPath` нет — создать файл с шаблоном (только комментарии с примером формата);
  - `Current` перечитывает личный файл, если изменилось время записи; при ошибке чтения (файл занят, IOException) — оставляет прежний словарь и пишет предупреждение.

- [ ] **Step 1:** Тесты `TermDictionaryTests`: `Parse_CanonicalWithAliases`, `Parse_CommentsBlankBomCrlf`, `Parse_AliasEqualToCanonical_Dropped`, `Parse_MissingCanonical_WarnsAndSkips`, `Merge_UserOverridesBuiltinCaseInsensitive`.
- [ ] **Step 2:** Тесты `TermDictionaryStoreTests` (временная папка): `Store_CreatesTemplateWhenMissing` (файл создан, `Current.Entries` = встроенные), `Store_ReloadsAfterFileChange`, `Store_LockedOrBrokenFile_KeepsPreviousDictionary` (открыть файл с `FileShare.None` → `Current` не бросает и равен прежнему).
- [ ] **Step 3:** Запуск → FAIL; реализовать; → PASS.
- [ ] **Step 4:** Commit `feat(terms): parse, merge and reload the term dictionary`.

### Task 8: Встроенный словарь SWIFT + IT

**Files:**
- Create: `MyASR/Assets/terms.builtin.txt`, `MyASR.Tests/Terms/BuiltinTermsTests.cs`
- Modify: `MyASR/MyASR.csproj` (`<EmbeddedResource Include="Assets\terms.builtin.txt" LogicalName="MyASR.terms.builtin.txt" />`), `MyASR/Terms/TermDictionaryStore.cs` (`public static string ReadBuiltin()` из ресурса)

**Interfaces:**
- Produces: `TermDictionaryStore.ReadBuiltin()`.
- Содержимое: разделы `# IT` (1–2 тыс. терминов: языки, фреймворки, СУБД, облака, DevOps, сервисы) и `# SWIFT` (MT103, MT202, MT202COV, MT900, MT910, MT940, MT950, MT199, MT299, pacs.008, pacs.009, pacs.002, pacs.004, camt.053, camt.054, camt.056, pain.001, ISO 20022, MX, BIC, IBAN, UETR, SWIFT gpi, Alliance Access, FIN, CLOB, поля 20, 32A, 50K, 52A, 57A, 59, 70, 71A и т. п.). Алиасы — только для частых искажений (кириллические прочтения), не короче 3 символов; варианты из dev‑части `sample2` добавляются после Task 6, из test — нельзя.

- [ ] **Step 1:** Тесты: `Builtin_ParsesWithoutWarnings`, `Builtin_HasNoDuplicateCanonicals`, `Builtin_ContainsCoreSwiftTerms` (MT103, pacs.008, camt.053, CLOB, BIC, IBAN, UETR), `Builtin_AliasesAreAtLeastThreeChars`.
- [ ] **Step 2:** Запуск → FAIL; составить файл; → PASS.
- [ ] **Step 3:** Commit `feat(terms): ship the built-in SWIFT and IT dictionary`.

### Task 9: Точные замены, подключение к AsrService и UI

**Files:**
- Create: `MyASR/Terms/TermReplacer.cs`, `MyASR.Tests/Terms/TermReplacerTests.cs`
- Modify: `MyASR/Asr/AsrService.cs` (конструктор, места `PreviewReady?.Invoke` и `ResultReady?.Invoke`), `MyASR/Program.cs` (регистрация `TermDictionaryStore`, передача пост‑обработки), `MyASR/Main.xaml` + `Main.xaml.cs` (флажок и кнопка), `MyASR.Tests/Asr/AsrServiceTests.cs`

**Interfaces:**
- `public sealed class TermReplacer { public TermReplacer(TermDictionary dictionary); public string Apply(string text); }` — ищет каждый алиас и сам канон по правилам `TermMatcher` (границы, регистр, ё = е, многословные), заменяет на канон; при пересечении побеждает самое длинное совпадение.
- `AsrService(IMicCapture, Func<ModelDescriptor, IAsrEngine>, ModelDescriptor, Func<string, string>? postProcess = null)` — `postProcess` применяется к тексту в `PreviewReady` и к `AsrResult.Text` в `ResultReady`, больше нигде.
- Program: `postProcess = text => settings.TermsEnabled ? new TermReplacer(store.Current).Apply(text) : text` (кешировать `TermReplacer`, пока `store.Current` тот же экземпляр).
- UI под выбором модели: `CheckBox x:Name="TermsCheck" Content="Словарь терминов"` (привязан к `UserSettings.TermsEnabled`, сохраняется сразу) и `Button x:Name="OpenTermsButton" Content="Открыть мой словарь"` (`Process.Start` с `UseShellExecute = true` на `TermDictionaryStore.DefaultUserPath`).

- [ ] **Step 1:** Тесты `TermReplacerTests`: `Apply_AliasToCanonical` («отправь в докер» → «отправь в Docker»), `Apply_CanonicalCaseNormalized` («postgresql» → «PostgreSQL»), `Apply_AliasInsideLongerWord_IsNotReplaced` («докерный» без изменений), `Apply_YoEqualsYe`, `Apply_MultiWordAlias` («факт номер восемь» → «pacs.008»), `Apply_LongestMatchWins`, `Apply_IsIdempotent` (Apply(Apply(x)) == Apply(x)), `Apply_EmptyDictionary_ReturnsInput`.
- [ ] **Step 2:** Тест `AsrServiceTests.PostProcess_AppliedToPreviewAndResult` (FakeEngine «докер» → оба события дают «Docker»).
- [ ] **Step 3:** Запуск → FAIL; реализовать; → PASS (весь набор тестов).
- [ ] **Step 4:** Ручная проверка: запустить приложение, флажок сохраняется после перезапуска, кнопка открывает `terms.txt`, правка файла действует со следующей записи.
- [ ] **Step 5:** Commit `feat(terms): replace exact misspellings with canonical terms`.

## Часть D. Подсказка декодеру

### Task 10: Выделить `IRnnTNetwork` из жадного декодера

**Files:**
- Create: `MyASR/Asr/IRnnTNetwork.cs`, `MyASR/Asr/OnnxRnnTNetwork.cs`, `MyASR.Tests/Asr/FakeRnnTNetwork.cs`, `MyASR.Tests/Asr/RnnTGreedyLoopTests.cs`
- Modify: `MyASR/Asr/RnnTGreedyDecoder.cs`, `MyASR/Asr/GigaAmRnnTEngine.cs`

**Interfaces:**
- `public interface IRnnTNetwork : IDisposable { int BlankIndex { get; } int EncoderFrames(float[,] mel, out float[][] frames); RnnTState InitialState(); (float[] pred, RnnTState next) Predict(int token, RnnTState state); float[] Joint(float[] encFrame, float[] pred); }` где `public sealed record RnnTState(float[] H, float[] C);` (`EncoderFrames` возвращает число кадров и кадры по `[768]`; `Joint` — логиты, не log‑softmax).
- `OnnxRnnTNetwork(string encoderPath, string decoderPath, string jointPath, int blankIndex)` — код ONNX из нынешнего `RnnTGreedyDecoder` без изменения поведения.
- `RnnTGreedyDecoder(IRnnTNetwork network, Vocabulary vocab, int maxSymbolsPerStep)`; поля — camelCase без `_`.

- [ ] **Step 1:** Тест `RnnTGreedyLoopTests.Greedy_EmitsArgmaxUntilBlank` на `FakeRnnTNetwork` (сценарий: кадр → таблица логитов по последнему токену).
- [ ] **Step 2:** Запуск → FAIL; рефакторинг; весь набор тестов (включая `RnnTGreedyDecoderTests` и `GigaAmV4ReferenceTests` с моделью) → PASS.
- [ ] **Step 3:** Commit `refactor(asr): split the RNN-T network from the greedy loop`.

### Task 11: Контекстный граф по символам

**Files:**
- Create: `MyASR/Terms/ContextGraph.cs`, `MyASR.Tests/Terms/ContextGraphTests.cs`

**Interfaces:**
- `public sealed class ContextGraph { public static ContextGraph Build(IEnumerable<string> canonicalTerms, IReadOnlySet<char> modelChars, float boostPerChar, ICollection<string>? skipped = null); public int Root { get; } public (int State, float Delta) Advance(int state, char c, bool atWordStart); public float Finish(int state); public bool IsEmpty { get; } }`
- Правила: граф по `ToLowerInvariant` канонов (ё → е); термин, где есть символ вне `modelChars` (в нижнем регистре), не добавляется и попадает в `skipped`. Начать термин можно только при `atWordStart` (начало текста или после пробела). Шаг по совпадающему символу даёт `+boostPerChar`; при обрыве — переход по суффиксным ссылкам Aho–Corasick и `Delta` включает возврат бонуса за потерянную часть совпадения; полное совпадение термина фиксирует бонус (без возврата) и возвращает в `Root`. `Finish` — возврат бонуса незавершённого совпадения в конце гипотезы.

- [ ] **Step 1:** Тесты: `Advance_FullTerm_KeepsBonus` («mt103» даёт 5×boost, затем `Finish` = 0), `Advance_BrokenMatch_RefundsBonus` («mt1» + «x» → сумма дельт 0), `Advance_MidWord_DoesNotStart` («xmt103» без бонуса), `Build_SkipsTermsWithCharsOutsideModel` (`#` вне набора → «C#» в skipped), `Advance_IsCaseInsensitiveAndYoAware`.
- [ ] **Step 2:** Запуск → FAIL; реализовать; → PASS.
- [ ] **Step 3:** Commit `feat(terms): character-level context graph for biasing`.

### Task 12: Beam‑декодер с подсказкой и выбор декодера по проходу

**Files:**
- Create: `MyASR/Asr/RnnTBeamDecoder.cs`, `MyASR/Asr/IPassAwareEngine.cs`, `MyASR/Terms/TermBiasing.cs` (`public static class TermBiasing { public const float DefaultBoostPerChar = 1.5f; public const int DefaultBeamWidth = 4; }`), `MyASR.Tests/Asr/RnnTBeamDecoderTests.cs`, `MyASR.Tests/Asr/GigaAmPassSelectionTests.cs`
- Modify: `MyASR/Asr/GigaAmRnnTEngine.cs`, `MyASR/Asr/AsrService.cs` (предпросмотр вызывает проход `Preview`), `MyASR/Program.cs`, `tools/AsrEval/Program.cs` (флаги `--boost`, `--beam`)

**Interfaces:**
- `public enum DecodePass { Preview, Final }`; `public interface IPassAwareEngine : IAsrEngine { AsrResult Transcribe(ReadOnlySpan<float> pcm16kMono, TimeSpan audioDuration, DecodePass pass); }` — `IAsrEngine.Transcribe` без прохода = `Final`. `AsrService.PreviewLoopAsync` вызывает `Preview`, если движок `IPassAwareEngine`.
- `RnnTBeamDecoder(IRnnTNetwork network, Vocabulary vocab, int beamWidth = 4, int maxSymbolsPerStep = 10)`; `AsrResult Decode(float[,] mel, TimeSpan audioDuration, ContextGraph graph)`. Оценка гипотезы = сумма log‑softmax + дельты графа; текст гипотезы для графа получается из токенов (`▁` → пробел). Кеш `Predict` по последовательности токенов. Вариант beam search (modified/полный) и ширина в пределах 2–8 — на выбор исполнителя по замеру; в финале к лучшей гипотезе прибавляется `graph.Finish`.
- `GigaAmRnnTEngine.Create(ModelPaths paths, Func<ContextGraph?>? graph = null)`; финальный проход идёт через beam, только если `paths.Model.SupportsTermBiasing`, `graph?.Invoke()` не null и не `IsEmpty`; иначе — жадный. `ContextGraph` строится в Program из `store.Current` (при `TermsEnabled`), `modelChars` — символы словаря модели, `boostPerChar` — константа `TermBiasing.DefaultBoostPerChar` (подбирается в Task 13), перестраивается при смене словаря; пропущенные термины — в лог.

- [ ] **Step 1:** Тесты `RnnTBeamDecoderTests` на `FakeRnnTNetwork`: `Beam_ClearAcoustics_MatchesGreedy` (без бонуса текст как у жадного), `Beam_AmbiguousAcoustics_BoostPicksTerm` (две близкие ветки, термин из графа побеждает только с бонусом), `Beam_UnfinishedTerm_GetsNoNetBonus`.
- [ ] **Step 2:** Тесты `GigaAmPassSelectionTests` (через фабрику с фейковыми декодерами): `Preview_AlwaysGreedy`, `Final_TermsDisabled_UsesGreedyAndSameText`, `Final_ModelWithoutBiasingSupport_UsesGreedy`, `Final_BiasingModelWithTerms_UsesBeam`.
- [ ] **Step 3:** Запуск → FAIL; реализовать; весь набор → PASS.
- [ ] **Step 4:** Commit `feat(asr): bias the final RNN-T decode towards dictionary terms`.

### Task 13: Подбор веса, контроль и решение о включении

**Files:**
- Modify: `MyASR/Terms/TermBiasing.cs` (константа), `docs/asr-quality-ru.md`, при необходимости `MyASR/Assets/terms.builtin.txt` (только из dev)

- [ ] **Step 1:** На `sample2/dev.tsv` с `--model gigaam-v4-e2e-rnnt-int8 --terms <builtin>` перебрать `--boost` ∈ {0.5, 1, 1.5, 2, 3} и `--beam` ∈ {4, 8}; выбрать по максимуму termRecall при falseTerms ≤ 1 на 100 фраз.
- [ ] **Step 2:** Контроль на `sample2/test.tsv`, `comedy/all.tsv`, FLEURS test: с словарём и без. Ворота из Global Constraints. Прошли → `TermBiasing.DefaultBoostPerChar` = выбранный вес, biasing включён по умолчанию; не прошли → `SupportsTermBiasing` у v4 выключить, оставить только точные замены, причину записать.
- [ ] **Step 3:** Раздел в `docs/asr-quality-ru.md`: таблица (без словаря / замены / замены + biasing) × (WER, term recall, ложные термины, время).
- [ ] **Step 4:** Commit `perf(terms): tune and gate term biasing`.
