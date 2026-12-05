using System.Diagnostics;
using System.Runtime.InteropServices;

// Commands (one per line on stdin):
//   alloc <MB>        commit and touch <MB> of private memory in 8 MB chunks → "OK <MB>" or "FAIL <MBreached>"
//   free              release everything allocated → "OK"
//   burn <threads> <ms>  spin <threads> threads for <ms> → "OK <cpuMs>" (process CPU time consumed)
//   affinity          → "OK <mask>"
//   mutex <name>      create and hold a named mutex (stands in for Roblox's single-instance lock) → "OK" or "FAIL"
//   exit
var blocks = new List<IntPtr>();
CancellationTokenSource? hotCts = null;
var heldMutexes = new List<Mutex>();
const int ChunkMb = 8;
Console.WriteLine("READY");

string? line;
while ((line = Console.ReadLine()) is not null)
{
    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (parts.Length == 0)
    {
        continue;
    }

    switch (parts[0])
    {
        case "alloc":
        {
            int target = int.Parse(parts[1]);
            int done = 0;
            bool ok = true;
            while (done < target)
            {
                IntPtr p = IntPtr.Zero;
                try
                {
                    p = Marshal.AllocHGlobal(ChunkMb * 1024 * 1024);
                    unsafe
                    {
                        byte* b = (byte*)p;
                        for (int i = 0; i < ChunkMb * 1024 * 1024; i += 4096)
                        {
                            b[i] = 1; // touch every page
                        }
                    }

                    blocks.Add(p);
                    done += ChunkMb;
                }
                catch (OutOfMemoryException)
                {
                    ok = false;
                    break;
                }
            }

            Console.WriteLine(ok ? $"OK {done}" : $"FAIL {done}");
            break;
        }

        case "mutex":
        {
            var mutex = new Mutex(true, parts[1], out bool createdNew);
            heldMutexes.Add(mutex);
            Console.WriteLine(createdNew ? "OK" : "FAIL");
            break;
        }

        case "free":
            foreach (var p in blocks)
            {
                Marshal.FreeHGlobal(p);
            }

            blocks.Clear();
            Console.WriteLine("OK");
            break;

        case "burn":
        {
            int threads = int.Parse(parts[1]);
            int ms = int.Parse(parts[2]);
            var before = Process.GetCurrentProcess().TotalProcessorTime;
            var sw = Stopwatch.StartNew();
            var workers = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
            {
                double x = 0;
                while (sw.ElapsedMilliseconds < ms)
                {
                    x += Math.Sqrt(x + 1);
                }

                GC.KeepAlive(x);
            })).ToList();
            workers.ForEach(t => t.Start());
            workers.ForEach(t => t.Join());
            var after = Process.GetCurrentProcess().TotalProcessorTime;
            Console.WriteLine($"OK {(after - before).TotalMilliseconds:0} {sw.ElapsedMilliseconds}");
            break;
        }

        case "hot":
        {
            // keeps <MB> of memory continuously in use from a background thread (like a running game)
            int mb = int.Parse(parts[1]);
            var hot = Marshal.AllocHGlobal((nint)(mb * 1024L * 1024L));
            hotCts?.Cancel();
            hotCts = new CancellationTokenSource();
            var token = hotCts.Token;
            new Thread(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    unsafe
                    {
                        byte* b = (byte*)hot;
                        for (long i = 0; i < mb * 1024L * 1024L; i += 4096)
                        {
                            b[i]++;
                        }
                    }

                    Thread.Sleep(200);
                }
            }) { IsBackground = true }.Start();
            Console.WriteLine("OK");
            break;
        }

        case "priority":
            Console.WriteLine($"OK {Process.GetCurrentProcess().PriorityClass}");
            break;

        case "affinity":
            Console.WriteLine($"OK {(ulong)Process.GetCurrentProcess().ProcessorAffinity}");
            break;

        case "exit":
            return;
    }
}
