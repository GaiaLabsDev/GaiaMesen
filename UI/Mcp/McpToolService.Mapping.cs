using Mesen.Debugger;
using Mesen.Debugger.Labels;
using Mesen.Interop;
using Mesen.Mapping;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mesen.Mcp
{
	/// <summary>
	/// Playthrough mapping for agents: the same recorder as the desktop app (mapping_session), and the tools that read the
	/// bundles players and agents make (load_mapping_bundle, get_segment_facts, merge_mapping_bundles,
	/// get_naming_candidates). Everything here reports evidence and candidates; nothing writes the game database.
	/// </summary>
	internal sealed partial class McpToolService
	{
		private MappingRecorder? _mappingRecorder;
		private string? _mappingGaiaRoot;
		private readonly Dictionary<string, MappingBundle> _mappingBundles = new Dictionary<string, MappingBundle>(StringComparer.OrdinalIgnoreCase);

		private void AddMappingTools(Dictionary<string, McpToolDefinition> tools)
		{
			AddTool(tools, "mapping_session",
				"Playthrough mapping, as the desktop app records it for players: start a session (the code/data log starts empty; the log from before is merged back at the end), " +
				"play or drive the game, then stop to get a .gmap bundle. The run is cut into segments when a segment variable of the game's mapping pack changes " +
				"(gaia-games games/<game>/regions/<region>/mapping.json), on save state loads and on resets; each segment keeps the code and data first seen in it, " +
				"the routines that ran with call counts, the WRAM it read and wrote, and the pack's watched RAM. The bundle also has pack events, DMA/HDMA classes, " +
				"indirect jumps with their pointer tables, and BRK/STP/WDM hits. Offsets and counts only: never ROM bytes. " +
				"action: start | stop | status. stop writes the bundle to path, else <gaia-games>/local/<game>/sessions/, else the results folder. " +
				"Without a pack the session is cut every intervalFrames, and the manifest lists variableCandidates: work RAM bytes that changed rarely and " +
				"mostly around loads (new code or large DMA), the likely scene or mode variables for a new pack. " +
				"Outside changes mark the segment, and merges leave marked segments out: memory written through MCP tools (taint memoryWrite), " +
				"a Lua script loaded or run (load_script, run_script, run_recipe, a lua condition of run_until, self_test; taint script, and every later segment while it stays loaded) " +
				"and set_cpu_state (taint cpuState). Unload scripts (list_scripts, unload_script) before a clean recording.",
				ObjectSchema(
					("action", StringSchema("start, stop or status"), true),
					("root", StringSchema("gaia-games folder, to find the game's pack (default: as load_gaia_db)"), false),
					("pack", StringSchema("A mapping.json to use instead of the game's own (for writing a pack)"), false),
					("path", StringSchema("stop: where to write the .gmap"), false),
					("intervalFrames", IntegerSchema("start: without segment variables, cut a segment every this many frames (default 18000, 5 minutes)"), false),
					("loadNewCode", IntegerSchema("start: new code bytes within 2 frames that count as a load, for variableCandidates (default 64)"), false),
					("loadDmaBytes", IntegerSchema("start: DMA bytes within 2 frames that count as a load (default 8192)"), false)
				), ToolMappingSession);

			AddTool(tools, "load_mapping_bundle",
				"Read a .gmap bundle (a playthrough recording, from a player or mapping_session): checks it is for the loaded ROM (sha1) and holds only bundle files, " +
				"loads its code/data log (merge: true ORs it into the current log, false replaces it) and returns the manifest, the counts and one line per segment " +
				"(label, cause, frames, taint, new code bytes, routines). Then use get_segment_facts, get_run_facts or get_addressing_stats.",
				ObjectSchema(
					("path", StringSchema(".gmap file"), true),
					("merge", BooleanSchema("OR the bundle's log into the current one (default true)"), false),
					("loadCdl", BooleanSchema("Load the log at all (default true)"), false)
				), ToolLoadMappingBundle);

			AddTool(tools, "get_segment_facts",
				"What one segment of a bundle shows: the code and data first seen in it (ranges), the routines that ran with their call counts and names (load_gaia_db first for names), " +
				"the WRAM it wrote and read (with RAM names), the pack events, the DMA transfers that started in it, and why it may be tainted. " +
				"Give segment (index) or label (all segments whose label contains it).",
				ObjectSchema(
					("path", StringSchema(".gmap file (default: the last one loaded or recorded)"), false),
					("segment", IntegerSchema("Segment index"), false),
					("label", StringSchema("Segments whose label contains this text"), false),
					("max", IntegerSchema("Rows per list (default 100, max 2000)"), false)
				), ToolGetSegmentFacts);

			AddTool(tools, "merge_mapping_bundles",
				"Merge bundles of the same ROM (a folder of .gmap files, or paths): the code/data logs of their clean segments are ORed (tainted segments' first-seen bytes are " +
				"left out unless includeTainted), and coverage is counted per 64 KB bank with how many independent sessions ran each byte (1 = a hint, 2+ = support). " +
				"Writes the merged CDLv2 log to out (gaia-kit trace and census read it) and with load: true loads it. Bundles of another ROM are listed and skipped.",
				ObjectSchema(
					("folder", StringSchema("Folder of .gmap files"), false),
					("paths", StringArraySchema("Bundle files"), false),
					("includeTainted", BooleanSchema("Keep bytes first seen in tainted segments (default false)"), false),
					("out", StringSchema("Write the merged .cdl here"), false),
					("load", BooleanSchema("Load the merged log into the core (default false)"), false)
				), ToolMergeMappingBundles);

			AddTool(tools, "get_naming_candidates",
				"Naming candidates from bundles: routines and WRAM addresses that only ever ran (or were written) under one value of a segment variable, " +
				"or around one pack event, across all clean segments of the given bundles. Each comes with the evidence (segments, sessions, calls). " +
				"Routines and RAM that already have a name (load_gaia_db) are left out unless named: true. Candidates only: an agent proposes, review decides.",
				ObjectSchema(
					("folder", StringSchema("Folder of .gmap files"), false),
					("paths", StringArraySchema("Bundle files"), false),
					("variable", StringSchema("Segment variable id to group by (default: the first in the bundles' labels)"), false),
					("named", BooleanSchema("Also list what already has a name (default false)"), false),
					("max", IntegerSchema("Rows per list (default 100, max 2000)"), false)
				), ToolGetNamingCandidates);
		}

		private void MappingOnNotification(NotificationEventArgs e)
		{
			MappingRecorder? recorder = _mappingRecorder;
			if(recorder == null || !recorder.IsRunning) {
				return;
			}
			try {
				switch(e.NotificationType) {
					case ConsoleNotificationType.PpuFrameDone: recorder.OnFrame(); break;
					case ConsoleNotificationType.StateLoaded: recorder.OnStateLoaded(); break;
					case ConsoleNotificationType.GameReset: recorder.OnReset(); break;
					case ConsoleNotificationType.GameLoaded:
						if(e.Parameter != IntPtr.Zero && System.Runtime.InteropServices.Marshal.PtrToStructure<GameLoadedEventParams>(e.Parameter).IsPowerCycle) {
							recorder.OnReset();
						}
						break;
				}
			} catch(Exception) {
			}
		}

		private void MappingNoteMemoryWrite()
		{
			_mappingRecorder?.Taint("memoryWrite");
		}

		//Scripts the server loads itself that only read: screenshots, Lua breakpoints (their conditions are translated
		//expressions, the callbacks return nothing) and the emu function list. Every other script may write memory or state.
		private static readonly HashSet<string> ReadOnlyScriptNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "__shot", BpScriptName, "__caps" };

		//True while a script that may write is loaded; read by the recorder on the emulation thread each frame.
		private volatile bool _writingScriptLoaded;

		private static bool ScriptMayWrite(string name) => !ReadOnlyScriptNames.Contains(name);

		/// <summary>A script was loaded: its main chunk has already run, so the current segment is marked now; while it stays
		/// loaded every segment it runs in is marked too (ScriptsActive, checked each frame).</summary>
		private void MappingNoteScriptLoaded(string name)
		{
			if(ScriptMayWrite(name)) {
				_writingScriptLoaded = true;
				_mappingRecorder?.Taint("script");
			}
		}

		/// <summary>Called after each tool call, on the thread that loads and unloads scripts.</summary>
		private void MappingRefreshScriptState()
		{
			_writingScriptLoaded = _scriptIds.Keys.Any(ScriptMayWrite);
		}

		private void MappingNoteCpuStateWrite()
		{
			_mappingRecorder?.Taint("cpuState");
		}

		private McpToolResult ToolMappingSession(JsonElement args)
		{
			string action = GetRequiredString(args, "action").Trim().ToLowerInvariant();
			switch(action) {
				case "start": {
					if(_mappingRecorder?.IsRunning == true) {
						throw new McpToolException("busy", "A mapping session is already running: stop it first.");
					}
					if(!IsSnesCpu(GetPrimaryCpuType())) {
						throw new McpToolException("unsupported", "Playthrough mapping reads the 65816 code/data log: SNES games only.");
					}
					EnsureDebuggerInitialized();
					MappingRomInfo rom = MappingRomInfo.FromLoadedRom(GetCurrentRomIdentity()?.FileSha1) ?? throw new McpToolException("no_rom", "No ROM is loaded.");
					string? root = null;
					try {
						root = ResolveGaiaRoot(GetOptionalString(args, "root"));
					} catch(McpToolException) {
					}

					MappingPack pack = MappingPack.Empty("", "", "none");
					if(root != null && GaiaGamesIndex.FindBySha1(root, new[] { rom.Sha1, rom.FileSha1 }) is var (game, region, gameJson)) {
						rom = rom.WithGame(game, region);
						string? file = GaiaGamesIndex.FindPackFile(root, game, region, gameJson);
						pack = file != null ? MappingPack.Parse(File.ReadAllText(file), game, region, "local") : MappingPack.Empty(game, region, "local");
					}
					string? packPath = GetOptionalString(args, "pack");
					if(packPath != null) {
						pack = MappingPack.Parse(File.ReadAllText(packPath), rom.Game, rom.Region, "file");
					}

					MappingRecorder recorder = new MappingRecorder(pack, rom, "mcp") {
						IntervalFrames = Math.Clamp(GetOptionalInt(args, "intervalFrames") ?? 18000, 60, 1 << 24),
						LoadNewCode = Math.Max(1, GetOptionalInt(args, "loadNewCode") ?? 64),
						LoadDmaBytes = Math.Max(1, GetOptionalInt(args, "loadDmaBytes") ?? 8192),
						//The host is headless (no debug windows, no cheat list): its outside writes are the tools and scripts
						ScriptsActive = () => _writingScriptLoaded
					};
					recorder.Start();
					_mappingRecorder = recorder;
					_mappingGaiaRoot = rom.Game.Length > 0 ? root : null;
					return Json(new JsonObject() {
						["started"] = true,
						["session"] = recorder.SessionId,
						["game"] = rom.Game,
						["region"] = rom.Region,
						["romSha1"] = rom.Sha1,
						["pack"] = PackSummary(pack)
					});
				}

				case "status": {
					MappingRecorder? r = _mappingRecorder;
					return Json(new JsonObject() {
						["running"] = r?.IsRunning == true,
						["session"] = r?.SessionId,
						["frames"] = r?.Frames ?? 0,
						["segments"] = r?.SegmentCount ?? 0,
						["game"] = r?.Rom.Game,
						["pack"] = r != null ? PackSummary(r.Pack) : null
					});
				}

				case "stop": {
					MappingRecorder r = _mappingRecorder?.IsRunning == true ? _mappingRecorder : throw new McpToolException("not_running", "No mapping session is running.");
					MappingBundle bundle = r.Stop("mcp");
					_mappingRecorder = null;
					string? path = GetOptionalString(args, "path");
					if(path == null) {
						string folder = _mappingGaiaRoot != null
							? Path.Combine(_mappingGaiaRoot, "local", r.Rom.Game, "sessions")
							: Path.Combine(ResultsDir, "mapping");
						path = Path.Combine(folder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{r.Rom.Region}-{bundle.SessionId.Substring(0, 8)}.gmap");
					}
					path = Path.GetFullPath(path);
					bundle.Write(path);
					_mappingBundles[path] = bundle;
					_lastMappingBundle = path;
					return Json(new JsonObject() {
						["path"] = path,
						["bytes"] = new FileInfo(path).Length,
						["manifest"] = bundle.Manifest.DeepClone(),
						["segments"] = SegmentLines(bundle, 200)
					});
				}

				default:
					throw new McpToolException("bad_args", "action must be start, stop or status.");
			}
		}

		private string? _lastMappingBundle;

		private static JsonObject PackSummary(MappingPack pack) => new JsonObject() {
			["source"] = pack.Source,
			["version"] = pack.Version,
			["segments"] = new JsonArray(pack.Segments.Select(s => (JsonNode)s.Id).ToArray()),
			["events"] = new JsonArray(pack.Events.Select(e => (JsonNode)e.Id).ToArray()),
			["watches"] = new JsonArray(pack.Watches.Select(w => (JsonNode)w.Id).ToArray())
		};

		private static int RangeBytes(JsonNode? ranges) => MappingBundle.ReadRanges(ranges).Sum(r => r.End - r.Start);

		private static JsonArray SegmentLines(MappingBundle bundle, int max)
		{
			JsonArray lines = new JsonArray();
			foreach(JsonNode? s in bundle.Segments.Take(max)) {
				lines.Add((JsonNode)new JsonObject() {
					["index"] = s?["index"]?.DeepClone(),
					["label"] = s?["label"]?.DeepClone(),
					["cause"] = s?["cause"]?.DeepClone(),
					["frames"] = s?["frames"]?.DeepClone(),
					["taint"] = s?["taint"]?.DeepClone(),
					["newCodeBytes"] = RangeBytes(s?["newCode"]),
					["newDataBytes"] = RangeBytes(s?["newData"]),
					["routines"] = (s?["routines"] as JsonArray)?.Count ?? 0
				});
			}
			return lines;
		}

		private MappingBundle GetBundle(string? path)
		{
			path ??= _lastMappingBundle ?? throw new McpToolException("bad_args", "Give path: no bundle was loaded or recorded yet.");
			path = Path.GetFullPath(path);
			if(!_mappingBundles.TryGetValue(path, out MappingBundle? bundle)) {
				bundle = ReadBundle(path);
				_mappingBundles[path] = bundle;
			}
			_lastMappingBundle = path;
			return bundle;
		}

		private static MappingBundle ReadBundle(string path)
		{
			try {
				return MappingBundle.Read(path);
			} catch(FileNotFoundException) {
				throw new McpToolException("not_found", $"No bundle at {path}.");
			} catch(InvalidDataException ex) {
				throw new McpToolException("bad_bundle", ex.Message);
			}
		}

		private McpToolResult ToolLoadMappingBundle(JsonElement args)
		{
			string path = Path.GetFullPath(GetRequiredString(args, "path"));
			MappingBundle bundle = ReadBundle(path);
			_mappingBundles[path] = bundle;
			_lastMappingBundle = path;

			JsonObject result = new JsonObject() { ["path"] = path, ["manifest"] = bundle.Manifest.DeepClone() };
			bool loadCdl = GetOptionalBool(args, "loadCdl") ?? true;
			if(loadCdl) {
				EnsureDebuggerInitialized();
				MappingRomInfo? rom = MappingRomInfo.FromLoadedRom(GetCurrentRomIdentity()?.FileSha1);
				if(rom == null || (!rom.Sha1.Equals(bundle.RomSha1, StringComparison.OrdinalIgnoreCase) && !rom.FileSha1.Equals(bundle.RomSha1, StringComparison.OrdinalIgnoreCase))) {
					throw new McpToolException("wrong_rom", $"The bundle is for ROM sha1 {bundle.RomSha1}, not the loaded ROM ({rom?.Sha1 ?? "none"}). Load that ROM, or pass loadCdl: false.");
				}
				bool merge = GetOptionalBool(args, "merge") ?? true;
				byte[] data = bundle.Cdl.ToArray();
				if(merge) {
					CdlFlags[] current = DebugApi.GetCdlData(0, (uint)data.Length, MemoryType.SnesPrgRom);
					for(int i = 0; i < data.Length; i++) {
						data[i] |= (byte)current[i];
					}
				}
				DebugApi.SetCdlData(MemoryType.SnesPrgRom, data, data.Length);
				result["cdlLoaded"] = merge ? "merged" : "replaced";
			}
			result["segments"] = SegmentLines(bundle, 500);
			return Json(result);
		}

		private static string? PrgName(int offset) => LabelManager.GetLabel((uint)offset, MemoryType.SnesPrgRom)?.Label is string l && l.Length > 0 ? l : null;
		private static string? WramName(int offset) => LabelManager.GetLabel((uint)offset, MemoryType.SnesWorkRam)?.Label is string l && l.Length > 0 ? l : null;

		private McpToolResult ToolGetSegmentFacts(JsonElement args)
		{
			MappingBundle bundle = GetBundle(GetOptionalString(args, "path"));
			int max = Math.Clamp(GetOptionalInt(args, "max") ?? 100, 1, 2000);
			int? index = GetOptionalInt(args, "segment");
			string? label = GetOptionalString(args, "label");
			List<JsonObject> chosen = bundle.Segments.OfType<JsonObject>()
				.Where(s => index != null ? s["index"]?.GetValue<int>() == index : label == null || (s["label"]?.GetValue<string>() ?? "").Contains(label, StringComparison.OrdinalIgnoreCase))
				.ToList();
			if(chosen.Count == 0) {
				throw new McpToolException("not_found", "No segment matches. Segments: " + string.Join(", ", bundle.Segments.OfType<JsonObject>().Take(50).Select(s => $"{s["index"]}: {s["label"]}")));
			}
			HashSet<int> indexes = new HashSet<int>(chosen.Select(s => s["index"]!.GetValue<int>()));

			JsonArray segments = new JsonArray();
			foreach(JsonObject s in chosen.Take(50)) {
				JsonArray routines = new JsonArray();
				foreach(JsonArray r in (s["routines"] as JsonArray ?? new JsonArray()).OfType<JsonArray>().OrderByDescending(r => r[1]!.GetValue<long>()).Take(max)) {
					int offset = r[0]!.GetValue<int>();
					routines.Add((JsonNode)new JsonObject() { ["prgOffset"] = offset, ["name"] = PrgName(offset), ["calls"] = r[1]!.GetValue<long>() });
				}
				JsonObject wram = new JsonObject();
				foreach(string kind in new[] { "written", "read" }) {
					JsonArray list = new JsonArray();
					foreach(JsonArray r in (s["wram"]?[kind] as JsonArray ?? new JsonArray()).OfType<JsonArray>().OrderByDescending(r => r[2]!.GetValue<long>()).Take(max)) {
						int start = r[0]!.GetValue<int>();
						list.Add((JsonNode)new JsonObject() { ["start"] = start, ["end"] = r[1]!.GetValue<int>(), ["accesses"] = r[2]!.GetValue<long>(), ["name"] = WramName(start) });
					}
					wram[kind] = list;
				}
				segments.Add((JsonNode)new JsonObject() {
					["index"] = s["index"]?.DeepClone(),
					["label"] = s["label"]?.DeepClone(),
					["cause"] = s["cause"]?.DeepClone(),
					["frames"] = s["frames"]?.DeepClone(),
					["taint"] = s["taint"]?.DeepClone(),
					["state"] = s["state"]?.DeepClone(),
					["newCode"] = new JsonArray(MappingBundle.ReadRanges(s["newCode"]).Take(max).Select(r => (JsonNode)new JsonArray(r.Start, r.End, PrgName(r.Start))).ToArray()),
					["newCodeBytes"] = RangeBytes(s["newCode"]),
					["newData"] = new JsonArray(MappingBundle.ReadRanges(s["newData"]).Take(max).Select(r => (JsonNode)new JsonArray(r.Start, r.End, PrgName(r.Start))).ToArray()),
					["newDataBytes"] = RangeBytes(s["newData"]),
					["routines"] = routines,
					["wram"] = wram,
					["suspects"] = s["suspects"]?.DeepClone(),
					["watchesAtEnd"] = s["watchesAtEnd"]?.DeepClone()
				});
			}

			return Json(new JsonObject() {
				["session"] = bundle.SessionId,
				["segments"] = segments,
				["events"] = new JsonArray(bundle.Events.Where(e => indexes.Contains(e["segment"]?.GetValue<int>() ?? -1)).Take(max).Select(e => (JsonNode)e.DeepClone()).ToArray()),
				["dma"] = new JsonArray(bundle.Dma.Where(d => (d["segments"] as JsonArray)?.Any(x => indexes.Contains(x!.GetValue<int>())) == true).Take(max).Select(d => {
					JsonObject o = (JsonObject)d.DeepClone();
					if(o["source"]?["prgOffset"]?.GetValue<int>() is int src) {
						o["sourceName"] = PrgName(src);
					}
					return (JsonNode)o;
				}).ToArray())
			});
		}

		private List<(string Path, MappingBundle Bundle)> BundlesFromArgs(JsonElement args)
		{
			List<string> paths = new List<string>();
			string? folder = GetOptionalString(args, "folder");
			if(folder != null) {
				if(!Directory.Exists(folder)) {
					throw new McpToolException("not_found", $"No folder {folder}.");
				}
				paths.AddRange(Directory.GetFiles(folder, "*.gmap", SearchOption.AllDirectories));
			}
			if(args.ValueKind == JsonValueKind.Object && args.TryGetProperty("paths", out JsonElement list) && list.ValueKind == JsonValueKind.Array) {
				paths.AddRange(list.EnumerateArray().Select(p => p.GetString() ?? "").Where(p => p.Length > 0));
			}
			if(paths.Count == 0) {
				throw new McpToolException("bad_args", "Give folder or paths.");
			}
			return paths.Select(Path.GetFullPath).Distinct().OrderBy(p => p).Select(p => (p, GetBundle(p))).ToList();
		}

		private static bool IsTainted(JsonNode? segment) => (segment?["taint"] as JsonArray)?.Count > 0;

		/// <summary>The bundle's log with the bytes first seen in tainted segments cleared.</summary>
		private static byte[] CleanCdl(MappingBundle bundle, bool includeTainted)
		{
			byte[] data = bundle.Cdl.ToArray();
			if(includeTainted) {
				return data;
			}
			foreach(JsonNode? s in bundle.Segments.Where(IsTainted)) {
				foreach((int start, int end) in MappingBundle.ReadRanges(s?["newCode"]).Concat(MappingBundle.ReadRanges(s?["newData"]))) {
					for(int i = Math.Max(0, start); i < Math.Min(end, data.Length); i++) {
						data[i] = 0;
					}
				}
			}
			return data;
		}

		private McpToolResult ToolMergeMappingBundles(JsonElement args)
		{
			List<(string Path, MappingBundle Bundle)> bundles = BundlesFromArgs(args);
			bool includeTainted = GetOptionalBool(args, "includeTainted") ?? false;
			string sha1 = bundles[0].Bundle.RomSha1;
			int size = bundles[0].Bundle.Cdl.Length;
			JsonArray skipped = new JsonArray();
			byte[] merged = new byte[size];
			byte[] sessionsRan = new byte[size];
			HashSet<string> sessions = new HashSet<string>();
			int used = 0;
			foreach((string path, MappingBundle bundle) in bundles) {
				if(!bundle.RomSha1.Equals(sha1, StringComparison.OrdinalIgnoreCase) || bundle.Cdl.Length != size) {
					skipped.Add((JsonNode)new JsonObject() { ["path"] = path, ["why"] = $"ROM sha1 {bundle.RomSha1}, not {sha1}" });
					continue;
				}
				if(!sessions.Add(bundle.SessionId)) {
					skipped.Add((JsonNode)new JsonObject() { ["path"] = path, ["why"] = "same session as an earlier bundle" });
					continue;
				}
				used++;
				byte[] clean = CleanCdl(bundle, includeTainted);
				for(int i = 0; i < size; i++) {
					merged[i] |= clean[i];
					if((clean[i] & (byte)CdlFlags.Code) != 0 && sessionsRan[i] < 255) {
						sessionsRan[i]++;
					}
				}
			}

			JsonArray banks = new JsonArray();
			for(int bank = 0; bank * 0x10000 < size; bank++) {
				int start = bank * 0x10000, end = Math.Min(size, start + 0x10000);
				int code = 0, data = 0, supported = 0;
				for(int i = start; i < end; i++) {
					if((merged[i] & (byte)CdlFlags.Code) != 0) {
						code++;
					}
					if((merged[i] & (byte)CdlFlags.Data) != 0) {
						data++;
					}
					if(sessionsRan[i] >= 2) {
						supported++;
					}
				}
				if(code + data > 0) {
					banks.Add((JsonNode)new JsonObject() { ["bank"] = bank.ToString("X2"), ["codeBytes"] = code, ["dataBytes"] = data, ["codeBytesRunByTwoOrMore"] = supported });
				}
			}

			JsonObject result = new JsonObject() {
				["romSha1"] = sha1,
				["bundles"] = used,
				["sessions"] = sessions.Count,
				["skipped"] = skipped,
				["codeBytes"] = merged.Count(b => (b & (byte)CdlFlags.Code) != 0),
				["dataBytes"] = merged.Count(b => (b & (byte)CdlFlags.Data) != 0),
				["codeBytesRunByTwoOrMore"] = sessionsRan.Count(c => c >= 2),
				["banks"] = banks
			};
			string? outPath = GetOptionalString(args, "out");
			if(outPath != null) {
				outPath = Path.GetFullPath(outPath);
				Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
				using(FileStream f = File.Create(outPath)) {
					f.Write(Encoding.ASCII.GetBytes("CDLv2"));
					f.Write(BitConverter.GetBytes(bundles[0].Bundle.CdlCrc32));
					f.Write(merged);
				}
				result["out"] = outPath;
			}
			if(GetOptionalBool(args, "load") == true) {
				EnsureDebuggerInitialized();
				if(DebugApi.GetMemorySize(MemoryType.SnesPrgRom) != size) {
					throw new McpToolException("wrong_rom", "The loaded ROM is not the bundles' ROM.");
				}
				DebugApi.SetCdlData(MemoryType.SnesPrgRom, merged, merged.Length);
				result["loaded"] = true;
			}
			return Json(result);
		}

		private McpToolResult ToolGetNamingCandidates(JsonElement args)
		{
			List<(string Path, MappingBundle Bundle)> bundles = BundlesFromArgs(args);
			bool named = GetOptionalBool(args, "named") ?? false;
			int max = Math.Clamp(GetOptionalInt(args, "max") ?? 100, 1, 2000);
			string? variable = GetOptionalString(args, "variable");
			string sha1 = bundles[0].Bundle.RomSha1;

			//offset -> value of the variable -> (segments, sessions, calls)
			Dictionary<int, Dictionary<string, (int Segments, HashSet<string> Sessions, long Calls)>> routines = new();
			Dictionary<int, Dictionary<string, (int Segments, HashSet<string> Sessions, long Calls)>> ram = new();
			Dictionary<int, Dictionary<string, int>> routineEvents = new();
			int segmentsUsed = 0;

			void Add(Dictionary<int, Dictionary<string, (int, HashSet<string>, long)>> map, int key, string value, string session, long calls)
			{
				if(!map.TryGetValue(key, out var byValue)) {
					map[key] = byValue = new Dictionary<string, (int, HashSet<string>, long)>();
				}
				var current = byValue.TryGetValue(value, out var c) ? c : (0, new HashSet<string>(), 0L);
				current.Item2.Add(session);
				byValue[value] = (current.Item1 + 1, current.Item2, current.Item3 + calls);
			}

			foreach((string _, MappingBundle bundle) in bundles) {
				if(!bundle.RomSha1.Equals(sha1, StringComparison.OrdinalIgnoreCase)) {
					continue;
				}
				foreach(JsonObject s in bundle.Segments.OfType<JsonObject>()) {
					if(IsTainted(s) || s["labels"] is not JsonObject labels || labels.Count == 0) {
						continue;
					}
					variable ??= labels.First().Key;
					string? value = labels[variable]?.GetValue<string>();
					if(value == null) {
						continue;
					}
					segmentsUsed++;
					foreach(JsonArray r in (s["routines"] as JsonArray ?? new JsonArray()).OfType<JsonArray>()) {
						Add(routines, r[0]!.GetValue<int>(), value, bundle.SessionId, r[1]!.GetValue<long>());
					}
					foreach(JsonArray r in (s["wram"]?["written"] as JsonArray ?? new JsonArray()).OfType<JsonArray>()) {
						int start = r[0]!.GetValue<int>(), end = r[1]!.GetValue<int>();
						if(end - start <= 16) {
							for(int a = start; a < end; a++) {
								Add(ram, a, value, bundle.SessionId, r[2]!.GetValue<long>());
							}
						}
					}
				}
				//Code first seen in the frames before a pack event: routines that likely handle it
				foreach(JsonObject e in bundle.Events) {
					string id = e["id"]?.GetValue<string>() ?? "";
					foreach((int start, int _) in MappingBundle.ReadRanges(e["newCode"])) {
						if(!routineEvents.TryGetValue(start, out var ids)) {
							routineEvents[start] = ids = new Dictionary<string, int>();
						}
						ids[id] = ids.TryGetValue(id, out int n) ? n + 1 : 1;
					}
				}
			}

			//A value "owns" an entry when nearly all its uses fall under it: a cut lands a frame after the change, so a routine of
			//the next scene can show one call in the segment before.
			JsonArray Pick(Dictionary<int, Dictionary<string, (int Segments, HashSet<string> Sessions, long Calls)>> map, Func<int, string?> name, string kind)
			{
				var rows = new List<(int Key, string Value, (int Segments, HashSet<string> Sessions, long Calls) Main, double Share, string[] Others)>();
				foreach(var item in map) {
					long total = item.Value.Sum(v => v.Value.Calls);
					var main = item.Value.OrderByDescending(v => v.Value.Calls).First();
					double share = total > 0 ? (double)main.Value.Calls / total : 0;
					if(share < 0.95) {
						continue;
					}
					rows.Add((item.Key, main.Key, main.Value, share, item.Value.Keys.Where(k => k != main.Key).OrderBy(k => k).ToArray()));
				}
				JsonArray list = new JsonArray();
				foreach(var row in rows.OrderByDescending(r => r.Main.Sessions.Count).ThenByDescending(r => r.Share).ThenByDescending(r => r.Main.Segments).ThenBy(r => r.Key)) {
					string? existing = name(row.Key);
					if(existing != null && !named) {
						continue;
					}
					JsonObject o = new JsonObject() {
						[kind] = row.Key,
						["name"] = existing,
						["onlyWhen"] = $"{variable}={row.Value}",
						["share"] = Math.Round(row.Share, 3),
						["segments"] = row.Main.Segments,
						["sessions"] = row.Main.Sessions.Count,
						[kind == "prgOffset" ? "calls" : "accesses"] = row.Main.Calls
					};
					if(row.Others.Length > 0) {
						o["alsoBriefly"] = new JsonArray(row.Others.Select(x => (JsonNode)x).ToArray());
					}
					list.Add((JsonNode)o);
					if(list.Count >= max) {
						break;
					}
				}
				return list;
			}

			JsonArray eventCandidates = new JsonArray();
			foreach(var item in routineEvents.Where(r => r.Value.Count == 1).OrderByDescending(r => r.Value.First().Value).Take(max * 4)) {
				string? existing = PrgName(item.Key);
				if(existing != null && !named) {
					continue;
				}
				eventCandidates.Add((JsonNode)new JsonObject() {
					["prgOffset"] = item.Key,
					["name"] = existing,
					["firstSeenBefore"] = item.Value.First().Key,
					["times"] = item.Value.First().Value
				});
				if(eventCandidates.Count >= max) {
					break;
				}
			}

			return Json(new JsonObject() {
				["romSha1"] = sha1,
				["variable"] = variable,
				["cleanSegments"] = segmentsUsed,
				["note"] = "Candidates only. onlyWhen: at least 95% of its calls (or writes) were in clean segments with that value (share); alsoBriefly lists the other values, usually one frame at a cut. More sessions = stronger evidence.",
				["routines"] = Pick(routines, PrgName, "prgOffset"),
				["wram"] = Pick(ram, WramName, "wram"),
				["routinesBeforeEvents"] = eventCandidates
			});
		}
	}
}
