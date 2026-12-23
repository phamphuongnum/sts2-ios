using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Runs;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Port of BetterSpire2 HUD widgets:
/// - Potion Drop Chance badge (draggable)
/// - Shop Remove Price label on map Shop nodes (always visible for touch screens)
/// - Clock display (12h/24h, draggable)
/// </summary>
internal static class Bs2HudWidgets
{
	private const float PotionPanelW = 148f;
	private const float PotionPanelH = 72f;
	private const string PotionBackdropPath = "res://images/atlases/ui_atlas.sprites/top_bar/top_bar_char_backdrop.tres";
	private const string PotionIconPath = "res://images/atlases/potion_atlas.sprites/attack_potion.tres";
	private const string GoldIconPath = "res://images/packed/sprite_fonts/gold_icon.png";
	private const string ShopTooltipName = "_bs2_remove_price_tooltip";

	private static Control? _potionRoot;
	private static Label? _potionLabel;
	private static bool _potionDragging;
	private static Vector2 _potionDragOffset;

	private static CanvasLayer? _clockLayer;
	private static Label? _clockLabel;
	private static ulong _lastClockUpdateMs;
	private static bool _clockDragging;
	private static Vector2 _clockDragOffset;

	private static readonly List<WeakReference<PanelContainer>> _shopTooltips = new();

	// ── Potion Drop Chance Badge ────────────────────────────────────────────
	public static void OnTopBarInitialize(NTopBar topBar, IRunState runState)
	{
		try
		{
			if (runState.Players.Count == 0)
			{
				return;
			}
			float odds = runState.Players[0].PlayerOdds.PotionReward.CurrentValue;
			Control badge = BuildPotionBadge(odds);
			topBar.AddChild(badge);
			_potionRoot = badge;
			if (Bs2Settings.PotionPos.HasValue)
			{
				ApplyPotionAbsPos(badge, Bs2Settings.PotionPos.Value);
			}
			else
			{
				ApplyPotionDefaultPos(badge, topBar);
			}
			badge.Visible = Bs2Settings.ShowPotionChance;
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "HudWidgets.OnTopBarInitialize", ex);
		}
	}

	public static void OnPotionRoll(PotionRewardOdds odds)
	{
		try
		{
			if (_potionLabel != null && GodotObject.IsInstanceValid(_potionLabel))
			{
				UpdatePotionLabel(odds.CurrentValue);
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "HudWidgets.OnPotionRoll", ex);
		}
	}

	public static void OnTopBarExitTree()
	{
		_potionRoot = null;
		_potionLabel = null;
		_potionDragging = false;
	}

	public static void RefreshPotionVisibility()
	{
		if (_potionRoot != null && GodotObject.IsInstanceValid(_potionRoot))
		{
			_potionRoot.Visible = Bs2Settings.ShowPotionChance;
		}
	}

	public static void ResetPotionPosition()
	{
		Bs2Settings.PotionPos = null;
		Bs2Settings.SaveLayout();
		if (_potionRoot != null && GodotObject.IsInstanceValid(_potionRoot))
		{
			ApplyPotionDefaultPos(_potionRoot, _potionRoot.GetParent());
		}
	}

	private static void ApplyPotionAbsPos(Control root, Vector2 pos)
	{
		root.AnchorLeft = 0f;
		root.AnchorRight = 0f;
		root.AnchorTop = 0f;
		root.AnchorBottom = 0f;
		root.OffsetLeft = pos.X;
		root.OffsetTop = pos.Y;
		root.OffsetRight = pos.X + PotionPanelW;
		root.OffsetBottom = pos.Y + PotionPanelH;
	}

	private static void ApplyPotionDefaultPos(Control root, Node? topBar)
	{
		Control? ras = topBar != null ? FindControlByName(topBar, "RightAlignedStuff") : null;
		float shift = ras != null ? -ras.OffsetLeft + 4f - 240f : -40f;
		root.AnchorLeft = 1f;
		root.AnchorRight = 1f;
		root.AnchorTop = 0f;
		root.AnchorBottom = 0f;
		root.OffsetRight = -shift;
		root.OffsetLeft = root.OffsetRight - PotionPanelW;
		root.OffsetTop = 6f;
		root.OffsetBottom = 6f + PotionPanelH;
	}

	private static Control BuildPotionBadge(float initValue)
	{
		var root = new Control
		{
			Name = "_bs2_potion_chance_icon",
			CustomMinimumSize = new Vector2(PotionPanelW, PotionPanelH),
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		Texture2D? backdrop = TryLoadTex(PotionBackdropPath);
		if (backdrop != null)
		{
			var np = new NinePatchRect
			{
				Texture = backdrop,
				PatchMarginLeft = 32,
				PatchMarginRight = 32,
				PatchMarginTop = 32,
				PatchMarginBottom = 32,
				AnchorRight = 1f,
				AnchorBottom = 1f,
				MouseFilter = Control.MouseFilterEnum.Ignore,
			};
			root.AddChild(np);
		}
		var margin = new MarginContainer
		{
			AnchorRight = 1f,
			AnchorBottom = 1f,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		margin.AddThemeConstantOverride("margin_left", 10);
		margin.AddThemeConstantOverride("margin_right", 10);
		margin.AddThemeConstantOverride("margin_top", 4);
		margin.AddThemeConstantOverride("margin_bottom", 4);
		root.AddChild(margin);

		var hbox = new HBoxContainer
		{
			Alignment = BoxContainer.AlignmentMode.Center,
			SizeFlagsHorizontal = Control.SizeFlags.Fill,
			SizeFlagsVertical = Control.SizeFlags.Fill,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		hbox.AddThemeConstantOverride("separation", 6);
		margin.AddChild(hbox);

		Texture2D? icon = TryLoadTex(PotionIconPath);
		if (icon != null)
		{
			hbox.AddChild(new TextureRect
			{
				Texture = icon,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				CustomMinimumSize = new Vector2(42f, 42f),
				StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
				SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
				MouseFilter = Control.MouseFilterEnum.Ignore,
			});
		}

		var label = new Label
		{
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Center,
			SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		label.AddThemeColorOverride("font_color", Colors.White);
		label.AddThemeColorOverride("font_outline_color", new Color("18282F"));
		label.AddThemeConstantOverride("outline_size", 10);
		label.AddThemeFontSizeOverride("font_size", 34);
		hbox.AddChild(label);
		_potionLabel = label;
		UpdatePotionLabel(initValue);
		return root;
	}

	private static void UpdatePotionLabel(float currentValue)
	{
		if (_potionLabel != null && GodotObject.IsInstanceValid(_potionLabel))
		{
			int pct = (int)Math.Round(Math.Clamp(currentValue, 0f, 1f) * 100f);
			_potionLabel.Text = $"{pct}%";
		}
	}

	// ── Shop Remove Price Label on Map ──────────────────────────────────────
	public static void AttachShopRemovePriceTooltip(NNormalMapPoint node)
	{
		try
		{
			MapPoint? point = node.Point;
			if (point == null || point.PointType != MapPointType.Shop || node.GetNodeOrNull<Control>(ShopTooltipName) != null)
			{
				return;
			}
			PanelContainer tooltip = BuildShopTooltip();
			node.AddChild(tooltip);
			RefreshShopTooltipCost(tooltip);
			tooltip.Visible = Bs2Settings.ShowShopRemovePrice;
			_shopTooltips.Add(new WeakReference<PanelContainer>(tooltip));
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "HudWidgets.AttachShopRemovePriceTooltip", ex);
		}
	}

	public static void RefreshShopTooltipsVisibility()
	{
		for (int i = _shopTooltips.Count - 1; i >= 0; i--)
		{
			if (!_shopTooltips[i].TryGetTarget(out PanelContainer? tip) || tip == null || !GodotObject.IsInstanceValid(tip))
			{
				_shopTooltips.RemoveAt(i);
				continue;
			}
			RefreshShopTooltipCost(tip);
			tip.Visible = Bs2Settings.ShowShopRemovePrice;
		}
	}

	private static PanelContainer BuildShopTooltip()
	{
		var panel = new PanelContainer
		{
			Name = ShopTooltipName,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			GrowHorizontal = Control.GrowDirection.Both,
			GrowVertical = Control.GrowDirection.Begin,
			OffsetTop = -20f,
			ZIndex = 20,
		};
		panel.SetAnchorsPreset(Control.LayoutPreset.CenterTop, false);

		var style = new StyleBoxFlat
		{
			BgColor = new Color(0.08f, 0.08f, 0.12f, 0.92f),
			BorderColor = new Color(0.6f, 0.5f, 0.2f, 1f),
		};
		style.SetBorderWidthAll(1);
		style.SetCornerRadiusAll(6);
		style.SetContentMarginAll(8f);
		panel.AddThemeStyleboxOverride("panel", style);

		var hbox = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		hbox.AddThemeConstantOverride("separation", 5);
		panel.AddChild(hbox);

		Texture2D? scissors = null;
		try
		{
			scissors = ModelDb.Relic<PreciseScissors>()?.Icon;
		}
		catch
		{
		}
		if (scissors != null)
		{
			hbox.AddChild(BuildTinyIcon("scissors", scissors, 28));
		}

		var costLabel = new Label
		{
			Name = "cost",
			VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		costLabel.AddThemeFontSizeOverride("font_size", 26);
		costLabel.AddThemeColorOverride("font_color", Colors.White);
		hbox.AddChild(costLabel);

		Texture2D? gold = TryLoadTex(GoldIconPath);
		if (gold != null)
		{
			hbox.AddChild(BuildTinyIcon("gold", gold, 26));
		}
		return panel;
	}

	private static TextureRect BuildTinyIcon(string name, Texture2D tex, int size)
	{
		return new TextureRect
		{
			Name = name,
			Texture = tex,
			CustomMinimumSize = new Vector2(size, size),
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
	}

	private static void RefreshShopTooltipCost(PanelContainer tooltip)
	{
		Label? costLabel = tooltip.GetNodeOrNull<Label>("HBoxContainer/cost");
		if (costLabel == null)
		{
			foreach (Node child in tooltip.GetChildren())
			{
				costLabel = child.GetNodeOrNull<Label>("cost");
				if (costLabel != null)
				{
					break;
				}
			}
		}
		if (costLabel == null)
		{
			return;
		}
		int cost = CalcShopRemoveCost();
		costLabel.Text = cost >= 0 ? $"{cost}" : "?";
	}

	private static int CalcShopRemoveCost()
	{
		try
		{
			RunManager? rm = RunManager.Instance;
			RunState? runState = rm?.DebugOnlyGetState();
			if (rm == null || runState == null)
			{
				return -1;
			}
			Player? me = LocalContext.GetMe(runState);
			if (me == null)
			{
				return -1;
			}
			bool inflation = rm.HasAscension(AscensionLevel.Inflation);
			int baseCost = inflation ? 100 : 75;
			int step = inflation ? 50 : 25;
			decimal price = baseCost + step * me.ExtraFields.CardShopRemovalsUsed;
			var entry = new MerchantCardRemovalEntry(me);
			price = Hook.ModifyMerchantPrice(runState, me, entry, price);
			return (int)price;
		}
		catch
		{
			return -1;
		}
	}

	// ── Clock Display ───────────────────────────────────────────────────────
	public static void ToggleClock(bool on)
	{
		if (on)
		{
			EnsureClockCreated();
			UpdateClockNow();
		}
		else
		{
			RemoveClock();
		}
	}

	public static void UpdateClock(ulong nowMs)
	{
		if (!Bs2Settings.ShowClock)
		{
			return;
		}
		if (nowMs - _lastClockUpdateMs < 1000UL)
		{
			return;
		}
		_lastClockUpdateMs = nowMs;
		EnsureClockCreated();
		UpdateClockNow();
	}

	private static void UpdateClockNow()
	{
		if (_clockLabel != null && GodotObject.IsInstanceValid(_clockLabel))
		{
			_clockLabel.Text = Bs2Settings.Clock24Hour
				? DateTime.Now.ToString("HH:mm")
				: DateTime.Now.ToString("h:mm tt");
		}
	}

	private static void EnsureClockCreated()
	{
		if (_clockLabel != null && GodotObject.IsInstanceValid(_clockLabel))
		{
			return;
		}
		NGame? game = NGame.Instance;
		if (game == null)
		{
			return;
		}
		_clockLayer = new CanvasLayer { Name = "Bs2ClockLayer", Layer = 127 };
		var label = new Label
		{
			HorizontalAlignment = HorizontalAlignment.Right,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			Size = new Vector2(190f, 38f),
		};
		label.AddThemeColorOverride("font_color", new Color(0.9f, 0.9f, 0.9f, 0.85f));
		label.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.8f));
		label.AddThemeConstantOverride("outline_size", 6);
		label.AddThemeFontSizeOverride("font_size", 28);
		label.Position = Bs2Settings.ClockPos ?? GetDefaultClockPos(game);
		_clockLayer.AddChild(label);
		game.AddChild(_clockLayer);
		_clockLabel = label;
	}

	private static Vector2 GetDefaultClockPos(Node node)
	{
		Vector2 viewSize = node.GetViewport()?.GetVisibleRect().Size ?? new Vector2(1680f, 1080f);
		return new Vector2(viewSize.X - 210f, PortSafeArea.TopInset + 100f);
	}

	public static void ResetClockPosition()
	{
		Bs2Settings.ClockPos = null;
		Bs2Settings.SaveLayout();
		if (_clockLabel != null && GodotObject.IsInstanceValid(_clockLabel) && NGame.Instance != null)
		{
			_clockLabel.Position = GetDefaultClockPos(NGame.Instance);
		}
	}

	private static void RemoveClock()
	{
		if (_clockLayer != null && GodotObject.IsInstanceValid(_clockLayer))
		{
			_clockLayer.QueueFree();
		}
		_clockLayer = null;
		_clockLabel = null;
		_clockDragging = false;
	}

	// ── Shared Touch/Mouse Drag Handler ─────────────────────────────────────
	public static void HandleInput(InputEvent inputEvent)
	{
		HandlePotionInput(inputEvent);
		HandleClockInput(inputEvent);
	}

	private static void HandlePotionInput(InputEvent inputEvent)
	{
		if (!Bs2Settings.ShowPotionChance || _potionRoot == null || !GodotObject.IsInstanceValid(_potionRoot) || !_potionRoot.Visible)
		{
			return;
		}
		if (inputEvent is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
		{
			if (mb.Pressed && !_potionDragging)
			{
				if (new Rect2(_potionRoot.GlobalPosition, _potionRoot.Size).HasPoint(mb.Position))
				{
					_potionDragging = true;
					_potionDragOffset = mb.Position - _potionRoot.GlobalPosition;
				}
			}
			else if (!mb.Pressed && _potionDragging)
			{
				_potionDragging = false;
				Bs2Settings.PotionPos = _potionRoot.GlobalPosition;
				Bs2Settings.SaveLayout();
			}
		}
		else if (inputEvent is InputEventMouseMotion mm && _potionDragging)
		{
			ApplyPotionAbsPos(_potionRoot, mm.Position - _potionDragOffset);
		}
	}

	private static void HandleClockInput(InputEvent inputEvent)
	{
		if (!Bs2Settings.ShowClock || _clockLabel == null || !GodotObject.IsInstanceValid(_clockLabel))
		{
			return;
		}
		if (inputEvent is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
		{
			if (mb.Pressed && !_clockDragging)
			{
				if (new Rect2(_clockLabel.GlobalPosition, _clockLabel.Size).HasPoint(mb.Position))
				{
					_clockDragging = true;
					_clockDragOffset = mb.Position - _clockLabel.Position;
				}
			}
			else if (!mb.Pressed && _clockDragging)
			{
				_clockDragging = false;
				Bs2Settings.ClockPos = _clockLabel.Position;
				Bs2Settings.SaveLayout();
			}
		}
		else if (inputEvent is InputEventMouseMotion mm && _clockDragging)
		{
			_clockLabel.Position = mm.Position - _clockDragOffset;
		}
	}

	private static Texture2D? TryLoadTex(string path)
	{
		try
		{
			return ResourceLoader.Load<Texture2D>(path, string.Empty, ResourceLoader.CacheMode.Reuse);
		}
		catch
		{
			return null;
		}
	}

	private static Control? FindControlByName(Node root, string name)
	{
		foreach (Node child in root.GetChildren())
		{
			if (child.Name == name && child is Control c)
			{
				return c;
			}
			Control? found = FindControlByName(child, name);
			if (found != null)
			{
				return found;
			}
		}
		return null;
	}
}
