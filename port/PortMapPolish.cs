using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Small-screen iPhone polish for NMapScreen:
///   1. Route contrast: darkens and enlarges dots on still-reachable legs (1.6x next, 1.3x onward)
///      and fades unreachable legs (alpha * 0.4), leaving traveled legs untouched.
///   2. Collapsible MapLegend drawer: hides _mapLegend by default behind a compact "Chú giải" pill
///      button tucked cleanly below the TopBar inside safe area, staying fully compatible with
///      MintyUiTweaks.StickyMapLegend.
/// Strongly typed with zero reflection and zero Godot subclasses.
/// </summary>
internal static class PortMapPolish
{
	private const string LegendPillName = "PortMapLegendPill";
	private const float OpenDarken = 0.35f;
	private const float NextDotScale = 1.6f;
	private const float OnwardDotScale = 1.3f;
	private const float UnreachableAlpha = 0.4f;
	private const float PillWidth = 172f;
	private const float PillHeight = 52f;

	private enum LegKind
	{
		Traveled,
		Next,
		Onward,
		Unreachable
	}

	private readonly struct RestyledDot
	{
		public readonly TextureRect Dot;
		public readonly Color OrigColor;
		public readonly Vector2 OrigScale;
		public readonly Vector2 OrigPivot;
		public readonly Color AppliedColor;
		public readonly Vector2 AppliedScale;

		public RestyledDot(TextureRect dot, Color origColor, Vector2 origScale, Vector2 origPivot, Color appliedColor, Vector2 appliedScale)
		{
			Dot = dot;
			OrigColor = origColor;
			OrigScale = origScale;
			OrigPivot = origPivot;
			AppliedColor = appliedColor;
			AppliedScale = appliedScale;
		}
	}

	private static readonly List<RestyledDot> _restyledDots = new();
	private static NMapScreen? _lastMapScreen;
	private static IReadOnlyDictionary<MapCoord, NMapPoint>? _lastPoints;
	private static IReadOnlyDictionary<(MapCoord, MapCoord), IReadOnlyList<TextureRect>>? _lastPaths;
	private static Control? _lastLegend;
	private static Button? _lastPill;
	private static bool _legendOpen;

	public static void AttachLegendToggle(NMapScreen? mapScreen, Control? mapLegend)
	{
		if (!PortPlatform.IsIos || mapScreen == null || mapLegend == null || !GodotObject.IsInstanceValid(mapScreen) || !GodotObject.IsInstanceValid(mapLegend))
		{
			return;
		}

		_lastMapScreen = mapScreen;
		_lastLegend = mapLegend;
		_legendOpen = false;

		Button pill = mapScreen.GetNodeOrNull<Button>(LegendPillName) ?? CreateLegendPill(mapScreen);
		_lastPill = pill;
		PositionLegendPill(pill);
		ApplyLegendState();

		mapScreen.VisibilityChanged += () =>
		{
			if (!GodotObject.IsInstanceValid(mapScreen) || !GodotObject.IsInstanceValid(mapLegend))
			{
				return;
			}
			_lastMapScreen = mapScreen;
			_lastLegend = mapLegend;
			if (mapScreen.Visible)
			{
				_legendOpen = false;
				if (_lastPill != null && GodotObject.IsInstanceValid(_lastPill))
				{
					PositionLegendPill(_lastPill);
				}
			}
			ApplyLegendState();
		};
		mapScreen.TreeExiting += () =>
		{
			if (_lastMapScreen == mapScreen)
			{
				ClearCache();
			}
		};
	}

	private static Button CreateLegendPill(NMapScreen mapScreen)
	{
		var normalStyle = new StyleBoxFlat
		{
			BgColor = new Color(0.09f, 0.14f, 0.18f, 0.92f),
			BorderColor = new Color(0.46f, 0.57f, 0.64f, 0.9f),
		};
		normalStyle.SetBorderWidthAll(2);
		normalStyle.SetCornerRadiusAll(24);

		var activeStyle = new StyleBoxFlat
		{
			BgColor = new Color(0.15f, 0.23f, 0.29f, 0.96f),
			BorderColor = new Color(0.75f, 0.85f, 0.92f, 0.95f),
		};
		activeStyle.SetBorderWidthAll(2);
		activeStyle.SetCornerRadiusAll(24);

		var pill = new Button
		{
			Name = LegendPillName,
			Text = "Chú giải ▾",
			FocusMode = Control.FocusModeEnum.None,
			MouseFilter = Control.MouseFilterEnum.Stop,
		};
		pill.AddThemeFontSizeOverride("font_size", 24);
		pill.AddThemeColorOverride("font_color", new Color(0.94f, 0.78f, 0.32f, 1f));
		pill.AddThemeStyleboxOverride("normal", normalStyle);
		pill.AddThemeStyleboxOverride("hover", activeStyle);
		pill.AddThemeStyleboxOverride("pressed", activeStyle);
		pill.Pressed += () =>
		{
			_legendOpen = !_legendOpen;
			PortHaptics.LightTap();
			ApplyLegendState();
		};
		mapScreen.AddChild(pill);
		return pill;
	}

	private static void PositionLegendPill(Button pill)
	{
		pill.AnchorLeft = 1f;
		pill.AnchorRight = 1f;
		pill.AnchorTop = 0f;
		pill.AnchorBottom = 0f;
		float rightPad = PortSafeArea.RightInset + 24f;
		float topPad = PortSafeArea.TopInset + 102f;
		pill.OffsetRight = -rightPad;
		pill.OffsetLeft = -(rightPad + PillWidth);
		pill.OffsetTop = topPad;
		pill.OffsetBottom = topPad + PillHeight;
	}

	private static void ApplyLegendState()
	{
		if (_lastLegend == null || !GodotObject.IsInstanceValid(_lastLegend))
		{
			return;
		}
		bool collapsible = PortPlatform.IsIos && PortIosSettings.CollapsibleMapLegend;
		if (_lastPill != null && GodotObject.IsInstanceValid(_lastPill))
		{
			_lastPill.Visible = collapsible;
			_lastPill.Text = _legendOpen ? "Chú giải ▴" : "Chú giải ▾";
		}
		_lastLegend.Visible = !collapsible || _legendOpen;
	}

	public static void RefreshRouteContrast(
		NMapScreen? mapScreen,
		IReadOnlyDictionary<MapCoord, NMapPoint>? points,
		IReadOnlyDictionary<(MapCoord, MapCoord), IReadOnlyList<TextureRect>>? paths)
	{
		if (!PortPlatform.IsIos)
		{
			return;
		}

		_lastMapScreen = mapScreen;
		_lastPoints = points;
		_lastPaths = paths;

		RestoreDots();

		if (!PortIosSettings.MapRouteContrast || mapScreen == null || points == null || paths == null || points.Count == 0 || paths.Count == 0)
		{
			return;
		}

		try
		{
			var traveled = new HashSet<MapCoord>();
			var travelable = new HashSet<MapCoord>();
			foreach (var kv in points)
			{
				if (!GodotObject.IsInstanceValid(kv.Value))
				{
					continue;
				}
				if (kv.Value.State == MapPointState.Traveled)
				{
					traveled.Add(kv.Key);
				}
				else if (kv.Value.State == MapPointState.Travelable)
				{
					travelable.Add(kv.Key);
				}
			}

			var adj = new Dictionary<MapCoord, List<MapCoord>>();
			foreach (var leg in paths.Keys)
			{
				if (!adj.TryGetValue(leg.Item1, out var list))
				{
					list = new List<MapCoord>();
					adj[leg.Item1] = list;
				}
				list.Add(leg.Item2);
			}

			var reachable = new HashSet<MapCoord>();
			var queue = new Queue<MapCoord>();
			foreach (MapCoord node in travelable)
			{
				if (reachable.Add(node))
				{
					queue.Enqueue(node);
				}
			}
			while (queue.Count > 0)
			{
				MapCoord curr = queue.Dequeue();
				if (!adj.TryGetValue(curr, out var nexts))
				{
					continue;
				}
				for (int i = 0; i < nexts.Count; i++)
				{
					if (reachable.Add(nexts[i]))
					{
						queue.Enqueue(nexts[i]);
					}
				}
			}

			bool atStart = traveled.Count == 0;
			foreach (var kv in paths)
			{
				MapCoord from = kv.Key.Item1;
				MapCoord to = kv.Key.Item2;
				LegKind kind;
				if (traveled.Contains(from) && traveled.Contains(to))
				{
					kind = LegKind.Traveled;
				}
				else if (travelable.Contains(to) && (traveled.Contains(from) || atStart))
				{
					kind = LegKind.Next;
				}
				else if (reachable.Contains(from) && reachable.Contains(to))
				{
					kind = LegKind.Onward;
				}
				else
				{
					kind = LegKind.Unreachable;
				}

				if (kind == LegKind.Traveled)
				{
					continue;
				}

				IReadOnlyList<TextureRect> dots = kv.Value;
				for (int i = 0; i < dots.Count; i++)
				{
					RestyleDot(dots[i], kind);
				}
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("PORT", "PortMapPolish.RefreshRouteContrast", ex);
			RestoreDots();
		}
	}

	private static void RestyleDot(TextureRect? dot, LegKind kind)
	{
		if (dot == null || !GodotObject.IsInstanceValid(dot))
		{
			return;
		}
		Color origColor = dot.Modulate;
		Vector2 origScale = dot.Scale;
		Vector2 origPivot = dot.PivotOffset;

		Color appliedColor;
		float scaleFactor;
		switch (kind)
		{
			case LegKind.Next:
				appliedColor = origColor.Darkened(OpenDarken);
				scaleFactor = NextDotScale;
				break;
			case LegKind.Onward:
				appliedColor = origColor.Darkened(OpenDarken);
				scaleFactor = OnwardDotScale;
				break;
			default:
				appliedColor = new Color(origColor.R, origColor.G, origColor.B, origColor.A * UnreachableAlpha);
				scaleFactor = 1f;
				break;
		}

		dot.Modulate = appliedColor;
		Vector2 appliedScale = origScale;
		if (scaleFactor != 1f)
		{
			dot.PivotOffset = dot.Size * 0.5f;
			appliedScale = origScale * scaleFactor;
			dot.Scale = appliedScale;
		}
		_restyledDots.Add(new RestyledDot(dot, origColor, origScale, origPivot, appliedColor, appliedScale));
	}

	private static void RestoreDots()
	{
		for (int i = 0; i < _restyledDots.Count; i++)
		{
			RestyledDot r = _restyledDots[i];
			if (!GodotObject.IsInstanceValid(r.Dot))
			{
				continue;
			}
			// Preserve dots that the game's travel animation subsequently recolored/rescaled.
			if (r.Dot.Modulate != r.AppliedColor || r.Dot.Scale != r.AppliedScale)
			{
				continue;
			}
			r.Dot.Modulate = r.OrigColor;
			r.Dot.Scale = r.OrigScale;
			r.Dot.PivotOffset = r.OrigPivot;
		}
		_restyledDots.Clear();
	}

	public static void OnSettingsChanged()
	{
		ApplyLegendState();
		if (_lastMapScreen != null && GodotObject.IsInstanceValid(_lastMapScreen))
		{
			RefreshRouteContrast(_lastMapScreen, _lastPoints, _lastPaths);
		}
		else
		{
			RestoreDots();
		}
	}

	public static void ClearCache()
	{
		RestoreDots();
		_lastMapScreen = null;
		_lastPoints = null;
		_lastPaths = null;
		_lastLegend = null;
		_lastPill = null;
		_legendOpen = false;
	}
}
