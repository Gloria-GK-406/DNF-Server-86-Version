#!/usr/bin/env python3
"""Cross-check the server's reachable Game wire identities against protocol docs.

This is deliberately a *coverage* check, not a correctness oracle.  A decoder or
encoder registration proves what this repository can currently consume or emit; it
does not prove that its type, layout, response or gameplay effect is correct for A21.

The ordinary mode reads the current C# source, the catalog and the protocol pages, and
reports two kinds of failure separately:

* recognition failures: a registration whose wire identity this script cannot read.  They
  say nothing about the documentation; the registration is listed so it is never mistaken
  for a covered one.
* documentation gaps: a recognised identity that is absent from the catalog or has no
  page, or a catalog-local Markdown link without a target.

``--self-test`` runs the fixtures in ``test_check_server_documentation_sync.py``, which
include deliberately broken ones so a permanently-green checker is not accepted.
"""

from __future__ import annotations

import argparse
import pathlib
import re
import sys
import unittest
from dataclasses import dataclass

from csharp_wire_source import (
    EncoderSite,
    OutboundResolver,
    Unresolved,
    blank_non_code,
    encoder_sites,
    game_wire_types,
    generic_arguments,
    index_types,
    line_of,
    resolve_argument,
    resolve_constants,
    scan_until,
    short_name,
    split_top,
)


@dataclass(frozen=True, order=True)
class Identity:
    direction: str
    family: str
    type_value: int

    @property
    def type_text(self) -> str:
        return f"0x{self.type_value:04X}"

    @property
    def command_text(self) -> str:
        return "0x01" if self.family == "CMD" else "0x00"

    @property
    def doc(self) -> str:
        if self.direction == "C2S":
            return f"game/client-to-server/{self.type_text}.md"
        if self.family == "CMD":
            # A CMD response belongs to the request page.  The old LOGIN response page
            # is a preserved historical exception, not the general naming rule.
            return f"game/client-to-server/{self.type_text}.md"
        return f"game/server-to-client/NOTI-{self.type_text}.md"


@dataclass(frozen=True)
class Registration:
    identity: Identity
    symbol: str
    source: str


# Category -> (is a recognition failure, heading).  Every failure carries one.
CATEGORIES = {
    "scan": (True, "source scan"),
    "inbound": (True, "unresolved C2S decoder registrations"),
    "outbound": (True, "unresolved S2C encoder registrations"),
    "override": (True, "outbound override table"),
    "catalog-inbound": (False, "C2S identities missing from the catalog"),
    "catalog-outbound": (False, "S2C identities missing from the catalog"),
    "page": (False, "missing protocol pages"),
    "link": (False, "broken catalog links"),
}


@dataclass(frozen=True)
class Failure:
    category: str
    text: str


def load_sources(source_root: pathlib.Path) -> dict[pathlib.Path, str]:
    return {
        path: blank_non_code(path.read_text(encoding="utf-8"))
        for path in sorted(source_root.rglob("*.cs"))
    }


def relative(path: pathlib.Path, root: pathlib.Path) -> str:
    return path.relative_to(root).as_posix()


DECODER_SITE_RE = re.compile(r"\.\s*AddGameCmd(?:Message|Family)Decoder\s*<")


def inbound_registrations(
    sources: dict[pathlib.Path, str], source_root: pathlib.Path, constants: dict[str, int]
) -> tuple[list[Registration], list[Failure]]:
    """Resolve every decoder call site; a loop yields one registration per element."""
    rows: list[Registration] = []
    failures: list[Failure] = []
    for path, text in sources.items():
        name = relative(path, source_root)
        for site in DECODER_SITE_RE.finditer(text):
            where = f"{name}:{line_of(text, site.start())}"
            generic = generic_arguments(text, site.end())
            opening = re.compile(r"\s*\(").match(text, generic[1]) if generic else None
            arguments = split_top(text[opening.end():scan_until(text, opening.end(), ")")]) if opening else []
            if not arguments:
                failures.append(Failure("inbound", f"unparsed C2S decoder registration at {where}"))
                continue
            decoder = short_name(generic[0][0])
            try:
                values = resolve_argument(text, arguments[0], site.start(), constants)
            except Unresolved as reason:
                failures.append(Failure(
                    "inbound", f"cannot resolve inbound type {arguments[0]} for {decoder} at {where}: {reason}"
                ))
                continue
            rows.extend(Registration(Identity("C2S", "CMD", value), decoder, name) for value in values)
    return rows, failures


def registered_encoders(
    sources: dict[pathlib.Path, str], source_root: pathlib.Path
) -> tuple[list[EncoderSite], list[Failure]]:
    failures: list[Failure] = []
    sites = encoder_sites(
        sources,
        lambda path, line, text: failures.append(
            Failure("outbound", f"{text} at {relative(path, source_root)}:{line}")
        ),
    )
    seen: set[tuple[str, str]] = set()
    for site in sites:
        key = (site.family, site.message)
        if key in seen:
            failures.append(Failure("scan", f"duplicate outbound registration {site.family} {site.message}"))
        seen.add(key)
    return sites, failures


def override_rows(path: pathlib.Path) -> list[dict[str, str]]:
    if not path.exists():
        return []
    header, *lines = path.read_text(encoding="utf-8").splitlines() or [""]
    return [
        dict(zip(header.split("\t"), line.split("\t")))
        for line in lines
        if line and not line.startswith("#")
    ]


def load_overrides(path: pathlib.Path) -> dict[tuple[str, str], list[int]]:
    out: dict[tuple[str, str], list[int]] = {}
    for row in override_rows(path):
        key = (row["family"].strip().upper(), row["symbol"].strip())
        out.setdefault(key, []).append(int(row["type"], 16))
    return out


def validate_overrides(
    path: pathlib.Path,
    source_root: pathlib.Path,
    registered: set[tuple[str, str]],
) -> list[Failure]:
    failures: list[str] = []
    seen: set[tuple[str, str, int]] = set()
    for row in override_rows(path):
        key = (row["family"].strip().upper(), row["symbol"].strip())
        identity = (*key, int(row["type"], 16))
        if key not in registered:
            failures.append(f"outbound override has no matching registration: {key}")
        if not (source_root / row["source"]).exists():
            failures.append(f"outbound override source does not exist: {row['source']}")
        if identity in seen:
            failures.append(f"duplicate outbound override: {identity}")
        seen.add(identity)
    return [Failure("override", text) for text in failures]


def outbound_registrations(
    sites: list[EncoderSite],
    sources: dict[pathlib.Path, str],
    source_root: pathlib.Path,
    constants: dict[str, int],
    overrides: dict[tuple[str, str], list[int]],
) -> tuple[list[Registration], list[Failure]]:
    """Read each encoder's wire types; the override table only fills what source cannot say."""
    resolver = OutboundResolver(index_types(sources), constants)
    rows: list[Registration] = []
    failures: list[Failure] = []
    for site in sites:
        source = relative(site.source, source_root)
        label = f"{site.family} {site.message}/{site.encoder} at {source}:{site.line}"
        declared = overrides.get((site.family, site.message))
        try:
            values, declaration = resolver.wire_types(site.message, site.encoder)
        except Unresolved as reason:
            if declared is None:
                failures.append(Failure("outbound", f"cannot resolve outbound type for {label}: {reason}"))
                continue
            values = declared
        else:
            source = relative(declaration.source, source_root)
            if declared is not None and set(declared) != set(values):
                failures.append(Failure(
                    "override",
                    f"outbound override for {label} says {type_list(declared)}, source says {type_list(values)}",
                ))
        rows.extend(
            Registration(Identity("S2C", site.family, value), site.message, source) for value in values
        )
    return rows, failures


def type_list(values: list[int]) -> str:
    return ", ".join(f"0x{value:04X}" for value in sorted(set(values)))


CATALOG_ROW_RE = re.compile(
    r"^\|\s*`(?P<command>0x(?:00|01))`(?:\s+(?P<family>CMD|NOTI))?\s*\|\s*"
    r"`(?P<type>0x[0-9A-Fa-f]{4})`\s*\|",
    re.M,
)


def catalog_identities(text: str) -> set[Identity]:
    out: set[Identity] = set()
    for match in CATALOG_ROW_RE.finditer(text):
        family = match.group("family") or ("CMD" if match.group("command") == "0x01" else "NOTI")
        # Rows without an explicit family belong to the C->S table; rows that spell the
        # family belong to the S->C table.  The generated coverage section always spells it.
        direction = "S2C" if match.group("family") else "C2S"
        out.add(Identity(direction, family, int(match.group("type"), 16)))
    return out


def compare(
    inbound: list[Registration],
    outbound: list[Registration],
    catalog: set[Identity],
    protocol_root: pathlib.Path,
) -> list[Failure]:
    failures: list[Failure] = []
    expected_in = {row.identity for row in inbound}
    expected_out = {row.identity for row in outbound}
    for identity in sorted(expected_in - catalog):
        failures.append(Failure(
            "catalog-inbound", f"catalog missing registered inbound {identity.family} {identity.type_text}"
        ))
    for identity in sorted(expected_out - catalog):
        failures.append(Failure(
            "catalog-outbound",
            f"catalog missing encoder-backed outbound {identity.family} {identity.type_text}",
        ))
    for identity in sorted(expected_in | expected_out):
        if not (protocol_root / identity.doc).exists():
            failures.append(Failure(
                "page",
                f"protocol page missing for {identity.direction} {identity.family} "
                f"{identity.type_text}: {identity.doc}",
            ))
    return failures


def source_scan_failures(
    source_root: pathlib.Path,
    sources: dict[pathlib.Path, str],
    inbound: list[Registration],
    encoders: list[EncoderSite],
) -> list[Failure]:
    """Reject a coverage check whose source registration scan has gone blind."""
    if not source_root.is_dir() or not sources:
        return [Failure("scan", f"server protocol source root is missing or empty: {source_root}")]
    failures = [
        f"unbalanced braces after removing comments and literals: {relative(path, source_root)}"
        for path, text in sources.items()
        if text.count("{") != text.count("}")
    ]
    if not inbound:
        failures.append("no C2S decoder registrations extracted from server source")
    for family in ("CMD", "NOTI"):
        if not any(site.family == family for site in encoders):
            failures.append(f"no S2C {family} encoder registrations extracted from server source")
    return [Failure("scan", text) for text in failures]


def catalog_link_failures(catalog_path: pathlib.Path, text: str) -> list[Failure]:
    """Return missing repository-local Markdown targets referenced by the catalog."""
    failures: set[str] = set()
    for match in re.finditer(r"\[[^\]]*\]\((?P<target>[^)]+)\)", text):
        target = match.group("target").strip().strip("<>")
        if not target or target.startswith("#") or re.match(r"^[A-Za-z][A-Za-z0-9+.-]*:", target):
            continue
        path_text = target.split("#", 1)[0].split("?", 1)[0]
        if not path_text:
            continue
        if not (catalog_path.parent / path_text).resolve().exists():
            failures.add(f"catalog link target does not exist: {target}")
    return [Failure("link", text) for text in sorted(failures)]


SERVER_COVERAGE_BEGIN = "<!-- rks:server-coverage:begin -->"
SERVER_COVERAGE_END = "<!-- rks:server-coverage:end -->"


def render_server_coverage(
    inbound: list[Registration], outbound: list[Registration]
) -> str:
    grouped: dict[Identity, set[str]] = {}
    for row in inbound + outbound:
        grouped.setdefault(row.identity, set()).add(row.symbol)

    lines = [
        SERVER_COVERAGE_BEGIN,
        "",
        "> **本区由 `patterns/data/check-server-documentation-sync.py --write-catalog` 从当前",
        "> `Dfo.Server.Protocol` 接入面生成。**它只回答“代码目前注册/可发送什么”，不证明",
        "> type、布局、响应或客户端效果正确；成熟度仍以本页上方进度表和协议页证据为准。",
        "",
        "### C→S：已注册 decoder",
        "",
        "| Command | Type | 当前代码入口 | 证据边界 | 文档 |",
        "|---:|---:|---|---|---|",
    ]
    for identity in sorted(key for key in grouped if key.direction == "C2S"):
        symbols = "、".join(f"`{item}`" for item in sorted(grouped[identity]))
        lines.append(
            f"| `{identity.command_text}` | `{identity.type_text}` | {symbols} | "
            f"仅证明 decoder 已注册 | [{identity.type_text}]({identity.doc}) |"
        )

    lines += [
        "",
        "### S→C：encoder-backed wire identity",
        "",
        "| Command | Type | 当前代码入口 | 证据边界 | 文档 |",
        "|---:|---:|---|---|---|",
    ]
    for identity in sorted(key for key in grouped if key.direction == "S2C"):
        symbols = "、".join(f"`{item}`" for item in sorted(grouped[identity]))
        lines.append(
            f"| `{identity.command_text}` {identity.family} | `{identity.type_text}` | {symbols} | "
            f"仅证明 encoder 可产生该 identity | [{identity.type_text}]({identity.doc}) |"
        )
    lines += ["", SERVER_COVERAGE_END]
    return "\n".join(lines)


def write_catalog_coverage(
    catalog_path: pathlib.Path,
    inbound: list[Registration],
    outbound: list[Registration],
) -> None:
    text = catalog_path.read_text(encoding="utf-8")
    rendered = render_server_coverage(inbound, outbound)
    if SERVER_COVERAGE_BEGIN in text and SERVER_COVERAGE_END in text:
        before = text.split(SERVER_COVERAGE_BEGIN, 1)[0]
        after = text.split(SERVER_COVERAGE_END, 1)[1]
        new_text = before + rendered + after
    else:
        new_text = (
            text.rstrip()
            + "\n\n## 当前服务端接入覆盖（实现现状，不是协议真相）\n\n"
            + "这张表补足上方进度表没有承担的代码覆盖职责。自动检查以此区与当前源码对账；"
              "发现差异后仍需回到 A21 逆向、线级记录与真实客户端行为裁决，不能按代码反推协议。\n\n"
            + rendered
            + "\n"
        )
    catalog_path.write_text(new_text, encoding="utf-8", newline="\n")


def self_test() -> int:
    directory = str(pathlib.Path(__file__).parent)
    suite = unittest.defaultTestLoader.discover(
        directory, pattern="test_check_server_documentation_sync.py", top_level_dir=directory
    )
    return 0 if unittest.TextTestRunner().run(suite).wasSuccessful() else 1


def print_failures(failures: list[Failure]) -> None:
    for recognition, title in ((True, "recognition failures"), (False, "documentation gaps")):
        categories = [name for name, (kind, _) in CATEGORIES.items() if kind == recognition]
        print(f"{title}: {sum(failure.category in categories for failure in failures)}")
        for category in categories:
            matching = [failure.text for failure in failures if failure.category == category]
            if matching:
                print(f"  {CATEGORIES[category][1]}: {len(matching)}")
                for text in matching:
                    print("    " + text)
    print(f"failures: {len(failures)}")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo-root", type=pathlib.Path)
    parser.add_argument("--self-test", action="store_true")
    parser.add_argument("--write-catalog", action="store_true")
    args = parser.parse_args(argv)
    if args.self_test:
        return self_test()
    if args.repo_root is None:
        parser.error("--repo-root is required unless --self-test is used")

    repo_root = args.repo_root.resolve()
    source_root = repo_root / "Server" / "src" / "Dfo.Server.Protocol"
    protocol_root = repo_root / "protocol"
    overrides_path = protocol_root / "patterns" / "data" / "server-wire-overrides.tsv"
    sources = load_sources(source_root)
    message_catalog = source_root.parent / "Dfo.Server.Data" / "Networking" / "NetworkMessages.cs"
    constants = resolve_constants(sources)
    constants.update(game_wire_types(blank_non_code(message_catalog.read_text(encoding="utf-8"))))
    inbound, failures = inbound_registrations(sources, source_root, constants)
    encoders, encoder_failures = registered_encoders(sources, source_root)
    failures.extend(encoder_failures)
    failures.extend(source_scan_failures(source_root, sources, inbound, encoders))
    overrides = load_overrides(overrides_path)
    outbound, outbound_failures = outbound_registrations(encoders, sources, source_root, constants, overrides)
    failures.extend(outbound_failures)
    failures.extend(
        validate_overrides(overrides_path, source_root, {(site.family, site.message) for site in encoders})
    )
    catalog_path = protocol_root / "catalog.md"
    if args.write_catalog and not failures:
        write_catalog_coverage(catalog_path, inbound, outbound)
    catalog_text = catalog_path.read_text(encoding="utf-8")
    catalog = catalog_identities(catalog_text)
    failures.extend(compare(inbound, outbound, catalog, protocol_root))
    failures.extend(catalog_link_failures(catalog_path, catalog_text))

    inbound_ids = {row.identity for row in inbound}
    outbound_ids = {row.identity for row in outbound}
    print("=== server documentation sync ===")
    print(f"  registered C2S decoders       : {len(inbound)} registrations / {len(inbound_ids)} identities")
    print(f"  encoder-backed S2C identities : {len(outbound_ids)}")
    print(
        "    CMD / NOTI                  : "
        f"{sum(1 for row in outbound_ids if row.family == 'CMD')} / "
        f"{sum(1 for row in outbound_ids if row.family == 'NOTI')}"
    )
    print(f"  catalog identities parsed     : {len(catalog)}")
    print(f"  explicit outbound overrides   : {sum(len(v) for v in overrides.values())} rows")
    print_failures(failures)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
