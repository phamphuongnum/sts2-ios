using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Logging;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Real-VFX Pure-Visual shader/pipeline warmup for iOS (MoltenVK/Metal):
///   1. Clones visual-only node trees from PackedScene.GetState() (GPUParticles2D with real
///      ProcessMaterial/Material/Trail settings, CPUParticles2D, Sprite2D, TextureRect,
///      NinePatchRect, ColorRect, Polygon2D, Line2D, MeshInstance2D, Panel, CanvasGroup,
///      BackBufferCopy, and 16x16 SubViewports) WITHOUT scripts, audio, or gameplay side-effects.
///   2. Persists incremental progress in Documents/warmed_scenes_v1.txt across launches so
///      background warmup never gives up permanently at a session timeout and resumes until 100%.
///   3. Exposes WarmupAssetPathsAsync() so PreloadManager can pre-warm newly loaded run/combat
///      VFX during dark room transitions within a strict millisecond budget.
/// </summary>
public static class PortShaderWarmup
{
	private const int WarmupVersion = 11;
	private const string ProgressFileName = "warmed_scenes_v1.txt";
	private const string CanvasMatrixKey = "__port_canvas_blend_matrix_v1__";

	private const int InitialDelayFrames = 90;
	private const long BackgroundSessionBudgetMs = 30_000;
	private const long ProgressFlushIntervalMs = 15_000;
	private const long SlowFrameMs = 33;
	private const int MaxSceneRecursionDepth = 4;
	private const int MaxVisualNodesPerScene = 24;

	private static readonly string[] MaterialScanDirs =
	{
		"res://shaders",
		"res://materials",
	};

	private static readonly string[] SceneScanDirs =
	{
		"res://scenes/vfx",
		"res://scenes/cards",
	};

	private static readonly HashSet<string> SkippedNodeTypes = new(StringComparer.Ordinal)
	{
		"AudioStreamPlayer",
		"AudioStreamPlayer2D",
		"AudioStreamPlayer3D",
		"AnimationPlayer",
		"AnimationTree",
		"Timer",
		"Camera2D",
		"Camera3D",
	};

	private static readonly HashSet<string> _warmedPaths = new(StringComparer.Ordinal);
	private static bool _warmedLoaded;
	private static bool _warmedDirty;
	private static bool _started;
	private static bool _stepBusy;
	private static int _transitionDepth;

	private static int _lastTotalDiscovered;
	private static int _lastSessionWarmed;
	private static int _totalTransitionWarmed;
	private static long _lastElapsedMs;
	private static bool _lastComplete;

	private static ImageTexture? _fallbackTex;
	private static QuadMesh? _fallbackQuadMesh;

	private sealed class SubViewportSpec
	{
		public bool TransparentBg;
		public bool UseHdr2D;
		public string Key => $"sv#{(TransparentBg ? 1 : 0)}#{(UseHdr2D ? 1 : 0)}";
	}

	private sealed class CloneBuildContext
	{
		public readonly Node2D Root;
		public readonly ImageTexture FallbackTex;
		public readonly QuadMesh FallbackMesh;
		public readonly Dictionary<string, SubViewport> SubViewports = new(StringComparer.Ordinal);
		public readonly HashSet<string> SceneNodeDedupe = new(StringComparer.Ordinal);
		public readonly HashSet<string> VisitedScenes = new(StringComparer.Ordinal);
		public int VisualNodeCount;
		public bool HasInterestingVisual;

		public CloneBuildContext(Node2D root, ImageTexture fallbackTex, QuadMesh fallbackMesh)
		{
			Root = root;
			FallbackTex = fallbackTex;
			FallbackMesh = fallbackMesh;
		}

		public Node GetOrCreateTargetParent(SubViewportSpec? svSpec)
		{
			if (svSpec == null)
			{
				return Root;
			}
			if (!SubViewports.TryGetValue(svSpec.Key, out SubViewport? sv) || !GodotObject.IsInstanceValid(sv))
			{
				sv = new SubViewport
				{
					Size = new Vector2I(16, 16),
					TransparentBg = svSpec.TransparentBg,
					UseHdr2D = svSpec.UseHdr2D,
					RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
				};
				Root.AddChild(sv);
				SubViewports[svSpec.Key] = sv;
			}
			return sv;
		}
	}

	public static void Start(SceneTree tree)
	{
		if (_started || tree == null || !PortPlatform.IsIos)
		{
			return;
		}
		_started = true;
		EnsureWarmedSetLoaded();
		_ = RunBackgroundWarmupAsync(tree);
	}

	/// <summary>
	/// Pre-warms un-warmed VFX scenes/materials/shaders from a freshly preloaded asset set
	/// (e.g., PreloadManager.LoadRunAssets or LoadRoomCombatAssets) during dark transitions.
	/// Cooperatively pauses background warmup while active and caps total time to budgetMs.
	/// </summary>
	public static async Task WarmupAssetPathsAsync(IEnumerable<string>? paths, long budgetMs)
	{
		if (!PortPlatform.IsIos || paths == null || budgetMs <= 0)
		{
			return;
		}
		SceneTree? tree = Engine.GetMainLoop() as SceneTree;
		if (tree == null || tree.Root == null || !GodotObject.IsInstanceValid(tree.Root))
		{
			return;
		}

		EnsureWarmedSetLoaded();

		var candidates = new List<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (string raw in paths)
		{
			if (string.IsNullOrEmpty(raw))
			{
				continue;
			}
			string clean = NormalizeAssetPath(raw);
			if (!IsWarmablePath(clean) || _warmedPaths.Contains(clean) || !seen.Add(clean))
			{
				continue;
			}
			candidates.Add(clean);
		}

		if (candidates.Count == 0)
		{
			return;
		}

		var sw = Stopwatch.StartNew();
		_transitionDepth++;
		Node2D? host = null;
		int warmedThisCall = 0;

		try
		{
			// Wait briefly if background warmup is mid-frame on a single scene.
			while (_stepBusy && sw.ElapsedMilliseconds < budgetMs)
			{
				await YieldFrames(tree, 1);
			}
			if (_stepBusy || sw.ElapsedMilliseconds >= budgetMs)
			{
				return;
			}

			_stepBusy = true;
			host = CreateHiddenHost(tree);
			EnsureFallbackResources();
			IReadOnlySet<string> cachedKeys = PreloadManager.Cache.GetLoadedCacheAssets();

			foreach (string path in candidates)
			{
				if (sw.ElapsedMilliseconds >= budgetMs)
				{
					break;
				}
				if (_warmedPaths.Contains(path))
				{
					continue;
				}

				bool rendered = false;
				try
				{
					Resource? res = TryGetCachedOrLoad(path, cachedKeys, reuseCache: true);
					if (res != null)
					{
						rendered = await WarmupResourceAsync(tree, host, res, path, restFrames: 2, slowExtraFrames: 0, sw);
					}
					MarkWarmed(path);
					if (rendered)
					{
						warmedThisCall++;
					}
				}
				catch (Exception ex)
				{
					Log.Warn($"[PortShaderWarmup] Transition pre-warm failed for {path}: {ex.Message}");
					MarkWarmed(path);
				}
			}

			_totalTransitionWarmed += warmedThisCall;
			FlushWarmedPaths();
			WriteDiag(
				warmedTotal: CountKnownWarmed(_lastTotalDiscovered),
				totalDiscovered: Math.Max(_lastTotalDiscovered, _warmedPaths.Count),
				sessionWarmed: _lastSessionWarmed,
				elapsedMs: _lastElapsedMs,
				complete: _lastComplete
			);

			if (warmedThisCall > 0)
			{
				Log.Info($"[PortShaderWarmup] Transition pre-warmed {warmedThisCall}/{candidates.Count} asset(s) in {sw.ElapsedMilliseconds}ms (budget={budgetMs}ms)");
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[PortShaderWarmup] Transition pre-warm error: {ex.Message}");
		}
		finally
		{
			SafeQueueFree(host);
			_stepBusy = false;
			_transitionDepth = Math.Max(0, _transitionDepth - 1);
		}
	}

	private static async Task RunBackgroundWarmupAsync(SceneTree tree)
	{
		var sw = Stopwatch.StartNew();
		int sessionWarmed = 0;
		int totalDiscovered = 0;
		bool complete = false;
		Node2D? host = null;

		try
		{
			await YieldFrames(tree, InitialDelayFrames);
			await tree.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);

			var allTargets = DiscoverAllWarmupTargets();
			totalDiscovered = allTargets.Count + 1; // +1 for CanvasItemMaterial blend/light matrix
			_lastTotalDiscovered = totalDiscovered;

			var pending = new List<string>(allTargets.Count + 1);
			if (!_warmedPaths.Contains(CanvasMatrixKey))
			{
				pending.Add(CanvasMatrixKey);
			}
			foreach (string p in allTargets)
			{
				if (!_warmedPaths.Contains(p))
				{
					pending.Add(p);
				}
			}

			if (pending.Count == 0)
			{
				complete = true;
				_lastComplete = true;
				_lastSessionWarmed = 0;
				_lastElapsedMs = sw.ElapsedMilliseconds;
				WriteDiag(totalDiscovered, totalDiscovered, sessionWarmed: 0, sw.ElapsedMilliseconds, complete: true);
				Log.Info($"[PortShaderWarmup] All {totalDiscovered} targets already warmed (v{WarmupVersion}, resumable progress complete).");
				return;
			}

			Log.Info($"[PortShaderWarmup] Resuming background warmup (v{WarmupVersion}): {pending.Count} remaining out of {totalDiscovered} total targets.");
			EnsureFallbackResources();

			long sessionStartMs = sw.ElapsedMilliseconds;
			long lastFlushMs = sessionStartMs;
			int processedInSession = 0;

			for (int i = 0; i < pending.Count; i++)
			{
				// Pause cleanly whenever a room/run transition pre-warm needs exclusive access.
				while (_transitionDepth > 0 || _stepBusy)
				{
					await YieldFrames(tree, 5);
				}

				if (sw.ElapsedMilliseconds - sessionStartMs >= BackgroundSessionBudgetMs)
				{
					Log.Info($"[PortShaderWarmup] Background session budget ({BackgroundSessionBudgetMs}ms) reached; saving progress to resume on next launch.");
					break;
				}

				string target = pending[i];
				if (_warmedPaths.Contains(target))
				{
					processedInSession++;
					continue;
				}

				_stepBusy = true;
				try
				{
					if (host == null || !GodotObject.IsInstanceValid(host))
					{
						host = CreateHiddenHost(tree);
					}

					if (target == CanvasMatrixKey)
					{
						await WarmupCanvasBlendMatrixAsync(tree, host, sw);
						MarkWarmed(CanvasMatrixKey);
						sessionWarmed++;
					}
					else
					{
						Resource? res = LoadForBackground(target);
						if (res != null)
						{
							bool rendered = await WarmupResourceAsync(tree, host, res, target, restFrames: 3, slowExtraFrames: 4, sw);
							if (rendered)
							{
								sessionWarmed++;
							}
						}
						MarkWarmed(target);
					}
					processedInSession++;
				}
				catch (Exception ex)
				{
					Log.Warn($"[PortShaderWarmup] Background warmup skipped {target}: {ex.Message}");
					MarkWarmed(target);
					processedInSession++;
				}
				finally
				{
					_stepBusy = false;
				}

				// Yield 1 extra frame even for skipped non-visual scenes so scanning stays 60 fps smooth.
				await YieldFrames(tree, 1);

				long nowMs = sw.ElapsedMilliseconds;
				if (nowMs - lastFlushMs >= ProgressFlushIntervalMs)
				{
					FlushWarmedPaths();
					lastFlushMs = nowMs;
					int currentWarmed = CountTargetsWarmed(allTargets);
					_lastSessionWarmed = sessionWarmed;
					_lastElapsedMs = nowMs;
					_lastComplete = currentWarmed >= totalDiscovered;
					WriteDiag(currentWarmed, totalDiscovered, sessionWarmed, nowMs, _lastComplete);
				}
			}

			SafeQueueFree(host);
			host = null;
			FlushWarmedPaths();

			int finalWarmed = CountTargetsWarmed(allTargets);
			complete = finalWarmed >= totalDiscovered;
			_lastSessionWarmed = sessionWarmed;
			_lastElapsedMs = sw.ElapsedMilliseconds;
			_lastComplete = complete;
			WriteDiag(finalWarmed, totalDiscovered, sessionWarmed, sw.ElapsedMilliseconds, complete);
			Log.Info($"[PortShaderWarmup] Session finished (v{WarmupVersion}): warmed_total={finalWarmed}/{totalDiscovered}, session_warmed={sessionWarmed}, processed={processedInSession}, elapsed={sw.ElapsedMilliseconds}ms, complete={complete}");
		}
		catch (Exception ex)
		{
			SafeQueueFree(host);
			_stepBusy = false;
			FlushWarmedPaths();
			_lastSessionWarmed = sessionWarmed;
			_lastElapsedMs = sw.ElapsedMilliseconds;
			_lastComplete = complete;
			WriteDiag(CountKnownWarmed(totalDiscovered), totalDiscovered, sessionWarmed, sw.ElapsedMilliseconds, complete);
			GD.PrintErr($"[PortShaderWarmup] Background error: {ex.Message}");
		}
	}

	private static async Task WarmupCanvasBlendMatrixAsync(SceneTree tree, Node2D host, Stopwatch sw)
	{
		EnsureFallbackResources();
		var container = new Node2D { Name = "WarmupCanvasMatrix" };
		foreach (CanvasItemMaterial.BlendModeEnum bm in Enum.GetValues<CanvasItemMaterial.BlendModeEnum>())
		{
			foreach (CanvasItemMaterial.LightModeEnum lm in Enum.GetValues<CanvasItemMaterial.LightModeEnum>())
			{
				var mat = new CanvasItemMaterial { BlendMode = bm, LightMode = lm };
				container.AddChild(new Sprite2D { Texture = _fallbackTex, Material = mat });
				container.AddChild(new Line2D
				{
					Points = new[] { Vector2.Zero, new Vector2(4f, 4f) },
					Width = 2f,
					Material = mat,
				});
				container.AddChild(new Polygon2D
				{
					Polygon = new[] { Vector2.Zero, new Vector2(4f, 0f), new Vector2(0f, 4f) },
					Material = mat,
				});
			}
		}
		await RenderAndReleaseAsync(tree, host, container, restFrames: 3, slowExtraFrames: 4, sw);
	}

	private static async Task<bool> WarmupResourceAsync(
		SceneTree tree,
		Node2D host,
		Resource res,
		string sourcePath,
		int restFrames,
		int slowExtraFrames,
		Stopwatch sw)
	{
		EnsureFallbackResources();

		Node2D? container = null;
		if (res is PackedScene packed)
		{
			container = BuildPureVisualSceneClone(packed, sourcePath);
			if (container == null)
			{
				return false;
			}
		}
		else if (res is Material mat)
		{
			container = BuildMaterialWarmupContainer(mat);
		}
		else if (res is Shader shader)
		{
			container = BuildMaterialWarmupContainer(new ShaderMaterial { Shader = shader });
		}

		if (container == null)
		{
			return false;
		}

		await RenderAndReleaseAsync(tree, host, container, restFrames, slowExtraFrames, sw);
		return true;
	}

	private static async Task RenderAndReleaseAsync(
		SceneTree tree,
		Node2D host,
		Node node,
		int restFrames,
		int slowExtraFrames,
		Stopwatch sw)
	{
		long startMs = sw.ElapsedMilliseconds;
		host.AddChild(node);
		await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
		long firstFrameMs = sw.ElapsedMilliseconds - startMs;

		int remaining = Math.Max(0, restFrames - 1);
		if (remaining > 0)
		{
			await YieldFrames(tree, remaining);
		}
		if (slowExtraFrames > 0 && firstFrameMs > SlowFrameMs)
		{
			await YieldFrames(tree, slowExtraFrames);
		}

		SafeQueueFree(node);
	}

	private static Node2D BuildMaterialWarmupContainer(Material mat)
	{
		EnsureFallbackResources();
		var container = new Node2D();
		if (mat is ParticleProcessMaterial || (mat is ShaderMaterial psm && psm.Shader?.GetMode() == Shader.Mode.Particles))
		{
			container.AddChild(new GpuParticles2D
			{
				ProcessMaterial = mat,
				Texture = _fallbackTex,
				Amount = 1,
				Emitting = true,
				OneShot = false,
				VisibilityRect = new Rect2(-64, -64, 128, 128),
			});
			container.AddChild(new GpuParticles2D
			{
				ProcessMaterial = mat,
				Texture = _fallbackTex,
				TrailEnabled = true,
				TrailSections = 4,
				TrailSectionSubdivisions = 2,
				Amount = 1,
				Emitting = true,
				OneShot = false,
				VisibilityRect = new Rect2(-64, -64, 128, 128),
			});
		}
		else
		{
			container.AddChild(new Sprite2D { Texture = _fallbackTex, Material = mat });
			container.AddChild(new ColorRect { Size = new Vector2(8f, 8f), Material = mat });
			container.AddChild(new Line2D
			{
				Points = new[] { Vector2.Zero, new Vector2(8f, 8f) },
				Width = 4f,
				Material = mat,
			});
			container.AddChild(new Polygon2D
			{
				Polygon = new[] { Vector2.Zero, new Vector2(8f, 0f), new Vector2(0f, 8f) },
				Material = mat,
			});
			container.AddChild(new MeshInstance2D
			{
				Mesh = _fallbackQuadMesh,
				Texture = _fallbackTex,
				Material = mat,
			});
			container.AddChild(new NinePatchRect { Texture = _fallbackTex, Size = new Vector2(8f, 8f), Material = mat });
		}
		return container;
	}

	/// <summary>
	/// Builds a pure-visual Node2D tree from PackedScene.GetState() with zero scripts and zero
	/// non-visual side effects. Returns null if the scene has no shaders/materials/particles/
	/// SubViewports/BackBufferCopy/CanvasGroup worth warming up.
	/// </summary>
	private static Node2D? BuildPureVisualSceneClone(PackedScene packed, string sourcePath)
	{
		EnsureFallbackResources();
		var root = new Node2D { Name = "WarmupSceneClone" };
		var ctx = new CloneBuildContext(root, _fallbackTex!, _fallbackQuadMesh!);
		if (!string.IsNullOrEmpty(sourcePath))
		{
			ctx.VisitedScenes.Add(sourcePath);
		}

		try
		{
			SceneState? state = packed.GetState();
			if (state != null)
			{
				PopulateFromSceneState(state, ctx, depth: 0, inheritedSubViewport: null, inheritedParentMaterial: null);
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[PortShaderWarmup] SceneState parse error ({sourcePath}): {ex.Message}");
		}

		if (!ctx.HasInterestingVisual || ctx.VisualNodeCount == 0)
		{
			root.Free();
			return null;
		}
		return root;
	}

	private static void PopulateFromSceneState(
		SceneState state,
		CloneBuildContext ctx,
		int depth,
		SubViewportSpec? inheritedSubViewport,
		Material? inheritedParentMaterial)
	{
		if (depth > MaxSceneRecursionDepth || ctx.VisualNodeCount >= MaxVisualNodesPerScene)
		{
			return;
		}

		// Recurse into inherited base scene first if present.
		SceneState? baseState = state.GetBaseSceneState();
		if (baseState != null)
		{
			PopulateFromSceneState(baseState, ctx, depth + 1, inheritedSubViewport, inheritedParentMaterial);
		}

		int nodeCount = state.GetNodeCount();
		if (nodeCount <= 0)
		{
			return;
		}

		var subViewportsByPath = new Dictionary<string, SubViewportSpec>(StringComparer.Ordinal);
		var materialsByPath = new Dictionary<string, Material>(StringComparer.Ordinal);

		for (int n = 0; n < nodeCount && ctx.VisualNodeCount < MaxVisualNodesPerScene; n++)
		{
			string nodePath = NormalizeSceneNodePath(state.GetNodePath(n).ToString());
			string nodeType = state.GetNodeType(n).ToString();

			// Collect properties on node n while explicitly ignoring any "script" property.
			Dictionary<string, Variant>? props = null;
			int propCount = state.GetNodePropertyCount(n);
			for (int p = 0; p < propCount; p++)
			{
				string propName = state.GetNodePropertyName(n, p).ToString();
				if (propName == "script")
				{
					continue;
				}
				if (!IsRelevantVisualProperty(propName))
				{
					continue;
				}
				try
				{
					props ??= new Dictionary<string, Variant>(StringComparer.Ordinal);
					props[propName] = state.GetNodePropertyValue(n, p);
				}
				catch { }
			}

			Material? nodeMat = GetMaterialProp(props, "material");
			if (nodeMat != null)
			{
				materialsByPath[nodePath] = nodeMat;
			}

			SubViewportSpec? activeSubViewport = FindAncestorSubViewport(nodePath, subViewportsByPath) ?? inheritedSubViewport;

			if (nodeType == "SubViewport")
			{
				var svSpec = new SubViewportSpec
				{
					TransparentBg = GetBoolProp(props, "transparent_bg", false),
					UseHdr2D = GetBoolProp(props, "use_hdr_2d", false),
				};
				subViewportsByPath[nodePath] = svSpec;
				ctx.HasInterestingVisual = true;
				continue;
			}

			// Handle nested PackedScene instances (with cycle & depth guards).
			PackedScene? nested = null;
			try
			{
				nested = state.GetNodeInstance(n);
			}
			catch { }

			if (nested != null && depth < MaxSceneRecursionDepth)
			{
				string nestedPath = nested.ResourcePath ?? string.Empty;
				bool canEnter = string.IsNullOrEmpty(nestedPath) || ctx.VisitedScenes.Add(nestedPath);
				if (canEnter)
				{
					Material? parentMatForNested = nodeMat ?? FindAncestorMaterial(nodePath, materialsByPath) ?? inheritedParentMaterial;
					SceneState? nestedState = nested.GetState();
					if (nestedState != null)
					{
						PopulateFromSceneState(nestedState, ctx, depth + 1, activeSubViewport, parentMatForNested);
					}
				}
				continue;
			}

			if (SkippedNodeTypes.Contains(nodeType))
			{
				continue;
			}

			bool useParentMat = GetBoolProp(props, "use_parent_material", false);
			Material? effectiveMat = nodeMat ?? (useParentMat ? (FindAncestorMaterial(nodePath, materialsByPath) ?? inheritedParentMaterial) : null);
			Material? processMat = GetMaterialProp(props, "process_material");

			bool nodeIsInteresting =
				effectiveMat != null
				|| processMat != null
				|| nodeType == "GPUParticles2D"
				|| nodeType == "CPUParticles2D"
				|| nodeType == "CanvasGroup"
				|| nodeType == "BackBufferCopy"
				|| activeSubViewport != null;

			if (!nodeIsInteresting)
			{
				continue;
			}

			Node? clone = CreateVisualCloneNode(nodeType, props, effectiveMat, processMat, activeSubViewport, ctx);
			if (clone == null)
			{
				continue;
			}

			Node parent = ctx.GetOrCreateTargetParent(activeSubViewport);
			parent.AddChild(clone);
			ctx.VisualNodeCount++;
			ctx.HasInterestingVisual = true;
		}
	}

	private static Node? CreateVisualCloneNode(
		string nodeType,
		Dictionary<string, Variant>? props,
		Material? effectiveMat,
		Material? processMat,
		SubViewportSpec? svSpec,
		CloneBuildContext ctx)
	{
		bool trailEnabled = GetBoolProp(props, "trail_enabled", false);
		int copyMode = GetIntProp(props, "copy_mode", (int)BackBufferCopy.CopyModeEnum.Rect);
		int clipChildren = GetIntProp(props, "clip_children", (int)CanvasItem.ClipChildrenMode.Disabled);

		string dedupeKey = string.Concat(
			nodeType, "|",
			MaterialKey(effectiveMat), "|",
			MaterialKey(processMat), "|",
			trailEnabled ? "T" : "F", "|",
			svSpec?.Key ?? "root", "|",
			nodeType == "BackBufferCopy" ? copyMode.ToString(CultureInfo.InvariantCulture) : "", "|",
			clipChildren.ToString(CultureInfo.InvariantCulture)
		);
		if (!ctx.SceneNodeDedupe.Add(dedupeKey))
		{
			return null;
		}

		try
		{
			switch (nodeType)
			{
				case "GPUParticles2D":
				{
					var gp = new GpuParticles2D
					{
						ProcessMaterial = processMat,
						Texture = GetTextureProp(props, "texture") ?? ctx.FallbackTex,
						TrailEnabled = trailEnabled,
						TrailSections = Math.Clamp(GetIntProp(props, "trail_sections", 8), 2, 16),
						TrailSectionSubdivisions = Math.Clamp(GetIntProp(props, "trail_section_subdivisions", 4), 1, 8),
						Amount = 1,
						Emitting = true,
						OneShot = false,
						VisibilityRect = new Rect2(-64, -64, 128, 128),
					};
					double trailLife = GetDoubleProp(props, "trail_lifetime", 0.3);
					if (trailLife > 0.01)
					{
						gp.TrailLifetime = Math.Min(trailLife, 1.0);
					}
					ApplyCommonCanvasProps(gp, props, effectiveMat);
					return gp;
				}
				case "CPUParticles2D":
				{
					var cp = new CpuParticles2D
					{
						Texture = GetTextureProp(props, "texture") ?? ctx.FallbackTex,
						Amount = 1,
						Emitting = true,
						OneShot = false,
					};
					ApplyCommonCanvasProps(cp, props, effectiveMat);
					return cp;
				}
				case "Sprite2D":
				{
					var sp = new Sprite2D
					{
						Texture = GetTextureProp(props, "texture") ?? ctx.FallbackTex,
					};
					ApplyCommonCanvasProps(sp, props, effectiveMat);
					return sp;
				}
				case "TextureRect":
				{
					var tr = new TextureRect
					{
						Texture = GetTextureProp(props, "texture") ?? ctx.FallbackTex,
						Size = new Vector2(8f, 8f),
					};
					ApplyCommonCanvasProps(tr, props, effectiveMat);
					return tr;
				}
				case "NinePatchRect":
				{
					var np = new NinePatchRect
					{
						Texture = GetTextureProp(props, "texture") ?? ctx.FallbackTex,
						Size = new Vector2(8f, 8f),
					};
					ApplyCommonCanvasProps(np, props, effectiveMat);
					return np;
				}
				case "ColorRect":
				{
					var cr = new ColorRect
					{
						Size = new Vector2(8f, 8f),
						Color = GetColorProp(props, "color", Colors.White),
					};
					ApplyCommonCanvasProps(cr, props, effectiveMat);
					return cr;
				}
				case "Polygon2D":
				{
					Vector2[] pts = GetVector2ArrayProp(props, "polygon");
					if (pts.Length < 3)
					{
						pts = new[] { Vector2.Zero, new Vector2(8f, 0f), new Vector2(0f, 8f) };
					}
					var poly = new Polygon2D
					{
						Polygon = pts,
						Texture = GetTextureProp(props, "texture"),
					};
					ApplyCommonCanvasProps(poly, props, effectiveMat);
					return poly;
				}
				case "Line2D":
				{
					Vector2[] pts = GetVector2ArrayProp(props, "points");
					if (pts.Length < 2)
					{
						pts = new[] { Vector2.Zero, new Vector2(8f, 8f) };
					}
					var line = new Line2D
					{
						Points = pts,
						Width = (float)Math.Max(1.0, GetDoubleProp(props, "width", 4.0)),
						Texture = GetTextureProp(props, "texture"),
						TextureMode = (Line2D.LineTextureMode)GetIntProp(props, "texture_mode", 0),
					};
					ApplyCommonCanvasProps(line, props, effectiveMat);
					return line;
				}
				case "MeshInstance2D":
				{
					var mi = new MeshInstance2D
					{
						Mesh = GetMeshProp(props, "mesh") ?? ctx.FallbackMesh,
						Texture = GetTextureProp(props, "texture") ?? ctx.FallbackTex,
					};
					ApplyCommonCanvasProps(mi, props, effectiveMat);
					return mi;
				}
				case "Panel":
				{
					var panel = new Panel { Size = new Vector2(8f, 8f) };
					ApplyCommonCanvasProps(panel, props, effectiveMat);
					return panel;
				}
				case "CanvasGroup":
				{
					var cg = new CanvasGroup
					{
						UseMipmaps = GetBoolProp(props, "use_mipmaps", false),
					};
					ApplyCommonCanvasProps(cg, props, effectiveMat);
					// Add a tiny sprite child so CanvasGroup allocates & blits its offscreen surface.
					cg.AddChild(new Sprite2D { Texture = ctx.FallbackTex });
					return cg;
				}
				case "BackBufferCopy":
				{
					var bbc = new BackBufferCopy
					{
						CopyMode = (BackBufferCopy.CopyModeEnum)Math.Clamp(copyMode, 0, 2),
						Rect = new Rect2(0f, 0f, 16f, 16f),
					};
					ApplyCommonCanvasProps(bbc, props, effectiveMat);
					return bbc;
				}
				default:
				{
					// Any custom node type (e.g. SpineSprite / Control subclass) carrying a custom Material.
					if (effectiveMat == null)
					{
						return null;
					}
					var fallback = new Sprite2D { Texture = ctx.FallbackTex };
					ApplyCommonCanvasProps(fallback, props, effectiveMat);
					return fallback;
				}
			}
		}
		catch
		{
			return null;
		}
	}

	private static void ApplyCommonCanvasProps(CanvasItem item, Dictionary<string, Variant>? props, Material? effectiveMat)
	{
		if (effectiveMat != null)
		{
			item.Material = effectiveMat;
		}
		// Never copy UseParentMaterial=true onto a flattened clone because effectiveMat is already resolved.
		item.UseParentMaterial = false;
		if (props == null)
		{
			return;
		}
		if (props.TryGetValue("light_mask", out Variant lm))
		{
			try { item.LightMask = lm.AsInt32(); } catch { }
		}
		if (props.TryGetValue("clip_children", out Variant cc))
		{
			try { item.ClipChildren = (CanvasItem.ClipChildrenMode)Math.Clamp(cc.AsInt32(), 0, 2); } catch { }
		}
		if (props.TryGetValue("self_modulate", out Variant sm))
		{
			try { item.SelfModulate = sm.AsColor(); } catch { }
		}
	}

	private static bool IsRelevantVisualProperty(string name)
	{
		return name switch
		{
			"material" => true,
			"process_material" => true,
			"texture" => true,
			"mesh" => true,
			"polygon" => true,
			"points" => true,
			"width" => true,
			"texture_mode" => true,
			"color" => true,
			"trail_enabled" => true,
			"trail_sections" => true,
			"trail_section_subdivisions" => true,
			"trail_lifetime" => true,
			"use_parent_material" => true,
			"light_mask" => true,
			"clip_children" => true,
			"self_modulate" => true,
			"copy_mode" => true,
			"use_mipmaps" => true,
			"transparent_bg" => true,
			"use_hdr_2d" => true,
			_ => false,
		};
	}

	private static string NormalizeSceneNodePath(string raw)
	{
		if (string.IsNullOrEmpty(raw) || raw == ".")
		{
			return ".";
		}
		return raw.StartsWith("./", StringComparison.Ordinal) ? raw[2..] : raw;
	}

	private static SubViewportSpec? FindAncestorSubViewport(string nodePath, Dictionary<string, SubViewportSpec> subViewports)
	{
		if (subViewports.Count == 0 || nodePath == ".")
		{
			return null;
		}
		int slash = nodePath.LastIndexOf('/');
		while (slash > 0)
		{
			string parent = nodePath[..slash];
			if (subViewports.TryGetValue(parent, out SubViewportSpec? spec))
			{
				return spec;
			}
			slash = parent.LastIndexOf('/');
		}
		if (subViewports.TryGetValue(".", out SubViewportSpec? rootSpec))
		{
			return rootSpec;
		}
		return null;
	}

	private static Material? FindAncestorMaterial(string nodePath, Dictionary<string, Material> materials)
	{
		if (materials.Count == 0 || nodePath == ".")
		{
			return null;
		}
		int slash = nodePath.LastIndexOf('/');
		while (slash > 0)
		{
			string parent = nodePath[..slash];
			if (materials.TryGetValue(parent, out Material? mat))
			{
				return mat;
			}
			slash = parent.LastIndexOf('/');
		}
		if (materials.TryGetValue(".", out Material? rootMat))
		{
			return rootMat;
		}
		return null;
	}

	private static Material? GetMaterialProp(Dictionary<string, Variant>? props, string key)
	{
		if (props != null && props.TryGetValue(key, out Variant val))
		{
			if (val.Obj is Material m)
			{
				return m;
			}
			if (val.Obj is Shader s)
			{
				return new ShaderMaterial { Shader = s };
			}
		}
		return null;
	}

	private static Texture2D? GetTextureProp(Dictionary<string, Variant>? props, string key)
	{
		if (props != null && props.TryGetValue(key, out Variant val) && val.Obj is Texture2D t)
		{
			return t;
		}
		return null;
	}

	private static Mesh? GetMeshProp(Dictionary<string, Variant>? props, string key)
	{
		if (props != null && props.TryGetValue(key, out Variant val) && val.Obj is Mesh m)
		{
			return m;
		}
		return null;
	}

	private static bool GetBoolProp(Dictionary<string, Variant>? props, string key, bool fallback)
	{
		if (props != null && props.TryGetValue(key, out Variant val))
		{
			try { return val.AsBool(); } catch { }
		}
		return fallback;
	}

	private static int GetIntProp(Dictionary<string, Variant>? props, string key, int fallback)
	{
		if (props != null && props.TryGetValue(key, out Variant val))
		{
			try { return val.AsInt32(); } catch { }
		}
		return fallback;
	}

	private static double GetDoubleProp(Dictionary<string, Variant>? props, string key, double fallback)
	{
		if (props != null && props.TryGetValue(key, out Variant val))
		{
			try { return val.AsDouble(); } catch { }
		}
		return fallback;
	}

	private static Color GetColorProp(Dictionary<string, Variant>? props, string key, Color fallback)
	{
		if (props != null && props.TryGetValue(key, out Variant val))
		{
			try { return val.AsColor(); } catch { }
		}
		return fallback;
	}

	private static Vector2[] GetVector2ArrayProp(Dictionary<string, Variant>? props, string key)
	{
		if (props != null && props.TryGetValue(key, out Variant val))
		{
			try
			{
				Vector2[] arr = val.AsVector2Array();
				if (arr != null)
				{
					return arr;
				}
			}
			catch { }
		}
		return Array.Empty<Vector2>();
	}

	private static string MaterialKey(Material? mat)
	{
		if (mat == null)
		{
			return "none";
		}
		try
		{
			if (mat is ShaderMaterial sm && sm.Shader != null)
			{
				if (!string.IsNullOrEmpty(sm.Shader.ResourcePath))
				{
					return $"sh:{sm.Shader.ResourcePath}";
				}
				string code = sm.Shader.Code;
				if (!string.IsNullOrEmpty(code))
				{
					return $"shc:{Fnv1a64(code):x16}";
				}
			}
			if (mat is CanvasItemMaterial cm)
			{
				return $"cm:{(int)cm.BlendMode}:{(int)cm.LightMode}";
			}
			if (mat is ParticleProcessMaterial ppm)
			{
				return string.Format(
					CultureInfo.InvariantCulture,
					"ppm:{0}:{1}:{2}:{3}:{4}:{5}",
					(int)ppm.CollisionMode,
					ppm.TurbulenceEnabled ? 1 : 0,
					(int)ppm.SubEmitterMode,
					ppm.AttractorInteractionEnabled ? 1 : 0,
					ppm.ColorRamp != null ? 1 : 0,
					ppm.AlphaCurve != null ? 1 : 0
				);
			}
			if (!string.IsNullOrEmpty(mat.ResourcePath))
			{
				return $"mat:{mat.ResourcePath}";
			}
		}
		catch { }
		return $"obj:{mat.GetType().Name}";
	}

	private static List<string> DiscoverAllWarmupTargets()
	{
		var ordered = new List<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal);

		foreach (string dir in MaterialScanDirs)
		{
			CollectPaths(dir, ordered, seen, scenesOnly: false);
		}
		foreach (string dir in SceneScanDirs)
		{
			CollectPaths(dir, ordered, seen, scenesOnly: true);
		}
		return ordered;
	}

	private static void CollectPaths(string dirPath, List<string> outPaths, HashSet<string> seen, bool scenesOnly)
	{
		try
		{
			using DirAccess? dir = DirAccess.Open(dirPath);
			if (dir == null)
			{
				return;
			}
			dir.ListDirBegin();
			string fn;
			while ((fn = dir.GetNext()) != "")
			{
				if (fn == "." || fn == "..")
				{
					continue;
				}
				string full = $"{dirPath}/{fn}";
				if (dir.CurrentIsDir())
				{
					if (fn != "debug")
					{
						CollectPaths(full, outPaths, seen, scenesOnly);
					}
					continue;
				}
				string clean = NormalizeAssetPath($"{dirPath}/{fn}");
				bool match = scenesOnly
					? clean.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
					: (clean.EndsWith(".tres", StringComparison.OrdinalIgnoreCase)
						|| clean.EndsWith(".gdshader", StringComparison.OrdinalIgnoreCase)
						|| clean.EndsWith(".material", StringComparison.OrdinalIgnoreCase));
				if (match && seen.Add(clean) && ResourceLoader.Exists(clean))
				{
					outPaths.Add(clean);
				}
			}
			dir.ListDirEnd();
		}
		catch { }
	}

	private static string NormalizeAssetPath(string path)
	{
		return path.EndsWith(".remap", StringComparison.OrdinalIgnoreCase)
			? path[..^".remap".Length]
			: path;
	}

	private static bool IsWarmablePath(string path)
	{
		return path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
			|| path.EndsWith(".tres", StringComparison.OrdinalIgnoreCase)
			|| path.EndsWith(".gdshader", StringComparison.OrdinalIgnoreCase)
			|| path.EndsWith(".material", StringComparison.OrdinalIgnoreCase);
	}

	private static Resource? TryGetCachedOrLoad(string path, IReadOnlySet<string> cachedKeys, bool reuseCache)
	{
		try
		{
			if (cachedKeys.Contains(path))
			{
				return PreloadManager.Cache.GetAsset<Resource>(path);
			}
		}
		catch { }
		try
		{
			if (!ResourceLoader.Exists(path))
			{
				return null;
			}
			var mode = reuseCache ? ResourceLoader.CacheMode.Reuse : ResourceLoader.CacheMode.Ignore;
			return ResourceLoader.Load<Resource>(path, null, mode);
		}
		catch
		{
			return null;
		}
	}

	private static Resource? LoadForBackground(string path)
	{
		try
		{
			if (!ResourceLoader.Exists(path))
			{
				return null;
			}
			// Load scenes with CacheMode.Ignore so background warmup does not pin hundreds of scenes in RAM.
			var mode = path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
				? ResourceLoader.CacheMode.Ignore
				: ResourceLoader.CacheMode.Reuse;
			return ResourceLoader.Load<Resource>(path, null, mode);
		}
		catch
		{
			return null;
		}
	}

	private static Node2D CreateHiddenHost(SceneTree tree)
	{
		var host = new Node2D
		{
			Name = "PortShaderWarmupHost",
			Position = new Vector2(4f, 4f),
			Modulate = new Color(1f, 1f, 1f, 0.01f),
			ZIndex = -4096,
		};
		tree.Root.AddChild(host);
		tree.Root.MoveChild(host, 0);
		return host;
	}

	private static void EnsureFallbackResources()
	{
		if (_fallbackTex == null)
		{
			var img = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
			img.Fill(Colors.White);
			_fallbackTex = ImageTexture.CreateFromImage(img);
		}
		_fallbackQuadMesh ??= new QuadMesh { Size = new Vector2(8f, 8f) };
	}

	private static void SafeQueueFree(Node? node)
	{
		try
		{
			if (node != null && GodotObject.IsInstanceValid(node))
			{
				node.QueueFree();
			}
		}
		catch { }
	}

	private static void EnsureWarmedSetLoaded()
	{
		if (_warmedLoaded)
		{
			return;
		}
		_warmedLoaded = true;
		try
		{
			string path = GetProgressFilePath();
			if (!File.Exists(path))
			{
				return;
			}
			foreach (string rawLine in File.ReadAllLines(path))
			{
				string line = rawLine.Trim();
				if (!string.IsNullOrEmpty(line))
				{
					_warmedPaths.Add(line);
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[PortShaderWarmup] Failed to load {ProgressFileName}: {ex.Message}");
		}
	}

	private static void MarkWarmed(string key)
	{
		if (_warmedPaths.Add(key))
		{
			_warmedDirty = true;
		}
	}

	private static void FlushWarmedPaths()
	{
		if (!_warmedDirty)
		{
			return;
		}
		try
		{
			string path = GetProgressFilePath();
			string tmp = path + ".tmp";
			var sorted = _warmedPaths.OrderBy(static s => s, StringComparer.Ordinal).ToArray();
			File.WriteAllLines(tmp, sorted);
			File.Move(tmp, path, overwrite: true);
			_warmedDirty = false;
		}
		catch (Exception ex)
		{
			Log.Warn($"[PortShaderWarmup] Failed to save {ProgressFileName}: {ex.Message}");
		}
	}

	private static string GetProgressFilePath()
	{
		return Path.Combine(OS.GetUserDataDir(), ProgressFileName);
	}

	private static int CountTargetsWarmed(List<string> allTargets)
	{
		int count = _warmedPaths.Contains(CanvasMatrixKey) ? 1 : 0;
		for (int i = 0; i < allTargets.Count; i++)
		{
			if (_warmedPaths.Contains(allTargets[i]))
			{
				count++;
			}
		}
		return count;
	}

	private static int CountKnownWarmed(int totalDiscovered)
	{
		return totalDiscovered > 0 ? Math.Min(_warmedPaths.Count, totalDiscovered) : _warmedPaths.Count;
	}

	private static void WriteDiag(int warmedTotal, int totalDiscovered, int sessionWarmed, long elapsedMs, bool complete)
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

			string diagPath = Path.Combine(OS.GetUserDataDir(), "port_diag.txt");
			string content = string.Format(
				CultureInfo.InvariantCulture,
				"utc={0:O}\nwarmup_version={1}\nwarmed_total={2}/{3}\nsession_warmed={4}\ntransition_warmed={5}\nelapsed_ms={6}\ncomplete={7}\nsafe_area={8}\n",
				DateTime.UtcNow,
				WarmupVersion,
				warmedTotal,
				totalDiscovered,
				sessionWarmed,
				_totalTransitionWarmed,
				elapsedMs,
				complete,
				safeSummary
			);
			File.WriteAllText(diagPath, content);
		}
		catch { }
	}

	private static async Task YieldFrames(SceneTree tree, int count)
	{
		for (int i = 0; i < count; i++)
		{
			await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
		}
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
}
