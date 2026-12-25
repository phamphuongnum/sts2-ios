using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Event-driven iOS memory pressure responder driven by MainLoop.NotificationOsMemoryWarning (2009),
/// startup/runtime available-memory telemetry via os_proc_available_memory(), and safe
/// ReturnToMainMenu/GoToTimeline teardown helper.
/// Replaces the removed PortGcPacer (no NoGCRegion, no blocking Gen2 stalls).
/// </summary>
internal static class PortMemoryPressure
{
	private const double DebounceMs = 5000.0;
	private static double _lastWarningMs = -1e9;
	private static unsafe delegate* unmanaged<int> _availMemFn;
	private static bool _memFnResolved;

	public static unsafe int GetAvailableMemoryMb()
	{
		if (!PortPlatform.IsIos)
		{
			return -1;
		}
		if (!_memFnResolved)
		{
			_memFnResolved = true;
			try
			{
				if (NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "sts2_ios_available_memory_mb", out nint ptr))
				{
					_availMemFn = (delegate* unmanaged<int>)ptr;
				}
			}
			catch
			{
				_availMemFn = null;
			}
		}
		if (_availMemFn == null)
		{
			return -1;
		}
		try
		{
			return _availMemFn();
		}
		catch
		{
			return -1;
		}
	}

	public static void LogStartupMemory()
	{
		try
		{
			int availMb = GetAvailableMemoryMb();
			long managedMb = GC.GetTotalMemory(forceFullCollection: false) / (1024L * 1024L);
			string msg = $"Startup memory: available={availMb} MB, managed~{managedMb} MB";
			PortLog.Info("MEM", msg);
			Log.Info("[PortMemoryPressure] " + msg);
		}
		catch (Exception ex)
		{
			Log.Warn("[PortMemoryPressure] LogStartupMemory failed: " + ex.Message);
		}
	}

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
			int availMb = GetAvailableMemoryMb();
			long managedMb = GC.GetTotalMemory(forceFullCollection: false) / (1024L * 1024L);
			string msg = $"iOS memory warning received (available={availMb} MB, managed~{managedMb} MB); triggering non-blocking optimized GC";
			PortLog.Warn("MEM", msg);
			Log.Warn("[PortMemoryPressure] " + msg);
			GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
		}
		catch (Exception ex)
		{
			Log.Warn("[PortMemoryPressure] Cleanup failed: " + ex.Message);
		}
	}

	/// <summary>
	/// Safely tears down an active Run on iOS before returning to Main Menu / Timeline:
	///   1. Runs RunManager.Instance.CleanUp() FIRST while NRun / NOverlayStack / NMapScreen are still valid.
	///   2. Detaches and frees RootSceneContainer children before loading Main Menu to keep peak RAM low.
	///   3. Waits ProcessFrame barriers so all QueueFree and CallDeferred(resource.Dispose) calls drain
	///      completely BEFORE NAssetLoader / NMainMenu.Create() instantiates PackedScenes (preventing
	///      SceneState::instantiate CowData::get CRASH_BAD_INDEX / SIGTRAP).
	/// </summary>
	public static async Task CleanUpBeforeMainMenuAsync(NGame game)
	{
		SceneTree? tree = game.GetTree();
		RunManager.Instance.CleanUp();

		foreach (Node c in game.RootSceneContainer.GetChildren())
		{
			game.RootSceneContainer.RemoveChildSafely(c);
			c.QueueFreeSafely();
		}

		if (tree != null)
		{
			await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
		}

		PreloadManager.Cache.UnloadMissedCacheAssets();
		if (tree != null)
		{
			await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
		}

		await PreloadManager.LoadMainMenuEssentials();
		if (tree != null)
		{
			await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
		}

		GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
	}
}
