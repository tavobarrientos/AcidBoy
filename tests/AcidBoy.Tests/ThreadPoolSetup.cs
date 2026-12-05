using System.Runtime.CompilerServices;

namespace AcidBoy.Tests;

internal static class ThreadPoolSetup
{
    /// <summary>
    /// The link tests block thread-pool threads on reads and waits while test classes run in parallel. On a 2-core CI
    /// runner the pool starts with 2 threads and adds more only slowly, so timers and continuations stall for seconds
    /// and timing-sensitive tests fail. Starting with more threads, like a bigger machine, keeps them on time.
    /// </summary>
    [ModuleInitializer]
    internal static void Initialize()
    {
        ThreadPool.GetMinThreads(out int worker, out int io);
        ThreadPool.SetMinThreads(Math.Max(worker, 16), Math.Max(io, 16));
    }
}
