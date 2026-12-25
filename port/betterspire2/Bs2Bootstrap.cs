using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Central lifecycle coordinator for the static iOS port of BetterSpire2 (v1.83.14).
/// </summary>
internal static class Bs2Bootstrap
{
	private static bool _initialized;

	public static void Init(Window? window)
	{
		if (!PortPlatform.IsIos || _initialized)
		{
			return;
		}
		_initialized = true;
		Bs2Settings.Load();
		MintySettings.Load();
		PortIosSettings.Load();
		PortIosSettings.ApplyGameSpeed();
		PortMemoryPressure.LogStartupMemory();
		Bs2MenuOverlay.Attach(window);
		if (Bs2Settings.ShowClock)
		{
			Bs2HudWidgets.ToggleClock(true);
		}
		PortLog.Info("BS2", "Bs2Bootstrap.Init complete");
	}

	public static void Update(double nowMs)
	{
		if (!_initialized)
		{
			return;
		}
		Bs2MenuOverlay.Update();
		Bs2HudWidgets.UpdateClock((ulong)nowMs);
		PortRewardTapGuard.Update(nowMs);
	}

	public static void OnInput(InputEvent inputEvent)
	{
		if (!_initialized)
		{
			return;
		}
		Bs2DamageTracker.HandleInput(inputEvent);
		Bs2HudWidgets.HandleInput(inputEvent);
	}

	public static void OnCombatStart()
	{
		if (!_initialized)
		{
			return;
		}
		Bs2GameplayQoL.OnCombatStart();
		Bs2HandBadge.ClearCache();
		Bs2DamageTracker.Recalculate();
	}

	public static void OnCombatEnd()
	{
		if (!_initialized)
		{
			return;
		}
		Bs2GameplayQoL.OnCombatEnd();
		Bs2DamageTracker.Hide();
		Bs2HandBadge.ClearCache();
	}

	public static void OnReturnToMainMenu()
	{
		if (!_initialized)
		{
			return;
		}
		Bs2GameplayQoL.OnCombatEnd();
		Bs2DamageTracker.Hide();
		Bs2HandBadge.ClearCache();
		Bs2MenuOverlay.CloseMenu();
		PortRewardTapGuard.RestoreAll();
		PortMapPolish.ClearCache();
	}
}
