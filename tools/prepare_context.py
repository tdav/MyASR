"""Build local read-only dictionary and phrase index from licensed, versioned sources."""

import collections
import re
import sqlite3
import unicodedata
import zipfile
from pathlib import Path

from fetch_eval import CACHE, MODELS, fetch

PACKS = "https://github.com/kafeg/inkpeek/releases/download/packs/"
DICTS = {
    "ru-en": "1e6d3333e310077392fa0c32b8b88c45edc77ff248e33ec419a065b183636ce2",
    "en-ru": "9885364a0e6f41a66989900575fe9dbd630b5f5babfdec7a722a0cb91e34c52b",
}
UD = "https://raw.githubusercontent.com/UniversalDependencies/UD_Russian-GSD/71b92ce4c8da2b779450b0297abada721796425f/"
K8S = "https://raw.githubusercontent.com/kubernetes/website/cc19388ff745f6e1c5e887d228308c10290fcb22/content/ru/docs/"


def norm(s):
    return (
        unicodedata.normalize("NFC", s).lower().replace("ё", "е").replace("\u0301", "")
    )


def records(data, width):
    i = 0
    while i < len(data):
        end = data.index(b"\0", i)
        yield norm(data[i:end].decode()), int.from_bytes(data[end + 1 : end + 5], "big")
        i = end + width + 1
    if i != len(data):
        raise ValueError("Invalid StarDict record")


def dictionary(db, pair, sha):
    name = "dict-" + pair
    try:
        path = fetch(PACKS + name + ".zip", CACHE / (name + ".zip"), sha)
    except ValueError:
        # Upstream periodically republishes packs. Never silently accept a changed archive.
        raise RuntimeError(
            "Check InkPeek packs.json, licence and new digest for " + name
        )
    with zipfile.ZipFile(path) as z:
        stem = name + "/" + name
        words = [k for k, _ in records(z.read(stem + ".idx"), 8)]
        db.executemany(
            "insert or ignore into forms values(?,?,?)", ((w, w, pair) for w in words)
        )
        db.executemany(
            "insert or ignore into forms values(?,?,?)",
            ((w, words[n], pair) for w, n in records(z.read(stem + ".syn"), 4)),
        )
    print(pair, len(words), flush=True)


def main():
    out = MODELS / "context"
    out.mkdir(parents=True, exist_ok=True)
    tmp = out / "building.sqlite"
    tmp.unlink(missing_ok=True)
    db = sqlite3.connect(tmp)
    db.executescript("""
    CREATE TABLE forms(form TEXT, lemma TEXT, source TEXT, PRIMARY KEY(form,lemma,source)) WITHOUT ROWID;
    CREATE TABLE examples(id INTEGER PRIMARY KEY, text TEXT, source TEXT);
    CREATE TABLE phrases(words TEXT PRIMARY KEY, n INTEGER, example INTEGER) WITHOUT ROWID;
    CREATE TABLE links(head TEXT, dependent TEXT, relation TEXT, n INTEGER, PRIMARY KEY(head,dependent,relation)) WITHOUT ROWID;
    """)
    for pair, sha in DICTS.items():
        dictionary(db, pair, sha)
    phrases = collections.Counter()
    links = collections.Counter()
    example = {}

    def add(text, source):
        words = re.findall(r"[а-яa-z0-9]+", norm(text))
        if len(words) < 2:
            return
        row = db.execute(
            "insert into examples(text,source) values(?,?)", (text, source)
        ).lastrowid
        for k in range(2, 6):
            for i in range(len(words) - k + 1):
                phrase = " ".join(words[i : i + k])
                phrases[phrase] += 1
                example.setdefault(phrase, row)

    source = UD + "ru_gsd-ud-train.conllu"
    data = fetch(source, CACHE / "ru.conllu").read_text(encoding="utf8")
    for sent in data.split("\n\n"):
        words = {}
        for line in sent.splitlines():
            if line.startswith("# text = "):
                add(line[9:], source)
            elif line and line[0].isdigit():
                row = line.split("\t")
                words[row[0]] = row
                db.execute(
                    "insert or ignore into forms values(?,?,?)",
                    (norm(row[1]), norm(row[2]), "UD"),
                )
        for row in words.values():
            if row[6] in words:
                links[norm(words[row[6]][2]), norm(row[2]), row[7]] += 1
    for page in [
        "concepts/overview/_index",
        "concepts/overview/what-is-kubernetes",
        "concepts/overview/components",
        "concepts/architecture/nodes",
        "concepts/workloads/pods/_index",
    ]:
        source = K8S + page + ".md"
        text = fetch(source, CACHE / (page.replace("/", "-") + ".md")).read_text(
            encoding="utf8"
        )
        text = re.sub(r"```.*?```|<!--.*?-->|\]\(.*?\)", " ", text, flags=re.DOTALL)
        for s in re.split(r"[.!?]\s+|\n\n", text):
            if re.search("[а-я]", s):
                add(" ".join(s.split()), source)
    db.executemany(
        "insert into phrases values(?,?,?)",
        ((w, n, example[w]) for w, n in sorted(phrases.items())),
    )
    db.executemany(
        "insert into links values(?,?,?,?)", ((*key, n) for key, n in links.items())
    )
    print(
        "forms",
        db.execute("select count(*) from forms").fetchone(),
        "phrases",
        len(phrases),
        "links",
        len(links),
    )
    db.commit()
    db.close()
    tmp.replace(out / "usage.sqlite")
    (out / "NOTICE.txt").write_text(
        """MyASR local context index. Normalized forms, dependency and phrase counts, examples.
InkPeek StarDict (Wiktionary contributors via Wiktextract / kaikki.org and WikDict via DBnary): CC BY-SA 4.0
https://github.com/kafeg/inkpeek/tree/main/packs
UD Russian GSD contributors: CC BY-SA 4.0 https://github.com/UniversalDependencies/UD_Russian-GSD
Kubernetes documentation contributors: CC BY 4.0 https://github.com/kubernetes/website
Index adaptation: CC BY-SA 4.0 https://creativecommons.org/licenses/by-sa/4.0/
"""
        + Path(__file__).with_name("rubert-notice.txt").read_text(encoding="utf8"),
        encoding="utf8",
    )


if __name__ == "__main__":
    main()
