using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.MapDrawing;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Settings;
using MegaCrit.Sts2.Core.Unlocks;

namespace MegaCrit.Sts2.Core.Helpers;

/// <summary>
/// Port of BetterSpire2 gameplay QoL features:
/// - Auto-Confirm Discard/Retain
/// - Instant Fast Mode (combat only, singleplayer)
/// - Quick Restart Run & Reset Round (singleplayer, zero reflection)
/// </summary>
internal static class Bs2GameplayQoL
{
	private static ulong _handBlockUntilMs;
	private static bool _combatSpeedActive;
	private static FastModeType _preCombatSpeed;
	private static bool _restartPending;

	// ── Auto-Confirm ────────────────────────────────────────────────────────
	public static void OnSelectCardsOpened()
	{
		if (Bs2Settings.AutoConfirmSingleCard)
		{
			_handBlockUntilMs = Time.GetTicksMsec() + 200UL;
		}
	}

	public static bool ShouldBlockBleedSelect()
	{
		return Bs2Settings.AutoConfirmSingleCard && Time.GetTicksMsec() < _handBlockUntilMs;
	}

	public static void TryAutoConfirmSimpleSelect(CardSelectorPrefs prefs, List<CardModel>? selectedCards, Action confirmAction)
	{
		try
		{
			if (!Bs2Settings.AutoConfirmSingleCard || selectedCards == null)
			{
				return;
			}
			if (prefs.MaxSelect >= 1 && selectedCards.Count == prefs.MaxSelect)
			{
				confirmAction();
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "GameplayQoL.TryAutoConfirmSimpleSelect", ex);
		}
	}

	// ── Instant Fast Mode ───────────────────────────────────────────────────
	public static void OnCombatStart()
	{
		try
		{
			if (!Bs2Settings.InstantFastMode || _combatSpeedActive || CombatManager.Instance?.IsInProgress != true)
			{
				return;
			}
			if (IsInMultiplayer())
			{
				return;
			}
			PrefsSave? prefs = SaveManager.Instance?.PrefsSave;
			if (prefs != null && prefs.FastMode != FastModeType.Instant)
			{
				_preCombatSpeed = prefs.FastMode;
				prefs.FastMode = FastModeType.Instant;
				_combatSpeedActive = true;
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "GameplayQoL.OnCombatStart", ex);
		}
	}

	public static void OnCombatEnd()
	{
		try
		{
			if (_combatSpeedActive)
			{
				PrefsSave? prefs = SaveManager.Instance?.PrefsSave;
				if (prefs != null)
				{
					prefs.FastMode = _preCombatSpeed;
				}
				_combatSpeedActive = false;
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "GameplayQoL.OnCombatEnd", ex);
		}
	}

	// ── Restart Run & Reset Round ───────────────────────────────────────────
	public static bool CanRestartOrReset()
	{
		if (_restartPending || IsInMultiplayer())
		{
			return false;
		}
		RunManager? rm = RunManager.Instance;
		if (rm == null || !rm.IsInProgress || rm.IsGameOver)
		{
			return false;
		}
		NGame? game = NGame.Instance;
		if (game == null || game.Transition?.InTransition == true)
		{
			return false;
		}
		return rm.DebugOnlyGetState() != null;
	}

	private static bool IsInMultiplayer()
	{
		try
		{
			INetGameService? net = RunManager.Instance?.NetService;
			return net != null && net.Type != NetGameType.Singleplayer && net.Type != NetGameType.Replay;
		}
		catch
		{
			return false;
		}
	}

	public static void RestartRun()
	{
		if (!CanRestartOrReset())
		{
			return;
		}
		RunState? state = RunManager.Instance?.DebugOnlyGetState();
		if (state == null || state.Players.Count == 0)
		{
			return;
		}
		CharacterModel character = state.Players[0].Character;
		List<ModifierModel> modifiers = state.Modifiers.ToList();
		int ascension = state.AscensionLevel;
		GameMode gameMode = state.GameMode;

		_restartPending = true;
		Bs2DamageTracker.Hide();
		OnCombatEnd();
		TaskHelper.RunSafely(RestartRunAsync(character, modifiers, ascension, gameMode));
	}

	private static async Task RestartRunAsync(CharacterModel character, List<ModifierModel> modifiers, int ascension, GameMode gameMode)
	{
		try
		{
			NGame? game = NGame.Instance;
			RunManager? rm = RunManager.Instance;
			if (game == null || rm == null)
			{
				return;
			}
			rm.ActionQueueSet.Reset();
			NRunMusicController.Instance?.StopMusic();
			await game.Transition.FadeOut();
			rm.CleanUp();

			string newSeed = SeedHelper.GetRandomSeed();
			UnlockState unlockState = SaveManager.Instance.GenerateUnlockStateFromProgress();
			List<ActModel> freshActs = ActModel.GetRandomList(new MegaCrit.Sts2.Core.Random.Rng(StringHelper.GetDeterministicHashCode(newSeed)), unlockState, isMultiplayer: false)
				.Select(a => a.ToMutable())
				.ToList();
			game.ReactionContainer.InitializeNetworking(new NetSingleplayerGameService());
			await game.StartNewSingleplayerRun(character, shouldSave: true, freshActs, modifiers, newSeed, gameMode, ascension);
			await game.Transition.FadeIn();
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "GameplayQoL.RestartRunAsync", ex);
			try
			{
				if (NGame.Instance != null)
				{
					await NGame.Instance.Transition.FadeIn();
				}
			}
			catch
			{
			}
		}
		finally
		{
			_restartPending = false;
		}
	}

	public static void ResetRound()
	{
		if (!CanRestartOrReset())
		{
			return;
		}
		_restartPending = true;
		Bs2DamageTracker.Hide();
		OnCombatEnd();
		TaskHelper.RunSafely(ResetRoundAsync());
	}

	private static async Task ResetRoundAsync()
	{
		try
		{
			NGame? game = NGame.Instance;
			RunManager? rm = RunManager.Instance;
			if (game == null || rm == null)
			{
				return;
			}
			RunState? liveState = rm.DebugOnlyGetState();
			int liveActFloor = liveState?.ActFloor ?? 0;
			int liveTotalFloor = liveState?.TotalFloor ?? 0;

			ReadSaveResult<SerializableRun> saveResult = SaveManager.Instance.LoadRunSave();
			if (!saveResult.Success || saveResult.SaveData == null)
			{
				PortLog.Info("BS2", "GameplayQoL.ResetRound: no save data found");
				return;
			}
			SerializableRun save = saveResult.SaveData;
			SerializableRoom? preFinishedRoom = save.PreFinishedRoom;
			if (preFinishedRoom == null)
			{
				AbstractRoom? currentRoom = liveState?.CurrentRoom;
				if (currentRoom != null)
				{
					preFinishedRoom = currentRoom.ToSerializable();
				}
			}

			SerializableMapDrawings? savedDrawings = NRun.Instance?.GlobalUi?.MapScreen?.Drawings?.GetSerializableMapDrawings();
			var savedEnemyPositions = new List<Vector2>();
			if (NCombatRoom.Instance != null)
			{
				foreach (NCreature node in NCombatRoom.Instance.CreatureNodes)
				{
					if (node.Entity.Side == CombatSide.Enemy)
					{
						savedEnemyPositions.Add(node.Position);
					}
				}
			}

			rm.ActionQueueSet.Reset();
			NRunMusicController.Instance?.StopMusic();
			await game.Transition.FadeOut();
			rm.CleanUp();

			RunState runState = RunState.FromSerializable(save);
			await rm.SetUpSavedSingleplayer(runState, save);
			game.ReactionContainer.InitializeNetworking(new NetSingleplayerGameService());
			await PreloadManager.LoadRunAssets(runState.Players.Select(p => p.Character));
			await PreloadManager.LoadActAssets(runState.Act);
			rm.Launch();
			game.RootSceneContainer.SetCurrentScene(NRun.Create(runState));
			await rm.GenerateMap();

			AbstractRoom? deserializedRoom = null;
			if (preFinishedRoom != null)
			{
				try
				{
					deserializedRoom = AbstractRoom.FromSerializable(preFinishedRoom, runState);
				}
				catch (Exception ex)
				{
					PortLog.Info("BS2", "GameplayQoL.ResetRound: room deserialization failed: " + ex.Message);
				}
			}
			if (deserializedRoom is EventRoom { CanonicalEvent: not null } eventRoom)
			{
				runState.AddVisitedEvent(eventRoom.CanonicalEvent);
			}
			if (deserializedRoom != null && runState.TotalFloor < liveTotalFloor)
			{
				MapPointType pt = runState.CurrentMapPoint?.PointType ?? MapPointType.Unknown;
				runState.AppendToMapPointHistory(pt, deserializedRoom.RoomType, deserializedRoom.ModelId);
			}
			runState.ActFloor = liveActFloor;
			try
			{
				await rm.LoadIntoLatestMapCoord(deserializedRoom);
			}
			catch
			{
				await rm.LoadIntoLatestMapCoord(null);
			}

			if (savedEnemyPositions.Count > 0 && NCombatRoom.Instance != null)
			{
				var enemies = NCombatRoom.Instance.CreatureNodes.Where(n => n.Entity.Side == CombatSide.Enemy).ToList();
				if (enemies.Count == savedEnemyPositions.Count)
				{
					for (int i = 0; i < enemies.Count; i++)
					{
						enemies[i].Position = savedEnemyPositions[i];
					}
				}
			}
			if (savedDrawings != null)
			{
				NRun.Instance?.GlobalUi?.MapScreen?.Drawings?.LoadDrawings(savedDrawings);
			}
			await game.Transition.FadeIn();
			if (runState.VisitedMapCoords.Count > 0)
			{
				MapCoord lastCoord = runState.VisitedMapCoords[runState.VisitedMapCoords.Count - 1];
				await game.ToSignal(game.GetTree(), SceneTree.SignalName.ProcessFrame);
				NMapScreen.Instance?.InitMarker(lastCoord);
			}
		}
		catch (Exception ex)
		{
			PortLog.Error("BS2", "GameplayQoL.ResetRoundAsync", ex);
			try
			{
				if (NGame.Instance != null)
				{
					await NGame.Instance.Transition.FadeIn();
				}
			}
			catch
			{
			}
		}
		finally
		{
			_restartPending = false;
		}
	}
}
