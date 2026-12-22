using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Persistent settings & layout store for the static iOS port of BetterSpire2 (v1.83.14).
/// Uses JsonDocument + Utf8JsonWriter so it is 100% NativeAOT-safe with zero reflection.
/// </summary>
internal static class Bs2Settings
{
	public static bool MultiHitTotals = true;
	public static bool PlayerDamageTotal = true;
	public static bool ShowExpectedHp = true;
	public static bool ShowNativeHandBadge = true;
	public static bool ShowPotionChance = true;
	public static bool ShowShopRemovePrice = true;
	public static bool AutoConfirmSingleCard = true;
	public static bool InstantFastMode = false;
	public static bool SkipSplash = true;
	public static bool ShowClock = false;
	public static bool Clock24Hour = true;

	public static Vector2? ClockPos;
	public static Vector2? PotionPos;
	public static readonly Dictionary<string, Vector2> DamageOffsets = new();

	private static bool _loaded;

	private static string SettingsPath => Path.Combine(OS.GetUserDataDir(), "betterspire2_settings.json");
	private static string LayoutPath => Path.Combine(OS.GetUserDataDir(), "betterspire2_layout.json");

	public static void Load()
	{
		if (_loaded)
		{
			return;
		}
		_loaded = true;
		LoadSettingsFile();
		LoadLayoutFile();
	}

	private static void LoadSettingsFile()
	{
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
			ReadBool(root, "MultiHitTotals", ref MultiHitTotals);
			ReadBool(root, "PlayerDamageTotal", ref PlayerDamageTotal);
			ReadBool(root, "ShowExpectedHp", ref ShowExpectedHp);
			ReadBool(root, "ShowNativeHandBadge", ref ShowNativeHandBadge);
			ReadBool(root, "ShowPotionChance", ref ShowPotionChance);
			ReadBool(root, "ShowShopRemovePrice", ref ShowShopRemovePrice);
			ReadBool(root, "AutoConfirmSingleCard", ref AutoConfirmSingleCard);
			ReadBool(root, "InstantFastMode", ref InstantFastMode);
			ReadBool(root, "SkipSplash", ref SkipSplash);
			ReadBool(root, "ShowClock", ref ShowClock);
			ReadBool(root, "Clock24Hour", ref Clock24Hour);
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "Settings.LoadSettingsFile", ex);
		}
	}

	private static void LoadLayoutFile()
	{
		try
		{
			if (!File.Exists(LayoutPath))
			{
				return;
			}
			string json = File.ReadAllText(LayoutPath);
			using JsonDocument doc = JsonDocument.Parse(json);
			JsonElement root = doc.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				return;
			}
			ClockPos = ReadVec2(root, "clockPos");
			PotionPos = ReadVec2(root, "potionPos");
			DamageOffsets.Clear();
			if (root.TryGetProperty("damageOffsets", out JsonElement offsets) && offsets.ValueKind == JsonValueKind.Object)
			{
				foreach (JsonProperty prop in offsets.EnumerateObject())
				{
					Vector2? v = ParseVec2Element(prop.Value);
					if (v.HasValue)
					{
						DamageOffsets[prop.Name] = v.Value;
					}
				}
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "Settings.LoadLayoutFile", ex);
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
				writer.WriteBoolean("MultiHitTotals", MultiHitTotals);
				writer.WriteBoolean("PlayerDamageTotal", PlayerDamageTotal);
				writer.WriteBoolean("ShowExpectedHp", ShowExpectedHp);
				writer.WriteBoolean("ShowNativeHandBadge", ShowNativeHandBadge);
				writer.WriteBoolean("ShowPotionChance", ShowPotionChance);
				writer.WriteBoolean("ShowShopRemovePrice", ShowShopRemovePrice);
				writer.WriteBoolean("AutoConfirmSingleCard", AutoConfirmSingleCard);
				writer.WriteBoolean("InstantFastMode", InstantFastMode);
				writer.WriteBoolean("SkipSplash", SkipSplash);
				writer.WriteBoolean("ShowClock", ShowClock);
				writer.WriteBoolean("Clock24Hour", Clock24Hour);
				writer.WriteEndObject();
			}
			File.WriteAllBytes(SettingsPath, ms.ToArray());
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "Settings.Save", ex);
		}
	}

	public static void SaveLayout()
	{
		try
		{
			using var ms = new MemoryStream();
			using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
			{
				writer.WriteStartObject();
				WriteVec2(writer, "clockPos", ClockPos);
				WriteVec2(writer, "potionPos", PotionPos);
				if (DamageOffsets.Count > 0)
				{
					writer.WriteStartObject("damageOffsets");
					foreach (KeyValuePair<string, Vector2> kv in DamageOffsets)
					{
						writer.WriteStartArray(kv.Key);
						writer.WriteNumberValue(kv.Value.X);
						writer.WriteNumberValue(kv.Value.Y);
						writer.WriteEndArray();
					}
					writer.WriteEndObject();
				}
				writer.WriteEndObject();
			}
			File.WriteAllBytes(LayoutPath, ms.ToArray());
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "Settings.SaveLayout", ex);
		}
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

	private static Vector2? ReadVec2(JsonElement root, string key)
	{
		if (root.TryGetProperty(key, out JsonElement el))
		{
			return ParseVec2Element(el);
		}
		return null;
	}

	private static Vector2? ParseVec2Element(JsonElement el)
	{
		if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() == 2)
		{
			JsonElement xEl = el[0];
			JsonElement yEl = el[1];
			if (xEl.ValueKind == JsonValueKind.Number && yEl.ValueKind == JsonValueKind.Number)
			{
				return new Vector2(xEl.GetSingle(), yEl.GetSingle());
			}
		}
		return null;
	}

	private static void WriteVec2(Utf8JsonWriter writer, string key, Vector2? value)
	{
		if (!value.HasValue)
		{
			return;
		}
		writer.WriteStartArray(key);
		writer.WriteNumberValue(value.Value.X);
		writer.WriteNumberValue(value.Value.Y);
		writer.WriteEndArray();
	}
}
