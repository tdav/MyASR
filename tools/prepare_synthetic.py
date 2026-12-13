"""Render 3,000 RU/EN challenge clips. Disjoint templates, speakers and deterministic noise."""

import itertools

import numpy as np
import soundfile as sf
from fetch_eval import BASE, CACHE, fetch
from piper_tts import PiperVoice, SynthesisConfig
from scipy.signal import resample_poly

VERIFIED_VOICES = {
    "denis.onnx": "879bc365cb14d1380e3f5ed6044162ccf54c99f6161871569b7f830aec3ce841",
    "denis.onnx.json": "5891b94580ae739a8cdc5d17591db6800333f85164d13599aca893883d99b9eb",
    "irina.onnx": "4b728cb782e535c3042df35a7f29c08a720e72ceb3ad681d5bc786db4011fadd",
    "irina.onnx.json": "f525573fbc96f2f8c07cb4a1299496bd1aee3b807c81a27f408a6a282310491f",
}

TERMS = """Python|питон
GitHub|гитхаб
Docker|докер
Kubernetes|кубернетес
Kafka|кафка
NuGet|нюгет
PostgreSQL|постгрес
Redis|редис
Avalonia|авалония
.NET|дот нет
C#|си шарп
C++|си плюс плюс
Java|джава
JavaScript|джава скрипт
TypeScript|тайп скрипт
Node.js|нод джей эс
GitLab|гитлаб
Git|гит
Swift|свифт
Linux|линукс
Windows|виндовс
Azure|ажур
SQL|эс кью эль
React|реакт
PowerShell|пауэр шелл
RabbitMQ|рэббит эм кью
MySQL|май эс кью эль
MongoDB|монго диби
TensorFlow|тензор флоу
PyTorch|пай торч"""
TEMPLATES = [
    [
        "Установи {}",
        "Обнови {} сегодня",
        "Версия {} устарела",
        "Используем {} в проекте",
        "Мне нужен пример для {}",
        "Ошибка при установке {}",
        "Проверь настройки {}",
        "Как работает {}",
        "Документация по {}",
        "Запусти {}",
    ],
    [
        "Поставь {} на сервер",
        "Проверим версию {}",
        "Разработчики используют {}",
        "Открой документацию {}",
        "Тесты для {} готовы",
        "Нужно настроить {}",
        "Обновление {} завершено",
        "У нас ошибка в {}",
        "Скачай {}",
        "Наш проект поддерживает {}",
    ],
]
NEGATIVE = [
    [
        "В зоопарке живёт питон",
        "На грядке растёт редис",
        "Франц Кафка написал роман",
        "Тейлор Свифт поёт",
        "Не нужно менять три файла",
    ],
    [
        "Большой питон спит",
        "Добавь редис в салат",
        "Писатель Кафка жил в Праге",
        "Джонатан Свифт писал книги",
        "Не открывай пять окон",
    ],
]
BANK = [
    ("SWIFT", "свифт"),
    ("IBAN", "айбан"),
    ("MT103", "эмти сто три"),
    ("UETR", "юэтр"),
]


def main():
    for split, (name, voice) in enumerate([("dev", "denis"), ("test", "irina")]):
        folder = BASE / "synthetic" / name
        folder.mkdir(parents=True, exist_ok=True)
        for ext in [".onnx", ".onnx.json"]:
            fetch(
                "https://huggingface.co/rhasspy/piper-voices/resolve/787e2bde51f316fdd6727dbe37b765f37c766413/ru/ru_RU/"
                + voice
                + "/medium/ru_RU-"
                + voice
                + "-medium"
                + ext,
                CACHE / (voice + ext),
                VERIFIED_VOICES[voice + ext],
            )
        model = PiperVoice.load(str(CACHE / (voice + ".onnx")))
        terms = [x.split("|") for x in TERMS.splitlines()]
        cases = [
            (s.format(t), s.format(a), t)
            for s, (t, a) in itertools.product(TEMPLATES[split], terms)
        ]
        cases.extend(
            (s.format(t), s.format(a), t)
            for s, (t, a) in itertools.product(
                [
                    [
                        "Проверь код {}",
                        "Платёж через {}",
                        "Поле {}",
                        "Укажи {}",
                        "Банк проверяет {}",
                    ],
                    [
                        "Проверь реквизиты {}",
                        "Введи {}",
                        "Номер {}",
                        "Найди {}",
                        "Нужен {} для перевода",
                    ],
                ][split],
                BANK,
            )
        )
        cases.extend((s, s, "") for s in NEGATIVE[split])
        lines = []
        for i, (ref, say, term) in enumerate(cases):
            # Reuse each waveform at several SNRs. Do not pool noisy copies as independent speakers.
            config = SynthesisConfig(
                length_scale=[0.92, 1.0, 1.10][i % 3], noise_scale=0, noise_w_scale=0
            )
            raw = np.concatenate(
                [x.audio_float_array for x in model.synthesize(say, config)]
            )
            audio = resample_poly(raw, 16000, model.config.sample_rate)
            for j in range(5 if i < 200 else 4):
                file = folder / f"{i:03}-{j}.wav"
                sig = audio
                if j:
                    noise = np.random.default_rng(i * 10 + j).normal(size=len(audio))
                    sig = audio + noise * np.std(audio) * 10 ** (
                        -[0, 30, 24, 18, 12][j] / 20
                    )
                sf.write(file, sig, 16000)
                lines.append(f"{name}/{file.name}\t{ref}\t{term}\n")
        assert len(lines) == 1500
        (folder.parent / f"{name}.tsv").write_text("".join(lines), encoding="utf8")
        print(name, len(lines), flush=True)


if __name__ == "__main__":
    main()
