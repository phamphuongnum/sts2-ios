using System;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// iOS-only hand lift and Slay-the-Spire-1 style sticky card preview state machine.
///
/// Tap #1 on a hand card raises and previews it (scale 1, angle 0, hover tips) and keeps
/// it previewed after the finger lifts. Tap #2 on the previewed card starts the existing
/// click-to-play flow; dragging any card upward beyond UpwardDragThreshold immediately
/// starts the existing drag-to-play flow.
/// </summary>
internal static class PortCardPreview
{
	/// <summary>
	/// Vertical hand lift in 1080p logical canvas units on iOS (~4.8% of 1080p height,
	/// lifting hand cards cleanly above the home indicator on iPhone 12 landscape).
	/// </summary>
	public const float IosHandLift = -52f;

	/// <summary>
	/// Upward drag distance (logical canvas units) from touch-down before switching
	/// immediately into the existing drag-to-play flow.
	/// </summary>
	private const float UpwardDragThreshold = 28f;

	private static NPlayerHand? _previewHand;
	private static NHandCardHolder? _previewedHolder;
	private static Action? _previewedUnfocus;

	private static NPlayerHand? _pressHand;
	private static NHandCardHolder? _pressHolder;
	private static Vector2 _pressStartPos;
	private static bool _wasAlreadyPreviewed;
	private static bool _dragTriggered;

	private static bool _pendingDismiss;
	private static bool _dismissScheduled;

	private static bool IsIos => PortPlatform.IsIos;

	public static Vector2 HandPositionOffset => IsIos ? new Vector2(0f, IosHandLift) : Vector2.Zero;

	private static bool IsActive(NPlayerHand? hand)
	{
		if (!IsIos || hand == null || !GodotObject.IsInstanceValid(hand) || !hand.IsInsideTree())
		{
			return false;
		}
		if (hand.CurrentMode != NPlayerHand.Mode.Play || hand.InCardPlay)
		{
			return false;
		}
		if (hand.PeekButton != null && hand.PeekButton.IsPeeking)
		{
			return false;
		}
		if (!CombatManager.Instance.IsInProgress)
		{
			return false;
		}
		if (NControllerManager.Instance != null && NControllerManager.Instance.IsUsingDirectionalNavigation)
		{
			return false;
		}
		if (NRun.Instance != null)
		{
			if (NTargetManager.Instance != null && NTargetManager.Instance.IsInSelection)
			{
				return false;
			}
			if (NMapScreen.Instance != null && NMapScreen.Instance.IsOpen)
			{
				return false;
			}
		}
		if (NOverlayStack.Instance != null && NOverlayStack.Instance.ScreenCount > 0)
		{
			return false;
		}
		if (NModalContainer.Instance != null && NModalContainer.Instance.OpenModal != null)
		{
			return false;
		}
		return true;
	}

	/// <summary>
	/// Called from NPlayerHand.OnHolderFocused BEFORE FocusedHolder is overwritten.
	/// Unfocuses any previous sticky-previewed holder first so OnHolderUnfocused(old)
	/// runs cleanly before the new holder becomes FocusedHolder.
	/// </summary>
	public static void OnHolderFocused(NPlayerHand hand, NHandCardHolder holder)
	{
		if (!IsIos)
		{
			return;
		}
		if (_previewedHolder != null && _previewedHolder != holder)
		{
			Clear();
		}
	}

	/// <summary>
	/// Called from NHandCardHolder.OnUnfocus. Blocks mouse-exit unfocus on touch lift
	/// while this holder is the active sticky preview.
	/// </summary>
	public static bool ShouldBlockUnfocus(NHandCardHolder holder)
	{
		if (!IsIos || _previewedHolder != holder)
		{
			return false;
		}
		if (!IsActive(_previewHand) || !GodotObject.IsInstanceValid(holder) || !holder.IsInsideTree())
		{
			ClearStateOnly();
			return false;
		}
		return true;
	}

	/// <summary>
	/// Called from NHandCardHolder.OnMousePressed (Left button, clickable).
	/// Returns true when PortCardPreview handles the press (suppressing immediate HolderMouseClicked).
	/// </summary>
	public static bool TryHandleMousePressed(
		NPlayerHand? hand,
		NHandCardHolder holder,
		InputEventMouseButton mouseEvent,
		Action focusCallback,
		Action unfocusCallback)
	{
		if (!IsActive(hand))
		{
			return false;
		}
		if (holder.CardNode == null)
		{
			return false;
		}

		_pendingDismiss = false;

		bool alreadyPreviewed = _previewedHolder == holder;
		if (!alreadyPreviewed && _previewedHolder != null)
		{
			Clear();
		}

		_previewHand = hand;
		_previewedHolder = holder;
		_previewedUnfocus = unfocusCallback;

		_pressHand = hand;
		_pressHolder = holder;
		_pressStartPos = mouseEvent.GlobalPosition;
		_wasAlreadyPreviewed = alreadyPreviewed;
		_dragTriggered = false;

		if (hand!.FocusedHolder != holder)
		{
			focusCallback();
		}

		SfxCmd.Play("event:/sfx/ui/clicks/ui_click");
		PortHaptics.Selection();
		return true;
	}

	/// <summary>
	/// Must be invoked as the FIRST statement of NGame._Input so it observes all pointer
	/// motion, press, and release events before any early return.
	/// </summary>
	public static void OnInput(InputEvent inputEvent)
	{
		if (!IsIos)
		{
			return;
		}

		if (inputEvent is InputEventMouseMotion motion)
		{
			if (_pressHolder != null && !_dragTriggered)
			{
				if (!IsActive(_pressHand) || !GodotObject.IsInstanceValid(_pressHolder) || !_pressHolder.IsInsideTree())
				{
					Clear();
					return;
				}

				float upwardDelta = _pressStartPos.Y - motion.GlobalPosition.Y;
				if (upwardDelta >= UpwardDragThreshold)
				{
					NPlayerHand hand = _pressHand!;
					NHandCardHolder holder = _pressHolder;
					_dragTriggered = true;
					ClearStateOnly();
					hand.PortStartCardPlay(holder, viaClick: false);
				}
			}
			return;
		}

		if (inputEvent is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
		{
			if (mb.IsPressed())
			{
				if (_previewedHolder != null)
				{
					_pendingDismiss = true;
					if (!_dismissScheduled)
					{
						_dismissScheduled = true;
						Callable.From(FlushPendingDismiss).CallDeferred();
					}
				}
			}
			else if (mb.IsReleased() && _pressHolder != null)
			{
				NPlayerHand? hand = _pressHand;
				NHandCardHolder holder = _pressHolder;
				bool wasPreviewed = _wasAlreadyPreviewed;
				bool dragged = _dragTriggered;
				Action? unfocus = _previewedUnfocus;

				_pressHand = null;
				_pressHolder = null;
				_wasAlreadyPreviewed = false;
				_dragTriggered = false;

				if (dragged)
				{
					return;
				}

				if (wasPreviewed && IsActive(hand) && GodotObject.IsInstanceValid(holder) && holder.IsInsideTree())
				{
					// Clear sticky state without dropping the card for 1 frame before click-play starts.
					ClearStateOnly();
					Callable.From(() =>
					{
						if (hand != null && GodotObject.IsInstanceValid(hand) && GodotObject.IsInstanceValid(holder) && holder.IsInsideTree())
						{
							if (!hand.PortStartCardPlay(holder, viaClick: true))
							{
								unfocus?.Invoke();
							}
						}
					}).CallDeferred();
				}
			}
		}
	}

	private static void FlushPendingDismiss()
	{
		_dismissScheduled = false;
		if (_pendingDismiss)
		{
			_pendingDismiss = false;
			Clear();
		}
	}

	public static void OnHolderRemoved(NCardHolder? holder)
	{
		if (holder == null)
		{
			return;
		}
		if (_pressHolder == holder)
		{
			_pressHand = null;
			_pressHolder = null;
			_wasAlreadyPreviewed = false;
			_dragTriggered = false;
		}
		if (_previewedHolder == holder)
		{
			ClearStateOnly();
		}
	}

	public static void Revalidate(NPlayerHand hand)
	{
		if (!IsIos || _previewedHolder == null)
		{
			return;
		}
		if (!IsActive(hand)
			|| !GodotObject.IsInstanceValid(_previewedHolder)
			|| !_previewedHolder.IsInsideTree()
			|| !ContainsHolder(hand.ActiveHolders, _previewedHolder))
		{
			Clear();
		}
	}

	private static bool ContainsHolder(System.Collections.Generic.IReadOnlyList<NHandCardHolder> holders, NHandCardHolder target)
	{
		for (int i = 0; i < holders.Count; i++)
		{
			if (holders[i] == target)
			{
				return true;
			}
		}
		return false;
	}

	public static void Clear()
	{
		NHandCardHolder? oldHolder = _previewedHolder;
		Action? oldUnfocus = _previewedUnfocus;
		ClearStateOnly();

		if (oldHolder != null && GodotObject.IsInstanceValid(oldHolder) && oldHolder.IsInsideTree())
		{
			oldUnfocus?.Invoke();
		}
	}

	private static void ClearStateOnly()
	{
		_previewHand = null;
		_previewedHolder = null;
		_previewedUnfocus = null;
		_pressHand = null;
		_pressHolder = null;
		_wasAlreadyPreviewed = false;
		_dragTriggered = false;
		_pendingDismiss = false;
	}
}
