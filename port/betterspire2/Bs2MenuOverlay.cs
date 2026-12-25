using System;
using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Touch-friendly BetterSpire2 settings overlay for iOS.
/// Places a compact "BS2" pill button next to PortFpsOverlay; tapping it opens a scrollable settings panel.
/// Zero Godot subclasses (static class only).
/// </summary>
internal static class Bs2MenuOverlay
{
	private const ulong ConfirmWindowMs = 3000UL;

	private static bool _attached;
	private static CanvasLayer? _layer;
	private static Button? _pillBtn;
	private static ColorRect? _backdrop;
	private static Button? _resetRoundBtn;
	private static Button? _restartRunBtn;
	private static Button? _speedBtn;
	private static Label? _ramLabel;
	private static ulong _resetConfirmUntilMs;
	private static ulong _restartConfirmUntilMs;
	private static float _lastTopInset = -1f;

	public static void Attach(Window? window)
	{
		if (window == null || !GodotObject.IsInstanceValid(window) || _attached)
		{
			return;
		}
		_attached = true;

		var layer = new CanvasLayer { Name = "Bs2MenuLayer", Layer = 129 };

		var pillStyle = new StyleBoxFlat { BgColor = new Color(0.08f, 0.14f, 0.22f, 0.8f) };
		pillStyle.SetCornerRadiusAll(8);
		pillStyle.SetBorderWidthAll(1);
		pillStyle.BorderColor = new Color(0.45f, 0.65f, 0.9f, 0.65f);
		pillStyle.SetContentMargin(Side.Left, 14f);
		pillStyle.SetContentMargin(Side.Right, 14f);
		pillStyle.SetContentMargin(Side.Top, 6f);
		pillStyle.SetContentMargin(Side.Bottom, 6f);

		var pillHoverStyle = new StyleBoxFlat { BgColor = new Color(0.14f, 0.24f, 0.36f, 0.92f) };
		pillHoverStyle.SetCornerRadiusAll(8);
		pillHoverStyle.SetBorderWidthAll(2);
		pillHoverStyle.BorderColor = new Color(0.6f, 0.8f, 1f, 0.85f);
		pillHoverStyle.SetContentMargin(Side.Left, 14f);
		pillHoverStyle.SetContentMargin(Side.Right, 14f);
		pillHoverStyle.SetContentMargin(Side.Top, 6f);
		pillHoverStyle.SetContentMargin(Side.Bottom, 6f);

		var pill = new Button
		{
			Name = "Bs2PillButton",
			Text = "MOD",
			FocusMode = Control.FocusModeEnum.None,
			AnchorLeft = 0.5f,
			AnchorRight = 0.5f,
			AnchorTop = 0f,
			AnchorBottom = 0f,
			OffsetLeft = 152f,
			OffsetRight = 250f,
			OffsetTop = PortSafeArea.TopInset + 6f,
			OffsetBottom = PortSafeArea.TopInset + 46f,
		};
		pill.AddThemeFontSizeOverride("font_size", 22);
		pill.AddThemeColorOverride("font_color", new Color(0.95f, 0.98f, 1f, 0.95f));
		pill.AddThemeStyleboxOverride("normal", pillStyle);
		pill.AddThemeStyleboxOverride("hover", pillHoverStyle);
		pill.AddThemeStyleboxOverride("pressed", pillHoverStyle);
		pill.Pressed += ToggleMenu;
		layer.AddChild(pill);

		var backdrop = BuildSettingsPanel();
		backdrop.Visible = false;
		layer.AddChild(backdrop);

		window.CallDeferred(Node.MethodName.AddChild, layer);
		_layer = layer;
		_pillBtn = pill;
		_backdrop = backdrop;
		_lastTopInset = PortSafeArea.TopInset;
	}

	public static void Update()
	{
		if (!_attached)
		{
			return;
		}
		if (_pillBtn != null && GodotObject.IsInstanceValid(_pillBtn))
		{
			float topInset = PortSafeArea.TopInset;
			if (Mathf.Abs(topInset - _lastTopInset) > 0.5f)
			{
				_lastTopInset = topInset;
				_pillBtn.OffsetTop = topInset + 6f;
				_pillBtn.OffsetBottom = topInset + 46f;
			}
		}
		if (_backdrop != null && _backdrop.Visible)
		{
			ulong now = Time.GetTicksMsec();
			if (_resetConfirmUntilMs > 0 && now >= _resetConfirmUntilMs && _resetRoundBtn != null)
			{
				_resetConfirmUntilMs = 0UL;
				_resetRoundBtn.Text = "Reset Round";
			}
			if (_restartConfirmUntilMs > 0 && now >= _restartConfirmUntilMs && _restartRunBtn != null)
			{
				_restartConfirmUntilMs = 0UL;
				_restartRunBtn.Text = "Restart Run";
			}
		}
	}

	public static void CloseMenu()
	{
		if (_backdrop != null && GodotObject.IsInstanceValid(_backdrop))
		{
			_backdrop.Visible = false;
		}
		ResetActionButtons();
	}

	private static void ToggleMenu()
	{
		if (_backdrop == null || !GodotObject.IsInstanceValid(_backdrop))
		{
			return;
		}
		bool open = !_backdrop.Visible;
		_backdrop.Visible = open;
		if (open)
		{
			RefreshActionButtonsState();
		}
		else
		{
			ResetActionButtons();
		}
	}

	private static void RefreshActionButtonsState()
	{
		bool canAct = Bs2GameplayQoL.CanRestartOrReset();
		if (_resetRoundBtn != null)
		{
			_resetRoundBtn.Disabled = !canAct;
			_resetRoundBtn.Text = "Reset Round";
		}
		if (_restartRunBtn != null)
		{
			_restartRunBtn.Disabled = !canAct;
			_restartRunBtn.Text = "Restart Run";
		}
		if (_speedBtn != null && GodotObject.IsInstanceValid(_speedBtn))
		{
			_speedBtn.Text = PortIosSettings.FormatGameSpeedLabel();
		}
		if (_ramLabel != null && GodotObject.IsInstanceValid(_ramLabel))
		{
			int availMb = PortMemoryPressure.GetAvailableMemoryMb();
			_ramLabel.Text = availMb >= 0 ? $"RAM khả dụng: {availMb} MB" : "RAM khả dụng: N/A (Desktop)";
		}
		_resetConfirmUntilMs = 0UL;
		_restartConfirmUntilMs = 0UL;
	}

	private static void ResetActionButtons()
	{
		_resetConfirmUntilMs = 0UL;
		_restartConfirmUntilMs = 0UL;
		if (_resetRoundBtn != null && GodotObject.IsInstanceValid(_resetRoundBtn))
		{
			_resetRoundBtn.Text = "Reset Round";
		}
		if (_restartRunBtn != null && GodotObject.IsInstanceValid(_restartRunBtn))
		{
			_restartRunBtn.Text = "Restart Run";
		}
	}

	private static ColorRect BuildSettingsPanel()
	{
		var backdrop = new ColorRect
		{
			Name = "Bs2Backdrop",
			Color = new Color(0f, 0f, 0f, 0.55f),
			AnchorLeft = 0f,
			AnchorTop = 0f,
			AnchorRight = 1f,
			AnchorBottom = 1f,
			MouseFilter = Control.MouseFilterEnum.Stop,
		};
		backdrop.GuiInput += (InputEvent ev) =>
		{
			if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
			{
				CloseMenu();
			}
		};

		var panelStyle = new StyleBoxFlat { BgColor = new Color(0.08f, 0.1f, 0.14f, 0.96f) };
		panelStyle.SetBorderWidthAll(2);
		panelStyle.BorderColor = new Color(0.4f, 0.55f, 0.78f, 0.85f);
		panelStyle.SetCornerRadiusAll(14);
		panelStyle.SetContentMarginAll(24f);

		var panel = new PanelContainer
		{
			Name = "Bs2Panel",
			AnchorLeft = 0.5f,
			AnchorTop = 0.5f,
			AnchorRight = 0.5f,
			AnchorBottom = 0.5f,
			OffsetLeft = -480f,
			OffsetRight = 480f,
			OffsetTop = -410f,
			OffsetBottom = 410f,
			MouseFilter = Control.MouseFilterEnum.Stop,
		};
		panel.AddThemeStyleboxOverride("panel", panelStyle);
		backdrop.AddChild(panel);

		var rootVbox = new VBoxContainer();
		rootVbox.AddThemeConstantOverride("separation", 14);
		panel.AddChild(rootVbox);

		// Header
		var header = new HBoxContainer();
		header.AddThemeConstantOverride("separation", 12);
		var title = new Label
		{
			Text = "Mod Settings (iOS)",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			VerticalAlignment = VerticalAlignment.Center,
		};
		title.AddThemeFontSizeOverride("font_size", 34);
		title.AddThemeColorOverride("font_color", Colors.White);
		header.AddChild(title);

		var closeBtn = new Button
		{
			Text = "Đóng",
			CustomMinimumSize = new Vector2(130f, 54f),
			FocusMode = Control.FocusModeEnum.None,
		};
		closeBtn.AddThemeFontSizeOverride("font_size", 24);
		closeBtn.AddThemeColorOverride("font_color", Colors.White);
		ApplyActionButtonStyle(closeBtn, new Color(0.22f, 0.28f, 0.38f, 1f), new Color(0.55f, 0.7f, 0.9f, 0.85f));
		closeBtn.Pressed += CloseMenu;
		header.AddChild(closeBtn);
		rootVbox.AddChild(header);

		// Scrollable settings list
		var scroll = new ScrollContainer
		{
			SizeFlagsVertical = Control.SizeFlags.ExpandFill,
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		};
		rootVbox.AddChild(scroll);

		var list = new VBoxContainer
		{
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
		};
		list.AddThemeConstantOverride("separation", 10);
		scroll.AddChild(list);

		AddSectionHeader(list, "── BetterSpire2 ──");
		AddToggle(list, "Tổng sát thương multi-hit (quái)", Bs2Settings.MultiHitTotals, v =>
		{
			Bs2Settings.MultiHitTotals = v;
			Bs2Settings.Save();
		});
		AddToggle(list, "Tổng sát thương sắp nhận (trên đầu tướng)", Bs2Settings.PlayerDamageTotal, v =>
		{
			Bs2Settings.PlayerDamageTotal = v;
			Bs2Settings.Save();
			Bs2DamageTracker.Recalculate();
		});
		AddToggle(list, "Hiện HP dự kiến sau đòn đánh", Bs2Settings.ShowExpectedHp, v =>
		{
			Bs2Settings.ShowExpectedHp = v;
			Bs2Settings.Save();
			Bs2DamageTracker.Recalculate();
		});
		AddToggle(list, "Nhãn x2 / xN trên bài tay", Bs2Settings.ShowNativeHandBadge, v =>
		{
			Bs2Settings.ShowNativeHandBadge = v;
			Bs2Settings.Save();
			Bs2HandBadge.RefreshAll();
		});
		AddToggle(list, "Tỉ lệ rớt Potion (kéo thả được)", Bs2Settings.ShowPotionChance, v =>
		{
			Bs2Settings.ShowPotionChance = v;
			Bs2Settings.Save();
			Bs2HudWidgets.RefreshPotionVisibility();
		});
		AddToggle(list, "Giá xóa bài tại Shop trên bản đồ", Bs2Settings.ShowShopRemovePrice, v =>
		{
			Bs2Settings.ShowShopRemovePrice = v;
			Bs2Settings.Save();
			Bs2HudWidgets.RefreshShopTooltipsVisibility();
		});
		AddToggle(list, "Tự xác nhận Discard / Retain", Bs2Settings.AutoConfirmSingleCard, v =>
		{
			Bs2Settings.AutoConfirmSingleCard = v;
			Bs2Settings.Save();
		});
		AddToggle(list, "Instant Fast Mode (trong trận Singleplayer)", Bs2Settings.InstantFastMode, v =>
		{
			Bs2Settings.InstantFastMode = v;
			Bs2Settings.Save();
			if (v)
			{
				Bs2GameplayQoL.OnCombatStart();
			}
			else
			{
				Bs2GameplayQoL.OnCombatEnd();
			}
		});
		AddToggle(list, "Bỏ qua màn hình Splash khi mở game", Bs2Settings.SkipSplash, v =>
		{
			Bs2Settings.SkipSplash = v;
			Bs2Settings.Save();
		});
		AddToggle(list, "Hiện đồng hồ (kéo thả được)", Bs2Settings.ShowClock, v =>
		{
			Bs2Settings.ShowClock = v;
			Bs2Settings.Save();
			Bs2HudWidgets.ToggleClock(v);
		});
		AddToggle(list, "Đồng hồ định dạng 24 giờ", Bs2Settings.Clock24Hour, v =>
		{
			Bs2Settings.Clock24Hour = v;
			Bs2Settings.Save();
			Bs2HudWidgets.UpdateClock(Time.GetTicksMsec() + 2000UL);
		});

		AddSectionHeader(list, "── Minty Spire 2 ──");
		AddToggle(list, "Tăng tốc xào bài (2x)", MintySettings.FasterShuffle, v =>
		{
			MintySettings.FasterShuffle = v;
			MintySettings.Save();
		});
		AddToggle(list, "Hiện số thứ 2 trên Power", MintySettings.TwoAmountPowers, v =>
		{
			MintySettings.TwoAmountPowers = v;
			MintySettings.Save();
		});
		AddToggle(list, "Icon Relic nhắc trên bài tay", MintySettings.CardOverlayReminders, v =>
		{
			MintySettings.CardOverlayReminders = v;
			MintySettings.Save();
			MintyRelicReminders.NotifyCardOverlaysChanged();
		});
		AddToggle(list, "Viền vàng bài tay khi Relic kích hoạt", MintySettings.RelicCardGlow, v =>
		{
			MintySettings.RelicCardGlow = v;
			MintySettings.Save();
		});
		AddToggle(list, "Relic nhắc cạnh nút End Turn", MintySettings.EndTurnButtonReminders, v =>
		{
			MintySettings.EndTurnButtonReminders = v;
			MintySettings.Save();
			MintyRelicReminders.NotifyEndTurnRemindersChanged();
		});
		AddToggle(list, "Relic nhắc Rest/Reward & Foul Potion", MintySettings.OutOfCombatReminders, v =>
		{
			MintySettings.OutOfCombatReminders = v;
			MintySettings.Save();
		});
		AddToggle(list, "Xem trước HP hồi tại Rest Site", MintySettings.RestHealPreview, v =>
		{
			MintySettings.RestHealPreview = v;
			MintySettings.Save();
		});
		AddToggle(list, "Xem trước vàng còn lại ở Shop", MintySettings.ShopCostPreview, v =>
		{
			MintySettings.ShopCostPreview = v;
			MintySettings.Save();
		});
		AddToggle(list, "Giá xóa bài trong Deck View", MintySettings.ShowCardRemovalCost, v =>
		{
			MintySettings.ShowCardRemovalCost = v;
			MintySettings.Save();
		});
		AddToggle(list, "Đổi màu tên bài đã cường hóa", MintySettings.HighlightModifiedCards, v =>
		{
			MintySettings.HighlightModifiedCards = v;
			MintySettings.Save();
		});
		AddToggle(list, "Tự xếp lại thứ tự phần thưởng", MintySettings.ChangeRewardOrder, v =>
		{
			MintySettings.ChangeRewardOrder = v;
			MintySettings.Save();
		});
		AddToggle(list, "Ghim highlight chú giải bản đồ", MintySettings.StickyMapLegend, v =>
		{
			MintySettings.StickyMapLegend = v;
			MintySettings.Save();
		});
		AddToggle(list, "Ẩn tooltip từ khóa cơ bản", MintySettings.HideCommonKeywordTooltips, v =>
		{
			MintySettings.HideCommonKeywordTooltips = v;
			MintySettings.Save();
		});
		AddToggle(list, "Tooltip lá bài & hiệu ứng History Course", MintySettings.HistoryCourseTooltip, v =>
		{
			MintySettings.HistoryCourseTooltip = v;
			MintySettings.Save();
		});

		AddSectionHeader(list, "── iOS Polish ──");
		AddToggle(list, "Rung phản hồi (Taptic Haptics)", PortIosSettings.HapticsEnabled, v =>
		{
			PortIosSettings.HapticsEnabled = v;
			PortIosSettings.Save();
			if (v)
			{
				PortHaptics.Selection();
			}
		});
		AddToggle(list, "Chống chạm nhầm phần thưởng nhảy dòng", PortIosSettings.RewardTapGuard, v =>
		{
			PortIosSettings.RewardTapGuard = v;
			PortIosSettings.Save();
			if (!v)
			{
				PortRewardTapGuard.RestoreAll();
			}
		});
		AddToggle(list, "Tăng tương phản nhánh bản đồ", PortIosSettings.MapRouteContrast, v =>
		{
			PortIosSettings.MapRouteContrast = v;
			PortIosSettings.Save();
			PortMapPolish.OnSettingsChanged();
		});
		AddToggle(list, "Thu gọn bảng Chú giải bản đồ", PortIosSettings.CollapsibleMapLegend, v =>
		{
			PortIosSettings.CollapsibleMapLegend = v;
			PortIosSettings.Save();
			PortMapPolish.OnSettingsChanged();
		});

		var speedRow = new HBoxContainer
		{
			CustomMinimumSize = new Vector2(0f, 58f),
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
		};
		speedRow.AddThemeConstantOverride("separation", 12);
		var speedTitle = new Label
		{
			Text = "Tốc độ game (giữ qua Boss HitStop)",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			VerticalAlignment = VerticalAlignment.Center,
		};
		speedTitle.AddThemeFontSizeOverride("font_size", 26);
		speedTitle.AddThemeColorOverride("font_color", new Color(0.95f, 0.97f, 1f, 1f));
		speedRow.AddChild(speedTitle);
		var speedBtn = new Button
		{
			Text = PortIosSettings.FormatGameSpeedLabel(),
			CustomMinimumSize = new Vector2(116f, 48f),
			FocusMode = Control.FocusModeEnum.None,
			SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
		};
		speedBtn.AddThemeFontSizeOverride("font_size", 24);
		speedBtn.AddThemeColorOverride("font_color", Colors.White);
		ApplyActionButtonStyle(speedBtn, new Color(0.18f, 0.34f, 0.56f, 1f), new Color(0.45f, 0.7f, 0.95f, 0.9f));
		speedBtn.Pressed += () =>
		{
			PortIosSettings.CycleGameSpeed();
			speedBtn.Text = PortIosSettings.FormatGameSpeedLabel();
			PortHaptics.Selection();
		};
		speedRow.AddChild(speedBtn);
		list.AddChild(speedRow);
		_speedBtn = speedBtn;

		var ramLabel = new Label
		{
			Text = "RAM khả dụng: -- MB",
			HorizontalAlignment = HorizontalAlignment.Center,
			CustomMinimumSize = new Vector2(0f, 40f),
			VerticalAlignment = VerticalAlignment.Center,
		};
		ramLabel.AddThemeFontSizeOverride("font_size", 22);
		ramLabel.AddThemeColorOverride("font_color", new Color(0.75f, 0.85f, 0.95f, 0.85f));
		list.AddChild(ramLabel);
		_ramLabel = ramLabel;

		// Action row
		var sep = new HSeparator();
		rootVbox.AddChild(sep);

		var actions = new HBoxContainer();
		actions.AddThemeConstantOverride("separation", 12);
		rootVbox.AddChild(actions);

		var actionBg = new Color(0.18f, 0.24f, 0.34f, 1f);
		var actionBorder = new Color(0.45f, 0.6f, 0.82f, 0.8f);

		var resetRoundBtn = new Button
		{
			Text = "Reset Round",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(0f, 58f),
			FocusMode = Control.FocusModeEnum.None,
		};
		resetRoundBtn.AddThemeFontSizeOverride("font_size", 24);
		resetRoundBtn.AddThemeColorOverride("font_color", Colors.White);
		ApplyActionButtonStyle(resetRoundBtn, actionBg, actionBorder);
		resetRoundBtn.Pressed += () =>
		{
			ulong now = Time.GetTicksMsec();
			if (_resetConfirmUntilMs > now)
			{
				CloseMenu();
				Bs2GameplayQoL.ResetRound();
			}
			else
			{
				_resetConfirmUntilMs = now + ConfirmWindowMs;
				resetRoundBtn.Text = "Xác nhận?";
			}
		};
		actions.AddChild(resetRoundBtn);
		_resetRoundBtn = resetRoundBtn;

		var restartRunBtn = new Button
		{
			Text = "Restart Run",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(0f, 58f),
			FocusMode = Control.FocusModeEnum.None,
		};
		restartRunBtn.AddThemeFontSizeOverride("font_size", 24);
		restartRunBtn.AddThemeColorOverride("font_color", Colors.White);
		ApplyActionButtonStyle(restartRunBtn, actionBg, actionBorder);
		restartRunBtn.Pressed += () =>
		{
			ulong now = Time.GetTicksMsec();
			if (_restartConfirmUntilMs > now)
			{
				CloseMenu();
				Bs2GameplayQoL.RestartRun();
			}
			else
			{
				_restartConfirmUntilMs = now + ConfirmWindowMs;
				restartRunBtn.Text = "Xác nhận?";
			}
		};
		actions.AddChild(restartRunBtn);
		_restartRunBtn = restartRunBtn;

		var resetPosBtn = new Button
		{
			Text = "Reset vị trí HUD",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(0f, 58f),
			FocusMode = Control.FocusModeEnum.None,
		};
		resetPosBtn.AddThemeFontSizeOverride("font_size", 24);
		resetPosBtn.AddThemeColorOverride("font_color", Colors.White);
		ApplyActionButtonStyle(resetPosBtn, actionBg, actionBorder);
		resetPosBtn.Pressed += () =>
		{
			Bs2DamageTracker.ResetDragOffset();
			Bs2HudWidgets.ResetPotionPosition();
			Bs2HudWidgets.ResetClockPosition();
		};
		actions.AddChild(resetPosBtn);

		return backdrop;
	}

	private static void ApplyActionButtonStyle(Button button, Color bg, Color border)
	{
		var normal = new StyleBoxFlat { BgColor = bg };
		normal.SetCornerRadiusAll(8);
		normal.SetBorderWidthAll(1);
		normal.BorderColor = border;
		normal.SetContentMargin(Side.Left, 12f);
		normal.SetContentMargin(Side.Right, 12f);

		var active = new StyleBoxFlat { BgColor = bg.Lightened(0.14f) };
		active.SetCornerRadiusAll(8);
		active.SetBorderWidthAll(2);
		active.BorderColor = border.Lightened(0.15f);
		active.SetContentMargin(Side.Left, 12f);
		active.SetContentMargin(Side.Right, 12f);

		var disabled = new StyleBoxFlat { BgColor = new Color(0.14f, 0.16f, 0.2f, 0.65f) };
		disabled.SetCornerRadiusAll(8);
		disabled.SetBorderWidthAll(1);
		disabled.BorderColor = new Color(0.3f, 0.34f, 0.4f, 0.45f);
		disabled.SetContentMargin(Side.Left, 12f);
		disabled.SetContentMargin(Side.Right, 12f);

		button.AddThemeStyleboxOverride("normal", normal);
		button.AddThemeStyleboxOverride("hover", active);
		button.AddThemeStyleboxOverride("pressed", active);
		button.AddThemeStyleboxOverride("disabled", disabled);
		button.AddThemeColorOverride("font_disabled_color", new Color(0.55f, 0.58f, 0.62f, 0.75f));
	}

	private static void AddSectionHeader(VBoxContainer parent, string text)
	{
		var header = new Label
		{
			Text = text,
			HorizontalAlignment = HorizontalAlignment.Center,
			CustomMinimumSize = new Vector2(0f, 44f),
			VerticalAlignment = VerticalAlignment.Center,
		};
		header.AddThemeFontSizeOverride("font_size", 24);
		header.AddThemeColorOverride("font_color", new Color(0.62f, 0.82f, 1f, 0.95f));
		parent.AddChild(header);
	}

	private static void AddToggle(VBoxContainer parent, string text, bool initialValue, Action<bool> onChanged)
	{
		var row = new HBoxContainer
		{
			CustomMinimumSize = new Vector2(0f, 58f),
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
		};
		row.AddThemeConstantOverride("separation", 12);

		var label = new Label
		{
			Text = text,
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			VerticalAlignment = VerticalAlignment.Center,
		};
		label.AddThemeFontSizeOverride("font_size", 26);
		label.AddThemeColorOverride("font_color", new Color(0.95f, 0.97f, 1f, 1f));
		row.AddChild(label);

		bool state = initialValue;
		var toggleBtn = new Button
		{
			CustomMinimumSize = new Vector2(116f, 48f),
			FocusMode = Control.FocusModeEnum.None,
			SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
		};
		toggleBtn.AddThemeFontSizeOverride("font_size", 24);
		toggleBtn.AddThemeColorOverride("font_color", Colors.White);

		void RefreshToggleVisual()
		{
			toggleBtn.Text = state ? "BẬT" : "TẮT";
			Color bg = state ? new Color(0.16f, 0.58f, 0.28f, 1f) : new Color(0.24f, 0.27f, 0.33f, 1f);
			Color border = state ? new Color(0.32f, 0.78f, 0.45f, 0.95f) : new Color(0.45f, 0.49f, 0.56f, 0.8f);
			ApplyActionButtonStyle(toggleBtn, bg, border);
		}

		RefreshToggleVisual();
		toggleBtn.Pressed += () =>
		{
			state = !state;
			RefreshToggleVisual();
			onChanged(state);
		};
		row.AddChild(toggleBtn);
		parent.AddChild(row);
	}
}
