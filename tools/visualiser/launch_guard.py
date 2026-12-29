"""Serialise FM27 QA launches across private homes and checkout copies on macOS."""
import fcntl
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys

LOCK = Path("/private/tmp/fm27-moneyball-qa.lock")
MIN_FREE = 8 * 1024**3


class UnsafeLaunch(Exception):
    pass


def acquire():
    # The inode stays in place. The kernel releases the lock on the last close.
    fd = os.open(LOCK, os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
    try:
        info = os.fstat(fd)
        if not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid() or info.st_nlink != 1:
            raise UnsafeLaunch("untrusted lock file")
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise UnsafeLaunch("another QA client is starting or running") from None
        return fd
    except BaseException:
        os.close(fd)
        raise


def check_clients(processes):
    if not processes.strip():
        raise UnsafeLaunch("process list unavailable")
    for line in processes.splitlines():
        pid, executable = line.strip().split(None, 1)
        if (Path(executable).name in {"Football Manager 27", "fm", "FM27"}
                or "/FMSkydive" in executable or "/FMAuto44.app/" in executable):
            raise UnsafeLaunch(f"FM27 is already running (PID {pid})")


def check_resources(pressure, free):
    if pressure != "1":
        raise UnsafeLaunch("memory pressure is not green")
    if free <= MIN_FREE:
        raise UnsafeLaunch("8 GiB or less free on the test volume")


def check():
    processes = subprocess.check_output(
        ["/bin/ps", "-axww", "-o", "pid=,comm="], text=True, timeout=5
    )
    check_clients(processes)
    pressure = subprocess.check_output(
        ["/usr/sbin/sysctl", "-n", "kern.memorystatus_vm_pressure_level"],
        text=True, timeout=5,
    )
    check_resources(pressure.strip(), shutil.disk_usage(LOCK.parent).free)


def main(args):
    if not args:
        raise UnsafeLaunch("expected --check, --recheck or a QA launcher")
    if args[0] == "--recheck":
        fd = int(os.environ["FM27_QA_LOCK_FD"])
        if not os.path.samestat(os.fstat(fd), LOCK.lstat()):
            raise UnsafeLaunch("launch lock was lost")
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        check()
        return

    fd = acquire()
    try:
        check()
        if args[0] == "--check":
            print("No FM27 process. Memory pressure green. More than 8 GiB free.")
            return
        # Keep the same PID and lock through bash, sandbox-exec and game startup.
        os.set_inheritable(fd, True)
        os.environ["FM27_QA_LOCK_FD"] = str(fd)
        os.environ["FM27_QA_LAUNCH_PID"] = str(os.getpid())
        os.execv("/bin/bash", ["/bin/bash", *args])
    finally:
        os.close(fd)


if __name__ == "__main__":
    try:
        main(sys.argv[1:])
    except (UnsafeLaunch, OSError, subprocess.SubprocessError, ValueError, KeyError) as error:
        sys.exit(f"FM27 QA launch blocked. {error}")
