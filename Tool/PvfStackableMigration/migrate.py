"""Materialize the unmodified JP86 0.4.4 consumable declarations as editable PVF source."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess

ROOT = Path(__file__).resolve().parents[2]
STOCK = ROOT / "Server/src/Dfo.Server.Infrastructure/Content/StockStackableExtensions.json"
BASE_SHA256 = "9eef78e1a510b443b1fe5b8decb1d9489f0fe0698f383a0693f3f1da83bace9c"
INDEX = "stackable/stackable.lst"
BUFFS = "etc/variousbuffstackablelist.etc"
NO_DEFAULTS = 'Identifier A "[server no defaults]"\n'


def dump(tool, archive, paths):
    result = subprocess.run(
        ["dotnet", tool, "dump-set", "--base", archive, "--format", "typed"],
        input=json.dumps(list(paths)).encode(), stdout=subprocess.PIPE, check=True)
    return {key: value.replace("\r\n", "\n") for key, value in json.loads(result.stdout).items()}


def block(name, values):
    if not all(type(n) is int and -2**31 <= n < 2**31 for n in values):
        raise ValueError(f"Invalid Int32 operands for {name}")
    return f'Identifier A "{name}"\n' + "".join(f"Int32 {n}\n" for n in values)


def overlay(entries, sources):
    ids = {}
    for value, relative in re.findall(r'Int32 (\d+)\nQuotedString A "([^"]+)"', sources[INDEX]):
        ids.setdefault("stackable/" + relative, []).append(int(value))
    output = {}
    buffs = sources[BUFFS].rstrip("\n") + "\n"
    for path, entry in entries.items():
        if (not path.startswith("stackable/") or not path.endswith(".stk") or ".." in Path(path).parts
                or len(ids.get(path, [])) != 1):
            raise ValueError(f"Expected one stock template for {path}")
        source = sources[path].rstrip("\n") + "\n"
        if 'Identifier A "[server ' in source:
            raise ValueError(f"Already migrated: {path}")
        tag, values = entry["Tag"], entry["Values"]
        target = source + NO_DEFAULTS
        if "MissingProbabilityList" in entry:
            # The relationship belongs in the native index. It is never an .stk flag.
            item, = ids[path]
            if block("[index]", [item]) in buffs:
                raise ValueError(f"Native buff mapping already exists for {path}")
            if tag != "[server timed potion]":
                raise ValueError(f"Unexpected native buff mapping for {path}")
            buffs += (block("[index]", [item]) + block("[probability buff list]", entry["MissingProbabilityList"])
                      + block("[/probability buff list]", []) + block("[/index]", []))
        if re.fullmatch(r"\[server [a-z ]+\]", tag) and tag != "[server no defaults]":
            target += block(tag, values)
        else:
            raise ValueError(f"Unsupported stock declaration {tag}")
        output[path] = target
    if buffs != sources[BUFFS]:
        output[BUFFS] = buffs
    return output


def verify_report(report, expected, digest):
    changes = report.get("changedFiles")
    if (report.get("verified") is not True or report.get("baseSha256") != BASE_SHA256
            or report.get("outputSha256") != digest or report.get("sourceCount") != len(expected)
            or not isinstance(changes, list) or sorted(changes) != sorted(expected)):
        raise ValueError("Build report does not match the source overlay and the output archive")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True, type=Path, help="Stock ClientStore content 0.4.4 Script.pvf")
    parser.add_argument("--tool", required=True, type=Path, help="DNF-Game-Content PvfBuild.dll")
    parser.add_argument("--output", required=True, type=Path, help="A new directory outside ClientStore")
    args = parser.parse_args()
    with args.base.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != BASE_SHA256:
            parser.error("Only the unmodified 0.4.4 base is supported. Do not overwrite customized content.")
    if args.output.exists():
        parser.error("Choose a new output directory.")
    entries = json.loads(STOCK.read_text(encoding="utf-8-sig"))
    sources = dump(args.tool, args.base, [INDEX, BUFFS, *entries])
    expected = overlay(entries, sources)
    args.output.mkdir(parents=True, exist_ok=False)
    folder = args.output / "Pvf"
    for name, source in expected.items():
        path = folder / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(source, encoding="utf-8", newline="\n")
    archive = args.output / "Script.pvf"
    subprocess.run(["dotnet", args.tool, "build", "--base", args.base, "--source", folder,
                    "--out", archive, "--report", args.output / "build.json"], check=True)
    report = json.loads((args.output / "build.json").read_text(encoding="utf-8-sig"))
    with archive.open("rb") as stream:
        verify_report(report, expected, hashlib.file_digest(stream, "sha256").hexdigest())
    actual = dump(args.tool, archive, expected)
    for name, source in expected.items():
        if actual.get(name) != source:
            raise ValueError(f"Typed token mismatch after build: {name}")
    print(f"Verified {len(entries)} stackables and {len(expected) - len(entries)} native table(s).")


if __name__ == "__main__":
    main()
