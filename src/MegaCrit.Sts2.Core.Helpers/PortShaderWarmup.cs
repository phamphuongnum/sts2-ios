using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace MegaCrit.Sts2.Core.Helpers;

public static class PortShaderWarmup
{
    private const int WarmupVersion = 9;
    private const int BatchSize = 6;
    private const int YieldEvery = 4;
    private static bool _started;

    public static void Start(SceneTree tree)
    {
        if (_started || tree == null) return;
        _started = true;
        if (!NeedsWarmup()) return;
        _ = RunWarmup(tree);
    }

    private static bool NeedsWarmup()
    {
        try
        {
            string p = System.IO.Path.Combine(OS.GetUserDataDir(), "shader_warmup_version");
            return !System.IO.File.Exists(p) || System.IO.File.ReadAllText(p).Trim() != WarmupVersion.ToString();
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
                WarmupVersion.ToString()
            );
        }
        catch { }
    }

    private static async Task RunWarmup(SceneTree tree)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            for (int f = 0; f < 90; f++)
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);

            var materials = await CollectMaterialsAsync(tree);
            Log.Info($"[PortShaderWarmup] Collected {materials.Count} unique materials (v{WarmupVersion})");
            if (materials.Count == 0)
            {
                WriteMarker();
                return;
            }

            // Render directly on tree.Root (behind UI) so Metal/MoltenVK compiles PSOs
            // against the exact swapchain/render-target format of the main window.
            var host = new Node2D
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

            // Also warm up standard CanvasItemMaterial blend modes across Sprite2D/Line2D/Polygon2D
            foreach (CanvasItemMaterial.BlendModeEnum bm in Enum.GetValues<CanvasItemMaterial.BlendModeEnum>())
                foreach (CanvasItemMaterial.LightModeEnum lm in Enum.GetValues<CanvasItemMaterial.LightModeEnum>())
                    materials.Add(new CanvasItemMaterial { BlendMode = bm, LightMode = lm });

            for (int i = 0; i < materials.Count; i += BatchSize)
            {
                var batch = new List<Node>();
                int end = Math.Min(i + BatchSize, materials.Count);
                for (int j = i; j < end; j++)
                {
                    try
                    {
                        var mat = materials[j];
                        if (mat is ParticleProcessMaterial || (mat is ShaderMaterial psm && psm.Shader?.GetMode() == Shader.Mode.Particles))
                        {
                            var gpu = new GpuParticles2D
                            {
                                ProcessMaterial = mat,
                                Amount = 1,
                                Emitting = true,
                                OneShot = false,
                                Texture = tex,
                                VisibilityRect = new Rect2(-32, -32, 64, 64)
                            };
                            host.AddChild(gpu);
                            batch.Add(gpu);
                        }
                        else
                        {
                            var sp = new Sprite2D { Texture = tex, Material = mat };
                            host.AddChild(sp);
                            batch.Add(sp);

                            if (mat is ShaderMaterial || mat is CanvasItemMaterial)
                            {
                                var line = new Line2D
                                {
                                    Points = new[] { Vector2.Zero, new Vector2(2f, 2f) },
                                    Width = 2f,
                                    Material = mat
                                };
                                host.AddChild(line);
                                batch.Add(line);

                                var poly = new Polygon2D
                                {
                                    Polygon = new[] { Vector2.Zero, new Vector2(2f, 0f), new Vector2(0f, 2f) },
                                    Material = mat
                                };
                                host.AddChild(poly);
                                batch.Add(poly);
                                var nine = new NinePatchRect { Texture = tex, Size = new Vector2(4f, 4f), Material = mat };
                                host.AddChild(nine);
                                batch.Add(nine);
                            }
                        }
                    }
                    catch { }
                }
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                foreach (var n in batch)
                    n.QueueFree();
            }

            host.QueueFree();
            WriteMarker();
            GD.Print($"[PortShaderWarmup] Done: {materials.Count} materials in {sw.ElapsedMilliseconds}ms");
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PortShaderWarmup] Error: {ex.Message}");
        }
    }

    private static async Task<List<Material>> CollectMaterialsAsync(SceneTree tree)
    {
        var unique = new Dictionary<string, Material>();
        var matPaths = new List<string>();
        CollectPaths("res://shaders", matPaths, false);
        CollectPaths("res://materials", matPaths, false);
        for (int i = 0; i < matPaths.Count; i++)
        {
            LoadAndAdd(matPaths[i], unique);
            if (i % YieldEvery == 0)
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }

        // Scan only res://scenes/vfx with CacheMode.Ignore so scenes aren't pinned in RAM
        var vfxPaths = new List<string>();
        CollectPaths("res://scenes/vfx", vfxPaths, true);
        for (int i = 0; i < vfxPaths.Count; i++)
        {
            try
            {
                var packed = ResourceLoader.Load<PackedScene>(vfxPaths[i], null, ResourceLoader.CacheMode.Ignore);
                if (packed != null)
                    ExtractFromScene(packed, unique);
            }
            catch { }
            if (i % YieldEvery == 0)
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }

        return unique.Values.ToList();
    }

    private static void TryAdd(Dictionary<string, Material> unique, Material mat)
    {
        try
        {
            string key = mat switch
            {
                ShaderMaterial sm when sm.Shader != null => string.IsNullOrEmpty(sm.Shader.ResourcePath) ? sm.Shader.GetRid().ToString() : sm.Shader.ResourcePath,
                CanvasItemMaterial cm => $"canvas#{(int)cm.BlendMode}#{(int)cm.LightMode}",
                ParticleProcessMaterial => $"particle#{mat.GetRid()}",
                _ => string.IsNullOrEmpty(mat.ResourcePath) ? mat.GetRid().ToString() : mat.ResourcePath
            };
            unique.TryAdd(key, mat);
        }
        catch { }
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
