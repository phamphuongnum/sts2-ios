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
	private const int WarmupVersion = 12;
	private const string ProgressFileName = "warmed_scenes_v2.txt";
	private const string StatsFileName = "port_warmup_stats_v2.txt";
	private const string CanvasMatrixKey = "__port_canvas_blend_matrix_v1__";

	private const int InitialDelayFrames = 45;
	private const int PreloadLookahead = 4;
	private const int MaxThreadedWaitFrames = 60;
	private const int NormalMaxBatchScenes = 2;
	private const int NormalBatchVisualNodeCap = 32;
	private const long NormalBuildBudgetMs = 12;
	private const long NormalVerySlowFrameMs = 100;
	private const int TurboMaxBatchScenes = 6;
	private const int TurboBatchVisualNodeCap = 64;
	private const long TurboBuildBudgetMs = 60;
	private const long TurboVerySlowFrameMs = 250;
	private const int CanvasMatrixChunkNodes = 16;
	private const long ProgressFlushIntervalMs = 5_000;
	private const int ProgressFlushEveryItems = 40;
	private const int LogMilestoneEveryItems = 50;
	private const long CompletionBannerMs = 1_500;
	private const int MaxSceneRecursionDepth = 4;
	private const int MaxVisualNodesPerScene = 48;

	// Priority order: combat/card VFX first, then card/combat/rest_site scenes, then raw shaders & materials.
	private static readonly string[] SceneScanDirs =
	{
		"res://scenes/vfx",
		"res://scenes/cards",
		"res://scenes/combat",
		"res://scenes/rest_site",
	};

	private static readonly string[] MaterialScanDirs =
	{
		"res://shaders",
		"res://materials",
		"res://images/vfx",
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

	private static readonly HashSet<string> HandledVisualNodeTypes = new(StringComparer.Ordinal)
	{
		"GPUParticles2D",
		"CPUParticles2D",
		"Sprite2D",
		"AnimatedSprite2D",
		"TextureRect",
		"NinePatchRect",
		"ColorRect",
		"Polygon2D",
		"Line2D",
		"MeshInstance2D",
		"Panel",
		"CanvasGroup",
		"BackBufferCopy",
		"SubViewport",
	};

	private static readonly HashSet<string> StructuralIgnoredNodeTypes = new(StringComparer.Ordinal)
	{
		"Node",
		"Node2D",
		"Control",
		"Marker2D",
	};

	private static readonly HashSet<string> _warmedPaths = new(StringComparer.Ordinal);
	private static readonly HashSet<string> _sessionWarmedPipelineKeys = new(StringComparer.Ordinal);
	private static bool _warmedLoaded;
	private static bool _warmedDirty;
	private static bool _started;
	private static bool _stepBusy;
	private static int _transitionDepth;
	private static bool _backgroundStoppedForSession;
	private static bool _turboMode;

	private static int CurrentMaxBatchScenes => _turboMode ? TurboMaxBatchScenes : NormalMaxBatchScenes;
	private static int CurrentBatchVisualNodeCap => _turboMode ? TurboBatchVisualNodeCap : NormalBatchVisualNodeCap;
	private static long CurrentBuildBudgetMs => _turboMode ? TurboBuildBudgetMs : NormalBuildBudgetMs;
	private static long CurrentVerySlowFrameMs => _turboMode ? TurboVerySlowFrameMs : NormalVerySlowFrameMs;

	public static bool IsWarmingUp => _stepBusy;

	private static CanvasLayer? _uiLayer;
	private static PanelContainer? _uiPanel;
	private static Label? _uiLabel;
	private static ProgressBar? _uiBar;
	private static Button? _uiTurboButton;
	private static Button? _uiPauseButton;

	private static int _lastTotalDiscovered;
	private static int _lastSessionWarmed;
	private static int _totalTransitionWarmed;
	private static long _lastElapsedMs;
	private static bool _lastComplete;

	private static bool _statsLoaded;
	private static bool _statsPopulated;
	private static int _scenesRenderedCount;
	private static int _scenesSkippedNullCount;
	private static int _ppmDedupedCount;
	private static int _sessionPipelineDedupedCount;
	private static int _threadedLoadCount;
	private static int _errorCount;
	private static int _scenesTruncatedCount;
	private static readonly Dictionary<string, int> _unknownNodeTypes = new(StringComparer.Ordinal);
	private static readonly Dictionary<string, int> _unknownWithMatNodeTypes = new(StringComparer.Ordinal);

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
		public readonly HashSet<string> ActiveSceneStack = new(StringComparer.Ordinal);
		public readonly bool AllowSessionDedupe;
		public int VisualNodeCount;
		public bool HasInterestingVisual;
		public bool HasGpuParticles;
		public int PpmDeduped;
		public bool HitNodeCap;

		public CloneBuildContext(Node2D root, ImageTexture fallbackTex, QuadMesh fallbackMesh, bool allowSessionDedupe)
		{
			Root = root;
			FallbackTex = fallbackTex;
			FallbackMesh = fallbackMesh;
			AllowSessionDedupe = allowSessionDedupe;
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
		PortLog.Init();
		EnsureWarmedSetLoaded();
		_ = RunBackgroundWarmupAsync(tree);
	}

	/// <summary>
	/// Pre-warms un-warmed VFX scenes/materials/shaders from a freshly preloaded asset set
	/// (e.g., PreloadManager.LoadRunAssets or LoadRoomCombatAssets) during dark transitions.
	/// Stops any Main Menu background warmup for this session and caps total time to budgetMs.
	/// </summary>
	public static async Task WarmupAssetPathsAsync(IEnumerable<string>? paths, long budgetMs)
	{
		if (!PortPlatform.IsIos || paths == null || budgetMs <= 0)
		{
			return;
		}

		// User entered a run or combat room: immediately stop Main Menu background warmup & hide banner.
		_backgroundStoppedForSession = true;
		DestroyProgressOverlay();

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
			// Wait briefly if background warmup is mid-frame on a single batch.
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
						Node2D? node = BuildWarmupContainerForResource(res, path);
						if (node != null)
						{
							await RenderAndReleaseAsync(tree, host, node, restFrames: 2, slowThresholdMs: long.MaxValue, slowExtraFrames: 0, sw);
							rendered = true;
						}
					}
					MarkWarmed(path);
					if (rendered)
					{
						warmedThisCall++;
					}
				}
				catch (Exception ex)
				{
					_errorCount++;
					PortLog.Warn("PortShaderWarmup", $"Transition pre-warm failed for {path}: {ex.Message}");
					MarkWarmed(path);
				}
			}

			_totalTransitionWarmed += warmedThisCall;
			FlushWarmedPaths();
			SaveStats();
			WriteDiag(
				warmedTotal: CountKnownWarmed(_lastTotalDiscovered),
				totalDiscovered: _lastTotalDiscovered,
				sessionWarmed: _lastSessionWarmed,
				elapsedMs: _lastElapsedMs,
				complete: _lastComplete
			);

			if (warmedThisCall > 0)
			{
				PortLog.Info("PortShaderWarmup", $"Transition pre-warmed {warmedThisCall}/{candidates.Count} asset(s) in {sw.ElapsedMilliseconds}ms (budget={budgetMs}ms)");
			}
		}
		catch (Exception ex)
		{
			_errorCount++;
			PortLog.Warn("PortShaderWarmup", $"Transition pre-warm error: {ex.Message}");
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
			EnsureStatsLoaded();
			await YieldFrames(tree, InitialDelayFrames);
			await tree.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);

			if (ShouldStopBackground())
			{
				return;
			}

			var allTargets = DiscoverAllWarmupTargets();
			totalDiscovered = allTargets.Count + 1; // +1 for CanvasItemMaterial blend/light matrix (at end)
			_lastTotalDiscovered = totalDiscovered;

			var pending = new List<string>(allTargets.Count + 1);
			foreach (string p in allTargets)
			{
				if (!_warmedPaths.Contains(p))
				{
					pending.Add(p);
				}
			}
			if (!_warmedPaths.Contains(CanvasMatrixKey))
			{
				pending.Add(CanvasMatrixKey);
			}

			if (pending.Count == 0)
			{
				complete = true;
				_lastComplete = true;
				_lastSessionWarmed = 0;
				if (!_statsPopulated)
				{
					await RunOneTimeCloneAuditAsync(tree, allTargets);
				}
				_lastElapsedMs = sw.ElapsedMilliseconds;
				WriteDiag(totalDiscovered, totalDiscovered, sessionWarmed: 0, sw.ElapsedMilliseconds, complete: true);
				PortLog.Info("PortShaderWarmup", $"All {totalDiscovered} targets already warmed (v{WarmupVersion}, complete=True).");
				return;
			}

			int initialWarmed = CountTargetsWarmed(allTargets);
			PortLog.Info("PortShaderWarmup", $"Starting full-shader Main Menu warmup (v{WarmupVersion}): {pending.Count} remaining out of {totalDiscovered} (lookahead={PreloadLookahead}, sessionDedupe=on).");
			EnsureFallbackResources();
			CreateProgressOverlay(tree, initialWarmed, totalDiscovered);

			var inFlightRequests = new HashSet<string>(StringComparer.Ordinal);
			long lastFlushMs = sw.ElapsedMilliseconds;
			int processedSinceFlush = 0;
			int nextLogMilestone = initialWarmed + LogMilestoneEveryItems;
			int idx = 0;
			int currentWaitFrames = 0;

			while (idx < pending.Count)
			{
				if (ShouldStopBackground())
				{
					PortLog.Info("PortShaderWarmup", $"Background warmup stopped cleanly (paused or gameplay started) at {CountTargetsWarmed(allTargets)}/{totalDiscovered}, deduped={_sessionPipelineDedupedCount}, threaded={_threadedLoadCount}, errors={_errorCount}.");
					break;
				}

				if (_stepBusy)
				{
					await YieldFrames(tree, 1);
					continue;
				}

				QueueLookaheadRequests(pending, idx, inFlightRequests);

				_stepBusy = true;
				int maxBatchScenes = CurrentMaxBatchScenes;
				int batchNodeCap = CurrentBatchVisualNodeCap;
				long buildBudgetMs = CurrentBuildBudgetMs;
				long verySlowFrameMs = CurrentVerySlowFrameMs;
				long batchBuildStartMs = sw.ElapsedMilliseconds;

				var batchContainer = new Node2D { Name = "WarmupBatch" };
				var batchRenderedPaths = new List<string>(maxBatchScenes);
				bool batchHasGpuParticles = false;
				bool ranCanvasMatrix = false;
				bool waitingForThreadedLoad = false;

				try
				{
					if (host == null || !GodotObject.IsInstanceValid(host))
					{
						host = CreateHiddenHost(tree);
					}

					// Fill up to maxBatchScenes visual items per render step within buildBudgetMs;
					// deduplicated/non-visual items are marked immediately without burning a render frame.
					int scannedThisTurn = 0;
					int batchVisualNodes = 0;
					while (idx < pending.Count
						&& batchRenderedPaths.Count < maxBatchScenes
						&& scannedThisTurn < 24
						&& (batchRenderedPaths.Count == 0 || batchVisualNodes < batchNodeCap))
					{
						if (ShouldStopBackground())
						{
							break;
						}
						if (batchRenderedPaths.Count > 0 && (sw.ElapsedMilliseconds - batchBuildStartMs) >= buildBudgetMs)
						{
							break;
						}

						QueueLookaheadRequests(pending, idx, inFlightRequests);

						string target = pending[idx];
						if (_warmedPaths.Contains(target))
						{
							idx++;
							scannedThisTurn++;
							continue;
						}

						if (target == CanvasMatrixKey)
						{
							// Flush any accumulated batch first, then run chunked CanvasMatrixKey at the end.
							if (batchRenderedPaths.Count > 0)
							{
								break;
							}
							idx++;
							batchContainer.Free();
							batchContainer = null;
							await WarmupCanvasBlendMatrixAsync(tree, host, sw);
							if (!ShouldStopBackground())
							{
								MarkWarmed(CanvasMatrixKey);
								_scenesRenderedCount++;
								_statsPopulated = true;
								sessionWarmed++;
								processedSinceFlush++;
							}
							ranCanvasMatrix = true;
							break;
						}

						Resource? res = null;
						bool stillLoading = false;
						if (inFlightRequests.Contains(target))
						{
							ResourceLoader.ThreadLoadStatus status;
							try
							{
								status = ResourceLoader.LoadThreadedGetStatus(target);
							}
							catch
							{
								status = ResourceLoader.ThreadLoadStatus.Failed;
							}

							if (status == ResourceLoader.ThreadLoadStatus.Loaded)
							{
								inFlightRequests.Remove(target);
								currentWaitFrames = 0;
								try
								{
									res = ResourceLoader.LoadThreadedGet(target);
									if (res != null)
									{
										_threadedLoadCount++;
									}
								}
								catch (Exception ex)
								{
									_errorCount++;
									PortLog.Warn("PortShaderWarmup", $"LoadThreadedGet failed for {target}: {ex.Message}");
									res = LoadForBackground(target);
								}
							}
							else if (status == ResourceLoader.ThreadLoadStatus.InProgress && currentWaitFrames < MaxThreadedWaitFrames)
							{
								stillLoading = true;
							}
							else
							{
								inFlightRequests.Remove(target);
								currentWaitFrames = 0;
								res = LoadForBackground(target);
							}
						}
						else
						{
							res = LoadForBackground(target);
						}

						if (stillLoading)
						{
							if (batchRenderedPaths.Count > 0)
							{
								// Render what we already have instead of waiting synchronously.
								break;
							}
							currentWaitFrames++;
							waitingForThreadedLoad = true;
							break;
						}

						idx++;
						scannedThisTurn++;

						try
						{
							bool itemHasGpuParticles = false;
							Node2D? itemNode = res != null ? BuildWarmupContainerForResource(res, target, allowSessionDedupe: true, out itemHasGpuParticles) : null;
							if (itemNode != null)
							{
								batchContainer.AddChild(itemNode);
								batchVisualNodes += Math.Max(1, itemNode.GetChildCount());
								batchRenderedPaths.Add(target);
								batchHasGpuParticles |= itemHasGpuParticles;
								_scenesRenderedCount++;
								_statsPopulated = true;
							}
							else
							{
								_scenesSkippedNullCount++;
								_statsPopulated = true;
								MarkWarmed(target);
								processedSinceFlush++;
							}
						}
						catch (Exception ex)
						{
							_errorCount++;
							PortLog.Warn("PortShaderWarmup", $"Background warmup skipped {target}: {ex.Message}");
							_scenesSkippedNullCount++;
							_statsPopulated = true;
							MarkWarmed(target);
							processedSinceFlush++;
						}
					}

					if (!ranCanvasMatrix && batchContainer != null)
					{
						if (batchRenderedPaths.Count > 0)
						{
							// GPUParticles2D needs 2 ProcessFrames (compute emit + draw) so Metal compiles both compute & render PSOs.
							int rest = batchHasGpuParticles ? 2 : 1;
							await RenderAndReleaseAsync(tree, host, batchContainer, restFrames: rest, slowThresholdMs: verySlowFrameMs, slowExtraFrames: 1, sw);
							batchContainer = null;
							foreach (string warmedPath in batchRenderedPaths)
							{
								MarkWarmed(warmedPath);
								sessionWarmed++;
								processedSinceFlush++;
							}
						}
						else
						{
							batchContainer.Free();
							batchContainer = null;
							// Yield 1 frame while waiting for threaded I/O or after scanning non-visual/deduped files.
							if (waitingForThreadedLoad || scannedThisTurn > 0)
							{
								await YieldFrames(tree, 1);
							}
						}
					}
				}
				catch (Exception ex)
				{
					_errorCount++;
					SafeQueueFree(batchContainer);
					PortLog.Warn("PortShaderWarmup", $"Batch error: {ex.Message}");
				}
				finally
				{
					_stepBusy = false;
				}

				int currentWarmed = CountTargetsWarmed(allTargets);
				UpdateProgressOverlay(currentWarmed, totalDiscovered);

				if (currentWarmed >= nextLogMilestone)
				{
					PortLog.Info("PortShaderWarmup", $"Progress {currentWarmed}/{totalDiscovered} elapsed={sw.ElapsedMilliseconds}ms turbo={_turboMode} deduped={_sessionPipelineDedupedCount} threaded={_threadedLoadCount} errors={_errorCount}");
					nextLogMilestone = currentWarmed + LogMilestoneEveryItems;
				}

				long nowMs = sw.ElapsedMilliseconds;
				if (processedSinceFlush >= ProgressFlushEveryItems || nowMs - lastFlushMs >= ProgressFlushIntervalMs)
				{
					FlushWarmedPaths();
					SaveStats();
					lastFlushMs = nowMs;
					processedSinceFlush = 0;
					_lastSessionWarmed = sessionWarmed;
					_lastElapsedMs = nowMs;
					_lastComplete = currentWarmed >= totalDiscovered;
					WriteDiag(currentWarmed, totalDiscovered, sessionWarmed, nowMs, _lastComplete);
				}
			}

			SafeQueueFree(host);
			host = null;
			FlushWarmedPaths();
			SaveStats();

			int finalWarmed = CountTargetsWarmed(allTargets);
			complete = finalWarmed >= totalDiscovered;
			_lastSessionWarmed = sessionWarmed;
			_lastElapsedMs = sw.ElapsedMilliseconds;
			_lastComplete = complete;
			WriteDiag(finalWarmed, totalDiscovered, sessionWarmed, sw.ElapsedMilliseconds, complete);
			PortLog.Info("PortShaderWarmup", $"Session finished (v{WarmupVersion}): warmed_total={finalWarmed}/{totalDiscovered}, session_warmed={sessionWarmed}, elapsed={sw.ElapsedMilliseconds}ms, complete={complete}, stopped={_backgroundStoppedForSession}, deduped={_sessionPipelineDedupedCount}, threaded={_threadedLoadCount}, errors={_errorCount}");

			if (complete && !_backgroundStoppedForSession)
			{
				ShowCompletionBanner(totalDiscovered);
				long bannerStart = sw.ElapsedMilliseconds;
				while (!_backgroundStoppedForSession && sw.ElapsedMilliseconds - bannerStart < CompletionBannerMs)
				{
					await YieldFrames(tree, 2);
				}
			}
			DestroyProgressOverlay();
		}
		catch (Exception ex)
		{
			_errorCount++;
			SafeQueueFree(host);
			DestroyProgressOverlay();
			_stepBusy = false;
			FlushWarmedPaths();
			_lastSessionWarmed = sessionWarmed;
			_lastElapsedMs = sw.ElapsedMilliseconds;
			_lastComplete = complete;
			WriteDiag(CountKnownWarmed(totalDiscovered), totalDiscovered, sessionWarmed, sw.ElapsedMilliseconds, complete);
			PortLog.Error("PortShaderWarmup", "Background warmup fatal error", ex);
		}
	}

	private static void QueueLookaheadRequests(List<string> pending, int startIdx, HashSet<string> inFlight)
	{
		if (inFlight.Count >= PreloadLookahead)
		{
			return;
		}
		for (int i = startIdx; i < pending.Count && inFlight.Count < PreloadLookahead; i++)
		{
			string candidate = pending[i];
			if (candidate == CanvasMatrixKey || _warmedPaths.Contains(candidate) || inFlight.Contains(candidate))
			{
				continue;
			}
			try
			{
				if (!ResourceLoader.Exists(candidate))
				{
					continue;
				}
				Error err = ResourceLoader.LoadThreadedRequest(candidate, "", useSubThreads: false, cacheMode: ResourceLoader.CacheMode.Reuse);
				if (err == Error.Ok)
				{
					inFlight.Add(candidate);
				}
			}
			catch (Exception ex)
			{
				_errorCount++;
				PortLog.Warn("PortShaderWarmup", $"LoadThreadedRequest failed for {candidate}: {ex.Message}");
			}
		}
	}

	private static bool ShouldStopBackground()
	{
		return _backgroundStoppedForSession || _transitionDepth > 0;
	}

	private static async Task WarmupCanvasBlendMatrixAsync(SceneTree tree, Node2D host, Stopwatch sw)
	{
		EnsureFallbackResources();
		var nodes = new List<Node>(48);
		foreach (CanvasItemMaterial.BlendModeEnum bm in Enum.GetValues<CanvasItemMaterial.BlendModeEnum>())
		{
			foreach (CanvasItemMaterial.LightModeEnum lm in Enum.GetValues<CanvasItemMaterial.LightModeEnum>())
			{
				var mat = new CanvasItemMaterial { BlendMode = bm, LightMode = lm };
				nodes.Add(new Sprite2D { Texture = _fallbackTex, Material = mat });
				nodes.Add(new Line2D
				{
					Points = new[] { Vector2.Zero, new Vector2(4f, 4f) },
					Width = 2f,
					Material = mat,
				});
				nodes.Add(new Polygon2D
				{
					Polygon = new[] { Vector2.Zero, new Vector2(4f, 0f), new Vector2(0f, 4f) },
					Material = mat,
				});
			}
		}

		// Split into small chunks (4 nodes/step) instead of 45 nodes in a single frame.
		for (int i = 0; i < nodes.Count; i += CanvasMatrixChunkNodes)
		{
			if (ShouldStopBackground())
			{
				for (int j = i; j < nodes.Count; j++)
				{
					nodes[j].Free();
				}
				return;
			}
			var chunk = new Node2D { Name = "WarmupCanvasChunk" };
			int end = Math.Min(nodes.Count, i + CanvasMatrixChunkNodes);
			for (int j = i; j < end; j++)
			{
				chunk.AddChild(nodes[j]);
			}
			await RenderAndReleaseAsync(tree, host, chunk, restFrames: 1, slowThresholdMs: CurrentVerySlowFrameMs, slowExtraFrames: 1, sw);
		}
	}

	private static Node2D? BuildWarmupContainerForResource(Resource res, string sourcePath)
	{
		return BuildWarmupContainerForResource(res, sourcePath, allowSessionDedupe: false, out _);
	}

	private static Node2D? BuildWarmupContainerForResource(Resource res, string sourcePath, bool allowSessionDedupe, out bool hasGpuParticles)
	{
		hasGpuParticles = false;
		EnsureFallbackResources();
		if (res is PackedScene packed)
		{
			return BuildPureVisualSceneClone(packed, sourcePath, allowSessionDedupe, out hasGpuParticles);
		}
		if (res is Material mat)
		{
			hasGpuParticles = mat is ParticleProcessMaterial || (mat is ShaderMaterial psm && psm.Shader?.GetMode() == Shader.Mode.Particles);
			return BuildMaterialWarmupContainer(mat, allowSessionDedupe);
		}
		if (res is Shader shader)
		{
			hasGpuParticles = shader.GetMode() == Shader.Mode.Particles;
			return BuildMaterialWarmupContainer(new ShaderMaterial { Shader = shader }, allowSessionDedupe);
		}
		return null;
	}

	private static async Task RenderAndReleaseAsync(
		SceneTree tree,
		Node2D host,
		Node node,
		int restFrames,
		long slowThresholdMs,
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
		if (slowExtraFrames > 0 && firstFrameMs > slowThresholdMs)
		{
			await YieldFrames(tree, slowExtraFrames);
		}

		SafeQueueFree(node);
	}

	private static void CreateProgressOverlay(SceneTree tree, int current, int total)
	{
		DestroyProgressOverlay();
		if (tree.Root == null || !GodotObject.IsInstanceValid(tree.Root))
		{
			return;
		}

		var layer = new CanvasLayer
		{
			Name = "PortShaderWarmupProgressLayer",
			Layer = 127,
		};

		var panelStyle = new StyleBoxFlat
		{
			BgColor = new Color(0.06f, 0.07f, 0.10f, 0.86f),
			BorderColor = new Color(0.85f, 0.72f, 0.38f, 0.55f),
		};
		panelStyle.SetBorderWidthAll(1);
		panelStyle.SetCornerRadiusAll(8);
		panelStyle.SetContentMargin(Side.Left, 14f);
		panelStyle.SetContentMargin(Side.Right, 12f);
		panelStyle.SetContentMargin(Side.Top, 7f);
		panelStyle.SetContentMargin(Side.Bottom, 7f);

		var panel = new PanelContainer
		{
			Name = "PortWarmupProgressPanel",
			MouseFilter = Control.MouseFilterEnum.Pass,
			AnchorLeft = 0.5f,
			AnchorRight = 0.5f,
			AnchorTop = 1f,
			AnchorBottom = 1f,
			GrowHorizontal = Control.GrowDirection.Both,
			GrowVertical = Control.GrowDirection.Begin,
			OffsetBottom = -(PortSafeArea.BottomInset + 10f),
		};
		panel.AddThemeStyleboxOverride("panel", panelStyle);

		var hbox = new HBoxContainer
		{
			MouseFilter = Control.MouseFilterEnum.Pass,
			Alignment = BoxContainer.AlignmentMode.Center,
		};
		hbox.AddThemeConstantOverride("separation", 12);

		var label = new Label
		{
			MouseFilter = Control.MouseFilterEnum.Ignore,
			VerticalAlignment = VerticalAlignment.Center,
		};
		label.AddThemeFontSizeOverride("font_size", 15);
		label.AddThemeColorOverride("font_color", new Color(0.96f, 0.94f, 0.88f, 0.98f));

		var barBg = new StyleBoxFlat { BgColor = new Color(0.18f, 0.20f, 0.25f, 0.95f) };
		barBg.SetCornerRadiusAll(5);
		var barFill = new StyleBoxFlat { BgColor = new Color(0.88f, 0.69f, 0.25f, 0.95f) };
		barFill.SetCornerRadiusAll(5);

		var bar = new ProgressBar
		{
			MouseFilter = Control.MouseFilterEnum.Ignore,
			CustomMinimumSize = new Vector2(180f, 14f),
			SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
			ShowPercentage = false,
			MinValue = 0.0,
			MaxValue = Math.Max(1, total),
			Value = Math.Clamp(current, 0, Math.Max(1, total)),
		};
		bar.AddThemeStyleboxOverride("background", barBg);
		bar.AddThemeStyleboxOverride("fill", barFill);

		var turboBtn = new Button
		{
			Text = _turboMode ? "Nhanh ✓" : "Nhanh",
			MouseFilter = Control.MouseFilterEnum.Stop,
			CustomMinimumSize = new Vector2(78f, 30f),
			Modulate = _turboMode ? new Color(1.0f, 0.85f, 0.35f, 1.0f) : Colors.White,
		};
		turboBtn.AddThemeFontSizeOverride("font_size", 14);
		turboBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnTurboButtonPressed));

		var pauseBtn = new Button
		{
			Text = "Tạm dừng",
			MouseFilter = Control.MouseFilterEnum.Stop,
			CustomMinimumSize = new Vector2(96f, 30f),
		};
		pauseBtn.AddThemeFontSizeOverride("font_size", 14);
		pauseBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnPauseButtonPressed));

		hbox.AddChild(label);
		hbox.AddChild(bar);
		hbox.AddChild(turboBtn);
		hbox.AddChild(pauseBtn);
		panel.AddChild(hbox);
		layer.AddChild(panel);
		tree.Root.AddChild(layer);

		_uiLayer = layer;
		_uiPanel = panel;
		_uiLabel = label;
		_uiBar = bar;
		_uiTurboButton = turboBtn;
		_uiPauseButton = pauseBtn;

		UpdateProgressOverlay(current, total);
	}

	private static void OnTurboButtonPressed()
	{
		_turboMode = !_turboMode;
		if (_uiTurboButton != null && GodotObject.IsInstanceValid(_uiTurboButton))
		{
			_uiTurboButton.Text = _turboMode ? "Nhanh ✓" : "Nhanh";
			_uiTurboButton.Modulate = _turboMode ? new Color(1.0f, 0.85f, 0.35f, 1.0f) : Colors.White;
		}
		PortLog.Info("PortShaderWarmup", $"Turbo mode toggled: {_turboMode} (maxBatch={CurrentMaxBatchScenes}, budgetMs={CurrentBuildBudgetMs})");
	}

	private static void OnPauseButtonPressed()
	{
		_backgroundStoppedForSession = true;
		DestroyProgressOverlay();
		PortLog.Info("PortShaderWarmup", "User tapped Pause; stopping background warmup for this session.");
	}

	private static void UpdateProgressOverlay(int current, int total)
	{
		if (_uiLabel == null || !GodotObject.IsInstanceValid(_uiLabel))
		{
			return;
		}
		int safeTotal = Math.Max(1, total);
		int clamped = Math.Clamp(current, 0, safeTotal);
		int pct = (int)Math.Round(clamped * 100.0 / safeTotal);
		_uiLabel.Text = string.Format(
			CultureInfo.InvariantCulture,
			"Đang tối ưu hiệu ứng lần đầu: {0} / {1} ({2}%)",
			clamped, safeTotal, pct
		);
		if (_uiBar != null && GodotObject.IsInstanceValid(_uiBar))
		{
			_uiBar.MaxValue = safeTotal;
			_uiBar.Value = clamped;
		}
		if (_uiPanel != null && GodotObject.IsInstanceValid(_uiPanel))
		{
			_uiPanel.OffsetBottom = -(PortSafeArea.BottomInset + 10f);
		}
	}

	private static void ShowCompletionBanner(int total)
	{
		if (_uiLabel == null || !GodotObject.IsInstanceValid(_uiLabel))
		{
			return;
		}
		_uiLabel.Text = "Tối ưu hoàn tất! (100%)";
		if (_uiBar != null && GodotObject.IsInstanceValid(_uiBar))
		{
			_uiBar.MaxValue = Math.Max(1, total);
			_uiBar.Value = Math.Max(1, total);
		}
		if (_uiTurboButton != null && GodotObject.IsInstanceValid(_uiTurboButton))
		{
			_uiTurboButton.Visible = false;
		}
		if (_uiPauseButton != null && GodotObject.IsInstanceValid(_uiPauseButton))
		{
			_uiPauseButton.Visible = false;
		}
	}

	private static void DestroyProgressOverlay()
	{
		SafeQueueFree(_uiLayer);
		_uiLayer = null;
		_uiPanel = null;
		_uiLabel = null;
		_uiBar = null;
		_uiTurboButton = null;
		_uiPauseButton = null;
	}

	private static bool ShouldEmitSessionPipeline(string dedupeKey, bool allowSessionDedupe)
	{
		if (!allowSessionDedupe)
		{
			return true;
		}
		if (_sessionWarmedPipelineKeys.Add(dedupeKey))
		{
			return true;
		}
		_sessionPipelineDedupedCount++;
		return false;
	}

	private static Node2D? BuildMaterialWarmupContainer(Material mat, bool allowSessionDedupe)
	{
		EnsureFallbackResources();
		var container = new Node2D();
		string matKey = MaterialKey(mat);
		if (mat is ParticleProcessMaterial || (mat is ShaderMaterial psm && psm.Shader?.GetMode() == Shader.Mode.Particles))
		{
			if (ShouldEmitSessionPipeline(string.Concat("GPUParticles2D|none|", matKey, "|F|root||0"), allowSessionDedupe))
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
			}
			if (ShouldEmitSessionPipeline(string.Concat("GPUParticles2D|none|", matKey, "|T|root||0"), allowSessionDedupe))
			{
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
		}
		else
		{
			if (ShouldEmitSessionPipeline(string.Concat("Sprite2D|", matKey, "|none|F|root||0"), allowSessionDedupe))
			{
				container.AddChild(new Sprite2D { Texture = _fallbackTex, Material = mat });
			}
			if (ShouldEmitSessionPipeline(string.Concat("ColorRect|", matKey, "|none|F|root||0"), allowSessionDedupe))
			{
				container.AddChild(new ColorRect { Size = new Vector2(8f, 8f), Material = mat });
			}
			if (ShouldEmitSessionPipeline(string.Concat("Line2D|", matKey, "|none|F|root||0"), allowSessionDedupe))
			{
				container.AddChild(new Line2D
				{
					Points = new[] { Vector2.Zero, new Vector2(8f, 8f) },
					Width = 4f,
					Material = mat,
				});
			}
			if (ShouldEmitSessionPipeline(string.Concat("Polygon2D|", matKey, "|none|F|root||0"), allowSessionDedupe))
			{
				container.AddChild(new Polygon2D
				{
					Polygon = new[] { Vector2.Zero, new Vector2(8f, 0f), new Vector2(0f, 8f) },
					Material = mat,
				});
			}
			if (ShouldEmitSessionPipeline(string.Concat("MeshInstance2D|", matKey, "|none|F|root||0"), allowSessionDedupe))
			{
				container.AddChild(new MeshInstance2D
				{
					Mesh = _fallbackQuadMesh,
					Texture = _fallbackTex,
					Material = mat,
				});
			}
			if (ShouldEmitSessionPipeline(string.Concat("NinePatchRect|", matKey, "|none|F|root||0"), allowSessionDedupe))
			{
				container.AddChild(new NinePatchRect { Texture = _fallbackTex, Size = new Vector2(8f, 8f), Material = mat });
			}
		}
		if (container.GetChildCount() == 0)
		{
			container.Free();
			return null;
		}
		return container;
	}

	/// <summary>
	/// Builds a pure-visual Node2D tree from PackedScene.GetState() with zero scripts and zero
	/// non-visual side effects. Returns null if the scene has no shaders/materials/particles/
	/// SubViewports/BackBufferCopy/CanvasGroup worth warming up.
	/// </summary>
	private static Node2D? BuildPureVisualSceneClone(PackedScene packed, string sourcePath, bool allowSessionDedupe, out bool hasGpuParticles)
	{
		hasGpuParticles = false;
		EnsureFallbackResources();
		var root = new Node2D { Name = "WarmupSceneClone" };
		var ctx = new CloneBuildContext(root, _fallbackTex!, _fallbackQuadMesh!, allowSessionDedupe);
		bool pushedRoot = !string.IsNullOrEmpty(sourcePath) && ctx.ActiveSceneStack.Add(sourcePath);

		try
		{
			SceneState? state = packed.GetState();
			if (state != null)
			{
				PopulateFromSceneState(state, ctx, depth: 0, inheritedSubViewport: null, inheritedParentMaterial: null, rootOverrides: null);
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[PortShaderWarmup] SceneState parse error ({sourcePath}): {ex.Message}");
		}
		finally
		{
			if (pushedRoot)
			{
				ctx.ActiveSceneStack.Remove(sourcePath);
			}
		}

		if (ctx.PpmDeduped > 0)
		{
			_ppmDedupedCount += ctx.PpmDeduped;
		}
		if (ctx.HitNodeCap)
		{
			_scenesTruncatedCount++;
		}
		hasGpuParticles = ctx.HasGpuParticles;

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
		Material? inheritedParentMaterial,
		Dictionary<string, Variant>? rootOverrides)
	{
		if (depth > MaxSceneRecursionDepth)
		{
			return;
		}
		if (ctx.VisualNodeCount >= MaxVisualNodesPerScene)
		{
			ctx.HitNodeCap = true;
			return;
		}

		// Recurse into inherited base scene first if present, forwarding rootOverrides to the base root node.
		SceneState? baseState = state.GetBaseSceneState();
		if (baseState != null)
		{
			PopulateFromSceneState(baseState, ctx, depth + 1, inheritedSubViewport, inheritedParentMaterial, rootOverrides);
		}

		int nodeCount = state.GetNodeCount();
		if (nodeCount <= 0)
		{
			return;
		}

		var subViewportsByPath = new Dictionary<string, SubViewportSpec>(StringComparer.Ordinal);
		var materialsByPath = new Dictionary<string, Material>(StringComparer.Ordinal);

		for (int n = 0; n < nodeCount; n++)
		{
			if (ctx.VisualNodeCount >= MaxVisualNodesPerScene)
			{
				ctx.HitNodeCap = true;
				break;
			}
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

			// Merge parent-scene overrides (e.g. overridden process_material / material / trail_enabled on an
			// instanced vfx_common_specks.tscn) onto the child scene's root node (n == 0).
			if (n == 0 && rootOverrides != null && rootOverrides.Count > 0)
			{
				props ??= new Dictionary<string, Variant>(StringComparer.Ordinal);
				foreach (KeyValuePair<string, Variant> kv in rootOverrides)
				{
					props[kv.Key] = kv.Value;
				}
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

			// Handle nested PackedScene instances (use active recursion stack so multiple instances of
			// vfx_common_specks.tscn / vfx_common_glow.tscn inside the same parent scene are ALL warmed
			// with their own overridden process_material / material properties!).
			PackedScene? nested = null;
			try
			{
				nested = state.GetNodeInstance(n);
			}
			catch { }

			if (nested != null && depth < MaxSceneRecursionDepth)
			{
				string nestedPath = nested.ResourcePath ?? string.Empty;
				bool pushedNested = string.IsNullOrEmpty(nestedPath) || ctx.ActiveSceneStack.Add(nestedPath);
				if (pushedNested)
				{
					try
					{
						Material? parentMatForNested = nodeMat ?? FindAncestorMaterial(nodePath, materialsByPath) ?? inheritedParentMaterial;
						SceneState? nestedState = nested.GetState();
						if (nestedState != null)
						{
							PopulateFromSceneState(nestedState, ctx, depth + 1, activeSubViewport, parentMatForNested, rootOverrides: props);
						}
					}
					finally
					{
						if (!string.IsNullOrEmpty(nestedPath))
						{
							ctx.ActiveSceneStack.Remove(nestedPath);
						}
					}
				}
				continue;
			}

			if (SkippedNodeTypes.Contains(nodeType))
			{
				continue;
			}

			if (!string.IsNullOrEmpty(nodeType)
				&& !HandledVisualNodeTypes.Contains(nodeType)
				&& !StructuralIgnoredNodeTypes.Contains(nodeType))
			{
				IncrementDict(_unknownNodeTypes, nodeType);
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
			if (clone is GpuParticles2D)
			{
				ctx.HasGpuParticles = true;
			}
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
			if (nodeType == "GPUParticles2D" && processMat is ParticleProcessMaterial)
			{
				ctx.PpmDeduped++;
			}
			return null;
		}

		// Deduplicate ALL pipeline combinations across the warmup session while preserving 100% of
		// unique shader/material/blend/trail/SubViewport/copy/clip Metal PSO combinations.
		if (ctx.AllowSessionDedupe && !_sessionWarmedPipelineKeys.Add(dedupeKey))
		{
			_sessionPipelineDedupedCount++;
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
						Texture = ctx.FallbackTex,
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
						Texture = ctx.FallbackTex,
						Amount = 1,
						Emitting = true,
						OneShot = false,
					};
					ApplyCommonCanvasProps(cp, props, effectiveMat);
					return cp;
				}
				case "Sprite2D":
				case "AnimatedSprite2D":
				{
					var sp = new Sprite2D
					{
						Texture = ctx.FallbackTex,
					};
					ApplyCommonCanvasProps(sp, props, effectiveMat);
					return sp;
				}
				case "TextureRect":
				{
					var tr = new TextureRect
					{
						Texture = ctx.FallbackTex,
						Size = new Vector2(8f, 8f),
					};
					ApplyCommonCanvasProps(tr, props, effectiveMat);
					return tr;
				}
				case "NinePatchRect":
				{
					var np = new NinePatchRect
					{
						Texture = ctx.FallbackTex,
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
						Texture = HasNonNullTextureProp(props, "texture") ? ctx.FallbackTex : null,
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
						Texture = HasNonNullTextureProp(props, "texture") ? ctx.FallbackTex : null,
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
						Texture = ctx.FallbackTex,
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
					if (!string.IsNullOrEmpty(nodeType))
					{
						IncrementDict(_unknownWithMatNodeTypes, nodeType);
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

	private static bool HasNonNullTextureProp(Dictionary<string, Variant>? props, string key)
	{
		return props != null && props.TryGetValue(key, out Variant val) && val.Obj != null;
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
				ulong bits = 0UL;
				bits |= ((ulong)(int)ppm.EmissionShape & 0x7UL) << 0;
				bits |= ((ulong)(int)ppm.CollisionMode & 0x3UL) << 3;
				bits |= ((ulong)(int)ppm.SubEmitterMode & 0x7UL) << 5;
				if (ppm.CollisionUseScale) bits |= 1UL << 8;
				if (ppm.TurbulenceEnabled) bits |= 1UL << 9;
				if (ppm.AttractorInteractionEnabled) bits |= 1UL << 10;
				if (ppm.ParticleFlagAlignY) bits |= 1UL << 11;
				if (ppm.ParticleFlagRotateY) bits |= 1UL << 12;
				if (ppm.ParticleFlagDisableZ) bits |= 1UL << 13;
				if (ppm.ParticleFlagDampingAsFriction) bits |= 1UL << 14;
				if (ppm.ColorRamp != null) bits |= 1UL << 15;
				if (ppm.ColorInitialRamp != null) bits |= 1UL << 16;
				if (ppm.AlphaCurve != null) bits |= 1UL << 17;
				if (ppm.EmissionCurve != null) bits |= 1UL << 18;
				if (ppm.VelocityLimitCurve != null) bits |= 1UL << 19;
				if (ppm.EmissionPointTexture != null) bits |= 1UL << 20;
				if (ppm.EmissionNormalTexture != null) bits |= 1UL << 21;
				if (ppm.EmissionColorTexture != null) bits |= 1UL << 22;
				if (ppm.AngleCurve != null) bits |= 1UL << 23;
				if (ppm.AngularVelocityCurve != null) bits |= 1UL << 24;
				if (ppm.DirectionalVelocityCurve != null) bits |= 1UL << 25;
				if (ppm.OrbitVelocityCurve != null)
				{
					bits |= 1UL << 26;
					if (ppm.OrbitVelocityCurve is CurveXyzTexture) bits |= 1UL << 27;
				}
				if (ppm.RadialVelocityCurve != null) bits |= 1UL << 28;
				if (ppm.LinearAccelCurve != null) bits |= 1UL << 29;
				if (ppm.RadialAccelCurve != null) bits |= 1UL << 30;
				if (ppm.TangentialAccelCurve != null) bits |= 1UL << 31;
				if (ppm.DampingCurve != null) bits |= 1UL << 32;
				if (ppm.ScaleCurve != null) bits |= 1UL << 33;
				if (ppm.ScaleOverVelocityCurve != null) bits |= 1UL << 34;
				if (ppm.HueVariationCurve != null) bits |= 1UL << 35;
				if (ppm.AnimSpeedCurve != null) bits |= 1UL << 36;
				if (ppm.AnimOffsetCurve != null) bits |= 1UL << 37;
				if (ppm.TurbulenceInfluenceOverLife != null) bits |= 1UL << 38;
				return string.Format(CultureInfo.InvariantCulture, "ppm:{0:x16}", bits);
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

		// Priority 1 & 2: combat/card VFX and card scenes first so gameplay shaders finish earliest.
		foreach (string dir in SceneScanDirs)
		{
			CollectPaths(dir, ordered, seen, scenesOnly: true);
		}
		// Priority 3: standalone shaders and materials.
		foreach (string dir in MaterialScanDirs)
		{
			CollectPaths(dir, ordered, seen, scenesOnly: false);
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
			// Use CacheMode.Reuse so shared sub-scenes/materials aren't re-parsed hundreds of times;
			// Godot's ResourceCache holds weak references so unused scenes still release promptly.
			return ResourceLoader.Load<Resource>(path, null, ResourceLoader.CacheMode.Reuse);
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

			string topUnknown = FormatTopNodeTypes(_unknownNodeTypes, 12);
			string topUnknownWithMat = FormatTopNodeTypes(_unknownWithMatNodeTypes, 8);

			string diagPath = Path.Combine(OS.GetUserDataDir(), "port_diag.txt");
			string content = string.Format(
				CultureInfo.InvariantCulture,
				"utc={0:O}\nwarmup_version={1}\nwarmed_total={2}/{3}\nwarmed_all_unique={4}\nsession_warmed={5}\ntransition_warmed={6}\nelapsed_ms={7}\ncomplete={8}\nscenes_rendered={9}\nscenes_skipped_null={10}\nppm_deduped={11}\nsession_pipeline_deduped={12}\nthreaded_loads={13}\nturbo_mode={14}\nerror_count={15}\nscenes_truncated_cap={16}\ntop_unknown_node_types={17}\ntop_unknown_with_mat={18}\nsafe_area={19}\n",
				DateTime.UtcNow,
				WarmupVersion,
				warmedTotal,
				totalDiscovered,
				_warmedPaths.Count,
				sessionWarmed,
				_totalTransitionWarmed,
				elapsedMs,
				complete,
				_scenesRenderedCount,
				_scenesSkippedNullCount,
				_ppmDedupedCount,
				_sessionPipelineDedupedCount,
				_threadedLoadCount,
				_turboMode,
				_errorCount,
				_scenesTruncatedCount,
				topUnknown,
				topUnknownWithMat,
				safeSummary
			);
			File.WriteAllText(diagPath, content);
		}
		catch { }
	}

	private static async Task RunOneTimeCloneAuditAsync(SceneTree tree, List<string> allTargets)
	{
		try
		{
			EnsureFallbackResources();
			_scenesRenderedCount = 1; // CanvasMatrixKey
			_scenesSkippedNullCount = 0;
			_ppmDedupedCount = 0;
			_scenesTruncatedCount = 0;
			_unknownNodeTypes.Clear();
			_unknownWithMatNodeTypes.Clear();

			for (int i = 0; i < allTargets.Count; i++)
			{
				if (ShouldStopBackground())
				{
					return;
				}
				string target = allTargets[i];
				try
				{
					Resource? res = LoadForBackground(target);
					Node2D? itemNode = res != null ? BuildWarmupContainerForResource(res, target) : null;
					if (itemNode != null)
					{
						_scenesRenderedCount++;
						itemNode.Free();
					}
					else
					{
						_scenesSkippedNullCount++;
					}
				}
				catch
				{
					_scenesSkippedNullCount++;
				}

				if ((i & 3) == 3)
				{
					await YieldFrames(tree, 1);
				}
			}

			_statsPopulated = true;
			SaveStats();
			Log.Info($"[PortShaderWarmup] One-time clone audit complete: rendered={_scenesRenderedCount}, skipped_null={_scenesSkippedNullCount}, ppm_deduped={_ppmDedupedCount}, truncated={_scenesTruncatedCount}");
		}
		catch (Exception ex)
		{
			Log.Warn($"[PortShaderWarmup] One-time clone audit error: {ex.Message}");
		}
	}

	private static void EnsureStatsLoaded()
	{
		if (_statsLoaded)
		{
			return;
		}
		_statsLoaded = true;
		try
		{
			string path = Path.Combine(OS.GetUserDataDir(), StatsFileName);
			if (!File.Exists(path))
			{
				return;
			}
			foreach (string raw in File.ReadAllLines(path))
			{
				string line = raw.Trim();
				if (string.IsNullOrEmpty(line))
				{
					continue;
				}
				int eq = line.IndexOf('=');
				if (eq <= 0)
				{
					continue;
				}
				string key = line[..eq];
				string val = line[(eq + 1)..];
				switch (key)
				{
					case "scenes_rendered":
						if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)) _scenesRenderedCount = r;
						break;
					case "scenes_skipped_null":
						if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)) _scenesSkippedNullCount = s;
						break;
					case "ppm_deduped":
						if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p)) _ppmDedupedCount = p;
						break;
					case "scenes_truncated_cap":
						if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int t)) _scenesTruncatedCount = t;
						break;
					case "unknown":
						ParseCountMap(val, _unknownNodeTypes);
						break;
					case "unknown_with_mat":
						ParseCountMap(val, _unknownWithMatNodeTypes);
						break;
				}
			}
			_statsPopulated = (_scenesRenderedCount + _scenesSkippedNullCount) > 0;
		}
		catch { }
	}

	private static void SaveStats()
	{
		if (!_statsPopulated)
		{
			return;
		}
		try
		{
			string path = Path.Combine(OS.GetUserDataDir(), StatsFileName);
			string tmp = path + ".tmp";
			string content = string.Format(
				CultureInfo.InvariantCulture,
				"scenes_rendered={0}\nscenes_skipped_null={1}\nppm_deduped={2}\nscenes_truncated_cap={3}\nunknown={4}\nunknown_with_mat={5}\n",
				_scenesRenderedCount,
				_scenesSkippedNullCount,
				_ppmDedupedCount,
				_scenesTruncatedCount,
				FormatTopNodeTypes(_unknownNodeTypes, 40),
				FormatTopNodeTypes(_unknownWithMatNodeTypes, 24)
			);
			File.WriteAllText(tmp, content);
			File.Move(tmp, path, overwrite: true);
		}
		catch { }
	}

	private static void IncrementDict(Dictionary<string, int> map, string key)
	{
		map.TryGetValue(key, out int count);
		map[key] = count + 1;
	}

	private static string FormatTopNodeTypes(Dictionary<string, int> map, int maxItems)
	{
		if (map.Count == 0)
		{
			return "(none)";
		}
		var top = map
			.OrderByDescending(static kv => kv.Value)
			.ThenBy(static kv => kv.Key, StringComparer.Ordinal)
			.Take(maxItems)
			.Select(static kv => string.Format(CultureInfo.InvariantCulture, "{0}:{1}", kv.Key, kv.Value));
		return string.Join(", ", top);
	}

	private static void ParseCountMap(string raw, Dictionary<string, int> target)
	{
		if (string.IsNullOrEmpty(raw) || raw == "(none)")
		{
			return;
		}
		foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			int colon = part.LastIndexOf(':');
			if (colon <= 0)
			{
				continue;
			}
			string k = part[..colon].Trim();
			if (!string.IsNullOrEmpty(k) && int.TryParse(part[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int c))
			{
				target[k] = c;
			}
		}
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
