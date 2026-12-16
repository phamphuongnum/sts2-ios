using System;
using System.Runtime.InteropServices;
using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

internal static unsafe class PortFrameGovernor
{
    private const double IdleAfterMs = 2000.0;
    private const double ThermalPollMs = 2000.0;
    private static delegate* unmanaged<int> _thermalFn;
    private static bool _resolved;
    private static double _lastTouchMs = -1e9;
    private static double _lastThermalMs = -1e9;
    private static int _thermalState;
    private static int _currentCap = -1;

    public static void Update(double now)
    {
        if (!_resolved)
        {
            _resolved = true;
            try
            {
                if (NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "sts2_ios_thermal_state", out nint ptr))
                    _thermalFn = (delegate* unmanaged<int>)ptr;
            }
            catch { }
        }

        bool touching = Input.IsMouseButtonPressed(MouseButton.Left);
        if (touching) _lastTouchMs = now;

        if (_thermalFn != null && now - _lastThermalMs >= ThermalPollMs)
        {
            _lastThermalMs = now;
            try { _thermalState = _thermalFn(); } catch { _thermalState = 0; }
        }

        int target = (!touching && now - _lastTouchMs >= IdleAfterMs) ? 30 : 60;
        if (_thermalState >= 3) target = Math.Min(target, 20);
        else if (_thermalState >= 2) target = Math.Min(target, 30);

        if (target != _currentCap)
        {
            _currentCap = target;
            Engine.MaxFps = target;
        }
    }
}