using System;
using System.Runtime.CompilerServices;
using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Touch drag scrolling helpers for screens that originally relied on mouse-wheel or trackpad gestures
/// (Timeline NSlotsContainer and Credits NCreditsScreen). Uses ConditionalWeakTable so no new Godot
/// fields or Node subclasses are required.
/// </summary>
internal static class PortTouchScroll
{
	private const float DragThresholdPx = 12f;

	private sealed class CreditsDragState
	{
		public bool PointerDown;
		public bool Dragged;
		public Vector2 StartPos;
		public Vector2 LastPos;
		public double LastMotionMs;
	}

	private static readonly ConditionalWeakTable<Control, CreditsDragState> CreditsStates = new();

	/// <summary>
	/// Supplements NSlotsContainer.ProcessScrollEvent with direct touch drag on iOS without double-applying
	/// when ProcessPanEvent is already tracking an emulated left-button drag.
	/// </summary>
	public static void HandleTimelineScroll(InputEvent inputEvent, bool isMouseDragging, ref Vector2 targetPosition)
	{
		if (!PortPlatform.IsIos)
		{
			return;
		}
		if (!isMouseDragging && inputEvent is InputEventScreenDrag drag)
		{
			targetPosition += new Vector2(drag.Relative.X, 0f);
		}
	}

	/// <summary>
	/// Handles touch-drag vertical scrolling and tap-to-close on NCreditsScreen on iOS.
	/// Returns true when the event has been handled and NCreditsScreen._GuiInput should return.
	/// </summary>
	public static bool HandleCreditsGuiInput(Control screen, InputEvent inputEvent, ref float targetPosition, Action closeCallback)
	{
		if (!PortPlatform.IsIos)
		{
			return false;
		}
		CreditsDragState state = CreditsStates.GetOrCreateValue(screen);
		if (inputEvent is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
		{
			if (mb.Pressed)
			{
				state.PointerDown = true;
				state.Dragged = false;
				state.StartPos = mb.Position;
				state.LastPos = mb.Position;
			}
			else
			{
				bool shouldClose = state.PointerDown && !state.Dragged;
				state.PointerDown = false;
				state.Dragged = false;
				if (shouldClose)
				{
					closeCallback();
				}
			}
			return true;
		}
		if (inputEvent is InputEventMouseMotion mm && state.PointerDown)
		{
			Vector2 delta = mm.Position - state.LastPos;
			state.LastPos = mm.Position;
			if (!state.Dragged && mm.Position.DistanceTo(state.StartPos) > DragThresholdPx)
			{
				state.Dragged = true;
			}
			if (state.Dragged)
			{
				targetPosition += delta.Y;
				state.LastMotionMs = Time.GetTicksMsec();
			}
			return true;
		}
		if (inputEvent is InputEventScreenDrag sd)
		{
			if (!state.PointerDown && Time.GetTicksMsec() - state.LastMotionMs > 20.0)
			{
				state.Dragged = true;
				targetPosition += sd.Relative.Y;
			}
			return true;
		}
		return false;
	}
}
