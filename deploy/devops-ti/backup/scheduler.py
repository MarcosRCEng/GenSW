import argparse
import fcntl
import json
import os
import re
import subprocess
import sys
import tempfile
from datetime import datetime, time, timedelta
from pathlib import Path
from zoneinfo import ZoneInfo


ZONE = ZoneInfo("America/Sao_Paulo")
DAILY_TIME = time(18, 30)
STATE_FILE = "schedule.json"


def clock_time(value):
    if not re.fullmatch(r"[0-9]{2}:[0-9]{2}", value):
        raise argparse.ArgumentTypeError("use HH:MM")
    try:
        return time.fromisoformat(value)
    except ValueError as exc:
        raise argparse.ArgumentTypeError("invalid local time") from exc


def due_window(now, daily_time):
    planned = datetime.combine(now.date(), daily_time, ZONE)
    return planned if now >= planned else datetime.combine(now.date() - timedelta(days=1), daily_time, ZONE)


def emit(receipt):
    print(json.dumps(receipt, separators=(",", ":")), flush=True)


def load_state(directory):
    try:
        with (directory / STATE_FILE).open() as source:
            return json.load(source)
    except FileNotFoundError:
        return {}


def save_state(directory, state):
    with tempfile.NamedTemporaryFile(dir=directory, delete=False, mode="w") as temporary:
        path = Path(temporary.name)
        try:
            json.dump(state, temporary, separators=(",", ":"))
            temporary.write("\n")
            temporary.flush()
            os.fsync(temporary.fileno())
            path.replace(directory / STATE_FILE)
            descriptor = os.open(directory, os.O_DIRECTORY)
            try:
                os.fsync(descriptor)
            finally:
                os.close(descriptor)
        finally:
            path.unlink(missing_ok=True)


def capture(args, window, lock):
    process = subprocess.run(
        [sys.executable, args.capture_script, "capture", "--config", args.config, "--window", window],
        capture_output=True,
        pass_fds=(lock.fileno(),),
        text=True,
        check=False,
    )
    try:
        result = json.loads(process.stdout)
        if not isinstance(result, dict):
            raise ValueError
    except ValueError:
        result = {}

    if process.returncode:
        # Failure details from subprocesses may contain private paths or connection parameters.
        reason = result.get("reason")
        if isinstance(reason, str) and re.fullmatch(r"[a-z][a-z0-9_]{0,63}", reason):
            return {"status": "failed", "reason": reason, "captureExitCode": process.returncode}
        return {"status": "failed", "reason": "capture_failed", "captureExitCode": process.returncode}

    backup_id = result.get("backupId")
    digest = result.get("ciphertextSha256")
    byte_count = result.get("bytes")
    if (
        result.get("ok") is not True
        or result.get("transportIntegrity") is not True
        or result.get("decryptionVerified") is not True
        or result.get("packageIntegrityVerified") is not True
        or not isinstance(backup_id, str)
        or not re.fullmatch(r"[a-zA-Z0-9_.-]{1,128}", backup_id)
        or not isinstance(digest, str)
        or not re.fullmatch(r"[0-9a-f]{64}", digest)
        or type(byte_count) is not int
        or byte_count <= 0
    ):
        return {"status": "failed", "reason": "unverified_capture_receipt"}
    try:
        captured_at = datetime.fromisoformat(result["capturedAtUtc"])
        verified_at = datetime.fromisoformat(result["verifiedAtUtc"])
        if captured_at.utcoffset() != timedelta(0) or verified_at.utcoffset() != timedelta(0):
            raise ValueError
        if verified_at < captured_at:
            raise ValueError
    except (KeyError, ValueError, TypeError):
        return {"status": "failed", "reason": "invalid_capture_timestamp"}

    return {
        "status": "success",
        "backupId": backup_id,
        "ciphertextSha256": digest,
        "bytes": byte_count,
        "capturedAtUtc": captured_at.isoformat(),
        "verifiedAtUtc": verified_at.isoformat(),
        "transportIntegrity": True,
        "decryptionVerified": True,
        "packageIntegrityVerified": True,
    }


def run(args):
    with (args.state_dir / "schedule.lock").open("a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            return 0

        state = load_state(args.state_dir)
        now = datetime.now(ZONE)
        planned = due_window(now, args.at)
        window = planned.date().isoformat()
        if state.get("lastSuccess", {}).get("window", "") >= window:
            return 0

        attempt = {
            "window": window,
            "scheduledAt": planned.isoformat(),
            "startedAt": now.isoformat(),
            "lateBySeconds": int((now - planned).total_seconds()),
            "status": "running",
        }
        state["lastAttempt"] = attempt
        save_state(args.state_dir, state)
        emit(attempt)

        result = capture(args, window, lock)
        attempt.update(result)
        attempt["finishedAt"] = datetime.now(ZONE).isoformat()
        if attempt["status"] == "success":
            state["lastSuccess"] = attempt
        save_state(args.state_dir, state)
        emit(attempt)
        return 0 if attempt["status"] == "success" else 1


def capture_in_progress(directory):
    try:
        with (directory / "schedule.lock").open("r") as lock:
            try:
                fcntl.flock(lock, fcntl.LOCK_SH | fcntl.LOCK_NB)
            except BlockingIOError:
                return True
    except FileNotFoundError:
        pass
    return False


def status(args):
    planned = due_window(datetime.now(ZONE), args.at)
    window = planned.date().isoformat()
    state = load_state(args.state_dir)
    last_success = state.get("lastSuccess")
    last_attempt = state.get("lastAttempt")
    last_window = last_success.get("window") if last_success else None

    if last_window == window:
        current = "success"
    elif last_window and last_window > window:
        current = "clock_before_last_success"
    elif not last_attempt or last_attempt["window"] != window:
        current = "missing"
    elif last_attempt["status"] == "running":
        current = "running" if capture_in_progress(args.state_dir) else "interrupted"
    else:
        current = last_attempt["status"]
    emit({
        "status": current,
        "scheduledAt": planned.isoformat(),
        "lastSuccess": last_success,
        "lastAttempt": last_attempt,
    })
    return 0 if current == "success" else 1


def main():
    parser = argparse.ArgumentParser(description="GenSW account backup scheduler")
    commands = parser.add_subparsers(required=True)
    for operation in (run, status):
        command = commands.add_parser(operation.__name__)
        command.set_defaults(operation=operation)
        command.add_argument("--state-dir", type=Path, required=True)
        command.add_argument("--at", type=clock_time, default=DAILY_TIME)

    run_command = commands.choices["run"]
    run_command.add_argument("--capture-script", type=Path, required=True)
    run_command.add_argument("--config", type=Path, required=True)

    args = parser.parse_args()
    os.umask(0o077)
    try:
        return args.operation(args)
    except (OSError, ValueError, TypeError, AttributeError, KeyError):
        emit({"status": "failed", "reason": "scheduler_state_or_runtime_error"})
        return 1


if __name__ == "__main__":
    sys.exit(main())
