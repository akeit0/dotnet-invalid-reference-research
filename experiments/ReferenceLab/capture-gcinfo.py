"""Decode only ReferenceLab's two local lifetime probes. Run after a Release build."""
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile


def analyze(tool, dump, commands):
    args = [tool, "analyze", dump]
    for command in [*commands, "exit"]:
        args.extend(["-c", command])
    output = subprocess.check_output(args, text=True)
    return "\n".join(line.rstrip() for line in output.splitlines()
                     if not line.startswith("Loading core dump:"))


def capture(tool, tiered, folder):
    dump = folder / "lab.dmp"
    asm = folder / "local.asm"
    dll = Path(__file__).resolve().parent / "bin/Release/net10.0/ReferenceLab.dll"
    env = dict(os.environ, DOTNET_TieredCompilation=tiered, DOTNET_TC_QuickJit="1",
               DOTNET_JitDisasm="Program:Local*", DOTNET_JitStdOutFile=str(asm))
    with subprocess.Popen(["dotnet", dll, "--pause"], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, text=True, env=env) as lab:
        try:
            for line in lab.stdout:
                if line.startswith(("local ", ".NET ", "PASS", "FAIL")):
                    print(line.rstrip())
                if line.strip() == f"Ready pid={lab.pid}":
                    break
            else:
                raise RuntimeError("ReferenceLab did not reach the capture point")
            subprocess.run([tool, "collect", "-p", str(lab.pid), "--type", "Heap", "-o", dump],
                           check=True, stdout=subprocess.DEVNULL)
        finally:
            lab.communicate("\n")
        if lab.returncode:
            raise RuntimeError("ReferenceLab failed")

    names = analyze(tool, dump, ["name2ee ReferenceLab.dll Program." + name
                                 for name in ("LocalLastUse", "LocalKeepAlive")])
    addresses = re.findall(r"JITTED Code Address:\s*([0-9a-fA-F]+)", names)
    if len(addresses) != 2:
        raise RuntimeError(names)
    info = analyze(tool, dump, ["gcinfo " + address for address in addresses])
    if info.count("Pointer table:") != 2:
        raise RuntimeError(info)
    print(names, info, sep="\n")
    print("\n".join(line.rstrip() for line in asm.read_text().rstrip().splitlines()))


if __name__ == "__main__":
    if len(sys.argv) != 2 or sys.argv[1] not in ("0", "1"):
        sys.exit("Usage: python3 capture-gcinfo.py 0|1")
    with tempfile.TemporaryDirectory() as tmp:
        capture(os.environ.get("DOTNET_DUMP", "dotnet-dump"), sys.argv[1], Path(tmp))
