using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.ValueProps;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Port of Minty-Spire-2 FasterShufflePatch and TwoAmountPowers (zero Harmony/transpiler, NativeAOT-safe).
/// </summary>
internal static class MintyCombatTweaks
{
	private const string SecondAmountLabelName = "MintyAmount2Label";
	private static readonly ConditionalWeakTable<PowerModel, HashSet<NPower>> _displays = new();
	private static readonly HashSet<Type> _supportedTypes = new()
	{
		typeof(PanachePower),
		typeof(TheBombPower),
		typeof(VoidFormPower),
		typeof(JugglingPower),
		typeof(PaleBlueDotPower),
		typeof(VulnerablePower),
		typeof(WeakPower),
		typeof(ToricToughnessPower),
		typeof(InfernoPower),
		typeof(CrimsonMantlePower),
		typeof(UnmovablePower),
		typeof(FeralPower),
	};

	public static float GetShuffleDelay(float normalDelay)
	{
		return MintySettings.FasterShuffle ? normalDelay * MintySettings.ShuffleSpeedMultiplier : normalDelay;
	}

	private static bool Handles(PowerModel? power)
	{
		return power != null && _supportedTypes.Contains(power.GetType());
	}

	public static void SubscribePower(NPower npower, PowerModel? model)
	{
		if (Handles(model) && model != null)
		{
			_displays.GetOrCreateValue(model).Add(npower);
		}
	}

	public static void UnsubscribePower(NPower npower, PowerModel? model)
	{
		if (model != null && _displays.TryGetValue(model, out HashSet<NPower>? set))
		{
			set.Remove(npower);
			if (set.Count == 0)
			{
				_displays.Remove(model);
			}
		}
	}

	public static void RefreshPowerDisplays(PowerModel power)
	{
		try
		{
			if (!_displays.TryGetValue(power, out HashSet<NPower>? set))
			{
				return;
			}
			foreach (NPower display in set.ToArray())
			{
				if (GodotObject.IsInstanceValid(display) && display.IsNodeReady() && display.Model == power)
				{
					display.PortRefreshAmount();
				}
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "RefreshPowerDisplays", ex);
		}
	}

	public static void RefreshVulnWeakOnDebilitateRemoval(PowerModel removed)
	{
		if (removed is not DebilitatePower || removed.Owner == null)
		{
			return;
		}
		foreach (PowerModel p in removed.Owner.Powers)
		{
			if (p is VulnerablePower or WeakPower)
			{
				RefreshPowerDisplays(p);
			}
		}
	}

	public static void RefreshSecondAmount(NPower npower, PowerModel? power, MegaLabel? amountLabel)
	{
		try
		{
			if (!npower.IsNodeReady() || amountLabel == null)
			{
				return;
			}
			MegaLabel? secondLabel = npower.GetNodeOrNull<MegaLabel>(SecondAmountLabelName);
			if (secondLabel != null)
			{
				secondLabel.Visible = false;
			}
			if (!MintySettings.TwoAmountPowers || !Handles(power) || power == null)
			{
				return;
			}

			(string? amount1, string? amount2, Color? color2) = ComputeAmounts(power);
			if (!string.IsNullOrEmpty(amount1))
			{
				amountLabel.SetTextAutoSize(amount1);
			}
			if (string.IsNullOrEmpty(amount2))
			{
				return;
			}

			if (secondLabel == null)
			{
				secondLabel = (MegaLabel)amountLabel.Duplicate();
				secondLabel.Name = SecondAmountLabelName;
				secondLabel.UniqueNameInOwner = false;
				npower.AddChild(secondLabel);
				npower.MoveChild(secondLabel, amountLabel.GetIndex());
			}
			secondLabel.Visible = true;
			secondLabel.AddThemeColorOverride(ThemeConstants.Label.FontColor, color2 ?? power.AmountLabelColor);
			secondLabel.SetTextAutoSize(amount2);
			int fontSize = secondLabel.GetThemeFontSize(ThemeConstants.Label.FontSize);
			secondLabel.Position = amountLabel.Position + new Vector2(0f, -(fontSize + 2f));
		}
		catch (Exception ex)
		{
			PortLog.Error("MINTY", "RefreshSecondAmount", ex);
		}
	}

	private static Creature? GetLocalOpponent(Creature owner)
	{
		return owner.IsEnemy ? LocalContext.GetMe(owner.CombatState)?.Creature : null;
	}

	private static (string? amount1, string? amount2, Color? color2) ComputeAmounts(PowerModel power)
	{
		switch (power)
		{
		case PanachePower:
			return (null, power.Amount.ToString(), null);
		case TheBombPower:
			return (null, power.DynamicVars.Damage.IntValue.ToString(), null);
		case VoidFormPower vf:
		{
			int left = Math.Max(0, vf.Amount - vf.PortCardsPlayedThisTurn);
			return ($"{left}/{vf.Amount}", null, null);
		}
		case JugglingPower jp:
			return (null, jp.PortAttacksPlayedThisTurn.ToString(), null);
		case PaleBlueDotPower:
		{
			int count = CombatManager.Instance.History.CardPlaysFinished.Count(c =>
				c.HappenedThisTurn(power.CombatState) && c.CardPlay.Player == power.Owner.Player);
			int threshold = power.DynamicVars[PaleBlueDotPower.cardPlayThresholdKey].IntValue;
			return (null, $"{count}/{threshold}", null);
		}
		case VulnerablePower:
		{
			decimal mult = power.ModifyDamageMultiplicative(power.Owner, 1m, ValueProp.Move, GetLocalOpponent(power.Owner), null, null);
			decimal baseVal = power.DynamicVars.TryGetValue("DamageIncrease", out var dv) ? dv.BaseValue : 1.5m;
			if (mult != baseVal)
			{
				return (null, ((mult - 1m) * 100m).ToString("0.##") + "%", null);
			}
			return (null, string.Empty, null);
		}
		case WeakPower:
		{
			decimal mult = power.ModifyDamageMultiplicative(GetLocalOpponent(power.Owner), 1m, ValueProp.Move, power.Owner, null, null);
			decimal baseVal = power.DynamicVars.TryGetValue("DamageDecrease", out var dv) ? dv.BaseValue : 0.75m;
			if (mult != baseVal)
			{
				return (null, ((1m - mult) * 100m).ToString("0.##") + "%", null);
			}
			return (null, string.Empty, null);
		}
		case ToricToughnessPower:
			return (null, power.DynamicVars.Block.IntValue.ToString(), null);
		case InfernoPower:
		{
			int selfDmg = power.DynamicVars.TryGetValue("SelfDamage", out var dv) ? dv.IntValue : 0;
			return selfDmg != 0 ? (null, selfDmg.ToString(), StsColors.red) : (null, string.Empty, null);
		}
		case CrimsonMantlePower:
		{
			int selfDmg = power.DynamicVars.TryGetValue("SelfDamage", out var dv) ? dv.IntValue : 0;
			return selfDmg != 0 ? (null, selfDmg.ToString(), StsColors.red) : (null, string.Empty, null);
		}
		case UnmovablePower:
		{
			int usesLeft = power.Amount - CombatManager.Instance.History.Entries
				.OfType<BlockGainedEntry>()
				.Where(e => e.HappenedThisTurn(power.CombatState) && e.CardPlay != null && e.CardPlay.Player.Creature == power.Owner && e.Props.IsCardOrMonsterMove())
				.Select(e => e.CardPlay)
				.Distinct()
				.Count();
			return ($"{Math.Max(0, usesLeft)}/{power.DisplayAmount}", null, null);
		}
		case FeralPower:
			return ($"{power.DisplayAmount}/{power.Amount}", null, null);
		default:
			return (null, null, null);
		}
	}
}
