using System;
using Godot;
using MegaCrit.Sts2.Core.Achievements;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Saves;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Shared platform guards and mobile platform bridge helpers (virtual keyboard, local achievements).
/// </summary>
internal static class PortPlatform
{
	public static bool IsIos => OS.HasFeature("ios") || OS.GetName() == "iOS";

	public static bool IsMobile => OS.HasFeature("mobile") || IsIos;

	public static void OpenVirtualKeyboard()
	{
		if (!IsIos || !DisplayServer.HasFeature(DisplayServer.Feature.VirtualKeyboard))
		{
			return;
		}
		try
		{
			Control? focus = (Engine.GetMainLoop() as SceneTree)?.Root?.GuiGetFocusOwner();
			if (focus is LineEdit le && GodotObject.IsInstanceValid(le))
			{
				var kbType = le.Secret
					? DisplayServer.VirtualKeyboardType.Password
					: DisplayServer.VirtualKeyboardType.Default;
				int maxLen = le.MaxLength > 0 ? le.MaxLength : -1;
				int selStart = le.HasSelection() ? le.GetSelectionFromColumn() : le.CaretColumn;
				int selEnd = le.HasSelection() ? le.GetSelectionToColumn() : le.CaretColumn;
				DisplayServer.VirtualKeyboardShow(le.Text ?? string.Empty, le.GetGlobalRect(), kbType, maxLen, selStart, selEnd);
				return;
			}
			if (focus is TextEdit te && GodotObject.IsInstanceValid(te))
			{
				DisplayServer.VirtualKeyboardShow(te.Text ?? string.Empty, te.GetGlobalRect(), DisplayServer.VirtualKeyboardType.Multiline);
				return;
			}
			DisplayServer.VirtualKeyboardShow(string.Empty);
		}
		catch (Exception ex)
		{
			Log.Warn("[PortPlatform] OpenVirtualKeyboard failed: " + ex.Message);
		}
	}

	public static void CloseVirtualKeyboard()
	{
		if (!IsIos || !DisplayServer.HasFeature(DisplayServer.Feature.VirtualKeyboard))
		{
			return;
		}
		try
		{
			DisplayServer.VirtualKeyboardHide();
		}
		catch (Exception ex)
		{
			Log.Warn("[PortPlatform] CloseVirtualKeyboard failed: " + ex.Message);
		}
	}

	public static void UnlockLocalAchievement(
		Achievement achievement,
		Player? localPlayer,
		IAchievementStrategy platform,
		Action? onChanged)
	{
		if (!IsMobile)
		{
			return;
		}
		if (localPlayer != null && !LocalContext.IsMe(localPlayer))
		{
			return;
		}
		try
		{
			ProgressState? progress = SaveManager.Instance?.Progress;
			if (progress == null || progress.IsAchievementUnlocked(achievement))
			{
				return;
			}
			platform.Unlock(achievement);
			progress.AddUnlockedAchievement(achievement, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			SaveManager.Instance!.SaveProgressFile();
			onChanged?.Invoke();
			Log.Info($"[PortPlatform] Unlocked local achievement: {achievement}");
		}
		catch (Exception ex)
		{
			Log.Warn($"[PortPlatform] Failed to unlock local achievement {achievement}: {ex.Message}");
		}
	}
}
