"""measure_one.py OUTPUT COMMAND...: runs a command and prints its time and memory as JSON. Linux and macOS.

A process of its own, because Linux counts the memory of the program that starts another one for that one, too: a peak could never be below that of
compare.py. This one stays small, so it imports little; start it with "python3 -I -S".
"""
import os
import sys
import time

out = os.open(sys.argv[1], os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o644)
null = os.open(os.devnull, os.O_RDONLY)
command = sys.argv[2:]
begin = time.perf_counter()
pid = os.posix_spawn(command[0], command, os.environ, file_actions=[(os.POSIX_SPAWN_DUP2, null, 0), (os.POSIX_SPAWN_DUP2, out, 1), (os.POSIX_SPAWN_DUP2, out, 2)])
_, status, used = os.wait4(pid, 0)
wall = time.perf_counter() - begin
peak = used.ru_maxrss * (1 if sys.platform == "darwin" else 1024)
print('{"exit":%d,"wall":%.6f,"user":%.6f,"sys":%.6f,"cpu":%.6f,"rss":%d,"faults":%d}' % (
    os.waitstatus_to_exitcode(status), wall, used.ru_utime, used.ru_stime, used.ru_utime + used.ru_stime, peak, used.ru_minflt))
