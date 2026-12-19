using CommonPluginsShared;
using GameActivity;
using GameActivity.Models;
using GameActivity.Services.HardwareMonitoring.Core;
using GameActivity.Services.HardwareMonitoring.Models;
using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GameActivity.Services.HardwareMonitoring.Providers
{
	public class LibreHardwareProvider : BaseHardwareProvider
	{
		private static readonly Dictionary<string, SensorPath[]> _sensorPaths = InitializeSensorPaths();

		public override string ProviderName => "LibreHardware";

		public override ProviderCapabilities Capabilities => new ProviderCapabilities
		{
			SupportedMetrics = MetricType.CpuUsage | MetricType.CpuTemperature | MetricType.CpuPower |
							 MetricType.GpuUsage | MetricType.GpuTemperature | MetricType.GpuPower |
							 MetricType.RamUsage,
			Priority = 5,
			RequiresExternalApp = true,
			RequiresAdminRights = false
		};

		public LibreHardwareProvider()
		{
		}

		private static bool TryGetLibreHardwareRemoteEndPoint(GameActivitySettings settings, out string remoteIp)
		{
			remoteIp = null;
			if (settings == null)
			{
				return false;
			}
			if (settings.WithRemoteServerWeb && !string.IsNullOrEmpty(settings.IpRemoteServerWeb))
			{
				remoteIp = settings.IpRemoteServerWeb.Trim();
				return true;
			}
			return false;
		}

		protected override bool InitializeInternal()
		{
			string remoteIp;
			if (TryGetLibreHardwareRemoteEndPoint(LivePluginSettings, out remoteIp))
			{
				try
				{
					var testData = GetRemoteData(remoteIp);
					if (testData != null)
					{
						logger.Info(string.Format("[{0}] Using remote web server: {1}", ProviderName, remoteIp));
						return true;
					}
				}
				catch (Exception ex)
				{
					logger.Warn(ex, string.Format("[{0}] Remote server at {1} is not accessible", ProviderName, remoteIp));
					return false;
				}
				return false;
			}

			logger.Warn(string.Format("[{0}] No remote web server IP configured.", ProviderName));
			return false;
		}

		protected override HardwareMetrics GetMetricsInternal()
		{
			string remoteIp;
			if (TryGetLibreHardwareRemoteEndPoint(LivePluginSettings, out remoteIp))
			{
				return GetRemoteMetrics(remoteIp);
			}

			return new HardwareMetrics();
		}

		private LibreHardwareData GetRemoteData(string remoteIp)
		{
			try
			{
				string url = string.Format("http://{0}/data.json", remoteIp);
				string webData = Web.DownloadStringData(url).GetAwaiter().GetResult();
				if (string.IsNullOrWhiteSpace(webData))
				{
					return null;
				}
				Serialization.TryFromJson(webData, out LibreHardwareData data);
				return data;
			}
			catch (Exception ex)
			{
				logger.Warn(ex, string.Format("[{0}] Failed to download data from {1}", ProviderName, remoteIp));
				return null;
			}
		}

		private static Dictionary<string, SensorPath[]> InitializeSensorPaths()
		{
			return new Dictionary<string, SensorPath[]>
			{
				{
					"CpuPower", new[]
					{
						new SensorPath { CategoryPath = new[] { "Powers" }, SensorName = "CPU Package", Unit = "W" },
						new SensorPath { CategoryPath = new[] { "Powers" }, SensorName = "Package", Unit = "W" }
					}
				},
				{
					"CpuUsage", new[]
					{
						new SensorPath { CategoryPath = new[] { "Load" }, SensorName = "CPU Total", Unit = "%" }
					}
				},
				{
					"CpuTemperature", new[]
					{
						new SensorPath { CategoryPath = new[] { "Temperatures" }, SensorName = "CPU Package", Unit = "°C", AlternateUnit = "°F" },
						new SensorPath { CategoryPath = new[] { "Temperatures" }, SensorName = "Core (Tctl/Tdie)", Unit = "°C", AlternateUnit = "°F" }
					}
				},
				{
					"RamUsage", new[]
					{
						new SensorPath { CategoryPath = new[] { "Load" }, SensorName = "Memory", Unit = "%" }
					}
				},
				{
					"GpuPower", new[]
					{
						// Dedicated GPUs first (priority) — verified against LibreHardwareMonitorLib/Hardware/Gpu/*.cs
						new SensorPath { HardwareIdContains = "/gpu-nvidia/", ExcludeTextPatterns = new[] { "Intel", "UHD", "Graphics" }, CategoryPath = new[] { "Powers" }, SensorName = "GPU Package", Unit = "W" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", ExcludeTextPatterns = new[] { "Radeon(TM)", "Graphics", "Vega" }, CategoryPath = new[] { "Powers" }, SensorName = "GPU Package", Unit = "W" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", ExcludeTextPatterns = new[] { "Radeon(TM)", "Graphics", "Vega" }, CategoryPath = new[] { "Powers" }, SensorName = "GPU PPT", Unit = "W" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", ExcludeTextPatterns = new[] { "Radeon(TM)", "Graphics", "Vega" }, CategoryPath = new[] { "Powers" }, SensorName = "GPU Core", Unit = "W" },
						new SensorPath { HardwareIdContains = "/gpu-intel/", CategoryPath = new[] { "Powers" }, SensorName = "GPU Package", Unit = "W" },
						new SensorPath { HardwareIdContains = "/gpu-intel/", CategoryPath = new[] { "Powers" }, SensorName = "GPU Total", Unit = "W" },
						// Integrated / fallback GPUs
						new SensorPath { HardwareIdContains = "/gpu-nvidia/", CategoryPath = new[] { "Powers" }, SensorName = "GPU Package", Unit = "W" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", CategoryPath = new[] { "Powers" }, SensorName = "GPU Package", Unit = "W" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", CategoryPath = new[] { "Powers" }, SensorName = "GPU PPT", Unit = "W" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", CategoryPath = new[] { "Powers" }, SensorName = "GPU Core", Unit = "W" },
						new SensorPath { HardwareIdContains = "/gpu-intel-integrated/", CategoryPath = new[] { "Powers" }, SensorName = "GPU Power", Unit = "W" }
					}
				},
				{
					"GpuUsage", new[]
					{
						new SensorPath { HardwareIdContains = "/gpu-nvidia/", ExcludeTextPatterns = new[] { "Intel", "UHD", "Graphics" }, CategoryPath = new[] { "Load" }, SensorName = "GPU Core", Unit = "%" },
						new SensorPath { HardwareIdContains = "/gpu-nvidia/", ExcludeTextPatterns = new[] { "Intel", "UHD", "Graphics" }, CategoryPath = new[] { "Load" }, SensorName = "D3D 3D", Unit = "%" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", ExcludeTextPatterns = new[] { "Radeon(TM)", "Graphics", "Vega" }, CategoryPath = new[] { "Load" }, SensorName = "GPU Core", Unit = "%" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", ExcludeTextPatterns = new[] { "Radeon(TM)", "Graphics", "Vega" }, CategoryPath = new[] { "Load" }, SensorName = "D3D 3D", Unit = "%" },
						new SensorPath { HardwareIdContains = "/gpu-intel/", CategoryPath = new[] { "Load" }, SensorName = "GPU Core", Unit = "%" },
						new SensorPath { HardwareIdContains = "/gpu-intel/", CategoryPath = new[] { "Load" }, SensorName = "D3D 3D", Unit = "%" },
						new SensorPath { HardwareIdContains = "/gpu-nvidia/", CategoryPath = new[] { "Load" }, SensorName = "GPU Core", Unit = "%" },
						new SensorPath { HardwareIdContains = "/gpu-nvidia/", CategoryPath = new[] { "Load" }, SensorName = "D3D 3D", Unit = "%" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", CategoryPath = new[] { "Load" }, SensorName = "GPU Core", Unit = "%" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", CategoryPath = new[] { "Load" }, SensorName = "D3D 3D", Unit = "%" },
						new SensorPath { HardwareIdContains = "/gpu-intel-integrated/", CategoryPath = new[] { "Load" }, SensorName = "D3D 3D", Unit = "%" }
					}
				},
				{
					"GpuTemperature", new[]
					{
						new SensorPath { HardwareIdContains = "/gpu-nvidia/", ExcludeTextPatterns = new[] { "Intel", "UHD", "Graphics" }, CategoryPath = new[] { "Temperatures" }, SensorName = "GPU Core", Unit = "°C", AlternateUnit = "°F" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", ExcludeTextPatterns = new[] { "Radeon(TM)", "Graphics", "Vega" }, CategoryPath = new[] { "Temperatures" }, SensorName = "GPU Core", Unit = "°C", AlternateUnit = "°F" },
						new SensorPath { HardwareIdContains = "/gpu-intel/", CategoryPath = new[] { "Temperatures" }, SensorName = "GPU Core", Unit = "°C", AlternateUnit = "°F" },
						new SensorPath { HardwareIdContains = "/gpu-nvidia/", CategoryPath = new[] { "Temperatures" }, SensorName = "GPU Core", Unit = "°C", AlternateUnit = "°F" },
						new SensorPath { HardwareIdContains = "/gpu-amd/", CategoryPath = new[] { "Temperatures" }, SensorName = "GPU Core", Unit = "°C", AlternateUnit = "°F" },
						new SensorPath { HardwareIdContains = "/gpu-intel-integrated/", CategoryPath = new[] { "Temperatures" }, SensorName = "GPU Core", Unit = "°C", AlternateUnit = "°F" }
					}
				}
			};
		}

		private HardwareMetrics GetRemoteMetrics(string remoteIp)
		{
			var metrics = new HardwareMetrics();
			var data = GetRemoteData(remoteIp);

			if (data?.Children == null || data.Children.Count == 0)
			{
				return metrics;
			}

			var rootNode = data.Children[0];
			if (rootNode?.Children == null)
			{
				return metrics;
			}

			metrics.CpuPower = FindMetricValue(rootNode, "CpuPower");
			metrics.CpuUsage = FindMetricValue(rootNode, "CpuUsage");
			metrics.CpuTemperature = FindMetricValue(rootNode, "CpuTemperature");
			metrics.RamUsage = FindMetricValue(rootNode, "RamUsage");
			metrics.GpuPower = FindMetricValue(rootNode, "GpuPower");
			metrics.GpuUsage = FindMetricValue(rootNode, "GpuUsage");
			metrics.GpuTemperature = FindMetricValue(rootNode, "GpuTemperature");

			return metrics;
		}

		private int? FindMetricValue(Child rootNode, string metricKey)
		{
			if (!_sensorPaths.ContainsKey(metricKey))
			{
				return null;
			}

			foreach (var sensorPath in _sensorPaths[metricKey])
			{
				var value = FindSensorValue(rootNode, sensorPath);
				if (value.HasValue)
				{
					return value;
				}
			}

			return null;
		}

		private int? FindSensorValue(Child rootNode, SensorPath path)
		{
			var hardwareNodes = rootNode.Children;

			if (!string.IsNullOrEmpty(path.HardwareIdContains))
			{
				hardwareNodes = hardwareNodes.Where(n => n.HardwareId != null && n.HardwareId.Contains(path.HardwareIdContains)).ToList();
			}

			// Exclude integrated GPUs if pattern specified
			if (path.ExcludeTextPatterns != null && path.ExcludeTextPatterns.Length > 0)
			{
				hardwareNodes = hardwareNodes.Where(n =>
				{
					if (string.IsNullOrEmpty(n.Text))
					{
						return true;
					}

					foreach (var pattern in path.ExcludeTextPatterns)
					{
						if (n.Text.Contains(pattern))
						{
							return false;
						}
					}
					return true;
				}).ToList();
			}

			foreach (var hardwareNode in hardwareNodes)
			{
				if (hardwareNode.Children == null)
				{
					continue;
				}

				var currentNode = hardwareNode.Children.AsEnumerable();

				foreach (var category in path.CategoryPath)
				{
					var categoryNode = currentNode.FirstOrDefault(n => n.Text == category);
					if (categoryNode?.Children == null)
					{
						break;
					}
					currentNode = categoryNode.Children;
				}

				var sensorNode = currentNode.FirstOrDefault(n => n.Text == path.SensorName);
				if (sensorNode != null && !string.IsNullOrEmpty(sensorNode.Value))
				{
					var units = string.IsNullOrEmpty(path.AlternateUnit)
						? new[] { path.Unit }
						: new[] { path.Unit, path.AlternateUnit };

					return ParseValue(sensorNode.Value, units);
				}
			}

			return null;
		}

		private int? ParseValue(string value, params string[] suffixes)
		{
			if (string.IsNullOrEmpty(value))
			{
				return null;
			}

			bool isFahrenheit = value.IndexOf("°F", StringComparison.OrdinalIgnoreCase) >= 0;
			string decSep = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
			string cleaned = value
				.Replace(".", decSep)
				.Replace(",", decSep)
				.Trim();

			foreach (var suffix in suffixes)
			{
				cleaned = cleaned.Replace(suffix, string.Empty).Trim();
			}

			if (double.TryParse(cleaned, out double result))
			{
				if (isFahrenheit)
				{
					result = (result - 32.0) * 5.0 / 9.0;
				}
				return (int)Math.Round(result, 0);
			}

			return null;
		}

		private class SensorPath
		{
			public string HardwareIdContains { get; set; }
			public string[] ExcludeTextPatterns { get; set; }
			public string[] CategoryPath { get; set; }
			public string SensorName { get; set; }
			public string Unit { get; set; }
			public string AlternateUnit { get; set; }
		}
	}
}