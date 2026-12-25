using System.Runtime.InteropServices;
using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Tactile iOS Taptic Engine feedback bridge calling exported C functions in sts2/Sts2IosBridge.m.
/// Zero Godot subclasses and 100% NativeAOT-safe; safely no-ops on desktop builds.
/// </summary>
internal static unsafe class PortHaptics
{
	private static delegate* unmanaged<int, void> _impactFn;
	private static delegate* unmanaged<int, void> _notifyFn;
	private static bool _resolved;
	private static ulong _lastHoveredTargetId;

	private static void EnsureResolved()
	{
		if (_resolved)
		{
			return;
		}
		_resolved = true;
		try
		{
			nint handle = NativeLibrary.GetMainProgramHandle();
			if (NativeLibrary.TryGetExport(handle, "sts2_ios_haptic_impact", out nint impactPtr))
			{
				_impactFn = (delegate* unmanaged<int, void>)impactPtr;
			}
			if (NativeLibrary.TryGetExport(handle, "sts2_ios_haptic_notify", out nint notifyPtr))
			{
				_notifyFn = (delegate* unmanaged<int, void>)notifyPtr;
			}
		}
		catch
		{
			_impactFn = null;
			_notifyFn = null;
		}
	}

	private static void TriggerImpact(int style)
	{
		if (!PortPlatform.IsIos || !PortIosSettings.HapticsEnabled)
		{
			return;
		}
		EnsureResolved();
		if (_impactFn == null)
		{
			return;
		}
		try
		{
			_impactFn(style);
		}
		catch { }
	}

	private static void TriggerNotify(int kind)
	{
		if (!PortPlatform.IsIos || !PortIosSettings.HapticsEnabled)
		{
			return;
		}
		EnsureResolved();
		if (_notifyFn == null)
		{
			return;
		}
		try
		{
			_notifyFn(kind);
		}
		catch { }
	}

	public static void Selection() => TriggerImpact(0);

	public static void PrimaryTap() => TriggerImpact(1);

	public static void LightTap() => TriggerImpact(2);

	public static void Success() => TriggerNotify(0);

	public static void Warning() => TriggerNotify(1);

	public static void OnCreatureHovered(Node? creature)
	{
		if (!PortPlatform.IsIos || !PortIosSettings.HapticsEnabled || creature == null || !GodotObject.IsInstanceValid(creature))
		{
			return;
		}
		ulong id = creature.GetInstanceId();
		if (id == _lastHoveredTargetId)
		{
			return;
		}
		_lastHoveredTargetId = id;
		LightTap();
	}

	public static void OnTargetingEnded()
	{
		_lastHoveredTargetId = 0;
	}
}
