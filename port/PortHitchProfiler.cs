using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Ultra-lightweight iOS hitch profiler that diagnoses first-card-play hitches directly on device.
/// Logs frames with frame_ms >= 45ms to Documents/hitch_log.txt (capped/rotated around ~200 KB),
/// separating CPU/asset/audio/GC time from RenderingServer draw/PSO time and tracking shader_cache
/// and vulkan pipeline cache disk growth.
/// Static class only (no GodotObject/Node subclasses; DisableImplicitGodotGeneratorReferences=true).
/// </summary>
public static class PortHitchProfiler
{
	private const double HitchThresholdMs = 45.0;
	private const double SlowAudioThresholdMs = 5.0;
	private const int MaxNodesPerFrame = 64;
	private const int MaxMissesPerFrame = 32;
	private const int MaxAudioPerFrame = 32;
	private const long MaxLogBytes = 200 * 1024;
	private const int KeepTailBytes = 140 * 1024;
	private const string LogFileName = "hitch_log.txt";
	private const string OptInMarkerPath = "user://enable_hitch_log.txt";

	private static readonly double TickToMs = 1000.0 / Stopwatch.Frequency;

	private sealed class FrameBucket
	{
		public readonly List<string> Nodes = new(16);
		public readonly List<string> AssetMisses = new(8);
		public readonly List<string> SlowAudio = new(4);
		public int DroppedNodes;
		public double AssetMissTotalMs;
		public double SlowAudioTotalMs;

		public void Clear()
		{
			Nodes.Clear();
			AssetMisses.Clear();
			SlowAudio.Clear();
			DroppedNodes = 0;
			AssetMissTotalMs = 0.0;
			SlowAudioTotalMs = 0.0;
		}
	}

	private readonly struct CacheSnapshot
	{
		public readonly int ShaderFiles;
		public readonly long ShaderBytes;
		public readonly int VulkanFiles;
		public readonly long VulkanBytes;

		public CacheSnapshot(int shaderFiles, long shaderBytes, int vulkanFiles, long vulkanBytes)
		{
			ShaderFiles = shaderFiles;
			ShaderBytes = shaderBytes;
			VulkanFiles = vulkanFiles;
			VulkanBytes = vulkanBytes;
		}
	}

	private static bool _attached;
	private static long _frameIndex;
	private static double _frameStartMs;
	private static double _lastPostDrawMs;
	private static double _lastDrawDurationMs;
	private static bool _hasPostDrawForCurrentFrame;

	private static int _lastGc0;
	private static int _lastGc1;
	private static int _lastGc2;

	private static FrameBucket _prevBucket = new();
	private static FrameBucket _currBucket = new();

	private static string _lastCardId = "(none)";
	private static double _lastCardMs = -1.0;

	private static CacheSnapshot _lastCacheSnap;
	private static CacheSnapshot _combatEntryCacheSnap;
	private static bool _hasCombatEntrySnap;
	private static int _combatCount;

	private static string? _logPath;

	public static void Attach(SceneTree tree)
	{
		if (_attached || tree == null || !PortPlatform.IsIos || !Godot.FileAccess.FileExists(OptInMarkerPath))
		{
			return;
		}
		_attached = true;

		double nowMs = NowMs();
		_frameStartMs = nowMs;
		_lastPostDrawMs = nowMs;
		_lastDrawDurationMs = 0.0;
		_hasPostDrawForCurrentFrame = false;

		_lastGc0 = GC.CollectionCount(0);
		_lastGc1 = GC.CollectionCount(1);
		_lastGc2 = GC.CollectionCount(2);

		_logPath = Path.Combine(OS.GetUserDataDir(), LogFileName);
		_lastCacheSnap = CaptureCacheSnapshot();

		tree.ProcessFrame += OnProcessFrame;
		tree.NodeAdded += OnNodeAdded;
		RenderingServer.Singleton.Connect(RenderingServer.SignalName.FramePostDraw, Callable.From(OnFramePostDraw));

		AppendLog(string.Format(
			CultureInfo.InvariantCulture,
			"\n=== SESSION START utc={0:O} shader_cache={1}f/{2}B vulkan_cache={3}f/{4}B ===\n",
			DateTime.UtcNow,
			_lastCacheSnap.ShaderFiles, _lastCacheSnap.ShaderBytes,
			_lastCacheSnap.VulkanFiles, _lastCacheSnap.VulkanBytes
		));
	}

	public static void OnCombatEntered()
	{
		if (!_attached)
		{
			return;
		}
		_combatCount++;
		_combatEntryCacheSnap = CaptureCacheSnapshot();
		_lastCacheSnap = _combatEntryCacheSnap;
		_hasCombatEntrySnap = true;
		AppendLog(string.Format(
			CultureInfo.InvariantCulture,
			"--- COMBAT #{0} START utc={1:O} shader_cache={2}f/{3}B vulkan_cache={4}f/{5}B ---\n",
			_combatCount,
			DateTime.UtcNow,
			_combatEntryCacheSnap.ShaderFiles, _combatEntryCacheSnap.ShaderBytes,
			_combatEntryCacheSnap.VulkanFiles, _combatEntryCacheSnap.VulkanBytes
		));
	}

	public static void RecordCardPlay(string? cardId)
	{
		if (!_attached || string.IsNullOrEmpty(cardId))
		{
			return;
		}
		_lastCardId = cardId;
		_lastCardMs = NowMs();
	}

	public static void RecordAssetCacheMiss(string? path, double elapsedMs)
	{
		if (!_attached || string.IsNullOrEmpty(path))
		{
			return;
		}
		_currBucket.AssetMissTotalMs += elapsedMs;
		if (_currBucket.AssetMisses.Count < MaxMissesPerFrame)
		{
			_currBucket.AssetMisses.Add(string.Format(
				CultureInfo.InvariantCulture,
				"{0} ({1:F1}ms)",
				path, elapsedMs
			));
		}
	}

	public static void RecordAudioCall(string method, string? path, double elapsedMs)
	{
		if (!_attached || elapsedMs < SlowAudioThresholdMs)
		{
			return;
		}
		_currBucket.SlowAudioTotalMs += elapsedMs;
		if (_currBucket.SlowAudio.Count < MaxAudioPerFrame)
		{
			_currBucket.SlowAudio.Add(string.Format(
				CultureInfo.InvariantCulture,
				"{0} {1} ({2:F1}ms)",
				method, path ?? "(null)", elapsedMs
			));
		}
	}

	public static long StartTimer()
	{
		return _attached ? Stopwatch.GetTimestamp() : 0L;
	}

	public static double ElapsedMs(long startTimestamp)
	{
		if (startTimestamp == 0L)
		{
			return 0.0;
		}
		return (Stopwatch.GetTimestamp() - startTimestamp) * TickToMs;
	}

	private static void OnFramePostDraw()
	{
		double nowMs = NowMs();
		_lastPostDrawMs = nowMs;
		_lastDrawDurationMs = Math.Max(0.0, nowMs - _frameStartMs);
		_hasPostDrawForCurrentFrame = true;
	}

	private static void OnProcessFrame()
	{
		double nowMs = NowMs();
		double frameMs = nowMs - _frameStartMs;
		double drawMs = _hasPostDrawForCurrentFrame ? _lastDrawDurationMs : -1.0;
		double postToNextMs = _hasPostDrawForCurrentFrame ? Math.Max(0.0, nowMs - _lastPostDrawMs) : -1.0;

		int gc0 = GC.CollectionCount(0);
		int gc1 = GC.CollectionCount(1);
		int gc2 = GC.CollectionCount(2);
		int dGc0 = gc0 - _lastGc0;
		int dGc1 = gc1 - _lastGc1;
		int dGc2 = gc2 - _lastGc2;
		_lastGc0 = gc0;
		_lastGc1 = gc1;
		_lastGc2 = gc2;

		_frameIndex++;

		if (_frameIndex > 5 && frameMs >= HitchThresholdMs && !PortShaderWarmup.IsWarmingUp)
		{
			LogHitch(nowMs, frameMs, drawMs, postToNextMs, dGc0, dGc1, dGc2);
		}

		// Swap ring buffer without allocating new Lists.
		FrameBucket oldPrev = _prevBucket;
		_prevBucket = _currBucket;
		oldPrev.Clear();
		_currBucket = oldPrev;

		_frameStartMs = nowMs;
		_hasPostDrawForCurrentFrame = false;
	}

	private static void OnNodeAdded(Node node)
	{
		if (!_attached || node == null || PortShaderWarmup.IsWarmingUp)
		{
			return;
		}
		if (_currBucket.Nodes.Count >= MaxNodesPerFrame)
		{
			_currBucket.DroppedNodes++;
			return;
		}

		try
		{
			string cls = node.GetClass();
			string csType = node.GetType().Name;
			string scene = node.SceneFilePath ?? string.Empty;

			var flags = new List<string>(4);
			if (cls == "SpineSprite" || csType.Contains("Spine", StringComparison.Ordinal))
			{
				flags.Add("SpineSprite");
			}
			else if (cls == "GPUParticles2D" || node is GpuParticles2D)
			{
				flags.Add("GpuParticles2D");
				if (node is GpuParticles2D gpFlag && gpFlag.TrailEnabled)
				{
					flags.Add("Trail");
				}
			}
			else if (cls == "CPUParticles2D" || node is CpuParticles2D)
			{
				flags.Add("CpuParticles2D");
			}
			else if (cls == "SubViewport" || node is SubViewport)
			{
				flags.Add("SubViewport");
			}
			else if (cls == "BackBufferCopy" || node is BackBufferCopy)
			{
				flags.Add("BackBufferCopy");
			}
			else if (cls == "PointLight2D" || cls == "DirectionalLight2D")
			{
				flags.Add(cls);
			}
			else if (cls == "AnimatedSprite2D")
			{
				flags.Add("AnimatedSprite2D");
			}
			else if (cls == "CanvasGroup" || node is CanvasGroup)
			{
				flags.Add("CanvasGroup");
			}
			else if (cls == "SubViewportContainer" || node is SubViewportContainer)
			{
				flags.Add("SubViewportContainer");
			}
			else if (cls == "WorldEnvironment" || node is WorldEnvironment)
			{
				flags.Add("WorldEnvironment");
			}

			string matDesc = DescribeMaterials(node);

			var sb = new StringBuilder(128);
			sb.Append(cls);
			if (!string.Equals(cls, csType, StringComparison.Ordinal))
			{
				sb.Append('/').Append(csType);
			}
			if (!string.IsNullOrEmpty(scene))
			{
				sb.Append(" scene=").Append(scene);
			}
			if (!string.IsNullOrEmpty(matDesc))
			{
				sb.Append(' ').Append(matDesc);
			}
			if (flags.Count > 0)
			{
				sb.Append(" [").Append(string.Join(',', flags)).Append(']');
			}

			_currBucket.Nodes.Add(sb.ToString());
		}
		catch { }
	}

	private static string DescribeMaterials(Node node)
	{
		var sb = new StringBuilder(64);
		if (node is CanvasItem ci && ci.Material != null)
		{
			AppendMaterial(sb, "mat=", ci.Material);
		}
		if (node is GpuParticles2D gp && gp.ProcessMaterial != null)
		{
			if (sb.Length > 0)
			{
				sb.Append(' ');
			}
			AppendMaterial(sb, "proc=", gp.ProcessMaterial);
		}
		return sb.ToString();
	}

	private static void AppendMaterial(StringBuilder sb, string prefix, Material mat)
	{
		sb.Append(prefix).Append(mat.GetClass());
		if (!string.IsNullOrEmpty(mat.ResourcePath))
		{
			sb.Append('(').Append(mat.ResourcePath).Append(')');
		}
		if (mat is ShaderMaterial sm && sm.Shader != null)
		{
			string sp = sm.Shader.ResourcePath;
			if (!string.IsNullOrEmpty(sp))
			{
				sb.Append(" sh=").Append(sp);
			}
			else
			{
				int codeLen = sm.Shader.Code?.Length ?? 0;
				sb.Append(" sh=inline:").Append(codeLen);
			}
		}
		else if (mat is CanvasItemMaterial cm)
		{
			sb.Append("[b=").Append((int)cm.BlendMode).Append(",l=").Append((int)cm.LightMode).Append(']');
		}
		else if (mat is ParticleProcessMaterial ppm)
		{
			sb.Append("[sh=").Append((int)ppm.EmissionShape)
				.Append(",c=").Append((int)ppm.CollisionMode)
				.Append(",t=").Append(ppm.TurbulenceEnabled ? 1 : 0)
				.Append(",se=").Append((int)ppm.SubEmitterMode)
				.Append(",cr=").Append(ppm.ColorRamp != null ? 1 : 0)
				.Append(",ac=").Append(ppm.AlphaCurve != null ? 1 : 0)
				.Append(",sc=").Append(ppm.ScaleCurve != null ? 1 : 0)
				.Append(']');
		}
	}

	private static void LogHitch(
		double nowMs,
		double frameMs,
		double drawMs,
		double postToNextMs,
		int dGc0,
		int dGc1,
		int dGc2)
	{
		CacheSnapshot snap = CaptureCacheSnapshot();
		int dShaderFiles = snap.ShaderFiles - _lastCacheSnap.ShaderFiles;
		long dShaderBytes = snap.ShaderBytes - _lastCacheSnap.ShaderBytes;
		int dVkFiles = snap.VulkanFiles - _lastCacheSnap.VulkanFiles;
		long dVkBytes = snap.VulkanBytes - _lastCacheSnap.VulkanBytes;
		_lastCacheSnap = snap;

		double cardAgeMs = _lastCardMs >= 0.0 ? Math.Max(0.0, nowMs - _lastCardMs) : -1.0;

		var sb = new StringBuilder(1024);
		sb.AppendFormat(
			CultureInfo.InvariantCulture,
			"[HITCH] utc={0:HH:mm:ss.fff} f={1} frame_ms={2:F1} draw_ms={3:F1} post_gap_ms={4:F1} gc=+{5}/+{6}/+{7} card={8}(age={9:F0}ms)\n",
			DateTime.UtcNow,
			_frameIndex,
			frameMs,
			drawMs,
			postToNextMs,
			dGc0, dGc1, dGc2,
			_lastCardId,
			cardAgeMs
		);

		sb.AppendFormat(
			CultureInfo.InvariantCulture,
			"  cache: shader={0}f({1:+#;-#;0})/{2}B({3:+#;-#;0}) vulkan={4}f({5:+#;-#;0})/{6}B({7:+#;-#;0})",
			snap.ShaderFiles, dShaderFiles, snap.ShaderBytes, dShaderBytes,
			snap.VulkanFiles, dVkFiles, snap.VulkanBytes, dVkBytes
		);
		if (_hasCombatEntrySnap)
		{
			sb.AppendFormat(
				CultureInfo.InvariantCulture,
				" | since_combat: shader={0:+#;-#;0}f/{1:+#;-#;0}B vulkan={2:+#;-#;0}f/{3:+#;-#;0}B",
				snap.ShaderFiles - _combatEntryCacheSnap.ShaderFiles,
				snap.ShaderBytes - _combatEntryCacheSnap.ShaderBytes,
				snap.VulkanFiles - _combatEntryCacheSnap.VulkanFiles,
				snap.VulkanBytes - _combatEntryCacheSnap.VulkanBytes
			);
		}
		sb.Append('\n');

		AppendBucket(sb, "curr", _currBucket);
		AppendBucket(sb, "prev", _prevBucket);

		AppendLog(sb.ToString());
	}

	private static void AppendBucket(StringBuilder sb, string label, FrameBucket bucket)
	{
		if (bucket.AssetMisses.Count > 0)
		{
			sb.AppendFormat(
				CultureInfo.InvariantCulture,
				"  {0}_asset_miss (count={1}, total={2:F1}ms):\n",
				label, bucket.AssetMisses.Count, bucket.AssetMissTotalMs
			);
			for (int i = 0; i < bucket.AssetMisses.Count; i++)
			{
				sb.Append("    - ").Append(bucket.AssetMisses[i]).Append('\n');
			}
		}

		if (bucket.SlowAudio.Count > 0)
		{
			sb.AppendFormat(
				CultureInfo.InvariantCulture,
				"  {0}_slow_audio (count={1}, total={2:F1}ms):\n",
				label, bucket.SlowAudio.Count, bucket.SlowAudioTotalMs
			);
			for (int i = 0; i < bucket.SlowAudio.Count; i++)
			{
				sb.Append("    - ").Append(bucket.SlowAudio[i]).Append('\n');
			}
		}

		if (bucket.Nodes.Count > 0)
		{
			sb.AppendFormat(
				CultureInfo.InvariantCulture,
				"  {0}_nodes (count={1}{2}):\n",
				label,
				bucket.Nodes.Count,
				bucket.DroppedNodes > 0 ? $", +{bucket.DroppedNodes} dropped" : string.Empty
			);
			for (int i = 0; i < bucket.Nodes.Count; i++)
			{
				sb.Append("    + ").Append(bucket.Nodes[i]).Append('\n');
			}
		}
	}

	private static CacheSnapshot CaptureCacheSnapshot()
	{
		string userDir = OS.GetUserDataDir();
		(int sf, long sb) = MeasureDirectory(Path.Combine(userDir, "shader_cache"));
		(int vf, long vb) = MeasureDirectory(Path.Combine(userDir, "vulkan"));
		return new CacheSnapshot(sf, sb, vf, vb);
	}

	private static (int files, long bytes) MeasureDirectory(string dirPath)
	{
		try
		{
			if (!Directory.Exists(dirPath))
			{
				return (0, 0L);
			}
			int count = 0;
			long total = 0L;
			foreach (string file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
			{
				count++;
				try
				{
					total += new FileInfo(file).Length;
				}
				catch { }
			}
			return (count, total);
		}
		catch
		{
			return (0, 0L);
		}
	}

	private static void AppendLog(string text)
	{
		if (string.IsNullOrEmpty(_logPath))
		{
			return;
		}
		try
		{
			if (File.Exists(_logPath))
			{
				long len = new FileInfo(_logPath).Length;
				if (len + text.Length > MaxLogBytes)
				{
					RotateLog(_logPath);
				}
			}
			File.AppendAllText(_logPath, text);
		}
		catch (Exception ex)
		{
			Log.Warn($"[PortHitchProfiler] Failed writing {LogFileName}: {ex.Message}");
		}
	}

	private static void RotateLog(string path)
	{
		try
		{
			byte[] data = File.ReadAllBytes(path);
			if (data.Length <= KeepTailBytes)
			{
				return;
			}
			int start = data.Length - KeepTailBytes;
			// Advance to the next newline so we don't split a UTF-8 line in half.
			while (start < data.Length && data[start] != (byte)'\n')
			{
				start++;
			}
			if (start < data.Length)
			{
				start++;
			}
			string header = $"=== LOG ROTATED utc={DateTime.UtcNow:O} ===\n";
			byte[] headerBytes = Encoding.UTF8.GetBytes(header);
			int tailLen = Math.Max(0, data.Length - start);
			string tmp = path + ".tmp";
			using (var fs = new FileStream(tmp, FileMode.Create, System.IO.FileAccess.Write, FileShare.None))
			{
				fs.Write(headerBytes, 0, headerBytes.Length);
				if (tailLen > 0)
				{
					fs.Write(data, start, tailLen);
				}
			}
			File.Move(tmp, path, overwrite: true);
		}
		catch { }
	}

	private static double NowMs()
	{
		return Stopwatch.GetTimestamp() * TickToMs;
	}
}
