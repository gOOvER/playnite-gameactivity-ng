using GameActivity.Services.HardwareMonitoring.Core;
using GameActivity.Services.HardwareMonitoring.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Xml;

namespace GameActivity.Services.HardwareMonitoring.Providers
{
	/// <summary>
	/// Reads hardware sensors from AIDA64 Extreme via its <c>AIDA64_SensorValues</c>
	/// shared memory XML buffer (Preferences -&gt; Hardware Monitoring -&gt; External Applications -&gt; Enable shared memory).
	/// </summary>
	public class Aida64Provider : BaseHardwareProvider
	{
		private const string SharedMemoryName = "AIDA64_SensorValues";
		private const int MaxReadBytes = 262144; // 256 KB safety cap

		public override string ProviderName => "Aida64";

		public override ProviderCapabilities Capabilities => new ProviderCapabilities
		{
			SupportedMetrics = MetricType.FPS |
							   MetricType.CpuUsage | MetricType.CpuTemperature | MetricType.CpuPower |
							   MetricType.GpuUsage | MetricType.GpuTemperature | MetricType.GpuPower |
							   MetricType.RamUsage,
			Priority = 4,
			RequiresExternalApp = true,
			RequiresAdminRights = false
		};

		protected override bool InitializeInternal()
		{
			try
			{
				Dictionary<string, double> sensors = ReadSensors();
				if (sensors != null && sensors.Count > 0)
				{
					logger.Info($"[{ProviderName}] Connected to AIDA64 shared memory ({sensors.Count} sensors).");
					return true;
				}
				return false;
			}
			catch (Exception ex)
			{
				logger.Warn($"[{ProviderName}] AIDA64 shared memory not available: {ex.Message}");
				return false;
			}
		}

		protected override HardwareMetrics GetMetricsInternal()
		{
			var metrics = new HardwareMetrics();
			try
			{
				Dictionary<string, double> sensors = ReadSensors();
				if (sensors == null || sensors.Count == 0)
				{
					return metrics;
				}

				metrics.FPS = PickBoundedInt(sensors, 0, 2000, "SRTSSFPS", "SFRAPS", "SFPS");
				metrics.CpuUsage = PickBoundedInt(sensors, 0, 100, "SCPUUTI");
				metrics.CpuTemperature = PickBoundedInt(sensors, 0, 125, "TCPUPKG", "TCPU", "TCPUDIO", "TCC-1-1");
				metrics.CpuPower = PickBoundedInt(sensors, 0, 1000, "PCPUPKG", "PCPU");
				metrics.GpuUsage = PickBoundedInt(sensors, 0, 100, "SGPU1UTI", "SGPUUTI");
				metrics.GpuTemperature = PickBoundedInt(sensors, 0, 125, "TGPU1DIO", "TGPU1", "TGPU", "TGPU1HOT");
				metrics.GpuPower = PickBoundedInt(sensors, 0, 2000, "PGPU1TDP", "PGPU1", "PGPU");
				metrics.RamUsage = PickBoundedInt(sensors, 0, 100, "SMEMUTI");
			}
			catch (Exception ex)
			{
				logger.Warn(ex, $"[{ProviderName}] Error reading AIDA64 shared memory.");
			}
			return metrics;
		}

		private static int? PickBoundedInt(Dictionary<string, double> sensors, int min, int max, params string[] ids)
		{
			for (int i = 0; i < ids.Length; i++)
			{
				if (sensors.TryGetValue(ids[i], out double val) && !double.IsNaN(val) && !double.IsInfinity(val))
				{
					int rounded = (int)Math.Round(val);
					if (rounded >= min && rounded <= max)
					{
						return rounded;
					}
				}
			}
			return null;
		}

		private static Dictionary<string, double> ReadSensors()
		{
			try
			{
				using (MemoryMappedFile mmf = MemoryMappedFile.OpenExisting(SharedMemoryName, MemoryMappedFileRights.Read))
				using (MemoryMappedViewStream stream = mmf.CreateViewStream(0, 0, MemoryMappedFileAccess.Read))
				{
					int toRead = (int)Math.Min(stream.Length, MaxReadBytes);
					if (toRead <= 0)
					{
						return null;
					}

					byte[] buffer = new byte[toRead];
					int read = stream.Read(buffer, 0, toRead);
					if (read <= 0)
					{
						return null;
					}

					int nullIdx = Array.IndexOf(buffer, (byte)0, 0, read);
					int len = nullIdx >= 0 ? nullIdx : read;
					if (len == 0)
					{
						return null;
					}

					string fragment = Encoding.UTF8.GetString(buffer, 0, len).Trim();
					if (string.IsNullOrEmpty(fragment))
					{
						return null;
					}

					return ParseAidaXml(fragment);
				}
			}
			catch (FileNotFoundException)
			{
				return null;
			}
		}

		private static Dictionary<string, double> ParseAidaXml(string fragment)
		{
			var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
			string wrapped = "<aida64>" + fragment + "</aida64>";

			var settings = new XmlReaderSettings
			{
				DtdProcessing = DtdProcessing.Prohibit,
				XmlResolver = null,
				IgnoreWhitespace = true,
				IgnoreComments = true
			};

			using (var sr = new StringReader(wrapped))
			using (var reader = XmlReader.Create(sr, settings))
			{
				string currentId = null;
				string currentValue = null;

				while (reader.Read())
				{
					if (reader.NodeType == XmlNodeType.Element)
					{
						if (reader.Depth == 1)
						{
							currentId = null;
							currentValue = null;
						}
						else if (reader.Depth == 2)
						{
							if (string.Equals(reader.Name, "id", StringComparison.OrdinalIgnoreCase))
							{
								currentId = reader.ReadElementContentAsString()?.Trim();
							}
							else if (string.Equals(reader.Name, "value", StringComparison.OrdinalIgnoreCase))
							{
								currentValue = reader.ReadElementContentAsString()?.Trim();
							}
						}
					}
					else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 1)
					{
						if (!string.IsNullOrEmpty(currentId) && !string.IsNullOrEmpty(currentValue))
						{
							string normalized = currentValue.Replace(',', '.');
							if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
							{
								result[currentId] = parsed;
							}
						}
						currentId = null;
						currentValue = null;
					}
				}
			}

			return result;
		}
	}
}
