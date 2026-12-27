"""The resident memory of another process (Windows: its working set), on Linux, macOS and Windows, without any package."""
from __future__ import annotations

import ctypes
import os
import platform
import threading
import time

_SYSTEM = platform.system()

if _SYSTEM == "Linux":
    _PAGE = os.sysconf("SC_PAGE_SIZE")

    def resident(pid: int) -> int | None:
        """In bytes; None if the process has ended."""
        try:
            with open(f"/proc/{pid}/statm", "rb") as f:
                return int(f.read().split()[1]) * _PAGE or None
        except (OSError, IndexError):
            return None

elif _SYSTEM == "Darwin":
    class _Usage(ctypes.Structure):  # rusage_info_v2 of <libproc.h>
        _fields_ = [("uuid", ctypes.c_uint8 * 16)] + [(n, ctypes.c_uint64) for n in (
            "user_time", "system_time", "pkg_idle_wkups", "interrupt_wkups", "pageins", "wired_size", "resident_size", "phys_footprint",
            "proc_start_abstime", "proc_exit_abstime", "child_user_time", "child_system_time", "child_pkg_idle_wkups", "child_interrupt_wkups",
            "child_pageins", "child_elapsed_abstime", "diskio_bytesread", "diskio_byteswritten")]
    _libproc = ctypes.CDLL("/usr/lib/libproc.dylib")

    def resident(pid: int) -> int | None:
        usage = _Usage()
        return usage.resident_size or None if _libproc.proc_pid_rusage(pid, 2, ctypes.byref(usage)) == 0 else None

else:
    from ctypes import wintypes

    class _Counters(ctypes.Structure):  # PROCESS_MEMORY_COUNTERS
        _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD)] + [(n, ctypes.c_size_t) for n in (
            "PeakWorkingSetSize", "WorkingSetSize", "a", "b", "c", "d", "PagefileUsage", "PeakPagefileUsage")]
    _k32 = ctypes.WinDLL("kernel32")
    _k32.OpenProcess.restype = wintypes.HANDLE
    _k32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    _k32.CloseHandle.argtypes = [wintypes.HANDLE]
    _k32.K32GetProcessMemoryInfo.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD]

    def resident(pid: int) -> int | None:
        handle = _k32.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not handle:
            return None
        try:
            counters = _Counters()
            counters.cb = ctypes.sizeof(counters)
            return counters.WorkingSetSize or None if _k32.K32GetProcessMemoryInfo(handle, ctypes.byref(counters), counters.cb) else None
        finally:
            _k32.CloseHandle(handle)


class Sampler:
    """Reads it every few milliseconds until the process ends: samples has (seconds since the start, bytes)."""

    def __init__(self, interval: float = 0.01):
        self.interval = interval
        self.samples: list[tuple[float, int]] = []

    def start(self, pid: int) -> None:
        begin = time.perf_counter()

        def loop():
            # A process that has just been started may have no memory yet, which looks like one that has ended.
            while (now := resident(pid)) is not None or not self.samples and time.perf_counter() - begin < 2:
                if now is not None:
                    self.samples.append((time.perf_counter() - begin, now))
                time.sleep(self.interval)
        threading.Thread(target=loop, daemon=True).start()
