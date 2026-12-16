using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace MegaCrit.Sts2.Core.Helpers;

public static class PortShaderWarmup
{
    private const int WarmupVersion = 6;
    private const int BatchSize = 8;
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
            if (materials.Count == 0)
            {
                WriteMarker();
                return;
            }

            var vp = new SubViewport
            {
                Size = new Vector2I(64, 64),
                RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
                TransparentBg = true
            };
            tree.Root.AddChild(vp);

            var img = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
            img.SetPixel(0, 0, Colors.White);
            var tex = ImageTexture.CreateFromImage(img);

            for (int i = 0; i < materials.Count; i += BatchSize)
            {
                var batch = new List<Node>();
                int end = Math.Min(i + BatchSize, materials.Count);
                for (int j = i; j < end; j++)
                {
                    try
                    {
                        Node n = materials[j] is ParticleProcessMaterial pm
                            ? new GpuParticles2D { ProcessMaterial = pm, Amount = 1, Emitting = true, OneShot = false, Texture = tex }
                            : new Sprite2D { Texture = tex, Material = materials[j] };
                        vp.AddChild(n);
                        batch.Add(n);
                    }
                    catch { }
                }
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                foreach (var n in batch)
                    n.QueueFree();
            }

            vp.QueueFree();
            WriteMarker();
            GD.Print($"[PortShaderWarmup] Done: {materials.Count} shaders in {sw.ElapsedMilliseconds}ms");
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
        CollectPaths("res://shaders", matPaths, false); CollectPaths("res://materials", matPaths, false);
        for (int i = 0; i < matPaths.Count; i++)
        {
            LoadAndAdd(matPaths[i], unique);
            if (i % YieldEvery == 0)
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }

        var scenePaths = new List<string>();
        // skip res://scenes on iOS
        for (int i = 0; i < scenePaths.Count; i++)
        {
            try
            {
                var packed = ResourceLoader.Load<PackedScene>(scenePaths[i], null, ResourceLoader.CacheMode.Reuse);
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
            string key = mat is ShaderMaterial sm && sm.Shader != null
                ? (sm.Shader.ResourcePath ?? sm.Shader.GetRid().ToString())
                : (mat is ParticleProcessMaterial ? $"particle#{mat.GetRid()}" : (mat.ResourcePath ?? mat.GetRid().ToString()));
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
