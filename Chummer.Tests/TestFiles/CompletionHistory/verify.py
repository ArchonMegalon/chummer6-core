#!/usr/bin/env python3
"""Verify the original replay bytes offline; never generate or reseal a baseline."""

import hashlib
import json
from pathlib import Path
import zipfile


PINS = {
    "graph352": (
        "f5b6538d247851914b29a546875c24893010c4bcd122b16abe12f2fdd0492f55",
        "1775a17fa9bebe1d84b0e0a6076659f5ce73fa8fbfd298ee597a1e5c76b9cae3",
        9,
    ),
    "history540": (
        "255ab956674abfd41081d558895d792126847fc65a859a17cad364a471c1b09c",
        "349c59dae9f1800c69c04ae5fe15b063a0a90091468405e490d97ec955748de8",
        17,
    ),
}
IMPLEMENTATION540 = "cd5b28eeb45d77345e10ff053cf4dd3bca96280cc507b517a7caa5f88449af27"


def digest(value):
    return hashlib.sha256(value).hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def verify(root):
    result = {}
    for name, (archive_digest, manifest_digest, count) in PINS.items():
        path = root / (name + ".zip")
        require(digest(path.read_bytes()) == archive_digest, name + ": archive identity")
        with zipfile.ZipFile(path) as archive:
            entries = archive.infolist()
            names = [entry.filename for entry in entries]
            require(len(names) == len(set(names)) == count + 1, name + ": entry count")
            require(all(0 <= entry.file_size <= 16 * 1024 * 1024 for entry in entries),
                    name + ": payload bound")
            require(all("/" not in file and "\\" not in file and file not in ("", ".", "..")
                        for file in names), name + ": flat filenames")
            manifest = archive.read("sha256.json")
            require(digest(manifest) == manifest_digest, name + ": original manifest identity")
            hashes = json.loads(manifest)
            require(set(hashes) | {"sha256.json"} == set(names), name + ": manifest membership")
            for file, expected in hashes.items():
                require(digest(archive.read(file)) == expected, name + ": " + file)
            if name == "history540":
                require(digest(archive.read("implementation.json")) == IMPLEMENTATION540,
                        "history540: original implementation identity")
                require(json.loads(archive.read("process.json"))["ImplementationDigest"] == IMPLEMENTATION540,
                        "history540: capture process implementation identity")
            result[name] = {"payloads": len(hashes), "manifest_sha256": manifest_digest}
    return result


if __name__ == "__main__":
    print(json.dumps(verify(Path(__file__).resolve().parent), indent=2))
