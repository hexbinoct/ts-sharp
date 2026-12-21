"""Report last boot time and recent hibernate/resume events (Windows), to decide whether benchmark numbers
can be trusted. On this machine, hibernation degrades performance until a fresh reboot."""
import subprocess
import sys

PS = r"""
$os = Get-CimInstance Win32_OperatingSystem
"LastBoot: " + $os.LastBootUpTime.ToString('s')
$ev = Get-WinEvent -FilterHashtable @{LogName='System'; ProviderName='Microsoft-Windows-Power-Troubleshooter'; Id=1} -MaxEvents 5 -ErrorAction SilentlyContinue
foreach ($e in $ev) { "Resumed: " + $e.TimeCreated.ToString('s') }
"""


def main() -> int:
    out = subprocess.run(["powershell", "-NoProfile", "-Command", PS], capture_output=True, text=True)
    print(out.stdout.strip())
    lines = out.stdout.splitlines()
    boot = next((l.split(": ", 1)[1] for l in lines if l.startswith("LastBoot")), None)
    resumes = [l.split(": ", 1)[1] for l in lines if l.startswith("Resumed")]
    if boot and any(r > boot for r in resumes):
        print("WARNING: system has resumed from sleep/hibernate since last boot; reboot before benchmarking.")
        return 2
    print("OK: no resume since last boot.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
