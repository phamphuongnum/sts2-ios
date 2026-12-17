using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace MegaCrit.Sts2.Core.Helpers;

public static class PortShaderWarmup
{
    private const int WarmupVersion = 10;
    private const int BatchSize = 1;
    private const int YieldEvery = 1;
    private const long MaxWarmupMs = 45_000;
    private const long SlowFileMs = 12;
    private const long SlowNodeFrameMs = 33;
    private static bool _started;

    private enum WarmupShape
    {
        GpuParticles,
        Sprite,
        Line,
        Polygon,
        NinePatch
    }

    public static void Start(SceneTree tree)
    {
        if (_started || tree == null) return;
        _started = true;
        if (!NeedsWarmup())
        {
            WriteDiag(materialsCollected: -1, nodesWarmed: 0, elapsedMs: 0, timedOut: false, skippedByMarker: true);
            return;
        }
        _ = RunWarmup(tree);
    }

    private static bool NeedsWarmup()
    {
        try
        {
            string p = System.IO.Path.Combine(OS.GetUserDataDir(), "shader_warmup_version");
            return !System.IO.File.Exists(p) || System.IO.File.ReadAllText(p).Trim() != WarmupVersion.ToString(CultureInfo.InvariantCulture);
        }
        catch
        {
            return true;
        }
    }

    private static void WriteMarker()
    {
        try
        {
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(OS.GetUserDataDir(), "shader_warmup_version"),
                WarmupVersion.ToString(CultureInfo.InvariantCulture)
            );
        }
        catch { }
    }

    private static void WriteDiag(int materialsCollected, int nodesWarmed, long elapsedMs, bool timedOut, bool skippedByMarker)
    {
        try
        {
            string safeSummary = "unavailable";
            try
            {
                Vector2I winSize = DisplayServer.WindowGetSize();
                Rect2I safeArea = DisplayServer.GetDisplaySafeArea();
                safeSummary = string.Format(
                    CultureInfo.InvariantCulture,
                    "win={0}x{1} safe=({2},{3},{4},{5})",
                    winSize.X, winSize.Y,
                    safeArea.Position.X, safeArea.Position.Y, safeArea.Size.X, safeArea.Size.Y
                );
            }
            catch { }

            string diagPath = System.IO.Path.Combine(OS.GetUserDataDir(), "port_diag.txt");
            string content = string.Format(
                CultureInfo.InvariantCulture,
                "utc={0:O}\nwarmup_version={1}\nwarmup_skipped={2}\nmaterials={3}\nnodes_warmed={4}\nelapsed_ms={5}\ntimed_out={6}\nsafe_area={7}\n",
                DateTime.UtcNow,
                WarmupVersion,
                skippedByMarker,
                materialsCollected,
                nodesWarmed,
                elapsedMs,
                timedOut,
                safeSummary
            );
            System.IO.File.WriteAllText(diagPath, content);
        }
        catch { }
    }

    private static async Task YieldFrames(SceneTree tree, int count)
    {
        for (int i = 0; i < count; i++)
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    private static async Task RunWarmup(SceneTree tree)
    {
        var sw = Stopwatch.StartNew();
        int materialsCount = 0;
        int nodesWarmed = 0;
        bool timedOut = false;
        Node2D? host = null;

        try
        {
            await YieldFrames(tree, 90);
            await tree.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);

            var materials = await CollectMaterialsAsync(tree, sw);
            materialsCount = materials.Count;
            Log.Info($"[PortShaderWarmup] Collected {materials.Count} unique materials (v{WarmupVersion}, {sw.ElapsedMilliseconds}ms)");

            if (sw.ElapsedMilliseconds >= MaxWarmupMs)
            {
                timedOut = true;
                Log.Warn($"[PortShaderWarmup] Timeout reached during collection ({sw.ElapsedMilliseconds}ms); marking v{WarmupVersion} done");
                WriteMarker();
                WriteDiag(materialsCount, nodesWarmed, sw.ElapsedMilliseconds, timedOut, skippedByMarker: false);
                return;
            }

            // Also warm up standard CanvasItemMaterial blend modes across Sprite2D/Line2D/Polygon2D/NinePatchRect
            var existingCanvas = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in materials)
            {
                if (m is CanvasItemMaterial existingCm)
                    existingCanvas.Add($"canvas#{(int)existingCm.BlendMode}#{(int)existingCm.LightMode}");
            }
            foreach (CanvasItemMaterial.BlendModeEnum bm in Enum.GetValues<CanvasItemMaterial.BlendModeEnum>())
            {
                foreach (CanvasItemMaterial.LightModeEnum lm in Enum.GetValues<CanvasItemMaterial.LightModeEnum>())
                {
                    if (existingCanvas.Add($"canvas#{(int)bm}#{(int)lm}"))
                        materials.Add(new CanvasItemMaterial { BlendMode = bm, LightMode = lm });
                }
            }
            materialsCount = materials.Count;

            if (materials.Count == 0)
            {
                WriteMarker();
                WriteDiag(0, 0, sw.ElapsedMilliseconds, timedOut: false, skippedByMarker: false);
                return;
            }

            // Build 1-node-per-step work queue so we never compile multiple pipelines in one frame
            var work = new List<(Material Mat, WarmupShape Shape)>(materials.Count * 2);
            foreach (var mat in materials)
            {
                if (mat is ParticleProcessMaterial || (mat is ShaderMaterial psm && psm.Shader?.GetMode() == Shader.Mode.Particles))
                {
                    work.Add((mat, WarmupShape.GpuParticles));
                }
                else if (mat is ShaderMaterial || mat is CanvasItemMaterial)
                {
                    work.Add((mat, WarmupShape.Sprite));
                    work.Add((mat, WarmupShape.Line));
                    work.Add((mat, WarmupShape.Polygon));
                    work.Add((mat, WarmupShape.NinePatch));
                }
                else
                {
                    work.Add((mat, WarmupShape.Sprite));
                }
            }

            // Render directly on tree.Root (behind UI) so Metal/MoltenVK compiles PSOs
            // against the exact swapchain/render-target format of the main window.
            host = new Node2D
            {
                Position = new Vector2(4f, 4f),
                Modulate = new Color(1f, 1f, 1f, 0.01f),
                ZIndex = -4096
            };
            tree.Root.AddChild(host);
            tree.Root.MoveChild(host, 0);

            var img = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
            img.Fill(Colors.White);
            var tex = ImageTexture.CreateFromImage(img);

            for (int i = 0; i < work.Count; i += BatchSize)
            {
                if (sw.ElapsedMilliseconds >= MaxWarmupMs)
                {
                    timedOut = true;
                    Log.Warn($"[PortShaderWarmup] Timeout reached after {nodesWarmed}/{work.Count} nodes ({sw.ElapsedMilliseconds}ms); marking v{WarmupVersion} done");
                    break;
                }

                var item = work[i];
                Node? spawned = SpawnWarmupNode(item.Mat, item.Shape, tex);
                if (spawned == null)
                    continue;

                long stepStartMs = sw.ElapsedMilliseconds;
                host.AddChild(spawned);
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                long firstFrameMs = sw.ElapsedMilliseconds - stepStartMs;

                // Rest at least 3 ProcessFrames total per node (+4 extra if compile frame > 33ms)
                await YieldFrames(tree, 2);
                if (firstFrameMs > SlowNodeFrameMs)
                    await YieldFrames(tree, 4);

                spawned.QueueFree();
                nodesWarmed++;
            }

            host.QueueFree();
            host = null;
            WriteMarker();
            WriteDiag(materialsCount, nodesWarmed, sw.ElapsedMilliseconds, timedOut, skippedByMarker: false);
            Log.Info($"[PortShaderWarmup] Done (v{WarmupVersion}): {materialsCount} materials, {nodesWarmed} nodes in {sw.ElapsedMilliseconds}ms (timedOut={timedOut})");
        }
        catch (Exception ex)
        {
            try { host?.QueueFree(); } catch { }
            WriteMarker();
            WriteDiag(materialsCount, nodesWarmed, sw.ElapsedMilliseconds, timedOut, skippedByMarker: false);
            GD.PrintErr($"[PortShaderWarmup] Error: {ex.Message}");
        }
    }

    private static Node? SpawnWarmupNode(Material mat, WarmupShape shape, ImageTexture tex)
    {
        try
        {
            return shape switch
            {
                WarmupShape.GpuParticles => new GpuParticles2D
                {
                    ProcessMaterial = mat,
                    Amount = 1,
                    Emitting = true,
                    OneShot = false,
                    Texture = tex,
                    VisibilityRect = new Rect2(-32, -32, 64, 64)
                },
                WarmupShape.Sprite => new Sprite2D { Texture = tex, Material = mat },
                WarmupShape.Line => new Line2D
                {
                    Points = new[] { Vector2.Zero, new Vector2(2f, 2f) },
                    Width = 2f,
                    Material = mat
                },
                WarmupShape.Polygon => new Polygon2D
                {
                    Polygon = new[] { Vector2.Zero, new Vector2(2f, 0f), new Vector2(0f, 2f) },
                    Material = mat
                },
                WarmupShape.NinePatch => new NinePatchRect { Texture = tex, Size = new Vector2(4f, 4f), Material = mat },
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    private static async Task<List<Material>> CollectMaterialsAsync(SceneTree tree, Stopwatch sw)
    {
        var unique = new Dictionary<string, Material>(StringComparer.Ordinal);
        var matPaths = new List<string>();
        CollectPaths("res://shaders", matPaths, false);
        CollectPaths("res://materials", matPaths, false);
        for (int i = 0; i < matPaths.Count; i++)
        {
            if (sw.ElapsedMilliseconds >= MaxWarmupMs)
                break;
            long fileStartMs = sw.ElapsedMilliseconds;
            LoadAndAdd(matPaths[i], unique);
            long fileMs = sw.ElapsedMilliseconds - fileStartMs;
            if ((i + 1) % YieldEvery == 0)
            {
                await YieldFrames(tree, fileMs > SlowFileMs ? 4 : 2);
            }
        }

        // Scan only res://scenes/vfx with CacheMode.Ignore so scenes aren't pinned in RAM
        var vfxPaths = new List<string>();
        CollectPaths("res://scenes/vfx", vfxPaths, true);
        for (int i = 0; i < vfxPaths.Count; i++)
        {
            if (sw.ElapsedMilliseconds >= MaxWarmupMs)
                break;
            long fileStartMs = sw.ElapsedMilliseconds;
            try
            {
                var packed = ResourceLoader.Load<PackedScene>(vfxPaths[i], null, ResourceLoader.CacheMode.Ignore);
                if (packed != null)
                    ExtractFromScene(packed, unique);
            }
            catch { }
            long fileMs = sw.ElapsedMilliseconds - fileStartMs;
            if ((i + 1) % YieldEvery == 0)
            {
                await YieldFrames(tree, fileMs > SlowFileMs ? 4 : 2);
            }
        }

        return unique.Values.ToList();
    }

    private static void TryAdd(Dictionary<string, Material> unique, Material mat)
    {
        try
        {
            string? key;
            if (mat is ShaderMaterial sm && sm.Shader != null)
            {
                if (!string.IsNullOrEmpty(sm.Shader.ResourcePath))
                {
                    key = $"shader#{sm.Shader.ResourcePath}";
                }
                else
                {
                    string code = sm.Shader.Code;
                    if (string.IsNullOrEmpty(code))
                        return;
                    key = $"shader_code#{Fnv1a64(code):x16}";
                }
            }
            else if (mat is CanvasItemMaterial cm)
            {
                key = $"canvas#{(int)cm.BlendMode}#{(int)cm.LightMode}";
            }
            else if (mat is ParticleProcessMaterial ppm)
            {
                key = string.Format(
                    CultureInfo.InvariantCulture,
                    "ppm#{0}#{1}#{2}#{3}#{4}#{5}",
                    (int)ppm.CollisionMode,
                    ppm.TurbulenceEnabled ? 1 : 0,
                    (int)ppm.SubEmitterMode,
                    ppm.AttractorInteractionEnabled ? 1 : 0,
                    ppm.ColorRamp != null ? 1 : 0,
                    ppm.AlphaCurve != null ? 1 : 0
                );
            }
            else
            {
                if (string.IsNullOrEmpty(mat.ResourcePath))
                    return;
                key = $"mat#{mat.ResourcePath}";
            }

            unique.TryAdd(key, mat);
        }
        catch { }
    }

    private static ulong Fnv1a64(string text)
    {
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            hash ^= (byte)(c & 0xFF);
            hash *= 1099511628211UL;
            hash ^= (byte)((c >> 8) & 0xFF);
            hash *= 1099511628211UL;
        }
        return hash;
    }

    private static void CollectPaths(string dirPath, List<string> outPaths, bool scenesOnly)
    {
        try
        {
            using var dir = DirAccess.Open(dirPath);
            if (dir == null) return;
            dir.ListDirBegin();
            string fn;
            while ((fn = dir.GetNext()) != "")
            {
                if (fn == "." || fn == "..") continue;
                string full = $"{dirPath}/{fn}";
                if (dir.CurrentIsDir())
                {
                    if (fn != "debug") CollectPaths(full, outPaths, scenesOnly);
                    continue;
                }
                string clean = fn.Replace(".remap", "");
                if (scenesOnly)
                {
                    if (clean.EndsWith(".tscn") && ResourceLoader.Exists($"{dirPath}/{clean}"))
                        outPaths.Add($"{dirPath}/{clean}");
                }
                else if (clean.EndsWith(".tres") || clean.EndsWith(".gdshader") || clean.EndsWith(".material"))
                {
                    outPaths.Add($"{dirPath}/{clean}");
                }
            }
            dir.ListDirEnd();
        }
        catch { }
    }

    private static void LoadAndAdd(string path, Dictionary<string, Material> unique)
    {
        try
        {
            if (!ResourceLoader.Exists(path)) return;
            Material? mat = null;
            if (path.EndsWith(".tres"))
            {
                mat = ResourceLoader.Load(path, "Material", ResourceLoader.CacheMode.Reuse) as Material;
                if (mat == null && ResourceLoader.Load(path, "Shader", ResourceLoader.CacheMode.Reuse) is Shader sh)
                    mat = new ShaderMaterial { Shader = sh };
            }
            else
            {
                var res = ResourceLoader.Load(path, null, ResourceLoader.CacheMode.Reuse);
                if (res is Material m) mat = m;
                else if (res is Shader s) mat = new ShaderMaterial { Shader = s };
            }
            if (mat != null) TryAdd(unique, mat);
        }
        catch { }
    }

    private static void ExtractFromScene(PackedScene packed, Dictionary<string, Material> unique)
    {
        var state = packed.GetState();
        for (int n = 0; n < state.GetNodeCount(); n++)
        {
            for (int p = 0; p < state.GetNodePropertyCount(n); p++)
            {
                string pn = state.GetNodePropertyName(n, p).ToString();
                if (pn != "material" && pn != "process_material" && pn != "surface_material_override/0") continue;
                try
                {
                    var val = state.GetNodePropertyValue(n, p);
                    if (val.Obj is Material m) TryAdd(unique, m);
                    else if (val.Obj is Shader s) TryAdd(unique, new ShaderMaterial { Shader = s });
                }
                catch { }
            }
        }
    }
}
