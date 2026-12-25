// The compiler with a second thread that watches its heap; scripts/live_heap.py sets these variables:
//   HP_CURVE=file HP_STEP=MB   live heap after a forced full collection, each time another HP_STEP MB have been allocated
//   HP_STOP=MB HP_READY=file   at that many allocated MB: collect, write the process id to the file, and stop (SIGSTOP)
using System; using System.IO; using System.Runtime.InteropServices; using System.Threading;
namespace HeapProbe;
public static class ProbeMain
{
    [DllImport("libc")] static extern int kill(int pid, int sig);
    static volatile bool done;
    public static int Main(string[] args)
    {
        string? curve = Environment.GetEnvironmentVariable("HP_CURVE"), ready = Environment.GetEnvironmentVariable("HP_READY");
        long step = long.Parse(Environment.GetEnvironmentVariable("HP_STEP") ?? "25") << 20, stop = long.Parse(Environment.GetEnvironmentVariable("HP_STOP") ?? "0") << 20;
        long next = curve != null ? step : stop;
        var sb = new System.Text.StringBuilder(); long max = 0, maxAt = 0;
        long Live(){ GC.Collect(2, GCCollectionMode.Forced, true, true); var i = GC.GetGCMemoryInfo(GCKind.FullBlocking); return i.HeapSizeBytes - i.FragmentedBytes; }
        var t = new Thread(() => {
            while (!done) {
                long a = GC.GetTotalAllocatedBytes(false);
                if (next > 0 && a >= next) {
                    long live = Live(); a = GC.GetTotalAllocatedBytes(false);
                    if (curve != null) { sb.Append($"{a>>20} {live/1048576.0:F1}\n"); if (live > max) { max = live; maxAt = a; } next = a + step; }
                    else { File.WriteAllText(ready!, $"{Environment.ProcessId} {live}"); kill(Environment.ProcessId, OperatingSystem.IsMacOS() ? 17 : 19 /* SIGSTOP */); return; }
                }
                Thread.Sleep(1);
            }
        }) { IsBackground = true, Priority = ThreadPriority.Highest };
        if (next > 0) t.Start();
        int rc = TsSharp.Cli.Program.Main(args);
        done = true;
        if (curve != null) { t.Join(); File.WriteAllText(curve, $"# max {max/1048576.0:F1} MB at {maxAt>>20} MB allocated, total {GC.GetTotalAllocatedBytes(true)>>20}\n" + sb); }
        return rc;
    }
}
