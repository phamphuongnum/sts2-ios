using System;
using System.Globalization;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Fits the entire 2D logical canvas inside iOS safe-area insets by setting the root
/// Window's GlobalCanvasTransform (uniform scale + centered translation).
///
/// Verified against Godot 4.5.1-stable source:
/// - DisplayServerAppleEmbedded::get_display_safe_area() returns physical screen pixels
///   (UIEdgeInsets * screen_get_scale()), matching DisplayServer.WindowGetSize() and
///   Window.GetStretchTransform().
/// - Window::get_final_transform() = window_transform * stretch_transform * global_canvas_transform.
/// - Viewport::_make_input_local(), Viewport::get_mouse_position(), and CanvasItem::get_global_mouse_position()
///   all invert get_final_transform(), keeping Control hit-testing, NMouseCardPlay, NTargetingArrow,
///   and NHoverTipSet mathematically aligned with the rendered canvas.
/// </summary>
internal static class PortSafeArea
{
	private const double PollIntervalMs = 250.0;
	private const float MinScale = 0.5f;

	private static Window? _window;
	private static bool _attached;
	private static double _lastPollMs = -1e9;
	private static Rect2I _lastSafeArea;
	private static DisplayServer.ScreenOrientation _lastOrientation = (DisplayServer.ScreenOrientation)(-1);

	private static bool IsIos => OS.HasFeature("ios") || OS.GetName() == "iOS";

	public static void Attach(Window? window)
	{
		if (!IsIos || window == null || _attached)
		{
			return;
		}
		_attached = true;
		_window = window;

		try
		{
			RenderingServer.SetDefaultClearColor(Colors.Black);
		}
		catch (Exception ex)
		{
			Log.Warn("[PortSafeArea] Could not set default clear color: " + ex.Message);
		}

		Vector2I winSize = SafeWindowSize();
		Rect2 visible = window.GetVisibleRect();
		Rect2I safe = SafeAreaPixels();
		Log.Info(string.Format(
			CultureInfo.InvariantCulture,
			"[PortSafeArea] Startup attach: windowSize={0} visibleRect={1} safeArea={2} scale=1.0000 origin=(0, 0)",
			winSize, visible, safe));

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

		Vector2I winSize = SafeWindowSize();
		Rect2 visible = window.GetVisibleRect();
		Rect2I safe = SafeAreaPixels();

		if (visible.Size.X <= 0f || visible.Size.Y <= 0f || safe.Size.X <= 0 || safe.Size.Y <= 0)
		{
			Log.Info(string.Format(
				CultureInfo.InvariantCulture,
				"[PortSafeArea] Apply skipped (zero rect): windowSize={0} visibleRect={1} safeArea={2} scale=1.0000 origin=(0, 0)",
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

		Vector2 safeCanvasPos = stretchInv * new Vector2(safe.Position.X, safe.Position.Y);
		Vector2 safeCanvasSize = stretchInv.BasisXform(new Vector2(safe.Size.X, safe.Size.Y));

		if (safeCanvasSize.X <= 0f || safeCanvasSize.Y <= 0f)
		{
			return;
		}

		float scaleX = safeCanvasSize.X / visible.Size.X;
		float scaleY = safeCanvasSize.Y / visible.Size.Y;
		float scale = Mathf.Clamp(Mathf.Min(scaleX, scaleY), MinScale, 1.0f);

		Vector2 scaledCanvas = visible.Size * scale;
		Vector2 origin = safeCanvasPos + (safeCanvasSize - scaledCanvas) * 0.5f;

		// Avoid micro-drift when the safe area already covers the full screen (e.g. non-notched iPad).
		if (Mathf.Abs(1.0f - scale) < 1e-4f && origin.LengthSquared() < 0.25f)
		{
			scale = 1.0f;
			origin = Vector2.Zero;
		}

		window.GlobalCanvasTransform = new Transform2D(
			new Vector2(scale, 0f),
			new Vector2(0f, scale),
			origin);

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
			"[PortSafeArea] Apply: windowSize={0} visibleRect={1} safeArea={2} scale={3:0.0000} origin={4}",
			winSize, visible, safe, scale, origin));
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
