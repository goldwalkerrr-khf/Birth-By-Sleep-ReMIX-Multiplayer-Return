using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>
/// A test that never ends would leave a run without a result for hours. After two minutes (the longest test takes well
/// under one; MIRAGENET_TEST_HANG_SECONDS changes it) this says where the test is and ends the program with exit code 1.
/// </summary>
internal static class HangWatch
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static long _sinceMs = -1;   // when the running test began, -1 between tests

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);

    public static void Begin() { Interlocked.Exchange(ref _sinceMs, Clock.ElapsedMilliseconds); }
    public static void End() { Interlocked.Exchange(ref _sinceMs, -1); }

    public static void Start(Thread tests)
    {
        int seconds;
        if (!int.TryParse(Environment.GetEnvironmentVariable("MIRAGENET_TEST_HANG_SECONDS"), out seconds) || seconds < 1) seconds = 120;
        var watch = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(500);
                long since = Interlocked.Read(ref _sinceMs);
                if (since < 0 || Clock.ElapsedMilliseconds - since < seconds * 1000L) continue;
                Console.WriteLine("FAILED");
                Console.WriteLine("    still running after " + seconds + " s, at:");
                Console.Out.Flush();
                // Reading a stopped thread's stack can block in turn: the program ends in any case.
                new Thread(() => { Thread.Sleep(10000); TerminateProcess(GetCurrentProcess(), 1); }) { IsBackground = true }.Start();
#pragma warning disable 618 // Suspend, Resume and this constructor: obsolete, and the only way to another thread's stack
                tests.Suspend();
                string stack;
                try { stack = new StackTrace(tests, false).ToString(); }
                catch (ThreadStateException) { stack = "(unknown)"; }
                finally { tests.Resume(); }
#pragma warning restore 618
                Console.WriteLine(stack);
                Console.Out.Flush();
                TerminateProcess(GetCurrentProcess(), 1);
            }
        });
        watch.IsBackground = true;
        watch.Name = "HangWatch";
        watch.Start();
    }
}
