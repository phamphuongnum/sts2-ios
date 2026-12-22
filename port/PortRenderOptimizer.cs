using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace MegaCrit.Sts2.Core.Helpers;

public static class PortRenderOptimizer
{
	private const int EpochBlurFreezeDelayFrames = 3;
	private const int SpineUpdateModeProcess = 0;
	private const int SpineUpdateModeManual = 2;
	private const double MaxDeltaSec = 0.1;

	private static readonly StringName GetSkeletonMethod = new("get_skeleton");
	private static readonly StringName GetUpdateModeMethod = new("get_update_mode");
	private static readonly StringName SetUpdateModeMethod = new("set_update_mode");
	private static readonly StringName UpdateSkeletonMethod = new("update_skeleton");

	private sealed class PendingViewportFreeze
	{
		public SubViewport Viewport;
		public ulong InstanceId;
		public int FramesLeft;

		public PendingViewportFreeze(SubViewport viewport, ulong instanceId, int framesLeft)
		{
			Viewport = viewport;
			InstanceId = instanceId;
			FramesLeft = framesLeft;
		}
	}

	private sealed class TrackedSpine
	{
		public Node Node;
		public ulong InstanceId;
		public double AccumSec;
		public int Parity;
		public bool ManualEnabled;

		public TrackedSpine(Node node, ulong instanceId, int parity)
		{
			Node = node;
			InstanceId = instanceId;
			Parity = parity;
		}
	}

	private static readonly List<PendingViewportFreeze> _pendingViewportFreezes = new();
	private static readonly HashSet<ulong> _pendingViewportIds = new();
	private static readonly List<TrackedSpine> _trackedSpines = new();
	private static readonly HashSet<ulong> _trackedSpineIds = new();

	private static bool _attached;
	private static bool _loggedSpineError;
	private static int _nextParity;
	private static int _frameIndex;
	private static double _lastUpdateMs = -1.0;

	public static void Attach(SceneTree tree)
	{
		if (_attached || tree == null || !PortPlatform.IsIos)
		{
			return;
		}
		_attached = true;
		tree.NodeAdded += OnNodeAdded;
	}

	public static void FreezeEpochBlurViewport(SubViewport? subViewport)
	{
		if (!PortPlatform.IsIos || subViewport == null || !GodotObject.IsInstanceValid(subViewport))
		{
			return;
		}
		ulong id = subViewport.GetInstanceId();
		if (!_pendingViewportIds.Add(id))
		{
			return;
		}
		_pendingViewportFreezes.Add(new PendingViewportFreeze(subViewport, id, EpochBlurFreezeDelayFrames));
	}

	private static void OnNodeAdded(Node node)
	{
		if (node == null || !GodotObject.IsInstanceValid(node))
		{
			return;
		}
		if (node.GetClass() != "SpineSprite")
		{
			return;
		}
		ulong id = node.GetInstanceId();
		if (!_trackedSpineIds.Add(id))
		{
			return;
		}
		_trackedSpines.Add(new TrackedSpine(node, id, _nextParity++ & 1));
	}

	public static void Update(double nowMs)
	{
		if (!PortPlatform.IsIos)
		{
			return;
		}

		double frameDeltaSec = _lastUpdateMs >= 0.0
			? Math.Clamp((nowMs - _lastUpdateMs) / 1000.0, 0.0, MaxDeltaSec)
			: 0.0;
		_lastUpdateMs = nowMs;
		_frameIndex++;

		ProcessPendingViewportFreezes();
		ProcessTrackedSpines(frameDeltaSec);
	}

	private static void ProcessPendingViewportFreezes()
	{
		for (int i = _pendingViewportFreezes.Count - 1; i >= 0; i--)
		{
			PendingViewportFreeze pending = _pendingViewportFreezes[i];
			SubViewport vp = pending.Viewport;
			if (!GodotObject.IsInstanceValid(vp))
			{
				_pendingViewportIds.Remove(pending.InstanceId);
				_pendingViewportFreezes.RemoveAt(i);
				continue;
			}
			if (!vp.IsInsideTree())
			{
				continue;
			}
			pending.FramesLeft--;
			if (pending.FramesLeft <= 0)
			{
				vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
				_pendingViewportIds.Remove(pending.InstanceId);
				_pendingViewportFreezes.RemoveAt(i);
			}
		}
	}

	private static void ProcessTrackedSpines(double frameDeltaSec)
	{
		for (int i = _trackedSpines.Count - 1; i >= 0; i--)
		{
			TrackedSpine entry = _trackedSpines[i];
			Node node = entry.Node;
			if (!GodotObject.IsInstanceValid(node))
			{
				_trackedSpineIds.Remove(entry.InstanceId);
				_trackedSpines.RemoveAt(i);
				continue;
			}
			if (!node.IsInsideTree())
			{
				continue;
			}

			try
			{
				if (!entry.ManualEnabled)
				{
					Variant skel = node.Call(GetSkeletonMethod);
					if (skel.VariantType != Variant.Type.Object || skel.AsGodotObject() == null)
					{
						continue;
					}
					int updateMode = node.Call(GetUpdateModeMethod).AsInt32();
					if (updateMode != SpineUpdateModeProcess)
					{
						_trackedSpineIds.Remove(entry.InstanceId);
						_trackedSpines.RemoveAt(i);
						continue;
					}
					node.Call(SetUpdateModeMethod, SpineUpdateModeManual);
					entry.ManualEnabled = true;
					entry.AccumSec = 0.0;
					continue;
				}

				if (!node.CanProcess() || (node is CanvasItem ci && !ci.IsVisibleInTree()))
				{
					continue;
				}

				entry.AccumSec += frameDeltaSec;
				if ((_frameIndex & 1) == entry.Parity && entry.AccumSec > 0.0)
				{
					float dt = (float)Math.Min(entry.AccumSec, MaxDeltaSec);
					entry.AccumSec = 0.0;
					node.Call(UpdateSkeletonMethod, dt);
				}
			}
			catch (Exception ex)
			{
				if (!_loggedSpineError)
				{
					_loggedSpineError = true;
					Log.Warn($"[PortRenderOptimizer] SpineSprite throttle error: {ex.Message}");
				}
				_trackedSpineIds.Remove(entry.InstanceId);
				_trackedSpines.RemoveAt(i);
			}
		}
	}
}
