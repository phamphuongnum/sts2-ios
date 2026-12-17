using System;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Event-driven iOS memory pressure responder driven by MainLoop.NotificationOsMemoryWarning (2009).
/// Replaces the removed PortGcPacer (no NoGCRegion, no blocking Gen2 stalls).
/// </summary>
internal static class PortMemoryPressure
{
	private const double DebounceMs = 5000.0;
	private static double _lastWarningMs = -1e9;

	public static void OnMemoryWarning()
	{
		double now = Time.GetTicksMsec();
		if (now - _lastWarningMs < DebounceMs)
		{
			return;
		}
		_lastWarningMs = now;

		try
		{
			long managedMb = GC.GetTotalMemory(forceFullCollection: false) / (1024L * 1024L);
			Log.Warn($"[PortMemoryPressure] iOS memory warning received (managed~{managedMb} MB); triggering non-blocking optimized GC");
			GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
		}
		catch (Exception ex)
		{
			Log.Warn("[PortMemoryPressure] Cleanup failed: " + ex.Message);
		}
	}
}
