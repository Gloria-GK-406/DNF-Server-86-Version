"""Read wire identities out of the server's C# registrations without compiling it.

Every resolver here either returns the closed set of values an expression can take or
raises ``Unresolved`` with the reason.  Nothing is guessed: a value that depends on a
constructor argument, a filtered loop or arithmetic on runtime data is reported to the
caller, never dropped.
"""

from __future__ import annotations

import re
from collections.abc import Callable, Iterator
from dataclasses import dataclass


class Unresolved(Exception):
    """The expression has no value set that can be read from the source text."""


NON_CODE_RE = re.compile(
    r'//[^\n]*|/\*.*?\*/'
    r'|[$@]*"""+.*?"""+'
    r'|(?:\$@|@\$?)"(?:[^"]|"")*"'
    r'|\$?"(?:\\.|[^"\\\n])*"'
    r"|'(?:\\.|[^'\\\n])+'",
    re.S,
)


def blank_non_code(text: str) -> str:
    """Blank comments and literals in place, so braces and offsets describe code only."""
    return NON_CODE_RE.sub(lambda match: re.sub(r"[^\n]", " ", match.group()), text)


def line_of(text: str, offset: int) -> int:
    return text.count("\n", 0, offset) + 1


def scan_until(text: str, start: int, stops: str) -> int:
    """Offset of the first stop character outside nested brackets, or ``len(text)``."""
    depth = 0
    for index in range(start, len(text)):
        char = text[index]
        if depth == 0 and char in stops:
            return index
        if char in "([{":
            depth += 1
        elif char in ")]}":
            depth -= 1
    return len(text)


def split_top(text: str, separator: str = ",") -> list[str]:
    parts: list[str] = []
    start = 0
    while True:
        end = scan_until(text, start, separator)
        parts.append(text[start:end].strip())
        if end == len(text):
            return [part for part in parts if part]
        start = end + 1


def generic_arguments(text: str, start: int) -> tuple[list[str], int] | None:
    """Split ``A, B<C>>`` that follows a ``<`` at ``start - 1``; also return its end."""
    depth, part, parts = 1, start, []
    for index in range(start, len(text)):
        char = text[index]
        if char == "<":
            depth += 1
        elif char == ">":
            depth -= 1
        if depth == 0 or (depth == 1 and char == ","):
            parts.append(text[part:index].strip())
            part = index + 1
        if depth == 0:
            return parts, index + 1
        if not (char.isalnum() or char.isspace() or char in "_.,<>"):
            return None
    return None


def short_name(name: str) -> str:
    return name.split("<", 1)[0].strip().rsplit(".", 1)[-1]


# --- type declarations -------------------------------------------------------------


@dataclass(frozen=True)
class TypeDeclaration:
    name: str
    source: object
    header: str
    body: str

    @property
    def base_names(self) -> list[str]:
        header, nested = re.split(r"\bwhere\b", self.header)[0], 1
        while nested:
            header, nested = re.subn(r"<[^<>]*>", "", header)
        bases = header[scan_until(header, 0, ":") + 1:]
        return [short_name(item.split("(", 1)[0]) for item in split_top(bases)]


TYPE_RE = re.compile(r"\b(?:class|record(?:\s+(?:class|struct))?|struct)\s+(?!where\b)([A-Za-z_]\w*)")


def index_types(sources: dict) -> dict[str, list[TypeDeclaration]]:
    types: dict[str, list[TypeDeclaration]] = {}
    for source, text in sources.items():
        for match in TYPE_RE.finditer(text):
            opening = scan_until(text, match.end(), "{;")
            body = ""
            if opening < len(text) and text[opening] == "{":
                body = text[opening + 1:scan_until(text, opening + 1, "}")]
            types.setdefault(match.group(1), []).append(
                TypeDeclaration(match.group(1), source, text[match.end():opening], body)
            )
    return types


# --- constants and catalog enums ---------------------------------------------------


CONST_RE = re.compile(
    r"\bconst\s+(?:byte|ushort|uint|int)\s+(?P<name>[A-Za-z_]\w*)\s*=\s*(?P<expr>[^;]+);"
)
LITERAL_RE = re.compile(r"(0[xX][0-9A-Fa-f_]+|\d[\d_]*)[uUlL]*")
CAST_RE = re.compile(r"\(\s*(?:byte|ushort|uint|int|ServerMessageType|ClientMessageType)\s*\)\s*")


def literal(expr: str) -> int | None:
    match = LITERAL_RE.fullmatch(expr)
    return int(match.group(1).replace("_", ""), 0) if match else None


def unwrap(expr: str) -> str:
    """Strip redundant parentheses, ``checked(...)`` and numeric or catalog casts."""
    while True:
        expr = expr.strip()
        opening = re.match(r"(?:(?:un)?checked\s*)?\(", expr)
        if opening and scan_until(expr, opening.end(), ")") == len(expr) - 1:
            expr = expr[opening.end():-1]
            continue
        cast = CAST_RE.match(expr)
        # A cast binds tighter than any operator, so only a lone operand may lose it.
        if cast and re.fullmatch(r"[\w.]+|\(.*\)", expr[cast.end():].strip(), re.S):
            expr = expr[cast.end():]
            continue
        return expr


def resolve_expr(expr: str, constants: dict[str, int]) -> int | None:
    expr = unwrap(expr)
    value = literal(expr)
    return constants.get(expr) if value is None else value


def resolve_constants(sources: dict) -> dict[str, int]:
    """Values of numeric constants by ``Type.Name``.

    Bare names are resolved by the caller, which knows the type they are written in.
    """
    pending: dict[str, set[tuple[str, str]]] = {}
    for declarations in index_types(sources).values():
        for declaration in declarations:
            for match in CONST_RE.finditer(declaration.body):
                pending.setdefault(f"{declaration.name}.{match.group('name')}", set()).add(
                    (declaration.name, match.group("expr").strip())
                )
    values: dict[str, int] = {}
    changed = True
    while changed:
        changed = False
        for name, declared in pending.items():
            # Same-named types that disagree on a constant leave it without one value.
            if name in values or len(declared) != 1:
                continue
            owner, expr = next(iter(declared))
            value = values.get(f"{owner}.{expr}")
            if value is None:
                value = resolve_expr(expr, values)
            if value is not None:
                values[name] = value
                changed = True
    return values


def catalog_values(catalog: str) -> dict[str, int]:
    """Raw ``selector << 16 | type`` values of both message catalogs, by qualified name."""
    values: dict[str, int] = {}
    for enum in ("ClientMessageType", "ServerMessageType"):
        match = re.search(rf"\benum\s+{enum}\s*\{{([^}}]*)}}", catalog)
        members = [item.partition("=") for item in split_top(match.group(1))] if match else []
        pending = {f"{enum}.{name.strip()}": expr for name, _, expr in members if expr}
        while pending:
            found = {
                name: value
                for name, expr in pending.items()
                if (value := resolve_expr(expr, values)) is not None
                or (value := values.get(f"{enum}.{unwrap(expr)}")) is not None
            }
            if not found:
                break
            values.update(found)
            pending = {name: expr for name, expr in pending.items() if name not in found}
    return values


def game_wire_types(catalog: str) -> dict[str, int]:
    """Mirror ``GameWireKey.TypeOf``.

    Client members keep only the CMD selector, the one inbound family.  A server member's
    family comes from its registration, because several push identities share a number and
    are told apart in the catalog by synthetic high bits.
    """
    return {
        name: value & 0xFFFF
        for name, value in catalog_values(catalog).items()
        if name.startswith("ServerMessageType.") or value >> 16 == 1
    }


# --- inbound arguments -------------------------------------------------------------


def enclosing_blocks(text: str, offset: int) -> list[int]:
    stack: list[int] = []
    for match in re.finditer(r"[{}]", text[:offset]):
        if match.group() == "{":
            stack.append(match.start())
        elif stack:
            stack.pop()
    return stack


def is_type_body(text: str, opening: int) -> bool:
    return re.search(r"\b(?:class|record|struct|interface|namespace)\b[^;{}]*$", text[:opening]) is not None


@dataclass(frozen=True)
class Binding:
    kind: str
    expr: str
    start: int


def find_binding(text: str, name: str, offset: int) -> Binding:
    """The local declaration or ``foreach`` variable that ``name`` means at ``offset``."""
    blocks = enclosing_blocks(text, offset)
    found: list[Binding] = []
    local_re = re.compile(rf"(?P<type>[\w.]+(?:<[\w.]+>)?(?:\[\])?)\s+{re.escape(name)}\s*=(?![=>])")
    for match in local_re.finditer(text, 0, offset):
        scope = enclosing_blocks(text, match.start())
        # Only method locals: a type-level field can be replaced outside this method.
        if not scope or is_type_body(text, scope[-1]) or scope != blocks[:len(scope)]:
            continue
        end = scan_until(text, match.end(), ";")
        block_end = scan_until(text, scope[-1] + 1, "}")
        writes = re.findall(
            rf"\bref\s+{re.escape(name)}\b|(?<![\w.]){re.escape(name)}\s*(?:\[[^\]]*\]\s*)?(?:[-+|&^]?=)(?![=>])",
            text[end:block_end],
        )
        if writes:
            raise Unresolved(f"{name} is written again after its declaration")
        found.append(Binding("local", text[match.end():end].strip(), match.start()))
    loop_re = re.compile(rf"\bforeach\s*\(\s*(?:var|[\w.]+)\s+{re.escape(name)}\s+in\b")
    for match in loop_re.finditer(text, 0, offset):
        closing = scan_until(text, match.end(), ")")
        start = closing + 1 + len(text[closing + 1:]) - len(text[closing + 1:].lstrip())
        braced = text[start] == "{"
        end = scan_until(text, start + braced, "}" if braced else ";")
        if not start <= offset < end:
            continue
        if re.search(r"\b(?:if|else|switch|case|continue|break|return|goto|when)\b|\?", text[start:offset]):
            raise Unresolved(f"the loop over {name} filters what it registers")
        found.append(Binding("loop", text[match.end():closing].strip(), match.start()))
    if not found:
        raise Unresolved(f"{name} is neither a method local nor a foreach variable")
    binding = max(found, key=lambda item: item.start)
    between = text[binding.start:offset]
    statement = re.split(r"[;{}]", between)[-1]
    if (re.search(rf"\b{re.escape(name)}\b[^;]*=>", statement)
            or re.search(rf"\b(?:ClientMessageType|ushort|int|byte)(?:\[\])?\s+{re.escape(name)}\s*[,)]", between)):
        raise Unresolved(f"{name} is redeclared as a parameter before the registration")
    return binding


def resolve_argument(text: str, expr: str, offset: int, constants: dict[str, int]) -> list[int]:
    """Every wire type a decoder registration's first argument stands for."""
    value = resolve_expr(expr, constants)
    if value is not None:
        return [value]
    if not re.fullmatch(r"[A-Za-z_]\w*", expr):
        raise Unresolved(f"{expr} is not a known CMD catalog member or constant")
    binding = find_binding(text, expr, offset)
    if binding.kind == "loop":
        return resolve_collection(text, binding.expr, binding.start, constants)
    return resolve_argument(text, binding.expr, binding.start, constants)


def resolve_collection(text: str, expr: str, offset: int, constants: dict[str, int]) -> list[int]:
    items = re.fullmatch(r"(?:\[|new\s*(?:[\w.]+\s*)?\[\s*\]\s*\{)(.*)[\]}]", expr, re.S)
    if items is None:
        if not re.fullmatch(r"[A-Za-z_]\w*", expr):
            raise Unresolved(f"loop collection {expr} is not a literal list")
        binding = find_binding(text, expr, offset)
        if binding.kind == "loop":
            raise Unresolved(f"loop collection {expr} is itself a loop variable")
        return resolve_collection(text, binding.expr, binding.start, constants)
    values: list[int] = []
    for item in split_top(items.group(1)):
        if item.startswith(".."):
            values.extend(resolve_collection(text, item[2:].strip(), offset, constants))
        else:
            values.extend(resolve_argument(text, item, offset, constants))
    if not values:
        raise Unresolved("the loop collection is empty")
    return values


# --- outbound identities -----------------------------------------------------------


def branches(expr: str) -> Iterator[str]:
    """Leaves of nested conditional and switch expressions; throwing arms emit nothing."""
    expr = unwrap(expr)
    if re.match(r"throw\b", expr):
        return
    question = next(conditional_marks(expr), None)
    if question is not None:
        colon = conditional_colon(expr, question)
        yield from branches(expr[question + 1:colon])
        yield from branches(expr[colon + 1:])
        return
    switch = re.search(r"\bswitch\s*\{", expr)
    if switch and scan_until(expr, 0, "{") == switch.end() - 1 and expr.endswith("}"):
        for arm in split_top(expr[switch.end():-1]):
            arrow = arm.find("=>")
            if arrow < 0:
                raise Unresolved(f"unreadable switch arm {arm}")
            yield from branches(arm[arrow + 2:])
        return
    yield expr


def conditional_marks(expr: str) -> Iterator[int]:
    index = scan_until(expr, 0, "?")
    while index < len(expr):
        following = expr[index + 1:index + 2]
        if following == "?":
            index += 1
        elif following not in (".", "["):
            yield index
        index = scan_until(expr, index + 1, "?")


def conditional_colon(expr: str, question: int) -> int:
    pending, index = 1, question
    while pending:
        index = scan_until(expr, index + 1, "?:")
        if index == len(expr):
            raise Unresolved(f"unreadable conditional {expr}")
        pending += 1 if expr[index] == "?" else -1
    return index


class OutboundResolver:
    """Follow an encoder registration to the wire types its payloads can carry."""

    def __init__(self, types: dict[str, list[TypeDeclaration]], constants: dict[str, int]):
        self.types = types
        self.constants = constants

    def declaration(self, name: str) -> TypeDeclaration:
        declared = self.types.get(name, [])
        if len(declared) != 1:
            raise Unresolved(f"{name} has {len(declared)} declarations")
        return declared[0]

    def lineage(self, name: str) -> Iterator[TypeDeclaration]:
        pending = [name]
        while pending:
            declaration = self.declaration(pending.pop(0))
            yield declaration
            pending = [base for base in declaration.base_names if base in self.types]

    def wire_types(self, message: str, encoder: str) -> tuple[list[int], TypeDeclaration]:
        for declaration in self.lineage(encoder):
            method = re.search(
                r"\bIReadOnlyList<GameMessagePayload>\s+EncodePayloads\s*\(\s*[\w.<>]+\s+(\w+)\s*\)\s*(=>|\{)",
                declaration.body,
            )
            if method:
                break
        else:
            raise Unresolved(f"{encoder} has no EncodePayloads body")
        body = declaration.body
        if method.group(2) == "=>":
            results = [body[method.end():scan_until(body, method.end(), ";")]]
        else:
            block = body[method.end():scan_until(body, method.end(), "}")]
            results = [
                block[match.end():scan_until(block, match.end(), ";")]
                for match in re.finditer(r"\breturn\b", block)
            ]
        parameter = method.group(1)
        values: set[int] = set()
        for result in results:
            for leaf in branches(result):
                call = re.match(r"OnePayload\s*\(", leaf)
                if call is None or scan_until(leaf, call.end(), ")") != len(leaf) - 1:
                    raise Unresolved(f"{declaration.name} builds payloads without OnePayload")
                argument = split_top(leaf[call.end():-1])[0]
                values |= self.identity(argument, message, declaration.name, parameter)
        if not values:
            raise Unresolved(f"{encoder} never returns a payload")
        return sorted(values), declaration

    def identity(self, expr: str, message: str, owner: str, parameter: str | None) -> set[int]:
        """Wire types of ``expr`` written inside ``owner``.

        ``parameter`` names the message inside an encoder; ``None`` means ``owner`` is the
        message (or its base), where members are written bare.
        """
        values: set[int] = set()
        for leaf in branches(expr):
            key = re.fullmatch(r"GameWireKey\.TypeOf\s*\((.*)\)", leaf, re.S)
            operands = split_top(leaf, "|")
            if key:
                values |= self.identity(key.group(1), message, owner, parameter)
            elif len(operands) == 2 and (literal(operands[0]) or 0) & 0xFFFF == 0 and literal(operands[0]) is not None:
                # Selector bits OR-ed onto a type; GameWireKey keeps the low half.
                values |= self.identity(operands[1], message, owner, parameter)
            elif (value := self.constants.get(f"{owner}.{leaf}", resolve_expr(leaf, self.constants))) is not None:
                values.add(value & 0xFFFF)
            else:
                values |= self.member(self.member_name(leaf, parameter), message)
        return values

    @staticmethod
    def member_name(leaf: str, parameter: str | None) -> str:
        if parameter is None:
            match = re.fullmatch(r"(?:this\.)?([A-Za-z_]\w*)", leaf)
        elif leaf == parameter:
            return "MessageType"
        else:
            match = re.fullmatch(rf"{re.escape(parameter)}\.([A-Za-z_]\w*)", leaf)
        if match is None:
            raise Unresolved(f"wire type expression {leaf} is not a constant or message member")
        return match.group(1)

    def member(self, name: str, message: str) -> set[int]:
        declared_re = re.compile(rf"\b(?:ServerMessageType|ushort)\s+{re.escape(name)}\s*(=>|\{{|=|;)")
        for declaration in self.lineage(message):
            if re.search(rf"\b(?:ServerMessageType|ushort)\s+{re.escape(name)}\s*[,)=]", declaration.header):
                raise Unresolved(f"{message}.{name} is chosen by each constructor call")
            for match in declared_re.finditer(declaration.body):
                if enclosing_blocks(declaration.body, match.start()):
                    continue
                if match.group(1) != "=>":
                    raise Unresolved(f"{message}.{name} is stored or abstract, not a fixed expression")
                expr = declaration.body[match.end():scan_until(declaration.body, match.end(), ";")]
                if re.search(rf"(?<![\w.]){re.escape(name)}\b", expr):
                    raise Unresolved(f"{message}.{name} refers to itself")
                return self.identity(expr, message, declaration.name, None)
        raise Unresolved(f"{message}.{name} has no declaration")


# --- outbound registrations --------------------------------------------------------


@dataclass(frozen=True)
class EncoderSite:
    family: str
    message: str
    encoder: str
    source: object
    line: int


ENCODER_SITE_RE = re.compile(r"\.\s*AddGame(?P<family>Cmd|Noti)MessageEncoder\s*<")


def encoder_sites(sources: dict, on_failure: Callable[[object, int, str], None]) -> list[EncoderSite]:
    """Concrete encoder registrations, expanding private generic registration helpers."""
    sites: list[EncoderSite] = []
    for source, text in sources.items():
        for match in ENCODER_SITE_RE.finditer(text):
            family, line = match.group("family").upper(), line_of(text, match.start())
            parsed = generic_arguments(text, match.end())
            if parsed is None or len(parsed[0]) != 2 or not re.match(r"\s*\(\s*\)", text[parsed[1]:]):
                on_failure(source, line, f"unparsed S2C {family} encoder registration")
                continue
            message, encoder = parsed[0]
            helper = enclosing_helper(text, match.start(), message)
            if helper is None:
                sites.append(EncoderSite(family, short_name(message), short_name(encoder), source, line))
                continue
            name, private = helper
            if not private:
                on_failure(source, line, f"S2C {family} registration helper {name}<{message}> is callable from other files")
                continue
            expanded = 0
            for call in re.finditer(rf"\b{name}\s*<", text):
                arguments = generic_arguments(text, call.end())
                if arguments is not None and arguments[0] == [message]:
                    continue
                expanded += 1
                call_line = line_of(text, call.start())
                if arguments is None or len(arguments[0]) != 1:
                    on_failure(source, call_line, f"unparsed call of S2C {family} registration helper {name}")
                    continue
                sites.append(
                    EncoderSite(family, short_name(arguments[0][0]), short_name(encoder), source, call_line)
                )
            if not expanded:
                on_failure(source, line, f"S2C {family} registration helper {name}<{message}> has no calls")
    return sites


def enclosing_helper(text: str, offset: int, message: str) -> tuple[str, bool] | None:
    """The generic method whose type parameter ``message`` is, and whether it is private."""
    if not re.fullmatch(r"\w+", message):
        return None
    declared = list(re.finditer(
        rf"(?P<modifiers>(?:\b(?:public|internal|private|protected|static)\s+)+)[\w.<>]+\s+"
        rf"(?P<name>\w+)\s*<[^>()]*\b{message}\b[^>()]*>\s*\(", text[:offset]))
    if not declared:
        return None
    last = declared[-1]
    opening = scan_until(text, scan_until(text, last.end(), ")") + 1, "{;")
    expression_bodied = "=>" in text[last.end():opening]
    end = opening if text[opening] == ";" or expression_bodied else scan_until(text, opening + 1, "}")
    if not last.start() < offset < end:
        return None
    return last.group("name"), not re.search(r"public|internal|protected", last.group("modifiers"))
