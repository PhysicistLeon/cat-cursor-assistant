using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace CatCursor.Assistant
{
    /// <summary>Pauses requests while the managed local model competes with CPU or GPU load.</summary>
    sealed class LoadGate
    {
        public const double Limit = 70;
        static readonly TimeSpan QuietPeriod = TimeSpan.FromMinutes(1);
        static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(1);

        [StructLayout(LayoutKind.Sequential)]
        struct SystemTime { public uint Low, High; public ulong Value => ((ulong)High << 32) | Low; }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetSystemTimes(out SystemTime idle, out SystemTime kernel, out SystemTime user);

        readonly Dictionary<string, PerformanceCounter> gpuCounters = new Dictionary<string, PerformanceCounter>();
        bool local, blocked, measured, haveCpu;
        DateTime? quietSince, lastPoll, nextGpuTry;
        ulong prevIdle, prevKernel, prevUser;

        public bool IsBlocked => local && blocked;
        public bool AllowsRequest => !local || (measured && !blocked);
        public double? LastCpu { get; private set; }
        public double? LastGpu { get; private set; }

        internal void Enable(bool useLocal)
        {
            if (useLocal == local) return;
            local = useLocal; blocked = false; measured = false; haveCpu = false;
            quietSince = null; lastPoll = null;
        }

        public void Update(bool useLocal, DateTime now)
        {
            Enable(useLocal);
            if (!local) return;
            if (lastPoll.HasValue && now - lastPoll.Value < PollEvery) return;
            lastPoll = now;
            double? cpu = ReadCpu();
            double? gpu = ReadGpu(now);
            Observe(now, cpu, gpu);
        }

        // Separate from hardware sampling so the pause/resume timing is easy to verify.
        internal void Observe(DateTime now, double? cpu, double? gpu)
        {
            if (!local) return;
            if (cpu.HasValue) { LastCpu = cpu; measured = true; }
            if (gpu.HasValue) LastGpu = gpu;
            bool high = (cpu.HasValue && cpu.Value > Limit) || (gpu.HasValue && gpu.Value > Limit);
            if (high)
            {
                blocked = true; quietSince = null;
            }
            else if (blocked && (cpu.HasValue || gpu.HasValue))
            {
                if (!quietSince.HasValue) quietSince = now;
                if (now - quietSince.Value >= QuietPeriod) { blocked = false; quietSince = null; }
            }
        }

        double? ReadCpu()
        {
            if (!GetSystemTimes(out SystemTime idle, out SystemTime kernel, out SystemTime user)) return null;
            if (!haveCpu)
            {
                haveCpu = true; prevIdle = idle.Value; prevKernel = kernel.Value; prevUser = user.Value;
                return null;
            }
            ulong di = idle.Value - prevIdle, dk = kernel.Value - prevKernel, du = user.Value - prevUser;
            prevIdle = idle.Value; prevKernel = kernel.Value; prevUser = user.Value;
            ulong total = dk + du;
            if (total == 0) return null;
            double busy = total > di ? 100.0 * (total - di) / total : 0;
            return Math.Max(0, Math.Min(100, busy));
        }

        double? ReadGpu(DateTime now)
        {
            if (nextGpuTry.HasValue && now < nextGpuTry.Value) return null;
            try
            {
                string[] names = new PerformanceCounterCategory("GPU Engine").GetInstanceNames();
                var present = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
                foreach (string name in names)
                {
                    if (gpuCounters.ContainsKey(name)) continue;
                    try
                    {
                        var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true);
                        counter.NextValue();
                        gpuCounters[name] = counter;
                    }
                    catch (Exception) { /* An engine can disappear while the list is read. */ }
                }
                foreach (string stale in gpuCounters.Keys.Where(k => !present.Contains(k)).ToArray())
                {
                    gpuCounters[stale].Dispose(); gpuCounters.Remove(stale);
                }
                double total = 0;
                foreach (var pair in gpuCounters.ToArray())
                {
                    try { total += pair.Value.NextValue(); }
                    catch (Exception) { pair.Value.Dispose(); gpuCounters.Remove(pair.Key); }
                }
                return Math.Max(0, Math.Min(100, total));
            }
            catch (Exception)
            {
                nextGpuTry = now.AddSeconds(30); // No GPU counters (for example a VM): fall back to CPU only.
                return null;
            }
        }
    }
}
