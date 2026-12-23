using System;
using System.IO;
using System.Text.Json;
using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Persistent settings for the static iOS port of Minty-Spire-2 (commit 67635eb, v0.111.1 compatible).
/// Uses JsonDocument + Utf8JsonWriter (100% NativeAOT-safe, zero reflection).
/// </summary>
internal static class MintySettings
{
	public const float ShuffleSpeedMultiplier = 0.5f;

	public static bool FasterShuffle = true;
	public static bool TwoAmountPowers = true;
	public static bool CardOverlayReminders = true;
	public static bool RelicCardGlow = true;
	public static bool EndTurnButtonReminders = true;
	public static bool OutOfCombatReminders = true;
	public static bool RestHealPreview = true;
	public static bool ShopCostPreview = true;
	public static bool ShowCardRemovalCost = true;
	public static bool HighlightModifiedCards = true;
	public static bool ChangeRewardOrder = true;
	public static bool StickyMapLegend = true;
	public static bool HideCommonKeywordTooltips = false;
	public static bool HistoryCourseTooltip = true;

	public static readonly Color HighlightTitleColor = new Color("#64C8FF");
	public static readonly Color HighlightTitleOutlineColor = new Color("#1A3A52");

	private static bool _loaded;
	private static string SettingsPath => Path.Combine(OS.GetUserDataDir(), "mintyspire2_settings.json");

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
			using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
			JsonElement root = doc.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				return;
			}
			ReadBool(root, "FasterShuffle", ref FasterShuffle);
			ReadBool(root, "TwoAmountPowers", ref TwoAmountPowers);
			ReadBool(root, "CardOverlayReminders", ref CardOverlayReminders);
			ReadBool(root, "RelicCardGlow", ref RelicCardGlow);
			ReadBool(root, "EndTurnButtonReminders", ref EndTurnButtonReminders);
			ReadBool(root, "OutOfCombatReminders", ref OutOfCombatReminders);
			ReadBool(root, "RestHealPreview", ref RestHealPreview);
			ReadBool(root, "ShopCostPreview", ref ShopCostPreview);
			ReadBool(root, "ShowCardRemovalCost", ref ShowCardRemovalCost);
			ReadBool(root, "HighlightModifiedCards", ref HighlightModifiedCards);
			ReadBool(root, "ChangeRewardOrder", ref ChangeRewardOrder);
			ReadBool(root, "StickyMapLegend", ref StickyMapLegend);
			ReadBool(root, "HideCommonKeywordTooltips", ref HideCommonKeywordTooltips);
			ReadBool(root, "HistoryCourseTooltip", ref HistoryCourseTooltip);
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "Settings.Load", ex);
		}
	}

	public static void Save()
	{
		try
		{
			using var ms = new MemoryStream();
			using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
			{
				writer.WriteStartObject();
				writer.WriteBoolean("FasterShuffle", FasterShuffle);
				writer.WriteBoolean("TwoAmountPowers", TwoAmountPowers);
				writer.WriteBoolean("CardOverlayReminders", CardOverlayReminders);
				writer.WriteBoolean("RelicCardGlow", RelicCardGlow);
				writer.WriteBoolean("EndTurnButtonReminders", EndTurnButtonReminders);
				writer.WriteBoolean("OutOfCombatReminders", OutOfCombatReminders);
				writer.WriteBoolean("RestHealPreview", RestHealPreview);
				writer.WriteBoolean("ShopCostPreview", ShopCostPreview);
				writer.WriteBoolean("ShowCardRemovalCost", ShowCardRemovalCost);
				writer.WriteBoolean("HighlightModifiedCards", HighlightModifiedCards);
				writer.WriteBoolean("ChangeRewardOrder", ChangeRewardOrder);
				writer.WriteBoolean("StickyMapLegend", StickyMapLegend);
				writer.WriteBoolean("HideCommonKeywordTooltips", HideCommonKeywordTooltips);
				writer.WriteBoolean("HistoryCourseTooltip", HistoryCourseTooltip);
				writer.WriteEndObject();
			}
			File.WriteAllBytes(SettingsPath, ms.ToArray());
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "Settings.Save", ex);
		}
	}

	public static bool IsRelicDisabled(RelicModel relic)
	{
		return relic.Status == RelicStatus.Disabled;
	}

	public static Player? GetLocalPlayer()
	{
		RunState? state = RunManager.Instance?.DebugOnlyGetState();
		return state == null ? null : LocalContext.GetMe(state);
	}

	private static void ReadBool(JsonElement root, string key, ref bool target)
	{
		if (root.TryGetProperty(key, out JsonElement el))
		{
			if (el.ValueKind == JsonValueKind.True)
			{
				target = true;
			}
			else if (el.ValueKind == JsonValueKind.False)
			{
				target = false;
			}
		}
	}
}
