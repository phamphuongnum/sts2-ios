using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Runs;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Port of all Minty-Spire-2 relic reminders (static classes, zero Godot subclasses, zero Harmony):
/// - Hand card overlay icons & gold glow (Pen Nib, Nunchaku, Tuning Fork, Galactic Dust, Throwing Axe, Rainbow Ring, Echo Form)
/// - End turn button relic reminders
/// - Rest site relic reminders & HP heal preview
/// - Card reward relic reminders (Bing Bong, Book of Five Rings, Lucky Fysh)
/// - History Course pulse & card hover tip
/// </summary>
internal static class MintyRelicReminders
{
	private const string CardOverlayNodeName = "MintyThresholdRelicIcons";
	private const string EndTurnNodeName = "MintyEndTurnRelicReminderContainer";
	private const string RestRelicNodeName = "MintyRestSiteRelicReminderContainer";
	private const string RestHealLabelName = "ModHealPreviewLabel";
	private const string RewardRelicNodeName = "MintyCardRewardRelicReminders";

	private static readonly List<WeakReference<NEndTurnButton>> _endTurnButtons = new();
	private static readonly List<WeakReference<NRestSiteButton>> _restButtons = new();

	// ── Hand Card Overlays & Gold Glow ──────────────────────────────────────
	public static bool ShouldGlowGold(CardModel card)
	{
		if (!MintySettings.RelicCardGlow || !MintySettings.CardOverlayReminders)
		{
			return false;
		}
		return CollectCardOverlayIcons(card, null);
	}

	public static void NotifyCardOverlaysChanged()
	{
		if (!MintySettings.CardOverlayReminders)
		{
			return;
		}
		try
		{
			IReadOnlyCollection<NHandCardHolder>? holders = NPlayerHand.Instance?.ActiveHolders;
			if (holders == null)
			{
				return;
			}
			foreach (NHandCardHolder holder in holders)
			{
				RefreshCardOverlay(holder);
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "NotifyCardOverlaysChanged", ex);
		}
	}

	public static void RefreshCardOverlay(NHandCardHolder holder)
	{
		try
		{
			if (!GodotObject.IsInstanceValid(holder))
			{
				return;
			}
			CardModel? model = holder.CardNode?.Model;
			if (model == null || !MintySettings.CardOverlayReminders)
			{
				HideCardOverlay(holder);
				return;
			}
			var icons = new List<(Texture2D tex, Texture2D? outline)>(4);
			CollectCardOverlayIcons(model, icons);
			if (icons.Count == 0)
			{
				HideCardOverlay(holder);
				return;
			}

			Control? container = holder.GetNodeOrNull<Control>(CardOverlayNodeName);
			if (container == null)
			{
				container = new Control
				{
					Name = CardOverlayNodeName,
					MouseFilter = Control.MouseFilterEnum.Ignore,
					AnchorLeft = 1f,
					AnchorRight = 1f,
					AnchorTop = 0f,
					AnchorBottom = 0f,
					Visible = false,
				};
				holder.AddChild(container);
			}
			while (container.GetChildCount() < icons.Count)
			{
				int idx = container.GetChildCount();
				float shift = idx * 36f;
				container.AddChild(new TextureRect
				{
					MouseFilter = Control.MouseFilterEnum.Ignore,
					ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
					StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
					AnchorLeft = 1f,
					AnchorRight = 1f,
					AnchorTop = 0f,
					AnchorBottom = 0f,
					OffsetLeft = 108f - shift,
					OffsetRight = 160f - shift,
					OffsetTop = -222f,
					OffsetBottom = -170f,
					Visible = false,
				});
			}

			for (int i = 0; i < icons.Count; i++)
			{
				var slot = container.GetChild<TextureRect>(i);
				slot.Texture = icons[i].tex;
				slot.Visible = true;
				TextureRect? outlineRect = slot.GetNodeOrNull<TextureRect>("Outline");
				if (outlineRect == null && icons[i].outline != null)
				{
					outlineRect = new TextureRect
					{
						Name = "Outline",
						MouseFilter = Control.MouseFilterEnum.Ignore,
						ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
						StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
						SelfModulate = StsColors.halfTransparentBlack,
						ShowBehindParent = true,
					};
					slot.AddChild(outlineRect);
					outlineRect.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
				}
				if (outlineRect != null)
				{
					outlineRect.Texture = icons[i].outline;
					outlineRect.Visible = icons[i].outline != null;
				}
			}
			for (int i = icons.Count; i < container.GetChildCount(); i++)
			{
				container.GetChild<TextureRect>(i).Visible = false;
			}
			container.Visible = true;
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "RefreshCardOverlay", ex);
		}
	}

	private static void HideCardOverlay(NHandCardHolder holder)
	{
		Control? container = holder.GetNodeOrNull<Control>(CardOverlayNodeName);
		if (container != null)
		{
			container.Visible = false;
		}
	}

	private static bool CollectCardOverlayIcons(CardModel card, List<(Texture2D tex, Texture2D? outline)>? output)
	{
		Player? me = MintySettings.GetLocalPlayer();
		if (me == null)
		{
			return false;
		}
		foreach (RelicModel relic in me.Relics)
		{
			if (MintySettings.IsRelicDisabled(relic))
			{
				continue;
			}
			bool match = relic switch
			{
				PenNib pn => card.Type == CardType.Attack && pn.Status == RelicStatus.Active,
				Nunchaku nc => card.Type == CardType.Attack && nc.Status == RelicStatus.Active,
				TuningFork tf => card.Type == CardType.Skill && tf.Status == RelicStatus.Active,
				GalacticDust gd => ShouldShowGalacticDust(gd, card),
				ThrowingAxe ta => ta.Status == RelicStatus.Active,
				RainbowRing rr => card.Type == RainbowRingRemainingType(rr),
				_ => false,
			};
			if (match)
			{
				if (output == null)
				{
					return true;
				}
				output.Add((relic.Icon, relic.IconOutline));
			}
		}
		foreach (PowerModel power in me.Creature.Powers)
		{
			if (power is EchoFormPower ef && ShouldShowEchoForm(ef, card))
			{
				if (output == null)
				{
					return true;
				}
				output.Add((ef.Icon, null));
			}
		}
		return output != null && output.Count > 0;
	}

	private static bool ShouldShowGalacticDust(GalacticDust gd, CardModel card)
	{
		int threshold = gd.DynamicVars.Stars.IntValue;
		if (threshold <= 0 || card.CurrentStarCost <= 0)
		{
			return false;
		}
		return (gd.StarsSpent % threshold) + card.CurrentStarCost >= threshold;
	}

	private static CardType? RainbowRingRemainingType(RainbowRing rr)
	{
		if (rr.Status != RelicStatus.Normal)
		{
			return null;
		}
		int atk = Math.Min(1, rr.PortAttacksPlayedThisTurn);
		int skl = Math.Min(1, rr.PortSkillsPlayedThisTurn);
		int pwr = Math.Min(1, rr.PortPowersPlayedThisTurn);
		if (atk + skl + pwr != 2)
		{
			return null;
		}
		if (atk == 0) return CardType.Attack;
		if (skl == 0) return CardType.Skill;
		return CardType.Power;
	}

	private static bool ShouldShowEchoForm(EchoFormPower power, CardModel card)
	{
		if (card.Owner.Creature != power.Owner)
		{
			return false;
		}
		int firstPlayed = CombatManager.Instance.History.CardPlaysStarted
			.Count(e => e.Actor == power.Owner && e.CardPlay.IsFirstInSeries && e.HappenedThisTurn(power.CombatState));
		return firstPlayed < power.Amount;
	}

	// ── End Turn Button Relic Reminders ─────────────────────────────────────
	public static void OnEndTurnButtonReady(NEndTurnButton button)
	{
		try
		{
			if (button.GetNodeOrNull<HBoxContainer>(EndTurnNodeName) != null)
			{
				return;
			}
			var box = new HBoxContainer
			{
				Name = EndTurnNodeName,
				AnchorLeft = 0f,
				AnchorRight = 0f,
				AnchorTop = 1f,
				AnchorBottom = 1f,
				OffsetLeft = 10f,
				OffsetRight = 10f,
				OffsetTop = -4f,
				OffsetBottom = 46f,
				Alignment = BoxContainer.AlignmentMode.Center,
				MouseFilter = Control.MouseFilterEnum.Ignore,
				Visible = false,
			};
			box.AddThemeConstantOverride("separation", 6);
			button.AddChild(box);
			_endTurnButtons.Add(new WeakReference<NEndTurnButton>(button));
			RefreshEndTurnButton(button);
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "OnEndTurnButtonReady", ex);
		}
	}

	public static void OnEndTurnButtonExitTree(NEndTurnButton button)
	{
		for (int i = _endTurnButtons.Count - 1; i >= 0; i--)
		{
			if (!_endTurnButtons[i].TryGetTarget(out NEndTurnButton? target) || target == button || !GodotObject.IsInstanceValid(target))
			{
				_endTurnButtons.RemoveAt(i);
			}
		}
	}

	public static void NotifyEndTurnRemindersChanged()
	{
		for (int i = _endTurnButtons.Count - 1; i >= 0; i--)
		{
			if (!_endTurnButtons[i].TryGetTarget(out NEndTurnButton? button) || button == null || !GodotObject.IsInstanceValid(button))
			{
				_endTurnButtons.RemoveAt(i);
				continue;
			}
			RefreshEndTurnButton(button);
		}
	}

	private static void RefreshEndTurnButton(NEndTurnButton button)
	{
		try
		{
			HBoxContainer? box = button.GetNodeOrNull<HBoxContainer>(EndTurnNodeName);
			if (box == null)
			{
				return;
			}
			foreach (Node child in box.GetChildren())
			{
				box.RemoveChild(child);
				child.QueueFree();
			}
			if (!MintySettings.EndTurnButtonReminders)
			{
				box.Visible = false;
				return;
			}
			Player? me = MintySettings.GetLocalPlayer();
			ICombatState? cs = me?.Creature?.CombatState;
			if (me == null || cs == null || cs.CurrentSide != CombatSide.Player || !CombatManager.Instance.IsInProgress)
			{
				box.Visible = false;
				return;
			}
			foreach (RelicModel relic in me.Relics)
			{
				if (MintySettings.IsRelicDisabled(relic))
				{
					continue;
				}
				bool show = relic switch
				{
					PaelsEye or RippleBasin or Pocketwatch or DiamondDiadem or ArtOfWar => relic.Owner == me && me.Creature.IsAlive && relic.Status == RelicStatus.Active,
					PaelsTears or IceCream => relic.Owner == me && me.Creature.IsAlive && (me.PlayerCombatState?.Energy ?? 0) > 0,
					Orichalcum or FakeOrichalcum => me.Creature.IsAlive && me.Creature.Block <= 0,
					CloakClasp cc => PileType.Hand.GetPile(cc.Owner).Cards.Count > 0,
					_ => false,
				};
				if (show)
				{
					box.AddChild(new TextureRect
					{
						Texture = relic.Icon,
						ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
						StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
						CustomMinimumSize = new Vector2(44f, 44f),
						MouseFilter = Control.MouseFilterEnum.Ignore,
					});
				}
			}
			box.Visible = box.GetChildCount() > 0;
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "RefreshEndTurnButton", ex);
		}
	}

	// ── Rest Site Relic Reminders & HP Heal Preview ─────────────────────────
	public static void OnRestSiteButtonRefresh(NRestSiteButton button)
	{
		try
		{
			if (!_restButtons.Any(w => w.TryGetTarget(out var t) && t == button))
			{
				_restButtons.Add(new WeakReference<NRestSiteButton>(button));
			}
			RefreshRestSiteRelics(button);
			UpdateRestHealPreview(button);
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "OnRestSiteButtonRefresh", ex);
		}
	}

	public static void OnRestSiteButtonPressed(NRestSiteButton button)
	{
		try
		{
			Control parent = button.GetNodeOrNull<Control>("%Visuals") ?? button;
			Label? label = parent.FindChild(RestHealLabelName, true, false) as Label;
			if (label != null)
			{
				label.Visible = false;
				parent.RemoveChild(label);
				label.QueueFree();
			}
		}
		catch
		{
		}
	}

	public static void OnCreatureHealed(Creature creature)
	{
		if (!LocalContext.IsMe(creature) || CombatManager.Instance?.IsInProgress == true)
		{
			return;
		}
		for (int i = _restButtons.Count - 1; i >= 0; i--)
		{
			if (!_restButtons[i].TryGetTarget(out NRestSiteButton? btn) || btn == null || !GodotObject.IsInstanceValid(btn))
			{
				_restButtons.RemoveAt(i);
				continue;
			}
			UpdateRestHealPreview(btn);
		}
	}

	private static void RefreshRestSiteRelics(NRestSiteButton button)
	{
		VBoxContainer? col = button.GetNodeOrNull<VBoxContainer>(RestRelicNodeName);
		if (col == null)
		{
			col = new VBoxContainer
			{
				Name = RestRelicNodeName,
				AnchorLeft = 0f,
				AnchorRight = 0f,
				AnchorTop = 0f,
				AnchorBottom = 1f,
				OffsetLeft = -58f,
				OffsetRight = -10f,
				Alignment = BoxContainer.AlignmentMode.Begin,
				MouseFilter = Control.MouseFilterEnum.Ignore,
				Visible = false,
			};
			col.AddThemeConstantOverride("separation", 4);
			button.AddChild(col);
		}
		foreach (Node child in col.GetChildren())
		{
			col.RemoveChild(child);
			child.QueueFree();
		}
		if (!MintySettings.OutOfCombatReminders)
		{
			col.Visible = false;
			return;
		}
		RestSiteOption? option = null;
		try { option = button.Option; } catch { }
		if (option == null || !LocalContext.IsMe(option.PortOwner))
		{
			col.Visible = false;
			return;
		}
		bool isHeal = option.OptionId == "HEAL";
		foreach (RelicModel relic in option.PortOwner.Relics)
		{
			if (MintySettings.IsRelicDisabled(relic))
			{
				continue;
			}
			bool show = isHeal && (relic is TinyMailbox or RegalPillow or DreamCatcher or StoneHumidifier
				|| (relic is Pantograph && IsNextNodeBoss(option.PortOwner)));
			if (show)
			{
				col.AddChild(new TextureRect
				{
					Texture = relic.Icon,
					ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
					StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
					CustomMinimumSize = new Vector2(48f, 48f),
					MouseFilter = Control.MouseFilterEnum.Ignore,
				});
			}
		}
		col.Visible = col.GetChildCount() > 0;
	}

	private static void UpdateRestHealPreview(NRestSiteButton button)
	{
		RestSiteOption? option = null;
		try { option = button.Option; } catch { }
		if (option is not HealRestSiteOption)
		{
			return;
		}
		Control parent = button.GetNodeOrNull<Control>("%Visuals") ?? button;
		Label? label = parent.FindChild(RestHealLabelName, true, false) as Label;
		if (!MintySettings.RestHealPreview)
		{
			if (label != null) label.Visible = false;
			return;
		}
		if (label == null)
		{
			label = new Label
			{
				Name = RestHealLabelName,
				MouseFilter = Control.MouseFilterEnum.Ignore,
				AnchorLeft = 0f,
				AnchorRight = 1f,
				AnchorTop = 0f,
				AnchorBottom = 0f,
				OffsetLeft = 8f,
				OffsetRight = -8f,
				OffsetTop = -34f,
				OffsetBottom = -4f,
				HorizontalAlignment = HorizontalAlignment.Center,
			};
			label.AddThemeColorOverride("font_color", Colors.LightGreen);
			label.AddThemeColorOverride("font_outline_color", Colors.Black);
			label.AddThemeConstantOverride("outline_size", 6);
			label.AddThemeFontSizeOverride("font_size", 24);
			parent.AddChild(label);
		}
		Player player = option.PortOwner;
		if (!LocalContext.IsMe(player))
		{
			label.Visible = false;
			return;
		}
		int curHp = player.Creature.CurrentHp;
		int maxHp = player.Creature.MaxHp;
		decimal healAmt = HealRestSiteOption.GetBaseHealAmount(player.Creature);
		foreach (RelicModel relic in player.Relics)
		{
			if (!MintySettings.IsRelicDisabled(relic))
			{
				healAmt = relic.ModifyRestSiteHealAmount(player.Creature, healAmt);
			}
		}
		int healedHp = Math.Min(maxHp, curHp + Math.Max(0, (int)Math.Floor(healAmt)));
		foreach (StoneHumidifier sh in player.Relics.OfType<StoneHumidifier>())
		{
			if (!MintySettings.IsRelicDisabled(sh))
			{
				healedHp += (int)Math.Floor(sh.DynamicVars.MaxHp.BaseValue);
			}
		}
		label.Text = $"HP: {curHp} → {healedHp}";
		label.Visible = true;
	}

	private static bool IsNextNodeBoss(Player player)
	{
		var cur = player.RunState.CurrentMapPoint;
		return cur != null && player.RunState.Map.BossMapPoint.parents.Contains(cur);
	}

	// ── Card Reward Relic Reminders ─────────────────────────────────────────
	public static void RefreshCardRewardReminders(Control banner, int optionCount)
	{
		try
		{
			HBoxContainer? prev = banner.GetNodeOrNull<HBoxContainer>(RewardRelicNodeName);
			if (prev != null)
			{
				banner.RemoveChild(prev);
				prev.QueueFree();
			}
			if (!MintySettings.OutOfCombatReminders || optionCount == 0 || MintySettings.GetLocalPlayer() is not Player me)
			{
				return;
			}
			var relics = new List<RelicModel>();
			foreach (RelicModel r in me.Relics)
			{
				if (MintySettings.IsRelicDisabled(r))
				{
					continue;
				}
				if (r is BingBong or LuckyFysh || (r is BookOfFiveRings book && WouldBookHeal(book)))
				{
					relics.Add(r);
				}
			}
			if (relics.Count == 0)
			{
				return;
			}
			var row = new HBoxContainer
			{
				Name = RewardRelicNodeName,
				Alignment = BoxContainer.AlignmentMode.Center,
				MouseFilter = Control.MouseFilterEnum.Ignore,
			};
			row.AddThemeConstantOverride("separation", 8);
			banner.AddChild(row);
			row.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomWide);
			row.OffsetTop = -64f;
			row.OffsetBottom = 0f;
			foreach (RelicModel r in relics)
			{
				row.AddChild(new TextureRect
				{
					Texture = r.Icon,
					ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
					StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
					CustomMinimumSize = new Vector2(64f, 64f),
					MouseFilter = Control.MouseFilterEnum.Ignore,
				});
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "RefreshCardRewardReminders", ex);
		}
	}

	private static bool WouldBookHeal(BookOfFiveRings book)
	{
		Creature c = book.Owner.Creature;
		if (c.IsDead || c.CurrentHp >= c.MaxHp || book.DynamicVars.Heal.BaseValue <= 0)
		{
			return false;
		}
		int cardsAdded = 1 + book.Owner.Relics.OfType<BingBong>().Count(r => !MintySettings.IsRelicDisabled(r));
		return book.PortCardsAddedSinceLastTrigger + cardsAdded >= book.DynamicVars.Cards.IntValue;
	}

	// ── History Course Tooltip & Pulse ──────────────────────────────────────
	private static bool IsAppropriateForHistoryCourse(RelicModel relic, CardPlay cardPlay)
	{
		return cardPlay.Player == relic.Owner && cardPlay.Card.Type == CardType.Attack && !cardPlay.Card.IsDupe;
	}

	public static IEnumerable<IHoverTip> AppendHistoryCourseTip(RelicModel relic, IEnumerable<IHoverTip> baseTips)
	{
		if (!MintySettings.HistoryCourseTooltip || relic is not HistoryCourse)
		{
			return baseTips;
		}
		int? round = relic.Owner?.Creature?.CombatState?.RoundNumber;
		if (round == null)
		{
			return baseTips;
		}
		CardModel? card = CombatManager.Instance.History.CardPlaysFinished
			.LastOrDefault(e => e.PortRoundNumber == round.Value && IsAppropriateForHistoryCourse(relic, e.CardPlay))
			?.CardPlay.Card;
		if (card == null)
		{
			return baseTips;
		}
		var list = baseTips.ToList();
		list.Add(HoverTipFactory.FromCard(card));
		return list;
	}

	public static void OnCardPlayedForHistoryCourse(CardPlay cardPlay)
	{
		if (!MintySettings.HistoryCourseTooltip)
		{
			return;
		}
		HistoryCourse? hc = MintySettings.GetLocalPlayer()?.GetRelic<HistoryCourse>();
		if (hc != null && IsAppropriateForHistoryCourse(hc, cardPlay))
		{
			hc.Status = RelicStatus.Active;
		}
	}

	public static void OnHistoryCourseStopPulse(HistoryCourse? hc)
	{
		if (hc != null)
		{
			hc.Status = RelicStatus.Normal;
		}
	}

	public static void OnCombatEndForHistoryCourse()
	{
		HistoryCourse? hc = MintySettings.GetLocalPlayer()?.GetRelic<HistoryCourse>();
		if (hc != null)
		{
			hc.Status = RelicStatus.Normal;
		}
	}
}
