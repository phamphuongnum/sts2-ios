using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Port of Minty-Spire-2 UI & QoL tweaks (zero Harmony, zero Godot subclasses, NativeAOT-safe):
/// - Highlight modified card names
/// - Deck view card removal cost
/// - Shop remaining gold cost preview
/// - Reward display order
/// - Sticky map legend highlights
/// - Hide common keyword tooltips
/// - Foul potion bounce reminder in Shop
/// </summary>
internal static class MintyUiTweaks
{
	private const string PinOutlineNodeName = "MintySpirePinnedOutline";
	private const string FoulBounceTimerName = "MintyFoulPotionBounceLoop";

	private static readonly Dictionary<(CardModel, int), CardModel> _upgradedDefaults = new();
	private static readonly ConditionalWeakTable<NMapScreen, HashSet<MapPointType>> _pinnedTypesByScreen = new();
	private static MegaLabel? _shopCostPreviewLabel;

	private static readonly string[] _commonTooltipMarkers =
	{
		"card_keywords.EXHAUST.",
		"card_keywords.ETHEREAL.",
		"card_keywords.INNATE.",
		"card_keywords.RETAIN.",
		"card_keywords.UNPLAYABLE.",
		"static_hover_tips.BLOCK.",
		"static_hover_tips.ENERGY.",
		"static_hover_tips.CHANNELING.",
		"static_hover_tips.EVOKE.",
		"power.STRENGTH_POWER",
		"power.DEXTERITY_POWER",
		"power.FOCUS_POWER",
		"power.VULNERABLE_POWER",
		"power.WEAK_POWER",
		"power.FRAIL_POWER",
	};

	// ── Highlight Modified Card Names ───────────────────────────────────────
	public static void UpdateModifiedCardTitle(NCard nCard, MegaLabel? titleLabel)
	{
		try
		{
			if (!MintySettings.HighlightModifiedCards || titleLabel == null || nCard.Model == null)
			{
				return;
			}
			if (!ShouldHighlightCard(nCard.Model))
			{
				return;
			}
			titleLabel.AddThemeColorOverride(ThemeConstants.Label.FontColor, MintySettings.HighlightTitleColor);
			titleLabel.AddThemeColorOverride(ThemeConstants.Label.FontOutlineColor, MintySettings.HighlightTitleOutlineColor);
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "UpdateModifiedCardTitle", ex);
		}
	}

	private static bool ShouldHighlightCard(CardModel card)
	{
		if (card.Enchantment != null)
		{
			return true;
		}
		if (!card.IsMutable)
		{
			return false;
		}
		var keywords = card.GetKeywordsWithSources(KeywordSources.Local);
		if (keywords.Count == 0 && card.BaseReplayCount == 0)
		{
			return false;
		}
		CardModel baseline = card.CanonicalInstance;
		if (card.IsUpgraded)
		{
			var key = (baseline, card.CurrentUpgradeLevel);
			if (!_upgradedDefaults.TryGetValue(key, out CardModel? upgraded))
			{
				upgraded = baseline.ToMutable();
				for (int i = 0; i < card.CurrentUpgradeLevel; i++)
				{
					upgraded.UpgradeInternal();
					upgraded.FinalizeUpgradeInternal();
				}
				_upgradedDefaults[key] = upgraded;
			}
			baseline = upgraded;
		}
		return card.BaseReplayCount > baseline.BaseReplayCount
			|| !keywords.IsSubsetOf(baseline.GetKeywordsWithSources(KeywordSources.Local));
	}

	public static void SubscribeCardTitle(NCard nCard, CardModel? model)
	{
		if (model == null || !nCard.IsInsideTree())
		{
			return;
		}
		model.KeywordsChanged += nCard.PortUpdateTitleLabel;
		model.ReplayCountChanged += nCard.PortUpdateTitleLabel;
	}

	public static void UnsubscribeCardTitle(NCard nCard, CardModel? model)
	{
		if (model == null)
		{
			return;
		}
		model.KeywordsChanged -= nCard.PortUpdateTitleLabel;
		model.ReplayCountChanged -= nCard.PortUpdateTitleLabel;
	}

	// ── Deck Card Removal Cost ──────────────────────────────────────────────
	public static void AttachDeckRemovalCost(NDeckViewScreen screen, Player? player)
	{
		try
		{
			if (!MintySettings.ShowCardRemovalCost || player == null)
			{
				return;
			}
			var run = player.RunState;
			var entry = new MerchantCardRemovalEntry(player);
			int cost = entry.Cost;
			if (run.CurrentRoom is not MerchantRoom)
			{
				cost = (int)Hook.ModifyMerchantPrice(run, player, entry, cost);
			}
			Control? upgrades = screen.GetNodeOrNull<Control>("ViewUpgrades");
			if (upgrades == null)
			{
				return;
			}
			var row = new HBoxContainer
			{
				AnchorLeft = upgrades.AnchorLeft,
				AnchorRight = upgrades.AnchorLeft,
				AnchorTop = upgrades.AnchorTop,
				AnchorBottom = upgrades.AnchorTop,
				OffsetLeft = upgrades.OffsetLeft + 12f,
				OffsetRight = upgrades.OffsetLeft + 260f,
				OffsetTop = upgrades.OffsetTop - 48f,
				OffsetBottom = upgrades.OffsetTop - 4f,
				Scale = upgrades.Scale,
				MouseFilter = Control.MouseFilterEnum.Ignore,
			};
			row.AddThemeConstantOverride("separation", 6);
			screen.AddChild(row);

			var caption = new Label
			{
				Text = "Xóa bài:",
				VerticalAlignment = VerticalAlignment.Center,
				MouseFilter = Control.MouseFilterEnum.Ignore,
			};
			caption.AddThemeFontSizeOverride("font_size", 26);
			caption.AddThemeColorOverride("font_color", Colors.White);
			caption.AddThemeColorOverride("font_outline_color", Colors.Black);
			caption.AddThemeConstantOverride("outline_size", 6);
			row.AddChild(caption);

			Texture2D? goldTex = ResourceLoader.Load<Texture2D>("res://images/atlases/ui_atlas.sprites/top_bar/top_bar_gold.tres", string.Empty, ResourceLoader.CacheMode.Reuse);
			if (goldTex != null)
			{
				row.AddChild(new TextureRect
				{
					Texture = goldTex,
					CustomMinimumSize = new Vector2(36f, 36f),
					ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
					StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
					MouseFilter = Control.MouseFilterEnum.Ignore,
				});
			}

			var costLabel = new Label
			{
				Text = cost.ToString(),
				VerticalAlignment = VerticalAlignment.Center,
				MouseFilter = Control.MouseFilterEnum.Ignore,
			};
			costLabel.AddThemeFontSizeOverride("font_size", 28);
			costLabel.AddThemeColorOverride("font_color", new Color(1f, 0.88f, 0.35f, 1f));
			costLabel.AddThemeColorOverride("font_outline_color", Colors.Black);
			costLabel.AddThemeConstantOverride("outline_size", 6);
			row.AddChild(costLabel);
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "AttachDeckRemovalCost", ex);
		}
	}

	// ── Shop Remaining Gold Preview ─────────────────────────────────────────
	public static void OnMerchantSlotFocus(NMerchantSlot slot)
	{
		try
		{
			if (!MintySettings.ShopCostPreview || slot.PortPlayer is not Player player)
			{
				return;
			}
			if (_shopCostPreviewLabel == null || !GodotObject.IsInstanceValid(_shopCostPreviewLabel))
			{
				MegaLabel? goldLabel = NRun.Instance?.GlobalUi?.TopBar?.Gold?.PortGoldLabel;
				if (goldLabel == null)
				{
					return;
				}
				var label = (MegaLabel)goldLabel.Duplicate();
				label.Visible = false;
				label.AddThemeColorOverride(ThemeConstants.Label.FontColor, StsColors.red);
				label.AddThemeFontSizeOverride("font_size", 24);
				Node? parent = goldLabel.GetParent()?.GetParent()?.GetParent();
				if (parent == null)
				{
					return;
				}
				parent.AddChild(label);
				label.TopLevel = true;
				label.GlobalPosition = goldLabel.GlobalPosition + Vector2.Down * 30f;
				_shopCostPreviewLabel = label;
			}
			int remaining = player.Gold - slot.Entry.Cost;
			if (remaining >= 0)
			{
				_shopCostPreviewLabel.SetTextAutoSize($"→ {remaining}");
				_shopCostPreviewLabel.Visible = true;
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "OnMerchantSlotFocus", ex);
		}
	}

	public static void OnMerchantSlotUnfocus()
	{
		if (_shopCostPreviewLabel != null && GodotObject.IsInstanceValid(_shopCostPreviewLabel))
		{
			_shopCostPreviewLabel.Visible = false;
		}
	}

	// ── Reward Display Order ────────────────────────────────────────────────
	public static void ReorderRewards(List<Control> buttons, Node container)
	{
		try
		{
			if (!MintySettings.ChangeRewardOrder || buttons.Count <= 1)
			{
				return;
			}
			var reordered = buttons.ToList();
			MoveToFirst(reordered, b => b is NRewardButton { Reward: RelicReward { Relic: BowlerHat } });
			MoveToLast(reordered, b => b is NRewardButton { Reward: SpecialCardReward });
			MoveToLast(reordered, b => b is NRewardButton { Reward: RelicReward { Relic: WarPaint or Whetstone } });
			if (reordered.SequenceEqual(buttons))
			{
				return;
			}
			buttons.Clear();
			buttons.AddRange(reordered);
			for (int i = 0; i < reordered.Count; i++)
			{
				container.MoveChildSafely(reordered[i], i);
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "ReorderRewards", ex);
		}
	}

	private static void MoveToFirst(List<Control> list, Func<Control, bool> pred)
	{
		var items = list.Where(pred).ToList();
		foreach (Control item in items) list.Remove(item);
		list.InsertRange(0, items);
	}

	private static void MoveToLast(List<Control> list, Func<Control, bool> pred)
	{
		var items = list.Where(pred).ToList();
		foreach (Control item in items) list.Remove(item);
		list.AddRange(items);
	}

	// ── Sticky Map Legend Highlights ────────────────────────────────────────
	public static void OnMapLegendReady(NMapLegendItem item, MapPointType pointType)
	{
		try
		{
			TextureRect? icon = item.GetNodeOrNull<TextureRect>("Icon");
			if (icon != null && !icon.HasNode(PinOutlineNodeName))
			{
				string? outlinePath = pointType switch
				{
					MapPointType.Shop => NNormalMapPoint.PortOutlinePath("map_shop"),
					MapPointType.Treasure => NNormalMapPoint.PortOutlinePath("map_chest"),
					MapPointType.RestSite => NNormalMapPoint.PortOutlinePath("map_rest"),
					MapPointType.Monster => NNormalMapPoint.PortOutlinePath("map_monster"),
					MapPointType.Elite => NNormalMapPoint.PortOutlinePath("map_elite"),
					MapPointType.Unknown => NNormalMapPoint.PortOutlinePath("map_unknown"),
					_ => null,
				};
				if (outlinePath != null)
				{
					var outline = new TextureRect
					{
						Name = PinOutlineNodeName,
						MouseFilter = Control.MouseFilterEnum.Ignore,
						Texture = ResourceLoader.Load<Texture2D>(outlinePath, string.Empty, ResourceLoader.CacheMode.Reuse),
						ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
						StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
						ShowBehindParent = true,
						Visible = IsMapPointPinned(item, pointType),
					};
					icon.AddChild(outline);
					outline.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
				}
			}
			item.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ => ToggleMapPin(item, pointType)));
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "OnMapLegendReady", ex);
		}
	}

	public static void PreservePinnedMapHighlight(NNormalMapPoint point)
	{
		if (point.Point != null && IsMapPointPinned(point, point.Point.PointType))
		{
			point.PortAnimHover();
		}
	}

	private static void ToggleMapPin(NMapLegendItem item, MapPointType pointType)
	{
		if (!MintySettings.StickyMapLegend)
		{
			return;
		}
		NMapScreen? screen = FindMapScreen(item);
		if (screen == null)
		{
			return;
		}
		HashSet<MapPointType> set = _pinnedTypesByScreen.GetOrCreateValue(screen);
		bool pinned = set.Add(pointType);
		if (!pinned)
		{
			set.Remove(pointType);
		}
		TextureRect? outline = item.GetNodeOrNull<TextureRect>($"Icon/{PinOutlineNodeName}");
		if (outline != null)
		{
			outline.Visible = pinned;
		}
		screen.HighlightPointType(pointType);
	}

	private static bool IsMapPointPinned(Node node, MapPointType pointType)
	{
		if (!MintySettings.StickyMapLegend)
		{
			return false;
		}
		NMapScreen? screen = FindMapScreen(node);
		return screen != null && _pinnedTypesByScreen.TryGetValue(screen, out var set) && set.Contains(pointType);
	}

	private static NMapScreen? FindMapScreen(Node node)
	{
		for (Node? cur = node; cur != null; cur = cur.GetParent())
		{
			if (cur is NMapScreen screen)
			{
				return screen;
			}
		}
		return null;
	}

	// ── Hide Common Keyword Tooltips ────────────────────────────────────────
	public static IEnumerable<IHoverTip> FilterHoverTips(IEnumerable<IHoverTip> tips)
	{
		if (!MintySettings.HideCommonKeywordTooltips)
		{
			return tips;
		}
		var filtered = new List<IHoverTip>();
		foreach (IHoverTip tip in tips)
		{
			if (tip == null)
			{
				continue;
			}
			string id = tip.Id;
			bool isCommon = !string.IsNullOrEmpty(id) && _commonTooltipMarkers.Any(m => id.Contains(m, StringComparison.OrdinalIgnoreCase));
			if (!isCommon)
			{
				filtered.Add(tip);
			}
		}
		return filtered;
	}

	// ── Foul Potion Bounce Reminder in Shop ─────────────────────────────────
	public static void OnMerchantRoomReady(NMerchantRoom room)
	{
		try
		{
			if (!MintySettings.OutOfCombatReminders)
			{
				return;
			}
			Player? me = MintySettings.GetLocalPlayer();
			if (me == null || !me.Potions.Any(p => p is FoulPotion))
			{
				return;
			}
			if (room.HasNode(FoulBounceTimerName))
			{
				return;
			}
			var timer = new Godot.Timer
			{
				Name = FoulBounceTimerName,
				WaitTime = 1.0,
				Autostart = true,
			};
			timer.Timeout += () =>
			{
				if (GodotObject.IsInstanceValid(room))
				{
					BounceFoulPotions();
				}
			};
			room.AddChild(timer);
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "OnMerchantRoomReady", ex);
		}
	}

	private static void BounceFoulPotions()
	{
		Control? holdersRoot = NRun.Instance?.GlobalUi?.TopBar?.PotionContainer?.GetNodeOrNull<Control>("MarginContainer/PotionHolders");
		if (holdersRoot == null)
		{
			return;
		}
		foreach (Node child in holdersRoot.GetChildren())
		{
			if (child is NPotionHolder { Potion: { Model: FoulPotion } potion })
			{
				potion.DoBounce();
			}
		}
	}
}
