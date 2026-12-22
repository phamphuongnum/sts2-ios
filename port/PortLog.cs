using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace MegaCrit.Sts2.Core.Helpers;

public static class PortLog
{
	private const long MaxLogBytes = 256 * 1024;
	private const string LogFileName = "port_log.txt";
	private const string PrevLogFileName = "port_log.prev.txt";

	private static readonly object _sync = new();
	private static bool _initialized;
	private static bool _hooksInstalled;
	private static string? _logPath;

	public static void Init()
	{
		if (!PortPlatform.IsIos)
		{
			return;
		}
		lock (_sync)
		{
			if (_initialized)
			{
				return;
			}
			_initialized = true;
			try
			{
				string dir = OS.GetUserDataDir();
				if (string.IsNullOrEmpty(dir))
				{
					return;
				}
				_logPath = Path.Combine(dir, LogFileName);
				string prevPath = Path.Combine(dir, PrevLogFileName);

				if (File.Exists(_logPath))
				{
					var info = new FileInfo(_logPath);
					if (info.Length > MaxLogBytes)
					{
						File.Move(_logPath, prevPath, overwrite: true);
					}
				}

				string header = string.Format(
					CultureInfo.InvariantCulture,
					"\n=== STS2 iOS Session start utc={0:O} os={1} ===\n",
					DateTime.UtcNow,
					OS.GetName()
				);
				File.AppendAllText(_logPath, header);
			}
			catch
			{
				_logPath = null;
			}

			if (!_hooksInstalled)
			{
				_hooksInstalled = true;
				try
				{
					AppDomain.CurrentDomain.UnhandledException += (_, e) =>
					{
						Error("AppDomain", $"UnhandledException isTerminating={e.IsTerminating}", e.ExceptionObject as Exception);
					};
					TaskScheduler.UnobservedTaskException += (_, e) =>
					{
						Error("TaskScheduler", "UnobservedTaskException", e.Exception);
					};
				}
				catch { }
			}
		}
	}

	public static void Info(string tag, string message)
	{
		WriteLine("INFO", tag, message);
	}

	public static void Warn(string tag, string message)
	{
		WriteLine("WARN", tag, message);
		try { Log.Warn($"[{tag}] {message}"); } catch { }
	}

	public static void Error(string tag, string message, Exception? ex = null)
	{
		string full = ex == null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}";
		WriteLine("ERROR", tag, full);
		try { GD.PrintErr($"[{tag}] {full}"); } catch { }
	}

	private static void WriteLine(string level, string tag, string message)
	{
		if (!PortPlatform.IsIos)
		{
			return;
		}
		if (!_initialized)
		{
			Init();
		}
		lock (_sync)
		{
			if (string.IsNullOrEmpty(_logPath))
			{
				return;
			}
			try
			{
				string line = string.Format(
					CultureInfo.InvariantCulture,
					"[{0:HH:mm:ss.fff}] [{1}] [{2}] {3}\n",
					DateTime.UtcNow,
					level,
					tag,
					message
				);
				File.AppendAllText(_logPath, line);
			}
			catch { }
		}
	}
}
