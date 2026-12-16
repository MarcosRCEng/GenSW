#!/usr/bin/env python3
"""Pull a verified GenSW account backup over one Windows-initiated SSH session."""

import argparse
from contextlib import contextmanager
import ctypes
from datetime import datetime
import json
import os
from pathlib import Path
import re
import shutil
import signal
import stat
import subprocess
import sys
import threading
from uuid import uuid4

import backup


REMOTE_COMMAND = "gensw-backup-pull-v1"
FRAME_LIMIT = 4096
SESSION_TIMEOUT = 3 * 60 * 60

ACL_CHECK = r"""
$ErrorActionPreference = 'Stop'
$sid = [System.Security.Principal.SecurityIdentifier]
$caller = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$allowed = @($caller, 'S-1-5-18')
$path = $env:GENSW_BACKUP_ACL_PATH
if ([System.IO.Directory]::Exists($path)) {
    $acl = [System.IO.Directory]::GetAccessControl($path)
} else {
    $acl = [System.IO.File]::GetAccessControl($path)
}
foreach ($entry in $acl.GetAccessRules($true, $true, $sid)) {
    if ($entry.AccessControlType -eq 'Allow' -and $entry.IdentityReference.Value -notin $allowed) { exit 1 }
}
# S4U can assign the Administrators group as default owner even for a
# limited task. Change only the owner of objects created by this operation.
if ($env:GENSW_BACKUP_NEW_OBJECT -eq '1' -and $acl.GetOwner($sid).Value -eq 'S-1-5-32-544') {
    $acl.SetOwner([System.Security.Principal.WindowsIdentity]::GetCurrent().User)
    if ([System.IO.Directory]::Exists($path)) {
        [System.IO.Directory]::SetAccessControl($path, $acl)
    } else {
        [System.IO.File]::SetAccessControl($path, $acl)
    }
}
if ($acl.GetOwner($sid).Value -notin $allowed) { exit 1 }
exit 0
"""


def send_frame(stream, value):
    frame = json.dumps(value, separators=(",", ":")).encode("utf-8")
    backup.require(len(frame) < FRAME_LIMIT, "backup_frame_too_large")
    stream.write(frame + b"\n")
    stream.flush()


def read_frame(stream):
    data = stream.readline(FRAME_LIMIT)
    backup.require(data.endswith(b"\n") and len(data) < FRAME_LIMIT, "invalid_backup_frame")
    result = json.loads(data)
    backup.require(isinstance(result, dict), "invalid_backup_frame")
    return result


def read_source_frame(stream):
    result = read_frame(stream)
    if result.get("kind") == "failed":
        reason = result.get("reason")
        if isinstance(reason, str) and re.fullmatch(r"[a-z][a-z0-9_]{1,79}", reason):
            raise backup.Rejected(f"source_{reason}")
        raise backup.Rejected("backup_source_failed")
    return result


def serve(config_file):
    from scheduler import DAILY_TIME, ZONE, due_window

    backup.require(os.environ.get("SSH_ORIGINAL_COMMAND") == REMOTE_COMMAND, "invalid_pull_command")
    os.umask(0o077)
    signal.signal(signal.SIGTERM, backup.terminated)
    signal.signal(signal.SIGHUP, backup.terminated)
    inbound, outbound = sys.stdin.buffer, sys.stdout.buffer

    def deliver(config, operation, backup_id, *, payload=None, info=None):
        send_frame(outbound, {"kind": operation, "backupId": backup_id, **(info or {})})
        if payload:
            shutil.copyfileobj(payload, outbound, length=1024**2)
            outbound.flush()
        return backup.validate_destination_receipt(config, backup_id, read_frame(inbound), info)

    window = due_window(datetime.now(ZONE), DAILY_TIME).date().isoformat()
    result = backup.capture(argparse.Namespace(config=config_file, window=window), deliver=deliver)
    send_frame(outbound, {"kind": "complete", "receipt": result})


def windows_path(value, *, directory=False, private=False, newly_created=False):
    path = Path(value)
    backup.require(path.is_absolute() and path.resolve(strict=True) == path
                   and not {".gensw", "wwwroot"}.intersection(part.lower() for part in path.parts),
                   "unsafe_windows_path")
    info = path.lstat()
    backup.require((stat.S_ISDIR if directory else stat.S_ISREG)(info.st_mode)
                   and not info.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT,
                   "unsafe_windows_path_type")
    if private:
        shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
        backup.command([str(shell), "-NoProfile", "-NonInteractive", "-Command", ACL_CHECK],
                       "unsafe_windows_backup_acl", timeout=15,
                       env={**os.environ, "GENSW_BACKUP_ACL_PATH": str(path),
                            "GENSW_BACKUP_NEW_OBJECT": "1" if newly_created else "0"})
        if newly_created:
            return windows_path(path, directory=directory, private=True)
    return path


@contextmanager
def windows_lock(root, name=".pull-578.lock"):
    import msvcrt

    lock = root / name
    try:
        lock.touch(exist_ok=False)
    except FileExistsError:
        windows_path(lock, private=True)
    else:
        windows_path(lock, private=True, newly_created=True)
    with lock.open("a+b") as stream:
        if stream.tell() == 0:
            stream.write(b"\0")
            stream.flush()
        stream.seek(0)
        try:
            msvcrt.locking(stream.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError:
            raise backup.Rejected("backup_already_running") from None
        yield


def publish_windows(incoming, folder):
    for name in ("bundle.age", "receipt.json"):
        windows_path(incoming / name, private=True, newly_created=True)
    move = ctypes.WinDLL("kernel32", use_last_error=True).MoveFileExW
    move.argtypes = [ctypes.c_wchar_p, ctypes.c_wchar_p, ctypes.c_ulong]
    move.restype = ctypes.c_int
    # Write through, with no replacement of a verified set.
    if not move(str(incoming), str(folder), 8):
        raise backup.Rejected("windows_backup_publish_failed")


@contextmanager
def temporary_windows_directory(*, prefix, dir):
    # The private root supplies the same inheritable ACL for temporary and committed files.
    child = dir / f"{prefix}{uuid4().hex}"
    child.mkdir()
    try:
        yield windows_path(child, directory=True, private=True, newly_created=True)
    finally:
        if child.exists():
            shutil.rmtree(child)


def receive_session(inbound, outbound, config, root, scratch, identity, age):
    first = read_source_frame(inbound)
    backup.require(first.get("kind") == "lookup", "unexpected_backup_frame")
    backup_id = backup.valid(backup.IDENTIFIER, first.get("backupId"), "invalid_backup_id")
    receipt = backup.lookup(root, config, backup_id, windows_path)
    send_frame(outbound, receipt)

    message = read_source_frame(inbound)
    if message.get("kind") == "receive":
        backup.require(message.get("backupId") == backup_id, "backup_window_changed")
        receipt = backup.receive_payload(
            root, scratch, identity, receipt, message.get("sha256"), message.get("bytes"),
            inbound, expect_eof=False, path_check=windows_path, age=str(age), publish=publish_windows,
            temporary=temporary_windows_directory)
        send_frame(outbound, receipt)
        message = read_source_frame(inbound)

    backup.require(message.get("kind") == "complete" and receipt.get("found") is True,
                   "unconfirmed_backup_transfer")
    remote = backup.validate_destination_receipt(config, backup_id, message.get("receipt"),
                                                {"sha256": receipt["ciphertextSha256"], "bytes": receipt["bytes"]})
    backup.require(all(remote.get(key) == value for key, value in receipt.items()), "backup_receipt_changed")
    return receipt


def pull(config, root):
    scratch = windows_path(config["scratchRoot"], directory=True, private=True)
    identity = windows_path(config["identityFile"], private=True)
    age = windows_path(config["ageExecutable"])
    backup.disjoint(root, scratch, identity)
    ssh = backup.configured_command(config["sourceCommand"])
    windows_path(ssh[0])
    backup.require(Path(ssh[0]).name.lower() == "ssh.exe", "invalid_windows_ssh_command")
    ssh_options = ["-T", "-oBatchMode=yes", "-oStrictHostKeyChecking=yes", "-oConnectTimeout=15"]
    with windows_lock(root), subprocess.Popen(
        [ssh[0], *ssh_options, *ssh[1:], REMOTE_COMMAND],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
    ) as peer:
        timer = threading.Timer(SESSION_TIMEOUT, peer.kill)
        timer.daemon = True
        timer.start()
        try:
            receipt = receive_session(peer.stdout, peer.stdin, config, root, scratch, identity, age)
            peer.stdin.close()
            backup.require(peer.wait(timeout=30) == 0, "backup_source_failed")
            return receipt
        finally:
            timer.cancel()
            if peer.poll() is None:
                peer.kill()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=["serve", "pull", "status"])
    parser.add_argument("--config", required=True)
    parser.add_argument("--backup-id")
    args = parser.parse_args()
    try:
        if args.operation == "serve":
            serve(args.config)
            return 0
        backup.require(os.name == "nt", "windows_receiver_required")
        config = backup.settings(args.config, windows_path)
        root = windows_path(config["setRoot"], directory=True, private=True)
        if args.operation == "pull":
            receipt = pull(config, root)
        else:
            backup_id = backup.valid(backup.IDENTIFIER, args.backup_id, "invalid_backup_id")
            receipt = backup.lookup(root, config, backup_id, windows_path)
        print(json.dumps(receipt, sort_keys=True))
        return 0 if receipt["found"] else 2
    except (backup.Rejected, KeyError, ValueError, TypeError, OSError, subprocess.SubprocessError) as error:
        reason = str(error) if isinstance(error, backup.Rejected) else "backup_pull_failed"
        if args.operation == "serve":
            try:
                send_frame(sys.stdout.buffer, {"kind": "failed", "reason": reason})
            except OSError:
                pass
        else:
            print(json.dumps({"ok": False, "reason": reason}))
        return 1


if __name__ == "__main__":
    sys.exit(main())
