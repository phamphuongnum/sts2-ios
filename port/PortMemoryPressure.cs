using System;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Event-driven iOS memory pressure responder driven by MainLoop.NotificationOsMemoryWarning (2009)
/// and safe ReturnToMainMenu/GoToTimeline teardown helper.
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
