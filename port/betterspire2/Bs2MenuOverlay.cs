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

		var pillStyle = new StyleBoxFlat { BgColor = new Color(0.08f, 0.14f, 0.22f, 0.72f) };
		pillStyle.SetCornerRadiusAll(6);
		pillStyle.SetBorderWidthAll(1);
		pillStyle.BorderColor = new Color(0.45f, 0.65f, 0.9f, 0.55f);
		pillStyle.SetContentMargin(Side.Left, 10f);
		pillStyle.SetContentMargin(Side.Right, 10f);
		pillStyle.SetContentMargin(Side.Top, 3f);
		pillStyle.SetContentMargin(Side.Bottom, 3f);

		var pill = new Button
		{
			Name = "Bs2PillButton",
			Text = "BS2",
			FocusMode = Control.FocusModeEnum.None,
			AnchorLeft = 0.5f,
			AnchorRight = 0.5f,
			AnchorTop = 0f,
			AnchorBottom = 0f,
			OffsetLeft = 104f,
			OffsetRight = 158f,
			OffsetTop = PortSafeArea.TopInset + 6f,
			OffsetBottom = PortSafeArea.TopInset + 32f,
		};
		pill.AddThemeFontSizeOverride("font_size", 14);
		pill.AddThemeColorOverride("font_color", new Color(0.95f, 0.98f, 1f, 0.95f));
		pill.AddThemeStyleboxOverride("normal", pillStyle);
		pill.AddThemeStyleboxOverride("hover", pillStyle);
		pill.AddThemeStyleboxOverride("pressed", pillStyle);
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
				_pillBtn.OffsetBottom = topInset + 32f;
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
		panelStyle.BorderColor = new Color(0.4f, 0.55f, 0.78f, 0.8f);
		panelStyle.SetCornerRadiusAll(12);
		panelStyle.SetContentMarginAll(18f);

		var panel = new PanelContainer
		{
			Name = "Bs2Panel",
			AnchorLeft = 0.5f,
			AnchorTop = 0.5f,
			AnchorRight = 0.5f,
			AnchorBottom = 0.5f,
			OffsetLeft = -320f,
			OffsetRight = 320f,
			OffsetTop = -310f,
			OffsetBottom = 310f,
			MouseFilter = Control.MouseFilterEnum.Stop,
		};
		panel.AddThemeStyleboxOverride("panel", panelStyle);
		backdrop.AddChild(panel);

		var rootVbox = new VBoxContainer();
		rootVbox.AddThemeConstantOverride("separation", 10);
		panel.AddChild(rootVbox);

		// Header
		var header = new HBoxContainer();
		var title = new Label
		{
			Text = "BetterSpire2 (iOS)",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
		};
		title.AddThemeFontSizeOverride("font_size", 24);
		title.AddThemeColorOverride("font_color", Colors.White);
		header.AddChild(title);

		var closeBtn = new Button
		{
			Text = "Đóng",
			CustomMinimumSize = new Vector2(96f, 40f),
			FocusMode = Control.FocusModeEnum.None,
		};
		closeBtn.AddThemeFontSizeOverride("font_size", 18);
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
		list.AddThemeConstantOverride("separation", 6);
		scroll.AddChild(list);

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

		// Action row
		var sep = new HSeparator();
		rootVbox.AddChild(sep);

		var actions = new HBoxContainer();
		actions.AddThemeConstantOverride("separation", 10);
		rootVbox.AddChild(actions);

		var resetRoundBtn = new Button
		{
			Text = "Reset Round",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(0f, 44f),
			FocusMode = Control.FocusModeEnum.None,
		};
		resetRoundBtn.AddThemeFontSizeOverride("font_size", 18);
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
				resetRoundBtn.Text = "Bấm lại để xác nhận!";
			}
		};
		actions.AddChild(resetRoundBtn);
		_resetRoundBtn = resetRoundBtn;

		var restartRunBtn = new Button
		{
			Text = "Restart Run",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(0f, 44f),
			FocusMode = Control.FocusModeEnum.None,
		};
		restartRunBtn.AddThemeFontSizeOverride("font_size", 18);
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
				restartRunBtn.Text = "Bấm lại để xác nhận!";
			}
		};
		actions.AddChild(restartRunBtn);
		_restartRunBtn = restartRunBtn;

		var resetPosBtn = new Button
		{
			Text = "Reset vị trí HUD",
			CustomMinimumSize = new Vector2(150f, 44f),
			FocusMode = Control.FocusModeEnum.None,
		};
		resetPosBtn.AddThemeFontSizeOverride("font_size", 16);
		resetPosBtn.Pressed += () =>
		{
			Bs2DamageTracker.ResetDragOffset();
			Bs2HudWidgets.ResetPotionPosition();
			Bs2HudWidgets.ResetClockPosition();
		};
		actions.AddChild(resetPosBtn);

		return backdrop;
	}

	private static void AddToggle(VBoxContainer parent, string text, bool initialValue, Action<bool> onChanged)
	{
		var check = new CheckButton
		{
			Text = text,
			ButtonPressed = initialValue,
			FocusMode = Control.FocusModeEnum.None,
			CustomMinimumSize = new Vector2(0f, 42f),
		};
		check.AddThemeFontSizeOverride("font_size", 19);
		check.Toggled += (bool pressed) => onChanged(pressed);
		parent.AddChild(check);
	}
}
