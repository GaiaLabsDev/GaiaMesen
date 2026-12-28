using Avalonia.Threading;
using Mesen.Config;
using Mesen.Debugger.Utilities;
using Mesen.Interop;
using Mesen.Mcp;
using Mesen.Utilities;
using Mesen.Windows;
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Mesen.Mapping
{
	/// <summary>
	/// Playthrough mapping in the desktop app: when a game that gaia-games knows is loaded, a MappingRecorder runs in the
	/// background; when the game is unloaded its bundle is saved and queued for the ingest service. On by default; the
	/// player is told once and can turn it off (Options > Preferences). Nothing is recorded for games gaia-games does not
	/// know, for patched ROMs (their hash differs) or while netplay or a movie is playing.
	/// </summary>
	public static class MappingService
	{
		/// <summary>Sessions shorter than this many frames (about 30 seconds) are not kept.</summary>
		public const int MinFrames = 1800;

		private static readonly object SessionLock = new object();
		private static MappingRecorder? _recorder;
		private static string? _gaiaRoot;
		private static bool _cheatsActive;
		private static bool _refreshing;

		public static bool IsRecording => _recorder?.IsRunning == true;

		/// <summary>True while debug windows are open (the player may edit memory): such segments are marked.</summary>
		public static bool DebugWindowsOpen() => DebugWindowManager.HasOpenedDebugWindows();

		/// <summary>The debugger must stay on while a session records (it keeps the code/data log).</summary>
		public static bool KeepsDebuggerAlive => IsRecording;

		public static void ProcessNotification(NotificationEventArgs e)
		{
			try {
				switch(e.NotificationType) {
					case ConsoleNotificationType.GameLoaded: {
						GameLoadedEventParams evt = Marshal.PtrToStructure<GameLoadedEventParams>(e.Parameter);
						if(evt.IsPowerCycle && IsRecording) {
							_recorder?.OnReset();
						} else {
							StopSession("gameChanged");
							StartSession();
						}
						break;
					}

					case ConsoleNotificationType.PpuFrameDone:
						MappingRecorder? recorder = _recorder;
						if(recorder != null && recorder.IsRunning) {
							if(!ConfigManager.Config.Preferences.PlaythroughMapping) {
								StopSession("turnedOff", keep: false);
							} else {
								recorder.OnFrame();
							}
						}
						break;

					case ConsoleNotificationType.StateLoaded:
						_recorder?.OnStateLoaded();
						break;

					case ConsoleNotificationType.GameReset:
						_recorder?.OnReset();
						break;

					case ConsoleNotificationType.CheatsChanged:
						UpdateCheats();
						break;

					case ConsoleNotificationType.BeforeGameUnload:
					case ConsoleNotificationType.BeforeEmulationStop:
						StopSession("unload");
						break;
				}
			} catch(Exception ex) {
				//Mapping must never get in the way of playing
				Debug.WriteLine("Playthrough mapping: " + ex);
				lock(SessionLock) {
					_recorder = null;
				}
			}
		}

		private static void UpdateCheats()
		{
			try {
				_cheatsActive = !ConfigManager.Config.Cheats.DisableAllCheats && CheatCodes.LoadCheatCodes().Cheats.Any(c => c.Enabled);
			} catch(Exception) {
				_cheatsActive = false;
			}
		}

		private static void StartSession()
		{
			if(!ConfigManager.Config.Preferences.PlaythroughMapping) {
				return;
			}
			RomInfo romInfo = EmuApi.GetRomInfo();
			if(romInfo.ConsoleType != ConsoleType.Snes || !romInfo.CpuTypes.Contains(CpuType.Snes)) {
				return;
			}
			if(NetplayApi.IsConnected() || NetplayApi.IsServerRunning() || RecordApi.MoviePlaying()) {
				return;
			}

			string? fileSha1 = McpRomIdentity.TryCompute(romInfo.RomPath, true)?.FileSha1;
			MappingRomInfo? rom = MappingRomInfo.FromLoadedRom(fileSha1);
			if(rom == null) {
				return;
			}

			var found = MappingStorage.FindPack(rom);
			if(found == null) {
				//Not a game we know (yet): fetch the pack index for next time
				RefreshPacksInBackground(rom);
				return;
			}
			UpdateCheats();
			MappingRecorder recorder = new MappingRecorder(found.Value.Pack, found.Value.Rom, "desktop") {
				CheatsActive = () => _cheatsActive,
				ExternalWritesPossible = DebugWindowsOpen
			};
			recorder.Start();
			lock(SessionLock) {
				_recorder = recorder;
				_gaiaRoot = found.Value.GaiaRoot;
			}
			if(found.Value.Pack.Source == "download") {
				RefreshPacksInBackground(null);
			}
			ShowNoticeOnce();
		}

		private static void RefreshPacksInBackground(MappingRomInfo? waitingRom)
		{
			if(!ConfigManager.Config.Preferences.PlaythroughMappingDownloadPacks || _refreshing) {
				return;
			}
			_refreshing = true;
			Task.Run(async () => {
				try {
					await MappingStorage.RefreshPacks().ConfigureAwait(false);
					if(waitingRom != null && _recorder == null && MappingStorage.FindPack(waitingRom) != null) {
						//The game is known now: start mapping from here (the first seconds are not in this session)
						MappingRomInfo? current = MappingRomInfo.FromLoadedRom(waitingRom.FileSha1);
						if(current?.Sha1 == waitingRom.Sha1) {
							StartSession();
						}
					}
				} catch(Exception) {
				} finally {
					_refreshing = false;
				}
			});
		}

		/// <summary>Ends the session, saves its bundle and queues it for upload (unless keep is false or it is too short).</summary>
		public static void StopSession(string reason, bool keep = true)
		{
			MappingRecorder? recorder;
			string? gaiaRoot;
			lock(SessionLock) {
				recorder = _recorder;
				gaiaRoot = _gaiaRoot;
				_recorder = null;
			}
			if(recorder == null || !recorder.IsRunning) {
				return;
			}
			MappingBundle bundle = recorder.Stop(reason);
			if(!keep || recorder.Frames < MinFrames) {
				return;
			}
			bool upload = ConfigManager.Config.Preferences.PlaythroughMappingUpload;
			Task.Run(async () => {
				try {
					string path = MappingStorage.SaveBundle(bundle, gaiaRoot);
					if(upload) {
						MappingStorage.QueueUpload(path);
						await MappingStorage.UploadOutbox().ConfigureAwait(false);
					}
				} catch(Exception ex) {
					Debug.WriteLine("Playthrough mapping: could not save the bundle: " + ex.Message);
				}
			});
		}

		private static void ShowNoticeOnce()
		{
			if(ConfigManager.Config.Preferences.PlaythroughMappingNoticeShown) {
				return;
			}
			Dispatcher.UIThread.Post(async () => {
				if(ConfigManager.Config.Preferences.PlaythroughMappingNoticeShown) {
					return;
				}
				ConfigManager.Config.Preferences.PlaythroughMappingNoticeShown = true;
				ConfigManager.Config.Save();
				DialogResult result = await MesenMsgBox.Show(ApplicationHelper.GetMainWindow(), "PlaythroughMappingNotice", MessageBoxButtons.YesNo, MessageBoxIcon.Info, MappingEndpoints.InfoUrl);
				if(result == DialogResult.No) {
					ConfigManager.Config.Preferences.PlaythroughMapping = false;
					ConfigManager.Config.Save();
				}
			});
		}

		/// <summary>Sends bundles left in the outbox (from a session that ended offline). Called once at startup.</summary>
		public static void UploadPending()
		{
			if(ConfigManager.Config.Preferences.PlaythroughMapping && ConfigManager.Config.Preferences.PlaythroughMappingUpload) {
				Task.Run(() => MappingStorage.UploadOutbox());
			}
		}
	}
}
