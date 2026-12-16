using System;
using System.Diagnostics;
using System.Runtime;
using Godot;
using MegaCrit.Sts2.Core.Runs;

namespace MegaCrit.Sts2.Core.Helpers;

internal static class PortGcPacer
{
    private const double CalmInputMs = 400;
    private const double QueueIdleMs = 400;
    private const double MinIntervalMs = 1500;
    private const long MinAllocated = 4L << 20;
    private static readonly long[] Budgets = { 64L << 20, 32L << 20, 16L << 20 };
    private static int _budgetIndex;
    private static bool _inRegion, _failed;
    private static double _lastMs = -1e9, _lastInputMs = -1e9, _queueIdleSinceMs = -1;
    private static long _allocAtLast, _heapAfterFull;

    public static void Update(double now)
    {
        if (_failed) return;
        if (Input.IsMouseButtonPressed(MouseButton.Left)) { _lastInputMs = now; return; }
        if (now - _lastInputMs < CalmInputMs) return;
        bool inRegion = GCSettings.LatencyMode == GCLatencyMode.NoGCRegion;
        _inRegion = inRegion;
        var run = RunManager.Instance;
        var queues = run?.ActionQueueSet;
        var executor = run?.ActionExecutor;
        if (queues != null && executor != null)
        {
            if (queues.IsEmpty && !executor.IsRunning) { if (_queueIdleSinceMs < 0) _queueIdleSinceMs = now; }
            else { _queueIdleSinceMs = -1; return; }
            if (now - _queueIdleSinceMs < QueueIdleMs) return;
        }
        if (now - _lastMs < MinIntervalMs) return;
        long allocated = GC.GetTotalAllocatedBytes(false);
        if (allocated - _allocAtLast < MinAllocated) return;
        _lastMs = now; _allocAtLast = allocated;
        try
        {
            if (inRegion) { try { GC.EndNoGCRegion(); } catch (InvalidOperationException) { } }
            long heap = GC.GetGCMemoryInfo().HeapSizeBytes;
            bool full = _heapAfterFull == 0 || heap > _heapAfterFull + Math.Max(_heapAfterFull / 2, 32L << 20);
            GC.Collect(full ? 2 : 1, GCCollectionMode.Forced, blocking: true, compacting: false);
            if (full) _heapAfterFull = GC.GetGCMemoryInfo().HeapSizeBytes;
            _inRegion = StartRegion();
        }
        catch { _failed = true; }
    }

    private static bool StartRegion()
    {
        while (_budgetIndex < Budgets.Length)
        {
            try { return GC.TryStartNoGCRegion(Budgets[_budgetIndex], disallowFullBlockingGC: true); }
            catch (ArgumentOutOfRangeException) { _budgetIndex++; }
        }
        return false;
    }
}
