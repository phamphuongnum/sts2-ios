using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Screens;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Prevents a moving reward row from being accidentally claimed under the player's finger on touchscreens.
/// While NRewardsScreen fades in or for 150 ms after any NRewardButton jumps >= 8 px, MouseFilter is
/// temporarily set to Ignore and then cleanly restored. Strongly typed with zero reflection.
/// </summary>
internal static class PortRewardTapGuard
{
	private const double JumpHoldMs = 150.0;
	private const float JumpDistanceSq = 64f;
	private const float StillEpsilonSq = 0.25f;

	private sealed class ScreenState
	{
		public readonly Control? RewardsNode;
		public readonly Control Container;
		public Dictionary<ulong, Vector2> LastPositions = new();
		public readonly Dictionary<ulong, double> HeldUntil = new();
		public readonly Dictionary<ulong, Control.MouseFilterEnum> Blocked = new();

		public ScreenState(Control? rewardsNode, Control container)
		{
			RewardsNode = rewardsNode;
			Container = container;
		}
	}

	private static readonly Dictionary<ulong, ScreenState> _screens = new();

	public static void Register(NRewardsScreen? screen, Control? rewardsNode, Control? container)
	{
		if (!PortPlatform.IsIos || screen == null || container == null || !GodotObject.IsInstanceValid(screen))
		{
			return;
		}
		ulong id = screen.GetInstanceId();
		if (_screens.ContainsKey(id))
		{
			return;
		}
		_screens[id] = new ScreenState(rewardsNode, container);
		screen.TreeExiting += () => UnregisterById(id);
	}

	public static void Unregister(NRewardsScreen? screen)
	{
		if (screen == null)
		{
			return;
		}
		UnregisterById(screen.GetInstanceId());
	}

	private static void UnregisterById(ulong id)
	{
		if (_screens.Remove(id, out ScreenState? state))
		{
			Unblock(state);
		}
	}

	public static void RestoreAll()
	{
		foreach (ScreenState state in _screens.Values)
		{
			Unblock(state);
		}
	}

	public static void Update(double nowMs)
	{
		if (_screens.Count == 0)
		{
			return;
		}
		if (!PortIosSettings.RewardTapGuard)
		{
			RestoreAll();
			return;
		}
		try
		{
			List<ulong>? dead = null;
			foreach ((ulong id, ScreenState state) in _screens)
			{
				if (GodotObject.InstanceFromId(id) is not NRewardsScreen screen || !GodotObject.IsInstanceValid(screen))
				{
					Unblock(state);
					(dead ??= new List<ulong>()).Add(id);
					continue;
				}
				if (!GodotObject.IsInstanceValid(state.Container) || !screen.IsInsideTree())
				{
					continue;
				}
				Step(screen, state, nowMs);
			}
			if (dead != null)
			{
				foreach (ulong id in dead)
				{
					_screens.Remove(id);
				}
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("PORT", "PortRewardTapGuard", ex);
			RestoreAll();
		}
	}

	private static void Unblock(ScreenState state)
	{
		foreach ((ulong rowId, Control.MouseFilterEnum filter) in state.Blocked)
		{
			if (GodotObject.InstanceFromId(rowId) is Control row && GodotObject.IsInstanceValid(row))
			{
				row.MouseFilter = filter;
			}
		}
		state.Blocked.Clear();
	}

	private static void Step(NRewardsScreen screen, ScreenState state, double nowMs)
	{
		var rows = new List<NRewardButton>();
		CollectRows(state.Container, rows, 0);

		float opacity = state.RewardsNode != null && GodotObject.IsInstanceValid(state.RewardsNode)
			? state.RewardsNode.Modulate.A
			: 1f;
		bool shown = screen.IsVisibleInTree() && opacity >= 0.99f;

		var positions = new Dictionary<ulong, Vector2>(rows.Count);
		foreach (NRewardButton row in rows)
		{
			ulong rowId = row.GetInstanceId();
			Vector2 pos = row.GlobalPosition;
			positions[rowId] = pos;

			bool seen = state.LastPositions.TryGetValue(rowId, out Vector2 last);
			float distSq = seen ? last.DistanceSquaredTo(pos) : 0f;
			if (seen && distSq >= JumpDistanceSq)
			{
				state.HeldUntil[rowId] = nowMs + JumpHoldMs;
			}
			bool still = seen && distSq < StillEpsilonSq && (!state.HeldUntil.TryGetValue(rowId, out double until) || nowMs >= until);

			if (shown && still)
			{
				if (state.Blocked.Remove(rowId, out Control.MouseFilterEnum savedFilter))
				{
					row.MouseFilter = savedFilter;
				}
			}
			else if (state.Blocked.TryAdd(rowId, row.MouseFilter))
			{
				row.MouseFilter = Control.MouseFilterEnum.Ignore;
			}
		}

		state.LastPositions = positions;
		foreach (ulong gone in state.Blocked.Keys.Where(k => !positions.ContainsKey(k)).ToList())
		{
			state.Blocked.Remove(gone);
		}
		foreach (ulong gone in state.HeldUntil.Keys.Where(k => !positions.ContainsKey(k)).ToList())
		{
			state.HeldUntil.Remove(gone);
		}
	}

	private static void CollectRows(Node node, List<NRewardButton> rows, int depth)
	{
		int count = node.GetChildCount();
		for (int i = 0; i < count; i++)
		{
			Node child = node.GetChild(i);
			if (child is not Control control || control.IsQueuedForDeletion())
			{
				continue;
			}
			if (control is NRewardButton btn)
			{
				rows.Add(btn);
			}
			else if (depth < 4)
			{
				CollectRows(control, rows, depth + 1);
			}
		}
	}
}
