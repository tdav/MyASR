# Пульт MyASR у часов в палитре Swiss Blue — план реализации

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Главное окно MyASR становится компактным пультом 400 × ~132 с раскрытием до ~520, открывается в правом нижнем углу рабочей области и оформлено палитрой Swiss Blue в светлой и тёмной теме.

**Architecture:** Палитра — словарь ресурсов с `ThemeDictionaries` в `App.axaml`, который переопределяет ключи темы Fluent; шаблоны контролов не переписываются. Разметка `Main.axaml` заменяется целиком с сохранением всех `x:Name`. В `Main.axaml.cs` добавляются позиция окна, раскрытие и строка пульта.

**Tech Stack:** .NET 11, Avalonia 12.2.1 (`Avalonia.Desktop`, `Avalonia.Themes.Fluent`), тесты — `Avalonia.Headless`.

**Spec:** `docs/superpowers/specs/2026-12-17-swiss-blue-compact-ui-design.md`

## Global Constraints

- Комментарии в коде и commit-сообщения — на русском; идентификаторы — на английском.
- Приватные поля без префикса `_`, обращение через `this.`; private-методы-помощники не создавать без необходимости (обработчик события — необходимость).
- Тесты (код, данные, моки) не менять и не добавлять без явного согласия пользователя. Блок «Тесты по согласию» выполняется только после него.
- Новых NuGet-пакетов не добавлять (шрифт — Segoe UI, Inter не подключается).
- Все `x:Name` из нынешнего `Main.axaml` сохраняются: `Preferences`, `ThemeCheck`, `StartupCheck`, `PackStatus`, `DeviceCombo`, `ModelCombo`, `TermsCheck`, `ContextCheck`, `OpenTermsButton`, `RecordButton`, `RecordGlyph`, `RecordLabel`, `ClockLabel`, `LevelLabel`, `LevelMeter`, `HotkeyHint`, `ResultBox`, `ClearButton`, `TextActions`, `SaveButton`, `CopyButton`, `StatusLabel`.
- Не входит: трей, смена горячей клавиши из интерфейса, движок тем Tandem.
- Коммиты — только по точным путям файлов, без `git add -A`.
- Окружение: Windows 11, БД и Docker не нужны. Сборка `dotnet build MyASR.slnx`, тесты `dotnet test MyASR.slnx`. Запущенный `MyASR.exe` блокирует выход сборки: завершать только свой процесс по PID.

## Исполнение

- Скиллы: `superpowers:executing-plans`, `superpowers:verification-before-completion`, `run` (живой запуск и скриншоты).
- Агенты: задачи правят одни и те же два файла, поэтому идут последовательно в одной сессии, без параллельных агентов. Финальное ревью ветки — один агент-ревьюер на `opus`.

## Review Focus

1. Панель задач сверху/слева или масштаб 125–150 % — окно целиком внутри рабочей области, отступ 12 DIP от правого и нижнего края.
2. Окно перетащили к верхнему краю и раскрыли — верх окна не уходит выше рабочей области.
3. Длинное сообщение состояния или фраза в строке пульта — одна строка с многоточием, полный текст в подсказке, высота окна не меняется.
4. Тёмная тема — текст на всех поверхностях читается, включая выпадающие списки, блок настроек и окна загрузки/ошибки.
5. Первый показ окна — без видимого прыжка из левого верхнего угла в правый нижний.

Автотестами эти пункты закрываются только в блоке «Тесты по согласию»; без него — живой проверкой в задаче 4.

---

### Task 0: Зелёная база

- [ ] **Step 1:** `git switch -c feature/swiss-blue-compact-ui`
- [ ] **Step 2:** `dotnet build MyASR.slnx` — ожидается 0 ошибок.
- [ ] **Step 3:** `dotnet test MyASR.slnx` — ожидается, что все тесты проходят. Если нет — остановиться и сообщить пользователю список падений, не обходить.

### Task 1: Палитра и общие стили

**Files:**
- Modify: `MyASR/App.axaml`

**Interfaces:**
- Produces: кисти `Swiss.Surface`, `Swiss.Bar`, `Swiss.Line`, `Swiss.Edge`, `Swiss.Ink`, `Swiss.InkMuted`, `Swiss.Accent`, `Swiss.OnAccent`, `Swiss.Track` (через `DynamicResource`); классы стилей `Button.accent` (уже есть во Fluent), `Button.round`, `Button.icon`, `TextBlock.note`, `TextBlock.heading`.

- [ ] **Step 1:** В `Application.Resources` добавить `ResourceDictionary` с `ThemeDictionaries` (`Light`, `Dark`). Значения ролей (светлая / тёмная):

| Роль | Светлая | Тёмная |
|---|---|---|
| surface | `#FFFFFF` | `#393F46` |
| bar | `#F3F5F9` | `#414751` |
| bar-hover | `#E2EAF6` | `#505969` |
| bar-pressed | `#D4E4F7` | `#364459` |
| field | `#FFFFFF` | `#2D343B` |
| line | `#D4DAE4` | `#59616C` |
| edge | `#788497` | `#9FAAB9` |
| ink | `#151F2E` | `#F5F8FF` |
| ink-muted | `#4D5B70` | `#D3D9E2` |
| ink-disabled | `#778396` | `#A5AFBD` |
| accent | `#0065CE` | `#49A3E6` |
| on-accent | `#FFFFFF` | `#111C26` |
| focus | `#005DC1` | `#6FBEFF` |
| track | `#CDD8E6` | `#232C34` |
| button | `#FFFFFF` | `#4B525D` |

- [ ] **Step 2:** В тех же `ThemeDictionaries` переопределить ключи Fluent (все проверены в `Avalonia.Themes.Fluent` 12.2.1):

| Ключ Fluent | Роль |
|---|---|
| `SystemAccentColor` (Color) | accent |
| `ButtonBackground` / `ButtonBackgroundPointerOver` / `ButtonBackgroundPressed` | button / bar-hover / bar-pressed |
| `ButtonBorderBrush` | line |
| `ButtonForeground` | ink |
| `AccentButtonBackground` / `AccentButtonBackgroundPointerOver` | accent / focus |
| `AccentButtonForeground` | on-accent |
| `ComboBoxBackground` / `ComboBoxBackgroundPointerOver` | field / bar-hover |
| `ComboBoxBorderBrush` | edge |
| `ComboBoxDropDownBackground`, `FlyoutPresenterBackground` | surface |
| `TextControlBackground`, `TextControlBackgroundPointerOver`, `TextControlBackgroundFocused` | field |
| `TextControlBorderBrush` / `TextControlBorderBrushFocused` | edge / focus |
| `TextControlForeground` | ink |
| `TextControlPlaceholderForeground` | ink-muted |
| `CheckBoxCheckBackgroundFillChecked` | focus |
| `ToolTipBackground` | bar |

Вне тематических словарей: `ControlCornerRadius` = 5, `TextControlBorderThemeThicknessFocused` = 2.

- [ ] **Step 3:** Обновить стили в `Application.Styles`:
  - `Window`: `Background` = `Swiss.Surface`, `Foreground` = `Swiss.Ink`, `FontFamily` = `Segoe UI`, `FontSize` 14; `WindowStartupLocation=CenterScreen` остаётся (главное окно переопределит).
  - `Button, ComboBox`: `CornerRadius` 5, `MinHeight` 32. `Button`: `BorderThickness` 1, `Padding` `12,4`.
  - `Button.round`: 44 × 44, `CornerRadius` 22, `Padding` 0. `Button.icon`: 32 × 32, `Padding` 0, прозрачный фон и рамка, наведение — `bar-hover`.
  - `ProgressBar`: `Foreground` = `Swiss.Accent`, `Background` = `Swiss.Track`, `CornerRadius` 4 (ключей Fluent для него нет — только сеттеры).
  - `TextBlock.note`: убрать `Opacity`, `Foreground` = `Swiss.InkMuted`, `FontSize` 13.
- [ ] **Step 4:** `dotnet build MyASR.slnx` — 0 ошибок; `dotnet test MyASR.slnx` — без новых падений.
- [ ] **Step 5:** Коммит `MyASR/App.axaml`: «Добавить палитру Swiss Blue и общие стили».

### Task 2: Разметка пульта и раскрытие

**Files:**
- Modify: `MyASR/Main.axaml` (заменить содержимое окна)
- Modify: `MyASR/Main.axaml.cs`
- Modify: `MyASR/TranscriptViewModel.cs`
- Modify: `MyASR.Core/Settings.cs`

**Interfaces:**
- Produces: `UserSettings.Expanded` (`bool`, по умолчанию `false`); `TranscriptViewModel.LastLine` (`string` — последняя непустая строка `history`, `""` если истории нет); новые элементы `ExpandButton` (`ToggleButton`), `Details` (контейнер раскрытой части).
- Consumes: ресурсы и классы из Task 1.

- [ ] **Step 1:** `UserSettings.Expanded { get; set; }` в `MyASR.Core/Settings.cs` (JSON-контекст генерируется сам).
- [ ] **Step 2:** `public string LastLine` в `TranscriptViewModel`: последняя непустая строка `history`.
- [ ] **Step 3:** Атрибуты окна: `Width="400" SizeToContent="Height" CanResize="False" WindowStartupLocation="Manual"`; `MinWidth`/`MinHeight`/`Height` убрать.
- [ ] **Step 4:** Разметка. Корень — `StackPanel` из двух частей.

  Пульт (`Margin` 12, `RowSpacing` 8):
  - строка 1, слева направо: `RecordButton` (`Classes="accent round"`, внутри только `RecordGlyph` 20 × 20; `ToolTip.Tip` — `StackPanel` с `RecordLabel` и `HotkeyHint`); блок таймера — сверху `ClockLabel` (16, SemiBold) слева и `LevelLabel` (`note`) справа, под ними `LevelMeter` (высота 6); `CopyButton` (`Classes="icon"`, `ToolTip.Tip="Копировать"`, `AutomationProperties.Name="Копировать"`, `IsEnabled="{Binding HasText}"`); `ExpandButton` (`Classes="icon"`, шеврон вниз, в отмеченном состоянии — вверх; `AutomationProperties.Name="Показать расшифровку и настройки"`).
  - строка 2: `StatusLabel` (`Classes="note"`, `TextWrapping="NoWrap"`, `TextTrimming="CharacterEllipsis"`, `ToolTip.Tip="{Binding #StatusLabel.Text}"`).

  Раскрытая часть `Details` (`IsVisible="{Binding #ExpandButton.IsChecked}"`):
  - `ResultBox` — прежние привязки и свойства, `Height="200"`, `Margin="12,0"`, `CornerRadius` 5, `FontSize` 14;
  - сетка из двух равных колонок, зазор 8: `DeviceCombo`, `ModelCombo` (прежние шаблоны, имена автоматизации, подсказки);
  - ряд: `TermsCheck`, `ContextCheck`, справа `OpenTermsButton`;
  - нижняя полоса — `Border` с фоном `Swiss.Bar`, верхней линией `Swiss.Line`, `Padding="12,8"`: слева `ClearButton` (прежние привязки), справа `TextActions` (`IsEnabled="{Binding HasText}"`) с `SaveButton`, затем `Preferences` (`Classes="icon"`, значок шестерёнки, `AutomationProperties.Name="Настройки"`, прежний `Flyout` без изменений).

  Значки — `PathIcon` с геометрией; `CopyButton` из `TextActions` вынесен, поэтому получает собственный `IsEnabled`.
- [ ] **Step 5:** `Main.axaml.cs`, конструктор: `ExpandButton.IsChecked = this.settings.Expanded;` и обработчик `ExpandButton.Click`, который пишет `settings.Expanded` (на диск настройки попадают при закрытии: `Cleanup` уже вызывает `settings.Save()`).
- [ ] **Step 6:** `UpdateControls`: после `RecordLabel.Text` — `AutomationProperties.SetName(RecordButton, RecordLabel.Text)`; последняя ветка `StatusLabel.Text` — `transcript.LastLine`, если она не пуста, иначе прежний текст (`LicenceNote ?? …`). В `ResultReady` и в обработчике `ClearButton.Click` добавить вызов `UpdateControls()`.
- [ ] **Step 7:** `dotnet build MyASR.slnx` — 0 ошибок; `dotnet test MyASR.slnx` — без новых падений.
- [ ] **Step 8:** Коммит четырёх файлов по путям: «Превратить главное окно в пульт с раскрытием».

### Task 3: Позиция у часов

**Files:**
- Modify: `MyASR/Main.axaml.cs`

**Interfaces:**
- Consumes: `Window.FrameSize`, `Window.Position`, `TopLevel.Screens.Primary`, `Screen.WorkingArea`, `Screen.Scaling` (проверены в Avalonia 12.2.1).

- [ ] **Step 1:** В обработчике `Opened` (первой строкой): взять `Screens.Primary`, размер рамки `FrameSize ?? ClientSize`, поставить `Position` так, чтобы правый и нижний край рамки были на 12 DIP (умножить на `Scaling`) внутри `WorkingArea`.
- [ ] **Step 2:** Подписка на изменение высоты окна (`PropertyChanged` для `BoundsProperty` или `SizeChanged`): `Position.Y` сдвигается на разницу высот в пикселях (нижний край остаётся на месте), результат ограничивается сверху значением `WorkingArea.Y` экрана, на котором окно находится (`Screens.ScreenFromWindow(this) ?? Screens.Primary`). До `Opened` обработчик ничего не делает.
- [ ] **Step 3:** `dotnet build MyASR.slnx`, `dotnet test MyASR.slnx` — как выше.
- [ ] **Step 4:** Коммит `MyASR/Main.axaml.cs`: «Открывать главное окно у часов и раскрывать его вверх».

### Task 4: Живая проверка

- [ ] **Step 1:** Запустить приложение (`dotnet run --project MyASR`), запомнить PID.
- [ ] **Step 2:** Скриншоты: пульт и раскрытое окно в светлой и тёмной теме; открытый список моделей; блок настроек. Сверить с таблицей «Поведение» из спецификации и пунктами Review Focus 1–5.
- [ ] **Step 3:** Проверить: раскрытие/сжатие держит нижний край; после перезапуска состояние восстановлено; запись по кнопке и по горячей клавише работает; «Копировать», «Сохранить TXT», «Очистить», «Словарь…» работают.
- [ ] **Step 4:** Если при первом показе виден прыжок окна — дополнительно выставлять `Position` перед `main.Show()` по той же формуле с расчётной высотой, повторить шаг 2.
- [ ] **Step 5:** Завершить свой процесс по PID. Найденные расхождения исправить отдельным коммитом.

### Тесты по согласию (только после «да» пользователя)

**Files:** `MyASR.Tests/` (новый файл `CompactWindowTests.cs`)

- `TranscriptViewModel.LastLine`: пусто без истории; после двух `Finish("а")`, `Finish("б")` — `"б"`; после `Clear()` — пусто.
- Headless: `Details.IsVisible == false` при `Expanded = false`; щелчок по `ExpandButton` делает `true` и пишет `settings.Expanded`.
- Headless: `StatusLabel.TextWrapping == NoWrap` и высота окна не меняется при тексте в 300 символов (Review Focus 3).
- Все имена из списка Global Constraints находятся через `FindControl`.
