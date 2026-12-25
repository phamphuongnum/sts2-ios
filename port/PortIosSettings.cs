using System;
using System.IO;
using System.Text.Json;
using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Persistent settings store for iOS UX & stability polish options.
/// Uses JsonDocument + Utf8JsonWriter so it is 100% NativeAOT-safe with zero reflection.
/// </summary>
internal static class PortIosSettings
{
	private static readonly double[] SpeedPresets = { 1.0, 1.5, 2.0, 3.0, 4.0 };

	public static bool HapticsEnabled = true;
	public static bool RewardTapGuard = true;
	public static bool MapRouteContrast = true;
	public static bool CollapsibleMapLegend = true;
	public static double GameSpeedScale = 1.0;

	private static bool _loaded;

	private static string SettingsPath => Path.Combine(OS.GetUserDataDir(), "ios_polish_settings.json");

	public static double EffectiveGameSpeedScale => PortPlatform.IsIos ? Math.Clamp(GameSpeedScale, 1.0, 4.0) : 1.0;

	public static string FormatGameSpeedLabel()
	{
		double s = EffectiveGameSpeedScale;
		return Math.Abs(s - Math.Round(s)) < 0.01 ? $"{(int)Math.Round(s)}x" : $"{s:0.#}x";
	}

	public static void Load()
	{
		if (_loaded)
		{
			return;
		}
		_loaded = true;
		try
		{
			if (!File.Exists(SettingsPath))
			{
				return;
			}
			string json = File.ReadAllText(SettingsPath);
			using JsonDocument doc = JsonDocument.Parse(json);
			JsonElement root = doc.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				return;
			}
			if (root.TryGetProperty("haptics_enabled", out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
				HapticsEnabled = v.GetBoolean();
			if (root.TryGetProperty("reward_tap_guard", out v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
				RewardTapGuard = v.GetBoolean();
			if (root.TryGetProperty("map_route_contrast", out v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
				MapRouteContrast = v.GetBoolean();
			if (root.TryGetProperty("collapsible_map_legend", out v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
				CollapsibleMapLegend = v.GetBoolean();
			if (root.TryGetProperty("game_speed_scale", out v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double speed))
				GameSpeedScale = NormalizeSpeedPreset(speed);
		}
		catch (Exception ex)
		{
			PortLog.Warn("PORT", "PortIosSettings.Load failed: " + ex.Message);
		}
	}

	public static void Save()
	{
		try
		{
			string dir = Path.GetDirectoryName(SettingsPath) ?? OS.GetUserDataDir();
			if (!string.IsNullOrEmpty(dir))
			{
				Directory.CreateDirectory(dir);
			}
			using var stream = new MemoryStream();
			using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
			{
				writer.WriteStartObject();
				writer.WriteBoolean("haptics_enabled", HapticsEnabled);
				writer.WriteBoolean("reward_tap_guard", RewardTapGuard);
				writer.WriteBoolean("map_route_contrast", MapRouteContrast);
				writer.WriteBoolean("collapsible_map_legend", CollapsibleMapLegend);
				writer.WriteNumber("game_speed_scale", NormalizeSpeedPreset(GameSpeedScale));
				writer.WriteEndObject();
			}
			File.WriteAllBytes(SettingsPath, stream.ToArray());
		}
		catch (Exception ex)
		{
			PortLog.Warn("PORT", "PortIosSettings.Save failed: " + ex.Message);
		}
	}

	public static double CycleGameSpeed()
	{
		int currentIdx = 0;
		double minDiff = double.MaxValue;
		for (int i = 0; i < SpeedPresets.Length; i++)
		{
			double diff = Math.Abs(SpeedPresets[i] - GameSpeedScale);
			if (diff < minDiff)
			{
				minDiff = diff;
				currentIdx = i;
			}
		}
		GameSpeedScale = SpeedPresets[(currentIdx + 1) % SpeedPresets.Length];
		ApplyGameSpeed();
		Save();
		return GameSpeedScale;
	}

	public static void ApplyGameSpeed()
	{
		if (!PortPlatform.IsIos)
		{
			return;
		}
		try
		{
			Engine.TimeScale = EffectiveGameSpeedScale;
		}
		catch (Exception ex)
		{
			PortLog.Warn("PORT", "PortIosSettings.ApplyGameSpeed failed: " + ex.Message);
		}
	}

	private static double NormalizeSpeedPreset(double value)
	{
		double clamped = Math.Clamp(value, 1.0, 4.0);
		double best = SpeedPresets[0];
		double bestDiff = Math.Abs(clamped - best);
		for (int i = 1; i < SpeedPresets.Length; i++)
		{
			double diff = Math.Abs(clamped - SpeedPresets[i]);
			if (diff < bestDiff)
			{
				bestDiff = diff;
				best = SpeedPresets[i];
			}
		}
		return best;
	}
}
