"""Generate the amd64 GenSW API profile from a pinned Moby allowlist."""

import argparse
import hashlib
import json
from pathlib import Path
from urllib.request import urlopen


REVISION = "4b8214fc4971e06172938a1f1554ccff6647ee80"  # seccomp/v0.3.0
SOURCE = f"https://raw.githubusercontent.com/moby/profiles/{REVISION}/seccomp/default.json"
EXPECTED_SHA256 = "6416b47770785a41ac59073cdc77d9fe98517df2799dc83ef207e622de3053f6"
CLONE_NEWUSER = 0x10000000
SOLVER_CLONE = 0x7C020011  # Five requested namespaces, mount namespace, SIGCHLD.


def constrained_call(name, flags):
    return {
        "names": [name],
        "action": "SCMP_ACT_ALLOW",
        "args": [{"index": 0, "value": flags, "op": "SCMP_CMP_EQ"}],
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--baseline", type=Path, help="Use an already downloaded baseline.")
    args = parser.parse_args()
    if args.baseline:
        payload = args.baseline.read_bytes()
    else:
        with urlopen(SOURCE, timeout=20) as response:
            payload = response.read()
    if hashlib.sha256(payload).hexdigest() != EXPECTED_SHA256:
        raise SystemExit("The pinned Moby seccomp baseline failed checksum verification.")

    profile = json.loads(payload)
    profile["archMap"] = [
        {"architecture": "SCMP_ARCH_X86_64", "subArchitectures": []},
    ]
    profile["syscalls"] += [
        constrained_call("clone", SOLVER_CLONE),
        constrained_call("unshare", CLONE_NEWUSER),
        {"names": ["mount", "pivot_root", "umount2"], "action": "SCMP_ACT_ALLOW"},
    ]
    with args.destination.open("x", encoding="utf-8", newline="\n") as dest:
        json.dump(profile, dest, indent=2)
        dest.write("\n")


if __name__ == "__main__":
    main()
