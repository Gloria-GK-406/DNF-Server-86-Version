"""只读复核 A21 制作通知、图纸 UI 和 70 制作参照。地址检查使用 VA。"""
from pathlib import Path
from struct import unpack_from
import argparse
import hashlib
import re

import pefile
from capstone import Cs, CS_ARCH_X86, CS_MODE_32
from elftools.elf.elffile import ELFFile

parser = argparse.ArgumentParser()
parser.add_argument("root", type=Path, nargs="?", default=Path("E:/Project/DNF"))
parser.add_argument("--listing", action="store_true", help="展开所核对的业务指令")
args = parser.parse_args()
cs = Cs(CS_ARCH_X86, CS_MODE_32)


def checked(relative, expected):
    path = args.root / relative
    if hashlib.sha256(path.read_bytes()).hexdigest() != expected.lower():
        raise ValueError(f"材料版本不符 {path}")
    return path


def strings(resource, digest):
    data = checked(f"Document/dstr_res_{resource}_plain.bin", digest).read_bytes()
    return {int(k): v.decode("utf8") for k, v in re.findall(rb"(?m)^(\d+)>([^\r\n]*)", data)}


def read_code(data, base, ranges):
    rows = {}
    for first, stop in ranges:
        for va, _, op, operands in cs.disasm_lite(data[first-base:stop-base], first):
            rows[va] = (op + " " + operands).strip()
            if args.listing:
                print(f"{va:08X} {rows[va]}")
    return rows


def verify(rows, expected):
    for va, prefix in expected.items():
        if not rows.get(va, "").startswith(prefix):
            raise ValueError(f"{va:08X} 预期 {prefix}, 得到 {rows.get(va)}")


zh = strings("66", "C25F87A323F4E16A5579DDD4933C2EAA418942EAEBE5D9607C4B57C12B1CB19F")
ja = strings("68", "096468298DEA19B7BDEAAEE15BD428743426E741062ED216B48F8670C51D8E15")
image = checked("ClientEvidence/binaries/DNF.unpacked-b1-full-0dc93d72.exe",
                "0DC93D729ADEDFF53788F86A5DC9EA53B59933C5513BE93E089F5FF8BCD04CA0")
pe = pefile.PE(str(image), fast_load=True)
base = pe.OPTIONAL_HEADER.ImageBase
data = pe.get_memory_mapped_image()
a = read_code(data, base, [
    (0x2397740, 0x23977B4), (0x23978D0, 0x2397A87), (0x2397A90, 0x2397AC1),
    (0x1852030, 0x185203B), (0x104B5B0, 0x104B5FD), (0x1872CC0, 0x1872CDB),
    (0x1863030, 0x18630E6), (0x166D2C0, 0x166D389), (0x166D3D0, 0x166D3DF),
    (0x2427958, 0x24279A8), (0x2431BF6, 0x2431C2D), (0x29A7478, 0x29A74EF),
])
verify(a, {
    0x2397A97: "push 0x15f", 0x2397AAF: "push 0x160",
    0x239775E: "call 0x1852030", 0x104B5F2: "mov dword ptr [edi + 0xc], 0",
    0x239778A: "cmp al, 0xb", 0x23977A1: "call 0x1872cc0", 0x23977AD: "jl 0x2397770",
    0x2397919: "cmp al, 0xd", 0x239791D: "cmp al, 0x16", 0x2397943: "jge 0x2397a78",
    0x2397949: "push 0xad44", 0x239795B: "push 0xad43", 0x2397973: "cmp al, 0xb",
    0x239798D: "call 0x166d2c0", 0x23979A7: "call 0x1863030", 0x23979C4: "call 0x1872cc0",
    0x23979F0: "push 0xad41", 0x2397A36: "call 0x1863030", 0x2397A42: "push 0xad42",
    0x1872CD5: "add dword ptr [eax], ecx", 0x18630C2: "cmp ebx, dword ptr [esi]",
    0x18630C6: "cmp edi, dword ptr [esi + 4]", 0x18630D8: "mov eax, 1",
    0x166D2D2: "jmp dword ptr [ecx*4 + 0x166d38c]", 0x29A74DB: "mov dword ptr [edi + 0x8f8], eax",
    0x242797F: "call 0x166d2c0", 0x2427988: "push 0xad19", 0x2431C0D: "push 0xad19",
})
for start, end in [(0x2397740, 0x23977B4), (0x23978D0, 0x2397A87)]:
    reads = [op for va, op in a.items() if start <= va < end and op.startswith("call 0x27c5")]
    if reads != ["call 0x27c5230", "call 0x27c5230", "call 0x27c52a0"]:
        raise ValueError(reads)
    print(f"A21 RVA {start-base:08X}", reads)

# 仅枚举 .text 内直接 call 的候选，不覆盖虚调用、内联和其他代码段。
section = next(s for s in pe.sections if s.Name.rstrip(b"\0") == b".text")
lo = section.VirtualAddress
hi = lo + section.Misc_VirtualSize
calls = [base+i for m in re.finditer(b"\xe8", data[lo:hi-4])
         if (i := lo + m.start()) + base + 5 + unpack_from("<i", data, i+1)[0] == 0x1863030]
print("A21 GetLevel direct call VA", [hex(x) for x in calls])

server = checked("Research/1995chen-dnf/build/dnf_data/home/template/init/df_game_r",
                 "DD0AE672B1DCE3FF9C6C403BEAEC71B3EF666B14DEB567D4CAB0DA99D8711F9E")
with server.open("rb") as f:
    elf = ELFFile(f)
    text, ro = (elf.get_section_by_name(k) for k in (".text", ".rodata"))
    code, code_base = text.data(), text["sh_addr"]
    literals, ro_base = ro.data(), ro["sh_addr"]
targets = {0x8545C0C: "GetSkillLevel", 0x8545CF4: "GetItemMakingSkillLevel",
           0x8545FDA: "GetNeedLevel", 0x85453E0: "GainItemMakingSkillPoint"}
for match in re.finditer(b"\xe8", code):
    i = match.start()
    if i + 5 <= len(code):
        dest = code_base + i + 5 + unpack_from("<i", code, i+1)[0]
        if dest in targets:
            print(f"70 VA {code_base+i:08X} -> {targets[dest]}")
r = read_code(code, code_base, [
    (0x89B8E29, 0x89B92DE), (0x850E2B3, 0x850E2D7), (0x8545FCC, 0x8545FE8),
    (0x890F652, 0x890F860), (0x85453E0, 0x85456B1), (0x854571C, 0x85459E8),
    (0x8545A62, 0x8545AE5), (0x86715D2, 0x86719B5), (0x8672D0C, 0x8672F6D),
    (0x8A86EB6, 0x8A86ED9), (0x850DAA3, 0x850DAC8), (0x89BA83C, 0x89BAB41),
    (0x86B1BB6, 0x86B1BCD), (0x86B1C5E, 0x86B1C7C),
])
verify(r, {
    0x890F677: "mov dword ptr [edx + 0x24]", 0x890F69D: "mov dword ptr [edx + 0x28]",
    0x890F6DE: "mov dword ptr [edx + 0x2c]", 0x854544B: "div ecx", 0x8545470: "jl",
    0x8545472: "mov dword ptr [ebp - 0x14], 0xd", 0x8545597: "mov dword ptr [ebp - 0x14], 0x16",
    0x8545629: "sub ecx, eax", 0x85459B2: "mov word ptr [eax + ebx*2 + 6], dx",
    0x854563B: "mov dword ptr [esp + 8], 0x15f", 0x8545A75: "mov dword ptr [esp + 8], 0x15e",
    0x8671797: "cmp eax, 5", 0x86717AE: "cmp eax, 0xb", 0x8A86ECD: "mov dword ptr [ebp - 0xc], 0xb",
    0x86717FA: "call 0x8545cf4", 0x86718B7: "movzx eax, byte ptr [eax + 0x199]",
    0x89BAB35: "cmp eax, 2", 0x89BAB3E: "mov byte ptr [eax + 0x25], dl",
    0x890F7C6: "imul eax, eax, 0x3e8", 0x890F7CC: "add eax, 0x3e7",
    0x890F852: "imul eax, eax, 0x3e8", 0x890F858: "add eax, 0x3e7",
    0x86718CE: "mov dword ptr [esp], 0x2710", 0x86718EF: "setb al",
    0x8671922: "mov edx, 0x10624dd3", 0x867196D: "mov edx, 0x10624dd3",
    0x86719B0: "call 0x80f0ffc", 0x8672F68: "call 0x85453e0",
})


def literal(va):
    offset = int(r[va].split(", ")[1], 16) - ro_base
    return literals[offset:literals.index(0, offset)].decode("ascii")


if literal(0x8A86EB6) != "[title name]":
    raise ValueError("70 称号类型不符")
branches = unpack_from("<11I", data, 0x166D38C-base)
for index, (branch, load) in enumerate(zip(branches, [
        0x89B8E29, 0x89B8E92, 0x89B8EFB, 0x89B8F64, 0x89B8FCD, 0x89B9036,
        0x89B909F, 0x89B9108, 0x89B9171, 0x89B91DA, 0x89B9240], strict=True)):
    resource = int(a[branch].split(", ")[1], 16)
    if int(r[load+0x3B].split(", ")[1], 0) != index or resource != 44302+index:
        raise ValueError(index)
    print(index, literal(load), hex(branch-base), resource, zh[resource], ja[resource])
for key in (44313, 44347, 44353, 44354, 44355, 44356):
    print(key, zh[key], ja[key])
print("只读指令和资源校验通过")
