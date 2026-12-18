using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Debug;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Fallback B (HUD-only safe insets) for iOS displays with notch / Dynamic Island / home indicator.
/// Keeps Window.GlobalCanvasTransform at Transform2D.Identity so full-screen backgrounds,
/// OverlayBackstop modals (e.g. Loot!), and NTransition always fill 100% of the viewport without
/// black letterboxing or edge gaps, while insetting edge-anchored HUD clusters using logical
/// safe-area insets derived from DisplayServer.GetDisplaySafeArea().
/// </summary>
internal static class PortSafeArea
{
	private readonly struct ControlBase
	{
		public readonly float Left;
		public readonly float Top;
		public readonly float Right;
		public readonly float Bottom;

		public ControlBase(Control c)
		{
			Left = c.OffsetLeft;
			Top = c.OffsetTop;
			Right = c.OffsetRight;
			Bottom = c.OffsetBottom;
		}
	}

	private readonly struct CardSelectionLayoutInfo
	{
		public readonly Control CardRow;
		public readonly Control? BottomContainer;
		public readonly int CardCount;
		public readonly float CardSpacing;

		public CardSelectionLayoutInfo(Control cardRow, Control? bottomContainer, int cardCount, float cardSpacing)
		{
			CardRow = cardRow;
			BottomContainer = bottomContainer;
			CardCount = cardCount;
			CardSpacing = cardSpacing;
		}
	}

	private const double PollIntervalMs = 250.0;
	private static readonly Vector2 MainMenuButtonsScale = new Vector2(1.15f, 1.15f);
	private static readonly Vector2 ProfileButtonScale = new Vector2(1.2f, 1.2f);
	private const float CardSelectionTargetScale = 1.50f;
	private const float CardSelectionBannerShiftY = -100f;
	private const float CardSelectionRowShiftY = -68f;
	private const float CardSelectionBottomMaxShiftY = 36f;

	private static readonly Dictionary<ulong, ControlBase> _baseOffsets = new Dictionary<ulong, ControlBase>();
	private static readonly Dictionary<ulong, Node> _trackedRoots = new Dictionary<ulong, Node>();
	private static readonly Dictionary<ulong, CardSelectionLayoutInfo> _cardSelectionLayouts = new Dictionary<ulong, CardSelectionLayoutInfo>();

	private static Window? _window;
	private static bool _attached;
	private static double _lastPollMs = -1e9;
	private static Rect2I _lastSafeArea;
	private static DisplayServer.ScreenOrientation _lastOrientation = (DisplayServer.ScreenOrientation)(-1);

	private static bool IsIos => PortPlatform.IsIos;

	public static float LeftInset { get; private set; }

	public static float TopInset { get; private set; }

	public static float RightInset { get; private set; }

	public static float BottomInset { get; private set; }

	public static Vector2 BottomLeftInset => IsIos ? new Vector2(LeftInset, -BottomInset) : Vector2.Zero;

	public static Vector2 BottomRightInset => IsIos ? new Vector2(-RightInset, -BottomInset) : Vector2.Zero;

	/// <summary>
	/// Shifts NCommonBanner upward on iOS card selection screens so larger cards have generous
	/// vertical clearance below the banner while staying well clear of the top bar.
	/// </summary>
	public static Vector2 GetBannerOffset(Control? banner)
	{
		if (!IsIos || !IsInsideCardSelectionScreen(banner))
		{
			return Vector2.Zero;
		}
		return new Vector2(0f, CardSelectionBannerShiftY);
	}

	/// <summary>
	/// Shifts bottom action buttons (e.g. Skip) slightly downward on iOS card selection screens
	/// while respecting BottomInset so the button stays cleanly above the home indicator.
	/// </summary>
	public static Vector2 GetCardSelectionBottomOffset(Control? ctrl)
	{
		if (!IsIos || !IsInsideCardSelectionScreen(ctrl))
		{
			return Vector2.Zero;
		}
		return new Vector2(0f, ComputeCardSelectionBottomShiftY());
	}

	/// <summary>
	/// Enlarges and re-centers the card row on iOS Choose-a-Card screens (NCardRewardSelectionScreen
	/// and NChooseACardSelectionScreen) so card text is comfortably legible on phone screens.
	/// Auto-fits horizontally for 4-5+ cards or narrower viewports (e.g. iPad).
	/// </summary>
	public static void ApplyCardSelectionScreen(
		Control? screen,
		Control? cardRow,
		Control? bottomContainer,
		int cardCount,
		float cardSpacing)
	{
		if (!IsIos || screen == null || cardRow == null
			|| !GodotObject.IsInstanceValid(screen) || !GodotObject.IsInstanceValid(cardRow))
		{
			return;
		}

		ulong id = screen.GetInstanceId();
		_trackedRoots[id] = screen;
		_cardSelectionLayouts[id] = new CardSelectionLayoutInfo(cardRow, bottomContainer, cardCount, cardSpacing);

		ApplyShiftIfChanged(cardRow, 0f, CardSelectionRowShiftY);
		UpdateCardRowScale(screen, cardRow, cardCount, cardSpacing);

		if (bottomContainer != null && GodotObject.IsInstanceValid(bottomContainer))
		{
			ApplyShiftIfChanged(bottomContainer, 0f, ComputeCardSelectionBottomShiftY());
		}
	}

	/// <summary>
	/// Updates the scale of the card row on an iOS Choose-a-Card screen (e.g. after option reroll
	/// or orientation/viewport size change).
	/// </summary>
	public static void UpdateCardRowScale(Control? screen, Control? cardRow, int cardCount, float cardSpacing)
	{
		if (!IsIos || screen == null || cardRow == null
			|| !GodotObject.IsInstanceValid(screen) || !GodotObject.IsInstanceValid(cardRow))
		{
			return;
		}

		ulong id = screen.GetInstanceId();
		if (_cardSelectionLayouts.TryGetValue(id, out CardSelectionLayoutInfo existing))
		{
			_cardSelectionLayouts[id] = new CardSelectionLayoutInfo(cardRow, existing.BottomContainer, cardCount, cardSpacing);
		}

		Rect2 visible = screen.GetViewportRect();
		float availWidth = visible.Size.X - LeftInset - RightInset - 80f;
		int count = Math.Max(1, cardCount);
		float baseWidth = (count - 1) * cardSpacing + NCard.defaultSize.X * NCardHolder.smallScale.X;
		float fitWidth = (availWidth > 0f && baseWidth > 0f) ? (availWidth / baseWidth) : CardSelectionTargetScale;
		float scale = Mathf.Clamp(Mathf.Min(CardSelectionTargetScale, fitWidth), 1.0f, CardSelectionTargetScale);

		cardRow.PivotOffset = Vector2.Zero;
		cardRow.Scale = new Vector2(scale, scale);
	}

	/// <summary>
	/// Returns the parent Control scale of a card holder on iOS (Vector2.One elsewhere) so hover tips
	/// align cleanly next to enlarged card rows without overlapping the card text.
	/// </summary>
	public static Vector2 GetCardHolderParentScale(NCardHolder? holder)
	{
		if (!IsIos || holder == null || !GodotObject.IsInstanceValid(holder))
		{
			return Vector2.One;
		}
		return holder.GetParent() is Control parent ? parent.Scale : Vector2.One;
	}

	/// <summary>
	/// Returns the effective visual scale of a card holder including its parent container scale on iOS.
	/// </summary>
	public static Vector2 GetCardHolderVisualScale(NCardHolder? holder)
	{
		if (holder == null || !GodotObject.IsInstanceValid(holder))
		{
			return Vector2.One;
		}
		return holder.Scale * GetCardHolderParentScale(holder);
	}

	/// <summary>
	/// Returns the iOS safe-area offset for an NBackButton. On NCardLibrary, shifts the button
	/// past the left filter column to the bottom-left of the card grid so it never overlaps Cost [0]
	/// or the bottom filter checkboxes. Other submenus keep the standard BottomLeftInset.
	/// </summary>
	public static Vector2 GetBackButtonOffset(NBackButton? backButton)
	{
		if (!IsIos)
		{
			return Vector2.Zero;
		}
		if (backButton != null && GodotObject.IsInstanceValid(backButton) && backButton.GetParent() is NCardLibrary lib)
		{
			FindCardLibraryPanels(lib, out _, out Control? leftPanel, out _, out Control? cardGrid);
			float targetX;
			if (leftPanel != null && leftPanel.Size.X > 100f)
			{
				targetX = leftPanel.GlobalPosition.X + leftPanel.Size.X + 12f;
			}
			else if (cardGrid != null && cardGrid.GlobalPosition.X > 150f)
			{
				targetX = cardGrid.GlobalPosition.X + 8f;
			}
			else
			{
				targetX = LeftInset + 430f;
			}
			float clampedX = Mathf.Clamp(targetX, LeftInset + 380f, 720f);
			return new Vector2(clampedX, -BottomInset);
		}
		return BottomLeftInset;
	}

	public static void Attach(Window? window)
	{
		if (!IsIos || window == null || _attached)
		{
			return;
		}
		_attached = true;
		_window = window;

		window.GlobalCanvasTransform = Transform2D.Identity;

		SceneTree? tree = window.GetTree();
		if (tree != null)
		{
			tree.NodeAdded += OnNodeAdded;
		}

		window.Connect(Viewport.SignalName.SizeChanged, Callable.From(() => Apply(window)));
		Apply(window);
		Callable.From(() => Apply(window)).CallDeferred();
	}

	public static void Apply(Window? window)
	{
		if (!IsIos || window == null || !GodotObject.IsInstanceValid(window))
		{
			return;
		}

		// Always keep root canvas full-screen (no black box on popups or transitions).
		window.GlobalCanvasTransform = Transform2D.Identity;

		Vector2I winSize = SafeWindowSize();
		Rect2 visible = window.GetVisibleRect();
		Rect2I safe = SafeAreaPixels();

		if (visible.Size.X <= 0f || visible.Size.Y <= 0f || safe.Size.X <= 0 || safe.Size.Y <= 0)
		{
			Log.Info(string.Format(
				CultureInfo.InvariantCulture,
				"[PortSafeArea] Apply skipped (zero rect): windowSize={0} visibleRect={1} safeArea={2}",
				winSize, visible, safe));
			return;
		}

		Transform2D stretch = window.GetStretchTransform();
		Transform2D stretchInv;
		if (Mathf.Abs(stretch.Determinant()) > 1e-6f)
		{
			stretchInv = stretch.AffineInverse();
		}
		else if (winSize.X > 0 && winSize.Y > 0)
		{
			float invX = visible.Size.X / winSize.X;
			float invY = visible.Size.Y / winSize.Y;
			stretchInv = new Transform2D(new Vector2(invX, 0f), new Vector2(0f, invY), Vector2.Zero);
		}
		else
		{
			stretchInv = Transform2D.Identity;
		}

		Vector2 safeTopLeft = stretchInv * new Vector2(safe.Position.X, safe.Position.Y);
		Vector2 safeBottomRight = stretchInv * new Vector2(safe.Position.X + safe.Size.X, safe.Position.Y + safe.Size.Y);

		float maxH = visible.Size.X * 0.2f;
		float maxV = visible.Size.Y * 0.15f;

		LeftInset = Mathf.Clamp(safeTopLeft.X, 0f, maxH);
		TopInset = Mathf.Clamp(safeTopLeft.Y, 0f, maxV);
		RightInset = Mathf.Clamp(visible.Size.X - safeBottomRight.X, 0f, maxH);
		BottomInset = Mathf.Clamp(visible.Size.Y - safeBottomRight.Y, 0f, maxV);

		_lastSafeArea = safe;
		try
		{
			_lastOrientation = DisplayServer.ScreenGetOrientation();
		}
		catch (Exception)
		{
		}

		Log.Info(string.Format(
			CultureInfo.InvariantCulture,
			"[PortSafeArea] HUD insets: windowSize={0} visibleRect={1} safeArea={2} insets=(L={3:0.0}, T={4:0.0}, R={5:0.0}, B={6:0.0})",
			winSize, visible, safe, LeftInset, TopInset, RightInset, BottomInset));

		ReapplyAllTracked();
	}

	/// <summary>
	/// Cheaply checks for safe-area or orientation changes (e.g. 180-degree landscape flip where
	/// pixel window dimensions do not change and Viewport.SizeChanged may not fire).
	/// </summary>
	public static void Poll(double nowMs)
	{
		if (!_attached || _window == null || !GodotObject.IsInstanceValid(_window))
		{
			return;
		}
		if (nowMs - _lastPollMs < PollIntervalMs)
		{
			return;
		}
		_lastPollMs = nowMs;

		Rect2I safe = SafeAreaPixels();
		DisplayServer.ScreenOrientation orientation = _lastOrientation;
		try
		{
			orientation = DisplayServer.ScreenGetOrientation();
		}
		catch (Exception)
		{
		}

		if (safe.Size.X > 0 && safe.Size.Y > 0 && (safe != _lastSafeArea || orientation != _lastOrientation))
		{
			Apply(_window);
		}
	}

	/// <summary>
	/// Re-captures base offsets for EnergyCounterContainer after game code explicitly repositions it
	/// (e.g. Regent character with star counter in NCombatUi.Activate), then applies safe-area shift.
	/// </summary>
	public static void RefreshCombatEnergy(Control? energyContainer)
	{
		if (!IsIos || energyContainer == null || !GodotObject.IsInstanceValid(energyContainer))
		{
			return;
		}
		_baseOffsets.Remove(energyContainer.GetInstanceId());
		ApplyShift(energyContainer, LeftInset, -BottomInset);
	}

	private static void OnNodeAdded(Node node)
	{
		if (!IsIos || node == null)
		{
			return;
		}
		if (node is NTopBar || node is NRelicInventory || node is NCombatUi || node is NMainMenu
			|| node is NDebugInfoLabelManager || node is NInspectCardScreen || node is NCardLibrary)
		{
			ulong id = node.GetInstanceId();
			_trackedRoots[id] = node;
			if (node is NCardLibrary cardLib)
			{
				cardLib.Connect(CanvasItem.SignalName.VisibilityChanged, Callable.From(() =>
				{
					if (GodotObject.IsInstanceValid(cardLib) && cardLib.Visible)
					{
						Callable.From(() => ApplyNodeIfValid(id)).CallDeferred();
					}
				}));
			}
			Callable.From(() => ApplyNodeIfValid(id)).CallDeferred();
		}
	}

	private static void ApplyNodeIfValid(ulong id)
	{
		if (!_trackedRoots.TryGetValue(id, out Node? node))
		{
			return;
		}
		if (node == null || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
		{
			_trackedRoots.Remove(id);
			return;
		}
		ApplyNode(node);
	}

	private static void ReapplyAllTracked()
	{
		if (_trackedRoots.Count == 0)
		{
			return;
		}
		List<ulong>? stale = null;
		foreach (KeyValuePair<ulong, Node> kv in _trackedRoots)
		{
			if (kv.Value == null || !GodotObject.IsInstanceValid(kv.Value) || !kv.Value.IsInsideTree())
			{
				stale ??= new List<ulong>();
				stale.Add(kv.Key);
				continue;
			}
			ApplyNode(kv.Value);
		}
		if (stale != null)
		{
			foreach (ulong id in stale)
			{
				_trackedRoots.Remove(id);
				_cardSelectionLayouts.Remove(id);
			}
		}
		PruneBaseOffsets();
	}

	private static void PruneBaseOffsets()
	{
		if (_baseOffsets.Count < 64)
		{
			return;
		}
		List<ulong>? stale = null;
		foreach (ulong id in _baseOffsets.Keys)
		{
			if (!GodotObject.IsInstanceIdValid(id))
			{
				stale ??= new List<ulong>();
				stale.Add(id);
			}
		}
		if (stale != null)
		{
			foreach (ulong id in stale)
			{
				_baseOffsets.Remove(id);
			}
		}
	}

	private static void ApplyNode(Node node)
	{
		try
		{
			switch (node)
			{
				case NTopBar topBar:
					ApplyTopBar(topBar);
					break;
				case NRelicInventory relics:
					ApplyRelicInventory(relics);
					break;
				case NCombatUi combatUi:
					ApplyCombatUi(combatUi);
					break;
				case NMainMenu mainMenu:
					ApplyMainMenu(mainMenu);
					break;
				case NDebugInfoLabelManager debugInfo:
					ApplyDebugInfoLabels(debugInfo);
					break;
				case NInspectCardScreen inspectCard:
					ApplyInspectCardScreen(inspectCard);
					break;
				case NCardLibrary cardLibrary:
					ApplyCardLibrary(cardLibrary);
					break;
				case NCardRewardSelectionScreen:
				case NChooseACardSelectionScreen:
					if (node is Control selScreen && _cardSelectionLayouts.TryGetValue(node.GetInstanceId(), out CardSelectionLayoutInfo info))
					{
						ApplyCardSelectionScreen(selScreen, info.CardRow, info.BottomContainer, info.CardCount, info.CardSpacing);
					}
					break;
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[PortSafeArea] ApplyNode({node.GetType().Name}) error: {ex.Message}");
		}
	}

	private static void ApplyTopBar(NTopBar topBar)
	{
		Control? portrait = topBar.GetNodeOrNull<Control>("%TopBarPortrait");
		Control? pause = topBar.GetNodeOrNull<Control>("%PauseButton");
		Control? leftParent = portrait?.GetParent() as Control;
		Control? rightParent = pause?.GetParent() as Control;

		if (leftParent != null && leftParent != topBar && leftParent == rightParent)
		{
			// Single inner content container (stone background remains full-width sibling)
			ApplyStretchOrShift(leftParent, LeftInset, TopInset, RightInset, 0f, isRightAnchored: false);
			return;
		}

		bool handledLeft = false;
		bool handledRight = false;

		if (leftParent != null && leftParent != topBar)
		{
			ApplyStretchOrShift(leftParent, LeftInset, TopInset, RightInset, 0f, isRightAnchored: false);
			handledLeft = true;
		}
		if (rightParent != null && rightParent != topBar)
		{
			ApplyStretchOrShift(rightParent, LeftInset, TopInset, RightInset, 0f, isRightAnchored: true);
			handledRight = true;
		}

		if (!handledLeft)
		{
			ShiftIfDirectOrFallback(topBar, "%TopBarPortrait", LeftInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%TopBarPortraitTip", LeftInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%TopBarHp", LeftInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%TopBarGold", LeftInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%PotionContainer", LeftInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%RoomIcon", LeftInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%FloorIcon", LeftInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%BossIcon", LeftInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%Modifiers", LeftInset, TopInset);
		}
		else
		{
			// Shift %Modifiers if it sits directly under topBar rather than inside leftParent
			Control? mods = topBar.GetNodeOrNull<Control>("%Modifiers");
			if (mods != null && mods.GetParent() == topBar)
			{
				ApplyShift(mods, LeftInset, TopInset);
			}
		}

		if (!handledRight)
		{
			ShiftIfDirectOrFallback(topBar, "%Map", -RightInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%Deck", -RightInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%PauseButton", -RightInset, TopInset);
			ShiftIfDirectOrFallback(topBar, "%TimerContainer", -RightInset, TopInset);
		}
		else
		{
			Control? timer = topBar.GetNodeOrNull<Control>("%TimerContainer");
			if (timer != null && timer.GetParent() == topBar)
			{
				ApplyShift(timer, -RightInset, TopInset);
			}
		}
	}

	private static void ApplyRelicInventory(NRelicInventory relics)
	{
		if (relics.AnchorRight - relics.AnchorLeft > 0.5f)
		{
			ApplyStretchInsets(relics, LeftInset, TopInset, RightInset, 0f);
		}
		else
		{
			ApplyShift(relics, LeftInset, TopInset);
		}
	}

	private static void ApplyCombatUi(NCombatUi combatUi)
	{
		Control? energy = combatUi.GetNodeOrNull<Control>("%EnergyCounterContainer");
		if (energy != null)
		{
			ApplyShift(energy, LeftInset, -BottomInset);
		}

		Control? star = combatUi.GetNodeOrNull<Control>("%StarCounter");
		if (star != null && star.GetParent() == combatUi)
		{
			ApplyShift(star, LeftInset, -BottomInset);
		}
	}

	private static void ApplyMainMenu(NMainMenu mainMenu)
	{
		Control? profileBtn = mainMenu.GetNodeOrNull<Control>("%ChangeProfileButton");
		if (profileBtn != null)
		{
			ApplyShift(profileBtn, LeftInset, TopInset);
			profileBtn.PivotOffset = Vector2.Zero;
			profileBtn.Scale = ProfileButtonScale;
		}

		Control? patchNotesBtn = mainMenu.GetNodeOrNull<Control>("%PatchNotesButton");
		if (patchNotesBtn != null)
		{
			ApplyShift(patchNotesBtn, -RightInset, TopInset);
		}

		Control? menuButtons = mainMenu.GetNodeOrNull<Control>("%MainMenuTextButtons");
		if (menuButtons != null)
		{
			ApplyShift(menuButtons, 0f, -BottomInset * 0.5f);
			menuButtons.PivotOffset = menuButtons.Size * 0.5f;
			menuButtons.Scale = MainMenuButtonsScale;
			Callable.From(() =>
			{
				if (GodotObject.IsInstanceValid(menuButtons))
				{
					menuButtons.PivotOffset = menuButtons.Size * 0.5f;
				}
			}).CallDeferred();
		}
	}

	private static void ApplyDebugInfoLabels(NDebugInfoLabelManager dbg)
	{
		Control? releaseInfo = dbg.GetNodeOrNull<Control>("%ReleaseInfo");
		Control? parent = releaseInfo?.GetParent() as Control;
		if (parent != null && !ReferenceEquals(parent, dbg) && parent.AnchorLeft > 0.5f
			&& parent.AnchorRight - parent.AnchorLeft <= 0.5f
			&& parent.GetNodeOrNull<Control>("%PatchNotesButton") == null)
		{
			float dy = parent.AnchorTop < 0.5f ? TopInset : -BottomInset;
			ApplyShift(parent, -RightInset, dy);
			return;
		}

		ShiftDebugLabel(dbg, "%ReleaseInfo");
		ShiftDebugLabel(dbg, "%ModdedWarning");
		ShiftDebugLabel(dbg, "%DebugSeed");
	}

	private static void ShiftDebugLabel(Node dbg, string path)
	{
		Control? c = dbg.GetNodeOrNull<Control>(path);
		if (c != null)
		{
			float dy = c.AnchorTop < 0.5f ? TopInset : -BottomInset;
			ApplyShift(c, -RightInset, dy);
		}
	}

	private static void ApplyInspectCardScreen(NInspectCardScreen screen)
	{
		float liftY = -BottomInset * 0.5f;
		Control? upgradeTickbox = screen.GetNodeOrNull<Control>("%Upgrade");
		Control? upgradeLabel = screen.GetNodeOrNull<Control>("%ShowUpgradeLabel");
		Control? parent = upgradeTickbox?.GetParent() as Control;

		if (parent != null && parent != screen && parent.AnchorTop > 0.5f && parent.AnchorBottom > 0.5f)
		{
			ApplyShift(parent, 0f, liftY);
			return;
		}

		if (upgradeTickbox != null)
		{
			ApplyShift(upgradeTickbox, 0f, liftY);
		}
		if (upgradeLabel != null)
		{
			ApplyShift(upgradeLabel, 0f, liftY);
		}
	}

	private static void ApplyCardLibrary(NCardLibrary lib)
	{
		FindCardLibraryPanels(lib, out Control? lca, out Control? leftPanel, out Control? rightPanel, out _);

		Node? rightInsetAncestor = null;
		if (lca != null && lca != lib && (lca is Container || lca.AnchorRight - lca.AnchorLeft > 0.5f))
		{
			ApplyStretchInsets(lca, LeftInset, TopInset, RightInset, 0f);
			rightInsetAncestor = lca;
		}
		else
		{
			if (leftPanel != null)
			{
				ApplyShift(leftPanel, LeftInset, TopInset);
			}
			if (rightPanel != null)
			{
				ApplyStretchInsets(rightPanel, LeftInset, TopInset, RightInset, 0f);
				rightInsetAncestor = rightPanel;
			}
		}

		Control? cardCountLabel = lib.GetNodeOrNull<Control>("%CardCountLabel");
		if (cardCountLabel != null && (rightInsetAncestor == null
			|| (cardCountLabel != rightInsetAncestor && !rightInsetAncestor.IsAncestorOf(cardCountLabel))))
		{
			ApplyShift(cardCountLabel, -RightInset, TopInset);
		}

		NBackButton? backBtn = lib.GetNodeOrNull<NBackButton>("BackButton");
		if (backBtn != null && GodotObject.IsInstanceValid(backBtn))
		{
			backBtn.CallDeferred(NBackButton.MethodName.OnWindowChange);
		}
	}

	private static void FindCardLibraryPanels(
		NCardLibrary lib,
		out Control? lca,
		out Control? leftPanel,
		out Control? rightPanel,
		out Control? cardGrid)
	{
		lca = null;
		leftPanel = null;
		rightPanel = null;
		cardGrid = lib.GetNodeOrNull<Control>("%CardGrid");
		Control? searchBar = lib.GetNodeOrNull<Control>("%SearchBar");
		if (searchBar == null && cardGrid == null)
		{
			return;
		}

		if (searchBar == null || cardGrid == null)
		{
			leftPanel = searchBar?.GetParent() as Control ?? searchBar;
			rightPanel = cardGrid;
			return;
		}

		List<Node> searchChain = new List<Node>();
		for (Node? cur = searchBar; cur != null; cur = cur.GetParent())
		{
			searchChain.Add(cur);
			if (cur == lib)
			{
				break;
			}
		}

		List<Node> gridChain = new List<Node>();
		for (Node? cur = cardGrid; cur != null; cur = cur.GetParent())
		{
			gridChain.Add(cur);
			if (cur == lib)
			{
				break;
			}
		}

		int sIdx = searchChain.Count - 1;
		int gIdx = gridChain.Count - 1;
		Node? common = null;
		while (sIdx >= 0 && gIdx >= 0 && searchChain[sIdx] == gridChain[gIdx])
		{
			common = searchChain[sIdx];
			sIdx--;
			gIdx--;
		}

		lca = common as Control;
		if (sIdx >= 0)
		{
			leftPanel = searchChain[sIdx] as Control;
		}
		if (gIdx >= 0)
		{
			rightPanel = gridChain[gIdx] as Control;
		}
		if (leftPanel == null)
		{
			leftPanel = searchBar.GetParent() as Control ?? searchBar;
		}
		if (rightPanel == null)
		{
			rightPanel = cardGrid;
		}
	}

	private static void ShiftIfDirectOrFallback(Node root, string path, float dx, float dy)
	{
		Control? c = root.GetNodeOrNull<Control>(path);
		if (c != null)
		{
			ApplyShift(c, dx, dy);
		}
	}

	private static void ApplyStretchOrShift(Control ctrl, float left, float top, float right, float bottom, bool isRightAnchored)
	{
		if (ctrl.AnchorRight - ctrl.AnchorLeft > 0.5f)
		{
			ApplyStretchInsets(ctrl, left, top, right, bottom);
		}
		else
		{
			ApplyShift(ctrl, isRightAnchored ? -right : left, top - bottom);
		}
	}

	private static ControlBase GetOrRecordBase(Control ctrl)
	{
		ulong id = ctrl.GetInstanceId();
		if (!_baseOffsets.TryGetValue(id, out ControlBase b))
		{
			b = new ControlBase(ctrl);
			_baseOffsets[id] = b;
		}
		return b;
	}

	private static void ApplyStretchInsets(Control ctrl, float left, float top, float right, float bottom)
	{
		ControlBase b = GetOrRecordBase(ctrl);
		ctrl.OffsetLeft = b.Left + left;
		ctrl.OffsetTop = b.Top + top;
		ctrl.OffsetRight = b.Right - right;
		ctrl.OffsetBottom = b.Bottom - bottom;
	}

	private static void ApplyShift(Control ctrl, float dx, float dy)
	{
		ControlBase b = GetOrRecordBase(ctrl);
		ctrl.OffsetLeft = b.Left + dx;
		ctrl.OffsetRight = b.Right + dx;
		ctrl.OffsetTop = b.Top + dy;
		ctrl.OffsetBottom = b.Bottom + dy;
	}

	private static void ApplyShiftIfChanged(Control ctrl, float dx, float dy)
	{
		ControlBase b = GetOrRecordBase(ctrl);
		if (Mathf.Abs(ctrl.OffsetLeft - (b.Left + dx)) <= 0.5f
			&& Mathf.Abs(ctrl.OffsetTop - (b.Top + dy)) <= 0.5f)
		{
			return;
		}
		ctrl.OffsetLeft = b.Left + dx;
		ctrl.OffsetRight = b.Right + dx;
		ctrl.OffsetTop = b.Top + dy;
		ctrl.OffsetBottom = b.Bottom + dy;
	}

	private static float ComputeCardSelectionBottomShiftY()
	{
		return Mathf.Clamp(90f - BottomInset, 0f, CardSelectionBottomMaxShiftY);
	}

	private static bool IsInsideCardSelectionScreen(Node? node)
	{
		Node? cur = node?.GetParent();
		for (int depth = 0; depth < 4 && cur != null; depth++)
		{
			if (cur is NCardRewardSelectionScreen || cur is NChooseACardSelectionScreen)
			{
				return true;
			}
			cur = cur.GetParent();
		}
		return false;
	}

	private static Rect2I SafeAreaPixels()
	{
		try
		{
			return DisplayServer.GetDisplaySafeArea();
		}
		catch (Exception)
		{
			return default;
		}
	}

	private static Vector2I SafeWindowSize()
	{
		try
		{
			return DisplayServer.WindowGetSize();
		}
		catch (Exception)
		{
			return Vector2I.Zero;
		}
	}
}
