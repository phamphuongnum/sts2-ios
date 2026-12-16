using System;
using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

public static class PortParticleTuner
{
    private const int MaxSteps = 240;
    private const double MinStepsPerLifetime = 10.0;
    private const double LifetimeMargin = 1.05;
    private const double GpuMinLifetime = 10.0;
    private static bool _attached;

    public static void Attach(SceneTree tree)
    {
        if (_attached || tree == null) return;
        _attached = true;
        tree.NodeAdded += OnNodeAdded;
    }

    private static void OnNodeAdded(Node node)
    {
        if (node is Control hc && node.GetType().Name == "NPlayerHand") { hc.OffsetTop -= 56f; hc.OffsetBottom -= 56f; }
        if (node is CpuParticles2D cpu) TuneCpu(cpu);
        else if (node is GpuParticles2D gpu) TuneGpu(gpu);
    }

    private static void TuneCpu(CpuParticles2D n)
    {
        double pre = n.Preprocess;
        if (pre <= 0.0) return;
        double life = Math.Max(n.Lifetime, 0.001);
        int fps = n.FixedFps > 0 ? n.FixedFps : 30;
        if ((int)Math.Ceiling(pre * fps) <= MaxSteps) return;
        if (!n.OneShot && pre > life * LifetimeMargin + 0.1) { pre = life * LifetimeMargin + 0.1; n.Preprocess = pre; }
        if ((int)Math.Ceiling(pre * fps) > MaxSteps)
        {
            int f = Math.Max(1, Math.Max((int)Math.Floor(MaxSteps / pre), (int)Math.Ceiling(MinStepsPerLifetime / life)));
            if (f < fps) n.FixedFps = f;
        }
    }

    private static void TuneGpu(GpuParticles2D n)
    {
        double pre = n.Preprocess;
        if (pre <= 0.0) return;
        double life = Math.Max(n.Lifetime, 0.001);
        int fps = n.FixedFps > 0 ? n.FixedFps : 30;
        if ((int)Math.Ceiling(pre * fps) <= MaxSteps) return;
        if (!n.OneShot && pre > life * LifetimeMargin + 0.1) { pre = life * LifetimeMargin + 0.1; n.Preprocess = pre; }
        int after = (int)Math.Ceiling(pre * fps);
        if (after > MaxSteps)
        {
            int f = Math.Max(1, Math.Max((int)Math.Floor(MaxSteps / pre), (int)Math.Ceiling(MinStepsPerLifetime / life)));
            if (f < fps && life >= GpuMinLifetime) { n.FixedFps = f; n.Interpolate = true; after = (int)Math.Ceiling(pre * f); }
            if (after > MaxSteps && !n.OneShot) n.Preprocess = Math.Min(pre, (double)MaxSteps / Math.Max(1, n.FixedFps > 0 ? n.FixedFps : 30));
        }
    }
}
