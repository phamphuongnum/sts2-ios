using System.Collections.Generic;
using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

public static class PortRenderOptimizer
{
	private const int EpochBlurFreezeDelayFrames = 3;
	private const int MaxBakesPerFrame = 4;

	private sealed class PendingViewportFreeze
	{
		public SubViewport Viewport;
		public SubViewportContainer? Container;
		public TextureRect? Portrait;
		public ulong InstanceId;
		public int FramesLeft;

		public PendingViewportFreeze(
			SubViewport viewport,
			SubViewportContainer? container,
			TextureRect? portrait,
			ulong instanceId,
			int framesLeft)
		{
			Viewport = viewport;
			Container = container;
			Portrait = portrait;
			InstanceId = instanceId;
			FramesLeft = framesLeft;
		}
	}

	private static readonly List<PendingViewportFreeze> _pendingViewportFreezes = new();
	private static readonly HashSet<ulong> _pendingViewportIds = new();

	private static bool _attached;

	public static void Attach(SceneTree tree)
	{
		if (_attached || tree == null || !PortPlatform.IsIos)
		{
			return;
		}
		_attached = true;
		tree.NodeAdded += OnNodeAdded;
	}

	public static void OptimizeEpochSlot(Control? slotImage, Control? outline)
	{
		if (!PortPlatform.IsIos)
		{
			return;
		}
		if (slotImage != null && GodotObject.IsInstanceValid(slotImage))
		{
			slotImage.ClipChildren = CanvasItem.ClipChildrenMode.Disabled;
		}
		if (outline != null && GodotObject.IsInstanceValid(outline))
		{
			outline.Material = null;
		}
	}

	public static void FreezeEpochBlurViewport(
		SubViewport? subViewport,
		SubViewportContainer? container = null,
		TextureRect? portrait = null)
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
		_pendingViewportFreezes.Add(new PendingViewportFreeze(subViewport, container, portrait, id, EpochBlurFreezeDelayFrames));
	}

	private static void OnNodeAdded(Node node)
	{
		if (!PortPlatform.IsIos || node is not GpuParticles2D gpu || !GodotObject.IsInstanceValid(gpu))
		{
			return;
		}

		if (gpu.Name == "StarsFg")
		{
			if (gpu.TrailSections > 6)
			{
				gpu.TrailSections = 6;
			}
			if (gpu.TrailSectionSubdivisions > 4)
			{
				gpu.TrailSectionSubdivisions = 4;
			}
			if (gpu.Amount > 32)
			{
				gpu.Amount = 32;
			}
			if (gpu.FixedFps == 0 || gpu.FixedFps > 30)
			{
				gpu.FixedFps = 30;
				gpu.Interpolate = true;
			}
		}
		else if (gpu.Name == "StarsBg")
		{
			if (gpu.Amount > 128)
			{
				gpu.Amount = 128;
			}
			if (gpu.FixedFps == 0 || gpu.FixedFps > 30)
			{
				gpu.FixedFps = 30;
				gpu.Interpolate = true;
			}
		}
	}

	public static void Update(double nowMs)
	{
		if (!PortPlatform.IsIos)
		{
			return;
		}
		_ = nowMs;
		ProcessPendingViewportFreezes();
	}

	private static void ProcessPendingViewportFreezes()
	{
		int bakedThisFrame = 0;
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
			if (pending.FramesLeft > 0)
			{
				pending.FramesLeft--;
			}
			if (pending.FramesLeft > 0)
			{
				continue;
			}
			if (bakedThisFrame >= MaxBakesPerFrame)
			{
				continue;
			}
			bakedThisFrame++;

			try
			{
				TextureRect? portrait = pending.Portrait;
				if (portrait != null && GodotObject.IsInstanceValid(portrait))
				{
					ViewportTexture? vpTex = vp.GetTexture();
					if (vpTex != null && portrait.Texture == vpTex)
					{
						Image? img = vpTex.GetImage();
						if (img != null && !img.IsEmpty())
						{
							portrait.Texture = ImageTexture.CreateFromImage(img);
						}
					}
				}
			}
			catch { }

			vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
			if (pending.Container != null && GodotObject.IsInstanceValid(pending.Container))
			{
				pending.Container.Visible = false;
			}
			_pendingViewportIds.Remove(pending.InstanceId);
			_pendingViewportFreezes.RemoveAt(i);
		}
	}
}
