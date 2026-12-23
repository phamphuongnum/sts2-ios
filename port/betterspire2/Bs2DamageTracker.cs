using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.ValueProps;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Port of BetterSpire2 DamageTracker + IntentLabelPatch.
/// Zero reflection, zero Harmony, zero Godot subclass.
/// </summary>
internal static class Bs2DamageTracker
{
	private const ulong ThrottleIntervalMs = 200UL;
	private static readonly Dictionary<Creature, Label> _labels = new();
	private static Font? _cachedFont;
	private static ulong _lastRecalcMs;
	private static bool _dragging;
	private static Vector2 _dragStartMousePos;
	private static Vector2 _dragStartOffset;
	private static string? _dragKey;

	public static void ApplyMultiHitTotal(AbstractIntent? intent, Creature? owner, IEnumerable<Creature>? targets, MegaRichTextLabel? valueLabel)
	{
		try
		{
			if (!Bs2Settings.MultiHitTotals || intent is not AttackIntent attackIntent || owner == null || targets == null || valueLabel == null)
			{
				return;
			}
			int singleDamage = attackIntent.GetSingleDamage(targets, owner);
			int totalDamage = attackIntent.GetTotalDamage(targets, owner);
			if (singleDamage > 0 && totalDamage > singleDamage)
			{
				string text = valueLabel.Text?.Trim() ?? string.Empty;
				if (!text.Contains('('))
				{
					valueLabel.Text = $"{text} ({totalDamage})";
				}
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "DamageTracker.ApplyMultiHitTotal", ex);
		}
	}

	public static void RecalculateThrottled()
	{
		ulong now = Time.GetTicksMsec();
		if (now - _lastRecalcMs < ThrottleIntervalMs)
		{
			return;
		}
		_lastRecalcMs = now;
		Recalculate();
	}

	public static void ResetDragOffset()
	{
		Bs2Settings.DamageOffsets.Clear();
		Bs2Settings.SaveLayout();
		Recalculate();
	}

	public static void HandleInput(InputEvent inputEvent)
	{
		try
		{
			if (_labels.Count == 0)
			{
				return;
			}
			if (inputEvent is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
			{
				if (mb.Pressed && !_dragging)
				{
					foreach (KeyValuePair<Creature, Label> kv in _labels)
					{
						Label label = kv.Value;
						if (label != null && GodotObject.IsInstanceValid(label) && label.Visible)
						{
							var rect = new Rect2(label.GlobalPosition, label.Size);
							if (rect.HasPoint(mb.Position))
							{
								_dragging = true;
								_dragStartMousePos = mb.Position;
								_dragKey = GetOffsetKey(kv.Key);
								_dragStartOffset = Bs2Settings.DamageOffsets.TryGetValue(_dragKey, out Vector2 existing) ? existing : Vector2.Zero;
								break;
							}
						}
					}
				}
				else if (!mb.Pressed && _dragging)
				{
					_dragging = false;
					_dragKey = null;
					Bs2Settings.SaveLayout();
				}
			}
			else if (inputEvent is InputEventMouseMotion mm && _dragging && _dragKey != null)
			{
				Bs2Settings.DamageOffsets[_dragKey] = _dragStartOffset + (mm.Position - _dragStartMousePos);
				Recalculate();
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "DamageTracker.HandleInput", ex);
		}
	}

	public static void Recalculate()
	{
		try
		{
			if (!Bs2Settings.PlayerDamageTotal)
			{
				Hide();
				return;
			}
			if (NCapstoneContainer.Instance is { InUse: true })
			{
				Hide();
				return;
			}
			if (NOverlayStack.Instance is { ScreenCount: > 0 })
			{
				Hide();
				return;
			}
			if (NMapScreen.Instance is { Visible: true })
			{
				Hide();
				return;
			}
			CombatManager combatManager = CombatManager.Instance;
			CombatState? state = combatManager?.DebugOnlyGetState();
			if (combatManager == null || state == null)
			{
				Hide();
				return;
			}
			if (combatManager.EndingPlayerTurnPhaseOne || combatManager.EndingPlayerTurnPhaseTwo || combatManager.IsEnemyTurnStarted)
			{
				return;
			}

			IReadOnlyList<Creature> playerCreatures = state.PlayerCreatures;
			int accelerantBonus = 0;
			foreach (Creature c in playerCreatures)
			{
				if (!c.IsDead && !c.IsPet && c.IsPlayer)
				{
					AccelerantPower? acc = c.GetPower<AccelerantPower>();
					if (acc != null)
					{
						accelerantBonus += acc.Amount;
					}
				}
			}

			var simEnemyHp = new Dictionary<Creature, int>();
			var simEnemyBlock = new Dictionary<Creature, int>();
			var simEnemyShellBudget = new Dictionary<Creature, int>();
			var shellMax = new Dictionary<Creature, int>();
			var simEnemyHardToKillCap = new Dictionary<Creature, int>();
			var simEnemyIntangibleCap = new Dictionary<Creature, int>();
			foreach (Creature enemy in state.Enemies)
			{
				if (!enemy.IsDead && enemy.Monster != null)
				{
					simEnemyHp[enemy] = enemy.CurrentHp;
					simEnemyBlock[enemy] = Math.Max(0, enemy.Block);
					HardToKillPower? htk = enemy.GetPower<HardToKillPower>();
					simEnemyHardToKillCap[enemy] = htk != null && htk.Amount > 0 ? htk.Amount : int.MaxValue;
					simEnemyIntangibleCap[enemy] = enemy.GetPower<IntangiblePower>() != null ? 1 : int.MaxValue;
					HardenedShellPower? hs = enemy.GetPower<HardenedShellPower>();
					simEnemyShellBudget[enemy] = hs != null && hs.Amount > 0 ? Math.Max(0, hs.DisplayAmount) : int.MaxValue;
					shellMax[enemy] = hs != null && hs.Amount > 0 ? hs.Amount : int.MaxValue;
				}
			}

			var fatalEnemies = new HashSet<Creature>();
			void ApplyEnemyDamage(Creature enemy, int rawDmg, bool unblockable)
			{
				if (fatalEnemies.Contains(enemy) || !simEnemyHp.ContainsKey(enemy))
				{
					return;
				}
				int rem = rawDmg;
				if (!unblockable)
				{
					int blocked = Math.Min(simEnemyBlock[enemy], rem);
					simEnemyBlock[enemy] -= blocked;
					rem -= blocked;
				}
				if (rem <= 0)
				{
					return;
				}
				int dmg = Math.Min(rem, simEnemyIntangibleCap[enemy]);
				dmg = Math.Min(dmg, simEnemyHardToKillCap[enemy]);
				dmg = Math.Min(dmg, simEnemyShellBudget[enemy]);
				simEnemyShellBudget[enemy] = Math.Max(0, simEnemyShellBudget[enemy] - dmg);
				simEnemyHp[enemy] -= dmg;
				if (simEnemyHp[enemy] <= 0)
				{
					fatalEnemies.Add(enemy);
				}
			}

			foreach (Creature playerCreature in playerCreatures)
			{
				if (playerCreature.IsDead || playerCreature.IsPet || !playerCreature.IsPlayer)
				{
					continue;
				}
				// HailstormPower
				HailstormPower? hail = playerCreature.GetPower<HailstormPower>();
				if (hail != null && hail.Amount > 0)
				{
					int reqFrost = hail.DynamicVars.TryGetValue("FrostOrbs", out DynamicVar? frostVar) ? (int)frostVar.BaseValue : 1;
					int frostCount = 0;
					IReadOnlyList<OrbModel>? orbs = playerCreature.Player?.PlayerCombatState?.OrbQueue?.Orbs;
					if (orbs != null)
					{
						foreach (OrbModel orb in orbs)
						{
							if (orb is FrostOrb)
							{
								frostCount++;
							}
						}
					}
					if (frostCount >= reqFrost)
					{
						foreach (Creature enemy in state.Enemies)
						{
							if (!enemy.IsDead && enemy.Monster != null && enemy.IsHittable)
							{
								ApplyEnemyDamage(enemy, hail.Amount, unblockable: false);
							}
						}
					}
				}
				// Lightning orbs when only 1 living hittable enemy remains
				IReadOnlyList<OrbModel>? orbList = playerCreature.Player?.PlayerCombatState?.OrbQueue?.Orbs;
				if (orbList != null && orbList.Count > 0)
				{
					Creature? soleTarget = null;
					int livingCount = 0;
					foreach (Creature enemy in state.Enemies)
					{
						if (!enemy.IsDead && enemy.Monster != null && enemy.IsHittable && !fatalEnemies.Contains(enemy))
						{
							livingCount++;
							soleTarget = enemy;
							if (livingCount > 1)
							{
								break;
							}
						}
					}
					if (livingCount == 1 && soleTarget != null)
					{
						bool hasCables = playerCreature.Player?.Relics?.OfType<GoldPlatedCables>().Any() == true;
						for (int i = 0; i < orbList.Count; i++)
						{
							if (orbList[i] is not LightningOrb lightning)
							{
								continue;
							}
							int dmg = Math.Max(0, (int)lightning.PassiveVal);
							int times = hasCables && i == 0 ? 2 : 1;
							for (int j = 0; j < times; j++)
							{
								ApplyEnemyDamage(soleTarget, dmg, unblockable: false);
								if (fatalEnemies.Contains(soleTarget))
								{
									break;
								}
							}
							if (fatalEnemies.Contains(soleTarget))
							{
								break;
							}
						}
					}
				}
				// InfernoPower
				InfernoPower? inferno = playerCreature.GetPower<InfernoPower>();
				if (inferno != null && inferno.Amount > 0)
				{
					int triggers = CountInfernoTriggers(playerCreature, combatManager, state);
					if (triggers > 0)
					{
						int totalInferno = inferno.Amount * triggers;
						foreach (Creature enemy in state.Enemies)
						{
							if (!enemy.IsDead && enemy.Monster != null && enemy.IsHittable)
							{
								ApplyEnemyDamage(enemy, totalInferno, unblockable: false);
							}
						}
					}
				}
			}

			foreach (Creature enemy in state.Enemies)
			{
				if (!enemy.IsDead && enemy.Monster != null && !fatalEnemies.Contains(enemy))
				{
					simEnemyShellBudget[enemy] = shellMax[enemy];
				}
			}
			// Poison ticks
			foreach (Creature enemy in state.Enemies)
			{
				if (enemy.IsDead || enemy.Monster == null || fatalEnemies.Contains(enemy))
				{
					continue;
				}
				PoisonPower? poison = enemy.GetPower<PoisonPower>();
				if (poison == null || poison.Amount <= 0)
				{
					continue;
				}
				int ticks = Math.Min(poison.Amount, 1 + accelerantBonus);
				int curPoison = poison.Amount;
				for (int k = 0; k < ticks; k++)
				{
					ApplyEnemyDamage(enemy, curPoison, unblockable: true);
					if (fatalEnemies.Contains(enemy))
					{
						break;
					}
					curPoison = Math.Max(0, curPoison - 1);
				}
			}
			// Secondary enemies die if all primary enemies die
			if (!state.Enemies.Any(e => !e.IsDead && e.Monster != null && e.IsPrimaryEnemy && !fatalEnemies.Contains(e)))
			{
				foreach (Creature enemy in state.Enemies)
				{
					if (!enemy.IsDead && enemy.Monster != null && enemy.IsSecondaryEnemy)
					{
						fatalEnemies.Add(enemy);
					}
				}
			}

			var survivingEnemies = new List<Creature>();
			foreach (Creature enemy in state.Enemies)
			{
				if (!enemy.IsDead && enemy.Monster != null && !fatalEnemies.Contains(enemy))
				{
					survivingEnemies.Add(enemy);
				}
			}

			Creature? interceptor = null;
			foreach (Creature pc in playerCreatures)
			{
				if (!pc.IsDead && !pc.IsPet && pc.GetPower<InterceptPower>() != null)
				{
					interceptor = pc;
					break;
				}
			}

			var activeCreatures = new HashSet<Creature>();
			foreach (Creature playerCreature in playerCreatures)
			{
				if (playerCreature.IsDead || playerCreature.IsPet || !playerCreature.IsPlayer || playerCreature.Player == null)
				{
					continue;
				}
				var attacks = new List<(Creature enemy, int damage)>();
				if (interceptor == null || interceptor == playerCreature)
				{
					foreach (Creature enemy in survivingEnemies)
					{
						if (enemy.Monster?.NextMove == null)
						{
							continue;
						}
						foreach (AbstractIntent intent in enemy.Monster.NextMove.Intents)
						{
							if (intent is AttackIntent { DamageCalc: not null } attackIntent)
							{
								decimal baseDmg = attackIntent.DamageCalc();
								decimal modified = Hook.ModifyDamage(
									playerCreature.Player.RunState,
									state,
									playerCreature,
									enemy,
									baseDmg,
									ValueProp.Move,
									null,
									null,
									ModifyDamageHookType.All,
									CardPreviewMode.None,
									out _);
								int dmg = Math.Max(0, (int)modified);
								for (int r = 0; r < attackIntent.Repeats; r++)
								{
									attacks.Add((enemy, dmg));
								}
							}
						}
					}
				}

				Creature? pet = playerCreature.Pets?.FirstOrDefault(p => !p.IsDead);
				var blockableDebuffs = new List<(Creature target, int damage)>();
				var unblockableDebuffs = new List<(Creature target, int damage)>();
				CollectEndTurnDebuffs(playerCreature, pet, blockableDebuffs, unblockableDebuffs);

				int totalRaw = blockableDebuffs.Sum(d => d.damage) + unblockableDebuffs.Sum(d => d.damage) + attacks.Sum(h => h.damage);
				if (totalRaw <= 0)
				{
					continue;
				}

				int block = playerCreature.Block + ComputeEndTurnBonusBlock(playerCreature, combatManager, state);
				bool petCanAbsorb = pet != null && !pet.IsDead && pet.MaxHp > 0 && (pet.Monster == null || pet.Monster.IsHealthBarVisible);
				int petHp = petCanAbsorb && pet != null ? pet.CurrentHp : 0;
				int petBlock = petCanAbsorb && pet != null ? pet.Block : 0;
				int petDmgTaken = 0;
				int playerDmgTaken = 0;

				bool hasIntangible = playerCreature.GetPower<IntangiblePower>() != null;
				bool hasTungstenRod = playerCreature.Player.Relics?.OfType<TungstenRod>().Any() == true;
				int remnantCap = int.MaxValue;
				BeatingRemnant? remnant = playerCreature.Player.Relics?.OfType<BeatingRemnant>().FirstOrDefault();
				if (remnant != null)
				{
					int maxLoss = remnant.DynamicVars.TryGetValue("MaxHpLoss", out DynamicVar? lossVar) ? (int)lossVar.BaseValue : 20;
					int received = (int)remnant.PortDamageReceivedThisTurn;
					remnantCap = Math.Max(0, maxLoss - received);
				}

				foreach ((Creature target, int dmg) in blockableDebuffs)
				{
					int amt = hasIntangible && !target.IsPet ? Math.Min(dmg, 1) : dmg;
					if (target.IsPet)
					{
						int b = Math.Min(petBlock, amt);
						petBlock -= b;
						int rem = amt - b;
						petHp -= rem;
						petDmgTaken += rem;
					}
					else
					{
						int b = Math.Min(block, amt);
						block -= b;
						int rem = amt - b;
						if (rem > 0 && hasTungstenRod)
						{
							rem = Math.Max(rem - 1, 0);
						}
						rem = Math.Min(rem, remnantCap);
						remnantCap -= rem;
						playerDmgTaken += rem;
					}
				}
				foreach ((Creature target, int dmg) in unblockableDebuffs)
				{
					int amt = hasIntangible && !target.IsPet ? Math.Min(dmg, 1) : dmg;
					if (target.IsPet)
					{
						petHp -= amt;
						petDmgTaken += amt;
					}
					else
					{
						if (amt > 0 && hasTungstenRod)
						{
							amt = Math.Max(amt - 1, 0);
						}
						amt = Math.Min(amt, remnantCap);
						remnantCap -= amt;
						playerDmgTaken += amt;
					}
				}
				foreach ((Creature _, int dmg) in attacks)
				{
					int amt = hasIntangible ? Math.Min(dmg, 1) : dmg;
					int b = Math.Min(block, amt);
					block -= b;
					amt -= b;
					if (petHp > 0 && amt > 0)
					{
						int absorbed = Math.Min(petHp, amt);
						petHp -= absorbed;
						petDmgTaken += absorbed;
						amt -= absorbed;
					}
					if (amt > 0 && hasTungstenRod)
					{
						amt = Math.Max(amt - 1, 0);
					}
					amt = Math.Min(amt, remnantCap);
					remnantCap -= amt;
					playerDmgTaken += amt;
				}

				int regen = playerCreature.GetPower<RegenPower>() is { Amount: > 0 } regenPower ? regenPower.Amount : 0;
				activeCreatures.Add(playerCreature);
				if (playerDmgTaken > 0)
				{
					string text = Bs2Settings.ShowExpectedHp
						? $"{playerDmgTaken} ({Math.Min(playerCreature.CurrentHp - playerDmgTaken + regen, playerCreature.MaxHp)})"
						: playerDmgTaken.ToString();
					ShowLabel(playerCreature, text, new Color(1f, 0.3f, 0.3f, 1f));
				}
				else if (Bs2Settings.ShowExpectedHp && regen > 0)
				{
					ShowLabel(playerCreature, $"0 ({Math.Min(playerCreature.CurrentHp + regen, playerCreature.MaxHp)})", new Color(0.3f, 1f, 0.3f, 1f));
				}
				else
				{
					ShowLabel(playerCreature, "0", new Color(0.3f, 1f, 0.3f, 1f));
				}

				if (petCanAbsorb && pet != null && petDmgTaken > 0)
				{
					activeCreatures.Add(pet);
					ShowLabel(pet, petDmgTaken.ToString(), new Color(1f, 0.6f, 0.2f, 1f));
				}
			}

			var toRemove = _labels.Keys.Where(c => !activeCreatures.Contains(c)).ToList();
			foreach (Creature c in toRemove)
			{
				RemoveLabel(c);
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "DamageTracker.Recalculate", ex);
		}
	}

	private static int ComputeEndTurnBonusBlock(Creature playerCreature, CombatManager combatManager, CombatState state)
	{
		int bonus = 0;
		Player? p = playerCreature.Player;
		if (p == null)
		{
			return 0;
		}
		if (playerCreature.Block == 0 && p.Relics != null)
		{
			if (p.Relics.OfType<Orichalcum>().Any())
			{
				bonus += 6;
			}
			if (p.Relics.OfType<FakeOrichalcum>().Any())
			{
				bonus += 3;
			}
		}
		RippleBasin? basin = p.Relics?.OfType<RippleBasin>().FirstOrDefault();
		if (basin != null
			&& !combatManager.History.CardPlaysFinished.Any(e => e.HappenedThisTurn(state) && e.CardPlay.Card.Type == CardType.Attack && e.CardPlay.Card.Owner == p)
			&& basin.DynamicVars.TryGetValue("Block", out DynamicVar? basinBlock))
		{
			bonus += (int)basinBlock.BaseValue;
		}
		PlatingPower? plating = playerCreature.GetPower<PlatingPower>();
		if (plating != null && plating.Amount > 0)
		{
			bonus += plating.Amount;
		}
		CloakClasp? cloak = p.Relics?.OfType<CloakClasp>().FirstOrDefault();
		if (cloak != null)
		{
			int handCount = p.PlayerCombatState?.Hand?.Cards?.Count ?? 0;
			if (handCount > 0)
			{
				int perCard = cloak.DynamicVars.TryGetValue("Block", out DynamicVar? cloakBlock) ? (int)cloakBlock.BaseValue : 1;
				bonus += handCount * perCard;
			}
		}
		IReadOnlyList<OrbModel>? orbs = p.PlayerCombatState?.OrbQueue?.Orbs;
		if (orbs != null)
		{
			bool hasCables = p.Relics?.OfType<GoldPlatedCables>().Any() == true;
			for (int i = 0; i < orbs.Count; i++)
			{
				if (orbs[i] is FrostOrb frost)
				{
					int times = hasCables && i == 0 ? 2 : 1;
					bonus += Math.Max((int)frost.PassiveVal, 0) * times;
				}
			}
		}
		bonus += GetHibernateSharedFrostBlock(p, state.Players);
		return bonus;
	}

	private static void CollectEndTurnDebuffs(Creature playerCreature, Creature? pet, List<(Creature target, int damage)> blockable, List<(Creature target, int damage)> unblockable)
	{
		Creature?[] targets = pet != null ? new Creature?[] { playerCreature, pet } : new Creature?[] { playerCreature };
		foreach (Creature? c in targets)
		{
			if (c == null || c.IsDead)
			{
				continue;
			}
			ConstrictPower? constrict = c.GetPower<ConstrictPower>();
			if (constrict != null && constrict.Amount > 0)
			{
				blockable.Add((c, constrict.Amount));
			}
			DemisePower? demise = c.GetPower<DemisePower>();
			if (demise != null && demise.Amount > 0)
			{
				unblockable.Add((c, demise.Amount));
			}
			foreach (MagicBombPower bomb in c.GetPowerInstances<MagicBombPower>())
			{
				if (bomb.Amount > 0 && bomb.Applier != null && !bomb.Applier.IsDead)
				{
					blockable.Add((c, bomb.Amount));
				}
			}
			DisintegrationPower? disint = c.GetPower<DisintegrationPower>();
			if (disint != null && disint.Amount > 0)
			{
				blockable.Add((c, disint.Amount));
			}
		}
		if (playerCreature.Player?.PlayerCombatState?.Hand?.Cards != null)
		{
			foreach (CardModel card in playerCreature.Player.PlayerCombatState.Hand.Cards)
			{
				if (!card.HasTurnEndInHandEffect)
				{
					continue;
				}
				if (card.DynamicVars.TryGetValue("Damage", out DynamicVar? dmgVar) && (int)dmgVar.BaseValue > 0)
				{
					blockable.Add((playerCreature, (int)dmgVar.BaseValue));
				}
				else if (card.DynamicVars.TryGetValue("HpLoss", out DynamicVar? hpVar) && (int)hpVar.BaseValue > 0)
				{
					unblockable.Add((playerCreature, (int)hpVar.BaseValue));
				}
			}
		}
	}

	private static int CountInfernoTriggers(Creature player, CombatManager combatManager, CombatState state)
	{
		bool hasIntangible = player.GetPower<IntangiblePower>() != null;
		int block = player.Block + ComputeEndTurnBonusBlock(player, combatManager, state);
		var blockable = new List<(Creature target, int damage)>();
		var unblockable = new List<(Creature target, int damage)>();
		CollectEndTurnDebuffs(player, null, blockable, unblockable);
		int triggers = 0;
		foreach ((Creature _, int dmg) in blockable)
		{
			int amt = hasIntangible ? Math.Min(dmg, 1) : dmg;
			int b = Math.Min(block, amt);
			block -= b;
			amt -= b;
			if (amt > 0)
			{
				triggers++;
			}
		}
		foreach ((Creature _, int dmg) in unblockable)
		{
			int amt = hasIntangible ? Math.Min(dmg, 1) : dmg;
			if (amt > 0)
			{
				triggers++;
			}
		}
		return triggers;
	}

	private static int GetHibernateSharedFrostBlock(Player self, IReadOnlyList<Player> allPlayers)
	{
		int total = 0;
		foreach (Player other in allPlayers)
		{
			if (other == self || other.Creature == null || other.Creature.GetPower<HibernatePower>() == null)
			{
				continue;
			}
			IReadOnlyList<OrbModel>? orbs = other.PlayerCombatState?.OrbQueue?.Orbs;
			if (orbs == null)
			{
				continue;
			}
			bool hasCables = other.Relics?.OfType<GoldPlatedCables>().Any() == true;
			for (int i = 0; i < orbs.Count; i++)
			{
				if (orbs[i] is FrostOrb frost)
				{
					int times = hasCables && i == 0 ? 2 : 1;
					total += Math.Max((int)frost.PassiveVal, 0) * times;
				}
			}
		}
		return total;
	}

	private static string GetOffsetKey(Creature creature)
	{
		if (creature.Player != null)
		{
			return $"p{creature.Player.NetId}";
		}
		if (creature.PetOwner != null)
		{
			return $"pet{creature.PetOwner.NetId}";
		}
		return "unknown";
	}

	private static Vector2 GetOffset(Creature creature)
	{
		return Bs2Settings.DamageOffsets.TryGetValue(GetOffsetKey(creature), out Vector2 v) ? v : Vector2.Zero;
	}

	private static void ShowLabel(Creature creature, string text, Color color)
	{
		NCombatRoom? room = NCombatRoom.Instance;
		if (room == null)
		{
			return;
		}
		if (!_labels.TryGetValue(creature, out Label? label) || label == null || !GodotObject.IsInstanceValid(label))
		{
			label = CreateLabel(room);
			_labels[creature] = label;
		}
		label.Text = text;
		label.AddThemeColorOverride("font_color", color);
		label.Visible = true;
		NCreature? creatureNode = room.GetCreatureNode(creature);
		if (creatureNode != null)
		{
			Vector2 offset = GetOffset(creature);
			label.GlobalPosition = new Vector2(creatureNode.GlobalPosition.X + 10f + offset.X, creatureNode.GlobalPosition.Y - 320f + offset.Y);
		}
	}

	public static void Hide()
	{
		foreach (Label label in _labels.Values)
		{
			if (label != null && GodotObject.IsInstanceValid(label))
			{
				label.QueueFree();
			}
		}
		_labels.Clear();
		_cachedFont = null;
	}

	private static void RemoveLabel(Creature creature)
	{
		if (_labels.TryGetValue(creature, out Label? label))
		{
			if (label != null && GodotObject.IsInstanceValid(label))
			{
				label.QueueFree();
			}
			_labels.Remove(creature);
		}
	}

	private static Label CreateLabel(Node parent)
	{
		var label = new Label
		{
			HorizontalAlignment = HorizontalAlignment.Center,
			ZIndex = 100,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		if (_cachedFont != null && !GodotObject.IsInstanceValid(_cachedFont))
		{
			_cachedFont = null;
		}
		_cachedFont ??= FindGameFont(parent);
		if (_cachedFont != null)
		{
			label.AddThemeFontOverride("font", _cachedFont);
		}
		label.AddThemeColorOverride("font_color", new Color(1f, 0.3f, 0.3f, 1f));
		label.AddThemeFontSizeOverride("font_size", 36);
		label.AddThemeConstantOverride("outline_size", 8);
		label.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 1f));
		parent.AddChild(label);
		return label;
	}

	private static Font? FindGameFont(Node root)
	{
		foreach (Node child in root.GetChildren())
		{
			if (child is NCreature { IntentContainer: { } container })
			{
				foreach (Node ic in container.GetChildren())
				{
					if (ic is not NIntent)
					{
						continue;
					}
					Control? valueNode = ic.GetNodeOrNull<Control>("%Value");
					if (valueNode is RichTextLabel r)
					{
						Font? f = r.GetThemeFont("normal_font");
						if (f != null)
						{
							return f;
						}
					}
					else if (valueNode is Label l)
					{
						Font? f = l.GetThemeFont("font");
						if (f != null)
						{
							return f;
						}
					}
				}
			}
		}
		return null;
	}
}
