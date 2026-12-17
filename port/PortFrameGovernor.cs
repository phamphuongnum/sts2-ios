using System.Runtime.InteropServices;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace MegaCrit.Sts2.Core.Helpers;

internal static unsafe class PortFrameGovernor
{
    private const double ThermalPollMs = 2000.0;
    private static delegate* unmanaged<int> _thermalFn;
    private static bool _resolved;
    private static double _lastThermalMs = -1e9;
    private static int _thermalState;
    private static int _currentCap = 60;

    public static int CurrentCap => _currentCap > 0 ? _currentCap : 60;

    public static int ThermalState => _thermalState;

    public static void Update(double now)
    {
        if (!_resolved)
        {
            _resolved = true;
            try
            {
                if (NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "sts2_ios_thermal_state", out nint ptr))
                {
                    _thermalFn = (delegate* unmanaged<int>)ptr;
                }
                else
                {
                    Log.Warn("[PortFrameGovernor] Could not resolve sts2_ios_thermal_state; thermal throttling disabled (holding 60 FPS).");
                }
            }
            catch
            {
                Log.Warn("[PortFrameGovernor] Exception resolving sts2_ios_thermal_state; thermal throttling disabled (holding 60 FPS).");
            }
        }

        if (_thermalFn != null && now - _lastThermalMs >= ThermalPollMs)
        {
            _lastThermalMs = now;
            try { _thermalState = _thermalFn(); } catch { _thermalState = 0; }
        }

        int target = _thermalState >= 3 ? 30 : (_thermalState == 2 ? 45 : 60);

        if (target != _currentCap || Engine.MaxFps != target)
        {
            _currentCap = target;
            Engine.MaxFps = target;
        }
    }
}