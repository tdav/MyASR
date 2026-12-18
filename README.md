# MyASR

MyASR распознаёт русскую диктовку с английскими техническими терминами локально на macOS 14+ (Apple Silicon) и Windows x64. Интерфейс работает на Avalonia и .NET 11. Звук и текст обрабатываются на компьютере. Сеть нужна для загрузки отсутствующей модели.

[Скачать MyASR для macOS и Windows](https://github.com/tdav/MyASR/releases/latest) · [Как работают словари и контекст](docs/dictionaries-ru.md)

## Начало работы

1. Распакуйте архив и откройте `MyASR.app` или `MyASR/MyASR.exe`. При первой загрузке GigaAM v4 e2e int8 потребуется около 252 МБ. Приложение сохраняет ранее выбранную модель. Для полного контекстного поиска выберите GigaAM v4 и включите «Словарь терминов» и «Контекст».
2. Выберите микрофон, нажмите «Начать запись» или `Ctrl+Shift+X`. На Mac разрешите доступ к микрофону при первом запросе. Черновик уточняется во время диктовки.
3. Остановите запись той же кнопкой или сочетанием клавиш. Последняя фраза копируется в буфер обмена. Весь текст окна можно скопировать или сохранить в TXT.

Тема и автозапуск доступны в настройках. Автозапуск включается вручную. Файлы `settings.json`, `terms.txt` и каталог `models` находятся в `~/Library/Application Support/MyASR` на Mac или `%LOCALAPPDATA%\MyASR` на Windows. Переменная `MYASR_MODELS_DIR` переопределяет корневой каталог моделей.

## Контекст и личный словарь

[Руководство по словарям](docs/dictionaries-ru.md) объясняет, как добавить произношение, где лежат файлы, как проверить пример употребления в SQLite и как пересобрать индекс из словарей InkPeek.

Кнопка «Словарь…» открывает `terms.txt`. Каждая строка задаёт написание и варианты произношения. Например, `MyASR | май аср, май эй эс ар`. Изменения подхватываются без перезапуска. Запись с тем же основным написанием заменяет встроенную. Используйте однозначные варианты, поскольку личные соответствия получают приоритет.

В режиме «Контекст» соседние слова помогают отличить «установи Python» от «в зоопарке живёт питон». GigaAM v4 также сравнивает несколько вариантов фразы по локальному индексу и RuBERT. На остальных моделях доступны правила написания. При отключении контекста остаются точные замены. Отключение словаря убирает обе обработки. Программа не обучается на прошлых диктовках. Для отключения только RuBERT можно задать `"LanguageModel": null` в настройках при закрытой программе.

## Сборка и проверка

Для разработки нужны .NET 11 SDK и на Mac инструменты командной строки Xcode. Сборка без подготовленных данных использует встроенные термины и правила. В готовые архивы входят индекс и RuBERT. Для подготовки ресурсов и измерений нужен Python 3.11. Команды ниже выполняются из корня репозитория на Mac.

```sh
python3.11 -m venv .asr-eval/venv
source .asr-eval/venv/bin/activate
python -m pip install -r tools/requirements-eval.txt
python tools/benchmark.py --prepare
export MYASR_MODELS_DIR="$PWD/.asr-eval/models"
dotnet test -c Release
python tools/publish_desktop.py
open build/osx-arm64/MyASR.app
```

По умолчанию скрипт создаёт обычные автономные Release-сборки без Native AOT. Выпуски собираются в Native AOT командой `python tools/publish_desktop.py --aot` на той системе, для которой предназначены: на Mac с Apple Silicon приложение и ZIP попадают в `build/osx-arm64-aot/`, на Windows x64 — в `build/win-x64-aot/`. Первый аргумент `osx-arm64` или `win-x64` ограничивает сборку одной платформой. Подпись Mac локальная, без нотариального заверения Apple. Для разработки на Windows можно запустить `dotnet run --project MyASR -c Release`. Утилита `tools/AsrEval` использует общее с приложением ядро `MyASR.Core`.

[Результаты и методика](docs/asr-quality-ru.md) · [Таблица метрик JSON](docs/benchmark-ru.json) · [Предыдущий эксперимент с v3](docs/asr-quality-v3-ru.md)

## CrisperWhisper 2.0 model export

`nyralabs/CrisperWhisper2.0_small` has no published ONNX build, so MyASR exports it:

```bash
python -m pip install -r tools/requirements-crisperwhisper.txt
python tools/export_crisperwhisper_onnx.py --out build/crisperwhisper
```

The script prints a `ModelCatalog` file list for each precision. Publish the folders to an
HTTP source, or point MyASR at them locally:

```
setx MYASR_MODEL_SOURCE_CRISPERWHISPER2_SMALL_INT8 C:\path\to\build\crisperwhisper\int8
```

The model is licensed `nyra-health-non-commercial-research` — non-commercial research use only.
