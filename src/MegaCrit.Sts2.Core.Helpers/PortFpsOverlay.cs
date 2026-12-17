using System.Globalization;
using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Lightweight iOS FPS / cap / thermal overlay using a CanvasLayer (Layer = 128) + PanelContainer + Label.
/// Uses a static class (no Godot.Node subclass) for DisableImplicitGodotGeneratorReferences=true compatibility.
/// </summary>
internal static class PortFpsOverlay
{
	private const double UpdateIntervalMs = 250.0;
	private static bool _attached;
	private static PanelContainer? _panel;
	private static Label? _label;
	private static double _lastUpdateMs = -1e9;
	private static float _lastTopInset = -1f;

	private static bool IsIos => OS.HasFeature("ios") || OS.GetName() == "iOS";

	public static void Attach(Window? window)
	{
		if (!IsIos || window == null || !GodotObject.IsInstanceValid(window) || _attached)
		{
			return;
		}
		_attached = true;

		var layer = new CanvasLayer
		{
			Name = "PortFpsOverlayLayer",
			Layer = 128,
		};

		var style = new StyleBoxFlat
		{
			BgColor = new Color(0f, 0f, 0f, 0.55f),
		};
		style.SetCornerRadiusAll(6);
		style.SetContentMargin(Side.Left, 8f);
		style.SetContentMargin(Side.Right, 8f);
		style.SetContentMargin(Side.Top, 3f);
		style.SetContentMargin(Side.Bottom, 3f);

		var panel = new PanelContainer
		{
			Name = "PortFpsPanel",
			MouseFilter = Control.MouseFilterEnum.Ignore,
			AnchorLeft = 0.5f,
			AnchorRight = 0.5f,
			AnchorTop = 0f,
			AnchorBottom = 0f,
			GrowHorizontal = Control.GrowDirection.Both,
			OffsetTop = PortSafeArea.TopInset + 6f,
		};
		panel.AddThemeStyleboxOverride("panel", style);

		var label = new Label
		{
			Name = "PortFpsLabel",
			MouseFilter = Control.MouseFilterEnum.Ignore,
			Text = "60 FPS | cap 60 | T0",
			HorizontalAlignment = HorizontalAlignment.Center,
		};
		label.AddThemeFontSizeOverride("font_size", 14);
		label.AddThemeColorOverride("font_color", new Color(0.95f, 0.98f, 0.95f, 0.95f));

		panel.AddChild(label);
		layer.AddChild(panel);
		window.CallDeferred(Node.MethodName.AddChild, layer);

		_panel = panel;
		_label = label;
		_lastTopInset = PortSafeArea.TopInset;
	}

	public static void Update(double nowMs)
	{
		if (!_attached || nowMs - _lastUpdateMs < UpdateIntervalMs)
		{
			return;
		}
		_lastUpdateMs = nowMs;

		if (_label == null || !GodotObject.IsInstanceValid(_label))
		{
			return;
		}

		if (_panel != null && GodotObject.IsInstanceValid(_panel))
		{
			float topInset = PortSafeArea.TopInset;
			if (Mathf.Abs(topInset - _lastTopInset) > 0.5f)
			{
				_lastTopInset = topInset;
				_panel.OffsetTop = topInset + 6f;
			}
		}

		int fps = Mathf.RoundToInt((float)Engine.GetFramesPerSecond());
		int cap = PortFrameGovernor.CurrentCap;
		int thermal = PortFrameGovernor.ThermalState;
		_label.Text = string.Format(
			CultureInfo.InvariantCulture,
			"{0} FPS | cap {1} | T{2}",
			fps, cap, thermal);
	}
}
