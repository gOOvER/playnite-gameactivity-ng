using GameActivity.Services.HardwareMonitoring.Core;
using GameActivity.Services.HardwareMonitoring.Models;
using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace GameActivity.Services.HardwareMonitoring.Providers
{
    /// <summary>
    /// Reads anti-cheat-safe hardware telemetry and ETW FPS metrics (including 1% / 0.1% Lows)
    /// from the NiteMetrics companion app via zero-copy Shared Memory (<c>NiteMetricsSharedMemory_v1</c>).
    /// </summary>
    public class NiteMetricsProvider : BaseHardwareProvider
    {
        private const string SharedMemoryName = "NiteMetricsSharedMemory_v1";
        private const uint ExpectedMagic = 0x4E4D5452; // 'NMTR'
        private const uint ExpectedVersion = 1;
        private static readonly TimeSpan StaleThreshold = TimeSpan.FromSeconds(10);

        [Flags]
        private enum TelemetryFlags : uint
        {
            None = 0,
            HasFps = 1 << 0,
            HasFpsLows = 1 << 1,
            HasCpuUsage = 1 << 2,
            HasCpuTemp = 1 << 3,
            HasCpuPower = 1 << 4,
            HasGpuUsage = 1 << 5,
            HasGpuTemp = 1 << 6,
            HasGpuPower = 1 << 7,
            HasRamUsage = 1 << 8,
            IsEtwActive = 1 << 9,
            IsDriverActive = 1 << 10
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct SnapshotHeaderAndValues
        {
            public uint Magic;
            public uint Version;
            public uint Sequence;
            public uint Flags;
            public long TimestampUtcTicks;
            public uint TrackedProcessId;

            public float Fps;
            public float Fps1PercentLow;
            public float Fps0Point1PercentLow;
            public float FrameTimeMs;

            public float CpuUsage;
            public float CpuTemperature;
            public float CpuPower;

            public float GpuUsage;
            public float GpuTemperature;
            public float GpuPower;

            public float RamUsage;
            public float RamUsedGb;
            public float RamTotalGb;
        }

        public override string ProviderName => "NiteMetrics";

        public override ProviderCapabilities Capabilities => new ProviderCapabilities
        {
            SupportedMetrics =
                MetricType.FPS |
                MetricType.Framerate1PercentLow |
                MetricType.Framerate0Point1PercentLow |
                MetricType.CpuUsage |
                MetricType.CpuTemperature |
                MetricType.CpuPower |
                MetricType.GpuUsage |
                MetricType.GpuTemperature |
                MetricType.GpuPower |
                MetricType.RamUsage,
            Priority = 10,
            RequiresExternalApp = true,
            RequiresAdminRights = false
        };

        protected override bool InitializeInternal()
        {
            if (TryReadSnapshot(out var snapshot) && IsFresh(snapshot))
            {
                logger.Info("[NiteMetrics] Connected to NiteMetricsSharedMemory_v1.");
                return true;
            }

            logger.Warn("[NiteMetrics] NiteMetricsSharedMemory_v1 is not available or stale. Start NiteMetrics to enable telemetry.");
            return false;
        }

        protected override HardwareMetrics GetMetricsInternal()
        {
            var metrics = new HardwareMetrics();
            if (!TryReadSnapshot(out var snap) || !IsFresh(snap))
            {
                return metrics;
            }

            TelemetryFlags flags = (TelemetryFlags)snap.Flags;

            if ((flags & TelemetryFlags.HasFps) != 0 && IsValid(snap.Fps) && snap.Fps > 0)
            {
                metrics.FPS = (int)Math.Round(snap.Fps);
                metrics.Source.FPS = ProviderName;
            }

            if ((flags & TelemetryFlags.HasFpsLows) != 0)
            {
                if (IsValid(snap.Fps1PercentLow) && snap.Fps1PercentLow > 0)
                {
                    metrics.FPS1PercentLow = (int)Math.Round(snap.Fps1PercentLow);
                    metrics.Source.FPS1PercentLow = ProviderName;
                }

                if (IsValid(snap.Fps0Point1PercentLow) && snap.Fps0Point1PercentLow > 0)
                {
                    metrics.FPS0Point1PercentLow = (int)Math.Round(snap.Fps0Point1PercentLow);
                    metrics.Source.FPS0Point1PercentLow = ProviderName;
                }
            }

            if ((flags & TelemetryFlags.HasCpuUsage) != 0 && IsValid(snap.CpuUsage))
            {
                metrics.CpuUsage = (int)Math.Round(snap.CpuUsage);
                metrics.Source.CpuUsage = ProviderName;
            }

            if ((flags & TelemetryFlags.HasCpuTemp) != 0 && IsValid(snap.CpuTemperature))
            {
                metrics.CpuTemperature = (int)Math.Round(snap.CpuTemperature);
                metrics.Source.CpuTemperature = ProviderName;
            }

            if ((flags & TelemetryFlags.HasCpuPower) != 0 && IsValid(snap.CpuPower))
            {
                metrics.CpuPower = (int)Math.Round(snap.CpuPower);
                metrics.Source.CpuPower = ProviderName;
            }

            if ((flags & TelemetryFlags.HasGpuUsage) != 0 && IsValid(snap.GpuUsage))
            {
                metrics.GpuUsage = (int)Math.Round(snap.GpuUsage);
                metrics.Source.GpuUsage = ProviderName;
            }

            if ((flags & TelemetryFlags.HasGpuTemp) != 0 && IsValid(snap.GpuTemperature))
            {
                metrics.GpuTemperature = (int)Math.Round(snap.GpuTemperature);
                metrics.Source.GpuTemperature = ProviderName;
            }

            if ((flags & TelemetryFlags.HasGpuPower) != 0 && IsValid(snap.GpuPower))
            {
                metrics.GpuPower = (int)Math.Round(snap.GpuPower);
                metrics.Source.GpuPower = ProviderName;
            }

            if ((flags & TelemetryFlags.HasRamUsage) != 0 && IsValid(snap.RamUsage))
            {
                metrics.RamUsage = (int)Math.Round(snap.RamUsage);
                metrics.Source.RamUsage = ProviderName;
            }

            return metrics;
        }

        private static bool TryReadSnapshot(out SnapshotHeaderAndValues snapshot)
        {
            snapshot = default(SnapshotHeaderAndValues);
            try
            {
                int size = Marshal.SizeOf(typeof(SnapshotHeaderAndValues));
                using (MemoryMappedFile mmf = MemoryMappedFile.OpenExisting(SharedMemoryName, MemoryMappedFileRights.Read))
                using (MemoryMappedViewAccessor accessor = mmf.CreateViewAccessor(0, size, MemoryMappedFileAccess.Read))
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        uint seq1 = accessor.ReadUInt32(8);
                        if ((seq1 & 1) != 0)
                        {
                            continue;
                        }

                        Thread.MemoryBarrier();
                        accessor.Read(0, out SnapshotHeaderAndValues candidate);
                        Thread.MemoryBarrier();

                        uint seq2 = accessor.ReadUInt32(8);
                        if (seq1 == seq2 &&
                            candidate.Magic == ExpectedMagic &&
                            candidate.Version == ExpectedVersion)
                        {
                            snapshot = candidate;
                            return true;
                        }
                    }
                }
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch
            {
                return false;
            }

            return false;
        }

        private static bool IsFresh(SnapshotHeaderAndValues snapshot)
        {
            if (snapshot.TimestampUtcTicks <= 0)
            {
                return false;
            }

            DateTime ts = new DateTime(snapshot.TimestampUtcTicks, DateTimeKind.Utc);
            return (DateTime.UtcNow - ts) <= StaleThreshold;
        }

        private static bool IsValid(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
