using GameActivity.Services.HardwareMonitoring.Core;
using GameActivity.Services.HardwareMonitoring.Models;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace GameActivity.Services.HardwareMonitoring.Providers
{
	/// <summary>
	/// Reads NVIDIA GPU metrics (usage, temperature, power) directly from the NVIDIA driver
	/// with zero third-party monitoring software required.
	/// Uses native NVML P/Invoke on 64-bit processes and falls back to the official 64-bit
	/// <c>nvidia-smi.exe</c> utility on 32-bit Playnite 10 processes.
	/// </summary>
	public class NvidiaNvmlProvider : BaseHardwareProvider
	{
		private const int NvmlSuccess = 0;
		private const uint NvmlTemperatureGpu = 0;

		private bool _useNativeNvml;
		private IntPtr _nvmlDeviceHandle = IntPtr.Zero;
		private string _nvidiaSmiPath;

		public override string ProviderName => "NvidiaNvml";

		public override ProviderCapabilities Capabilities => new ProviderCapabilities
		{
			SupportedMetrics = MetricType.GpuUsage | MetricType.GpuTemperature | MetricType.GpuPower,
			Priority = 4,
			RequiresExternalApp = false,
			RequiresAdminRights = false
		};

		protected override bool InitializeInternal()
		{
			if (Environment.Is64BitProcess)
			{
				try
				{
					if (nvmlInit_v2() == NvmlSuccess &&
						nvmlDeviceGetHandleByIndex_v2(0, out _nvmlDeviceHandle) == NvmlSuccess &&
						_nvmlDeviceHandle != IntPtr.Zero)
					{
						_useNativeNvml = true;
						logger.Info($"[{ProviderName}] Connected directly via native 64-bit nvml.dll.");
						return true;
					}
				}
				catch (Exception ex)
				{
					logger.Debug($"[{ProviderName}] Native nvml.dll unavailable, falling back to nvidia-smi: {ex.Message}");
				}
			}

			_nvidiaSmiPath = ResolveNvidiaSmiPath();
			if (string.IsNullOrEmpty(_nvidiaSmiPath))
			{
				logger.Warn($"[{ProviderName}] nvidia-smi.exe not found (NVIDIA driver not installed).");
				return false;
			}

			HardwareMetrics probe = PollViaNvidiaSmi();
			if (probe.GpuUsage.HasValue || probe.GpuTemperature.HasValue || probe.GpuPower.HasValue)
			{
				logger.Info($"[{ProviderName}] Initialized via {_nvidiaSmiPath}.");
				return true;
			}

			logger.Warn($"[{ProviderName}] nvidia-smi probe returned no GPU metrics.");
			return false;
		}

		protected override HardwareMetrics GetMetricsInternal()
		{
			if (_useNativeNvml && _nvmlDeviceHandle != IntPtr.Zero)
			{
				return PollViaNativeNvml();
			}

			if (!string.IsNullOrEmpty(_nvidiaSmiPath))
			{
				return PollViaNvidiaSmi();
			}

			return new HardwareMetrics();
		}

		private HardwareMetrics PollViaNativeNvml()
		{
			var metrics = new HardwareMetrics();
			try
			{
				if (nvmlDeviceGetUtilizationRates(_nvmlDeviceHandle, out NvmlUtilization util) == NvmlSuccess &&
					util.Gpu <= 100)
				{
					metrics.GpuUsage = (int)util.Gpu;
				}

				if (nvmlDeviceGetTemperature(_nvmlDeviceHandle, NvmlTemperatureGpu, out uint temp) == NvmlSuccess &&
					temp <= 125)
				{
					metrics.GpuTemperature = (int)temp;
				}

				if (nvmlDeviceGetPowerUsage(_nvmlDeviceHandle, out uint powerMw) == NvmlSuccess &&
					powerMw <= 2000000)
				{
					metrics.GpuPower = (int)Math.Round(powerMw / 1000.0);
				}
			}
			catch (Exception ex)
			{
				logger.Warn(ex, $"[{ProviderName}] Error polling native NVML metrics.");
			}
			return metrics;
		}

		private HardwareMetrics PollViaNvidiaSmi()
		{
			var metrics = new HardwareMetrics();
			try
			{
				var psi = new ProcessStartInfo
				{
					FileName = _nvidiaSmiPath,
					Arguments = "--query-gpu=utilization.gpu,temperature.gpu,power.draw --format=csv,noheader,nounits -i 0",
					UseShellExecute = false,
					RedirectStandardOutput = true,
					RedirectStandardError = true,
					CreateNoWindow = true
				};

				using (var proc = Process.Start(psi))
				{
					if (proc == null)
					{
						return metrics;
					}

					string output = proc.StandardOutput.ReadToEnd();
					if (!proc.WaitForExit(2000))
					{
						try { proc.Kill(); } catch { }
						return metrics;
					}

					if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
					{
						return metrics;
					}

					string firstLine = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
					string[] parts = firstLine.Split(',');
					if (parts.Length >= 3)
					{
						if (TryParseBoundedInt(parts[0], 0, 100, out int gpuUsage))
							metrics.GpuUsage = gpuUsage;
						if (TryParseBoundedInt(parts[1], 0, 125, out int gpuTemp))
							metrics.GpuTemperature = gpuTemp;
						if (TryParseBoundedInt(parts[2], 0, 2000, out int gpuPower))
							metrics.GpuPower = gpuPower;
					}
				}
			}
			catch (Exception ex)
			{
				logger.Warn(ex, $"[{ProviderName}] Error polling nvidia-smi.");
			}
			return metrics;
		}

		private static bool TryParseBoundedInt(string raw, int min, int max, out int value)
		{
			value = 0;
			if (string.IsNullOrWhiteSpace(raw))
			{
				return false;
			}
			string trimmed = raw.Trim();
			if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
				!double.IsNaN(parsed) && !double.IsInfinity(parsed))
			{
				int rounded = (int)Math.Round(parsed);
				if (rounded >= min && rounded <= max)
				{
					value = rounded;
					return true;
				}
			}
			return false;
		}

		private static string ResolveNvidiaSmiPath()
		{
			string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
			string progFiles = Environment.GetEnvironmentVariable("ProgramW6432")
				?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

			string[] candidates =
			{
				Path.Combine(winDir, "Sysnative", "nvidia-smi.exe"),
				Path.Combine(progFiles, "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"),
				Path.Combine(winDir, "System32", "nvidia-smi.exe")
			};

			for (int i = 0; i < candidates.Length; i++)
			{
				if (File.Exists(candidates[i]))
				{
					return candidates[i];
				}
			}

			return null;
		}

		protected override void DisposeInternal()
		{
			if (_useNativeNvml)
			{
				try { nvmlShutdown(); } catch { }
				_useNativeNvml = false;
				_nvmlDeviceHandle = IntPtr.Zero;
			}
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct NvmlUtilization
		{
			public uint Gpu;
			public uint Memory;
		}

		[DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern int nvmlInit_v2();

		[DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern int nvmlShutdown();

		[DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

		[DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

		[DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);

		[DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
		private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint power);
	}
}
