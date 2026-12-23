using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Saves;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Port of BetterSpire2 NativeHandBadge + PlayCountHelper.
/// Shows x2 / xN replay badges on hand cards using direct Hook.ModifyCardPlayCount calls (0 reflection).
/// </summary>
internal static class Bs2HandBadge
{
	private const string BadgeNodeName = "_bs2_x2_badge";
	private const ulong CacheTtlMs = 150UL;

	private static readonly ConditionalWeakTable<NCard, Action> _handlers = new();
	private static readonly Dictionary<CardModel, (ulong ts, int val)> _cache = new();

	public static void ClearCache()
	{
		_cache.Clear();
	}

	public static int GetEffectivePlayCount(CardModel? card)
	{
		if (card == null)
		{
			return 1;
		}
		try
		{
			ulong now = Time.GetTicksMsec();
			if (_cache.TryGetValue(card, out (ulong ts, int val) cached) && now - cached.ts < CacheTtlMs)
			{
				return cached.val;
			}
			CombatState? combatState = CombatManager.Instance?.DebugOnlyGetState();
			if (combatState == null)
			{
				return 1;
			}
			int baseCount = card.GetEnchantedReplayCount() + 1;
			int effective = Hook.ModifyCardPlayCount(combatState, card, baseCount, null, out _);
			int result = effective < 1 ? 1 : effective;
			_cache[card] = (now, result);
			return result;
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "HandBadge.GetEffectivePlayCount", ex);
			return 1;
		}
	}

	public static void UpdateBadge(NCard? nCard)
	{
		try
		{
			if (nCard == null || !GodotObject.IsInstanceValid(nCard))
			{
				return;
			}
			Control? body = nCard.Body;
			if (body == null || !GodotObject.IsInstanceValid(body))
			{
				return;
			}
			CardModel? model = nCard.Model;
			bool paused = CombatManager.Instance?.IsPaused ?? false;
			int count = !Bs2Settings.ShowNativeHandBadge || paused || model == null || nCard.DisplayingPile != PileType.Hand
				? 1
				: GetEffectivePlayCount(model);

			Label? badge = body.GetNodeOrNull<Label>(BadgeNodeName);
			if (count <= 1)
			{
				if (badge != null)
				{
					badge.Visible = false;
				}
				return;
			}
			badge ??= CreateBadge(body);
			badge.Text = $"x{count}";
			badge.Visible = true;
			bool showIndices = SaveManager.Instance?.PrefsSave?.ShowCardIndices == true;
			badge.OffsetTop = showIndices ? -380f : -300f;
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "HandBadge.UpdateBadge", ex);
		}
	}

	private static Label CreateBadge(Control parent)
	{
		var label = new Label
		{
			Name = BadgeNodeName,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			HorizontalAlignment = HorizontalAlignment.Center,
			GrowHorizontal = Control.GrowDirection.Both,
			GrowVertical = Control.GrowDirection.Begin,
			OffsetTop = -300f,
			ZIndex = 10,
		};
		label.SetAnchorsPreset(Control.LayoutPreset.CenterTop, false);
		label.AddThemeColorOverride("font_color", Colors.White);
		label.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.95f));
		label.AddThemeConstantOverride("outline_size", 10);
		label.AddThemeFontSizeOverride("font_size", 84);
		parent.AddChild(label);
		return label;
	}

	public static void RefreshAll()
	{
		try
		{
			ClearCache();
			foreach (KeyValuePair<NCard, Action> kv in _handlers)
			{
				UpdateBadge(kv.Key);
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "HandBadge.RefreshAll", ex);
		}
	}

	public static void OnEnterTree(NCard? nCard)
	{
		try
		{
			if (nCard == null)
			{
				return;
			}
			CombatHistory? history = CombatManager.Instance?.History;
			if (history != null && !_handlers.TryGetValue(nCard, out _))
			{
				Action handler = () => UpdateBadge(nCard);
				_handlers.Add(nCard, handler);
				history.Changed += handler;
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "HandBadge.OnEnterTree", ex);
		}
	}

	public static void OnExitTree(NCard? nCard)
	{
		try
		{
			if (nCard != null && _handlers.TryGetValue(nCard, out Action? handler))
			{
				CombatHistory? history = CombatManager.Instance?.History;
				if (history != null)
				{
					history.Changed -= handler;
				}
				_handlers.Remove(nCard);
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "HandBadge.OnExitTree", ex);
		}
	}
}
