using Mesen.Debugger;
using Mesen.Debugger.Labels;
using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mesen.Mcp
{
	/// <summary>
	/// The two recipes every game kit needs, built into the server (mesen-kits-plan 3.2, decision D1):
	/// open sets up a mapping session on the region's original ROM with the map loaded, and call runs one routine
	/// with chosen registers and memory to its return, then puts the state back.
	/// </summary>
	internal sealed partial class McpToolService
	{
		private const int CallMaxReadBytes = 4096;

		private void AddKitTools(Dictionary<string, McpToolDefinition> tools)
		{
			static JsonObject addressSchema(string description) => new JsonObject() { ["description"] = description };

			AddTool(tools, "open",
				"Set up or check a mapping session in one call: the region's original ROM, the map, no scripts. game and region default to the map whose sha1 matches the loaded ROM (or romPath). " +
				"Without romPath the ROM is the one already loaded when it is the region's original, else the original from <GAME>_<REGION>_ROM (the environment, else .env.local of the gaia-games folder, " +
				"as gaia-games keeps it). A ROM whose sha1 is not the region's original in games/<game>/game.json is refused (code not_original, nothing is loaded) unless rebuilt is true. " +
				"Then the map is loaded as load_gaia_db does. Returns ok, game, region, rom {path, sha1, originalSha1, isOriginal, action: kept|loaded, source}, map (the load_gaia_db reply), " +
				"scriptsLoaded (a mapping session must run none), mappingSession, serverVersion, frame and warnings. Works before any ROM is loaded.",
				ObjectSchema(
					("game", StringSchema("Game id (folder under games/), default: matched by the ROM's sha1"), false),
					("region", StringSchema("Region (us, jp, ...), default: matched by the ROM's sha1"), false),
					("romPath", StringSchema("Load this ROM file instead of the original named in .env.local"), false),
					("rebuilt", BooleanSchema("Accept a ROM that is not the region's original (a rebuilt or patched ROM; default false: refused)"), false),
					("reload", BooleanSchema("Load the ROM again even when it is already loaded (a fresh power-on; default false)"), false),
					("paused", BooleanSchema("After loading, stop before the first boot instruction, as load_rom paused (default false: the game runs)"), false),
					("notes", BooleanSchema("Also put the part notes into the label comments, as load_gaia_db notes"), false),
					("root", StringSchema("gaia-games folder (default: GAIA_GAMES_DIR, else the working directory or a parent of it)"), false)
				), ToolOpen);

			AddTool(tools, "call",
				"65816: run one routine to its return with chosen registers and memory, then put the whole emulator state back (a save state taken before). " +
				"Give the routine as label (names of load_gaia_db or open), address or prgOffset. A JSL frame is pushed below the current stack with the current PC as return address and the stack level is watched, " +
				"so routines that end in RTS and in RTL both return. Registers not given are left as they were: the reply names each of them with its value (leftAsItWas). " +
				"mem is written before the run: {\"0x7E0400\": 5, \"$0410\": [1, 2], \"player_x\": {\"value\": 300, \"size\": 2}} (keys: CPU address or label; a number is one byte). " +
				"read lists what to read after the return: addresses, labels or {address|label, length}. " +
				"Returns returned, returnKind (rts|rtl), the registers at return, the bytes read (before and after), instructions (exact count), cycles, framesCrossed (NMI/IRQ handlers run as on the console), and stateRestored. " +
				"If the routine does not return within maxInstructions, returned is false and the registers are those where it stopped.",
				ObjectSchema(
					("label", StringSchema("Routine label"), false),
					("address", addressSchema("Routine CPU address: number or \"BB:AAAA\" string"), false),
					("prgOffset", addressSchema("Routine ROM file offset (number, or \"0x...\")"), false),
					("a", addressSchema("A (16 bits, B included; number or \"0x...\")"), false),
					("x", addressSchema("X (number or \"0x...\"; 8 bits when xflag is 8)"), false),
					("y", addressSchema("Y (number or \"0x...\"; 8 bits when xflag is 8)"), false),
					("m", addressSchema("Accumulator width: 8 or 16 (or true = 8-bit, false = 16-bit)"), false),
					("xflag", addressSchema("Index width: 8 or 16 (or true = 8-bit, false = 16-bit)"), false),
					("carry", BooleanSchema("Carry flag"), false),
					("dbr", addressSchema("Data bank register (number or \"0x...\")"), false),
					("d", addressSchema("Direct page register (number or \"0x...\")"), false),
					("mem", new JsonObject() { ["type"] = "object", ["description"] = "Memory to write before the run: {address or label: byte | [bytes] | {value, size}}" }, false),
					("read", new JsonObject() { ["type"] = "array", ["description"] = "What to read after the return: address, label or {address|label, length}" }, false),
					("maxInstructions", IntegerSchema("Give up after this many instructions (default 1000000)"), false),
					("timeoutMs", IntegerSchema("Give up after this many milliseconds (default 10000)"), false)
				), ToolCall);
		}

		// ---------------------------------------------------------------------------------------------
		// The original ROM of a region
		// ---------------------------------------------------------------------------------------------

		private sealed class GaiaRomCheck
		{
			public string? ExpectedSha1;
			public string? LoadedSha1;
			public bool? IsOriginal;
		}

		/// <summary>Compares the loaded ROM with the region's original (sha1 of game.json).</summary>
		private GaiaRomCheck CheckGaiaRom(JsonObject gameJson, string region)
		{
			string? expected = RegionSha1(gameJson, region);
			HashSet<string> loaded = EmuApi.IsRunning() ? CurrentRomSha1s() : new HashSet<string>();
			string? fileSha1 = EmuApi.IsRunning() ? GetCurrentRomIdentity()?.FileSha1 : null;
			return new GaiaRomCheck() {
				ExpectedSha1 = expected,
				LoadedSha1 = fileSha1 ?? loaded.FirstOrDefault(),
				IsOriginal = expected == null || loaded.Count == 0 ? null : loaded.Contains(expected)
			};
		}

		private static string? RegionSha1(JsonObject gameJson, string region)
		{
			return (gameJson["regions"] as JsonObject)?[region]?["sha1"] is JsonValue v && v.TryGetValue(out string? s) ? s.ToLowerInvariant() : null;
		}

		/// <summary>The SHA-1s a ROM file is known by: the whole file, and without a 512-byte copier header when it has one.</summary>
		private static HashSet<string> FileSha1s(string path)
		{
			byte[] data = File.ReadAllBytes(path);
			HashSet<string> result = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Convert.ToHexString(SHA1.HashData(data)).ToLowerInvariant() };
			if(data.Length % 1024 == 512) {
				result.Add(Convert.ToHexString(SHA1.HashData(data.AsSpan(512))).ToLowerInvariant());
			}
			return result;
		}

		/// <summary>The environment variable gaia-games reads the ROM path of a region from, such as IOG_US_ROM.</summary>
		private static string GaiaRomVariable(string game, string region) => $"{game}_{region}_ROM".ToUpperInvariant().Replace('-', '_');

		/// <summary>The original ROM of a region: the environment variable, else the line of the same name in .env.local of the gaia-games folder.</summary>
		private static (string? Path, string Source) FindOriginalRomPath(string root, string game, string region)
		{
			string variable = GaiaRomVariable(game, region);
			string? value = Environment.GetEnvironmentVariable(variable);
			if(!string.IsNullOrWhiteSpace(value)) {
				return (ResolveRomPath(root, value), "environment variable " + variable);
			}
			string envFile = Path.Combine(root, ".env.local");
			if(File.Exists(envFile)) {
				foreach(string line in File.ReadLines(envFile)) {
					string t = line.Trim();
					if(t.StartsWith(variable + "=", StringComparison.Ordinal)) {
						value = t.Substring(variable.Length + 1).Trim().Trim('"', '\'');
					}
				}
			}
			return string.IsNullOrWhiteSpace(value) ? (null, variable) : (ResolveRomPath(root, value), $"{variable} in {envFile}");
		}

		private static string ResolveRomPath(string root, string value) => Path.IsPathRooted(value) ? Path.GetFullPath(value) : Path.GetFullPath(Path.Combine(root, value));

		/// <summary>The game and region whose original has one of these SHA-1s.</summary>
		private static (string Game, string Region)? MatchGaiaRegion(string root, HashSet<string> sha1s, string? game, string? region)
		{
			foreach(string gameJsonPath in Directory.EnumerateDirectories(Path.Combine(root, "games")).Select(d => Path.Combine(d, "game.json")).Where(File.Exists)) {
				string id = Path.GetFileName(Path.GetDirectoryName(gameJsonPath)!);
				if(game != null && !id.Equals(game, StringComparison.Ordinal)) {
					continue;
				}
				if(JsonNode.Parse(File.ReadAllText(gameJsonPath)) is not JsonObject json || json["regions"] is not JsonObject regions) {
					continue;
				}
				foreach(KeyValuePair<string, JsonNode?> r in regions) {
					string? sha1 = RegionSha1(json, r.Key);
					if(sha1 != null && sha1s.Contains(sha1) && (region == null || region == r.Key)) {
						return (id, r.Key);
					}
				}
			}
			return null;
		}

		// ---------------------------------------------------------------------------------------------
		// open
		// ---------------------------------------------------------------------------------------------

		private McpToolResult ToolOpen(JsonElement args)
		{
			string root = ResolveGaiaRoot(GetOptionalString(args, "root"));
			string? game = GetOptionalString(args, "game");
			string? region = GetOptionalString(args, "region");
			string? romPath = GetOptionalString(args, "romPath");
			bool rebuilt = GetOptionalBool(args, "rebuilt") ?? false;
			bool reload = GetOptionalBool(args, "reload") ?? false;
			bool paused = GetOptionalBool(args, "paused") ?? false;
			bool notes = GetOptionalBool(args, "notes") ?? false;

			bool romRunning = EmuApi.IsRunning();
			if(romRunning) {
				EnsureDebuggerInitialized();
			}
			if(romPath != null) {
				romPath = Path.GetFullPath(romPath);
				if(!File.Exists(romPath)) {
					throw new McpToolException("not_found", $"ROM file not found: {romPath}");
				}
			}

			// The ROM that names the game when none is given: romPath, else the loaded one.
			HashSet<string> identifySha1s = romPath != null ? FileSha1s(romPath) : romRunning ? CurrentRomSha1s() : new HashSet<string>();
			if(game == null || region == null) {
				(string Game, string Region)? match = MatchGaiaRegion(root, identifySha1s, game, region);
				if(match != null) {
					game = match.Value.Game;
					region = match.Value.Region;
				} else if(game == null) {
					throw new McpToolException(identifySha1s.Count > 0 ? "not_original" : "invalid_argument", identifySha1s.Count > 0
						? $"The ROM (sha1 {identifySha1s.First()}) is not the original of any game in {Path.Combine(root, "games")}. Give game and region, and rebuilt: true to map a rebuilt or patched ROM on purpose."
						: "No ROM is loaded: give game and region (the original is then taken from <GAME>_<REGION>_ROM, as gaia-games keeps it), or romPath.");
				}
			}

			string gameJsonPath = Path.Combine(root, "games", game!, "game.json");
			if(!File.Exists(gameJsonPath)) {
				throw new McpToolException("not_found", $"No game '{game}' in {Path.Combine(root, "games")}.");
			}
			JsonObject gameJson = JsonNode.Parse(File.ReadAllText(gameJsonPath)) as JsonObject ?? new JsonObject();
			JsonObject regions = gameJson["regions"] as JsonObject ?? new JsonObject();
			if(region == null) {
				if(regions.Count != 1) {
					throw new McpToolException("invalid_argument", $"The ROM is not an original of {game}, so the region is not known: give region ({string.Join(", ", regions.Select(r => r.Key))}).");
				}
				region = regions.First().Key;
			}
			if(!regions.ContainsKey(region)) {
				throw new McpToolException("not_found", $"{gameJsonPath} has no region '{region}' ({string.Join(", ", regions.Select(r => r.Key))}).");
			}
			string? originalSha1 = RegionSha1(gameJson, region);
			if(originalSha1 == null) {
				throw new McpToolException("not_found", $"{gameJsonPath} gives no sha1 for region '{region}', so its original cannot be checked.");
			}

			JsonArray warnings = new JsonArray();
			JsonObject rom = new JsonObject();

			// Which ROM: romPath, else the loaded one when it is the original (or rebuilt is accepted), else the original of .env.local.
			HashSet<string> loadedSha1s = romRunning ? CurrentRomSha1s() : new HashSet<string>();
			string? loadedPath = romRunning ? EmuApi.GetRomInfo().RomPath : null;
			string? file = null;
			string source;
			if(romPath != null) {
				file = romPath;
				source = "romPath";
			} else if(romRunning && !reload && (loadedSha1s.Contains(originalSha1) || rebuilt)) {
				source = "already loaded";
			} else {
				(string? path, string from) = FindOriginalRomPath(root, game!, region);
				if(path == null) {
					throw new McpToolException("not_found", $"No ROM path for {game} {region}: set {from} in {Path.Combine(root, ".env.local")} (as gaia-games keeps it), or pass romPath.");
				}
				if(!File.Exists(path)) {
					throw new McpToolException("not_found", $"{from} names {path}, which does not exist.");
				}
				file = path;
				source = from;
			}

			string action = "kept";
			if(file != null) {
				HashSet<string> fileSha1s = FileSha1s(file);
				bool fileIsOriginal = fileSha1s.Contains(originalSha1);
				if(!fileIsOriginal && !rebuilt) {
					throw new McpToolException("not_original",
						$"{file} has sha1 {fileSha1s.First()}, but the original of {game} {region} has {originalSha1}. Nothing was loaded. " +
						"Map the original (set its path in .env.local), or pass rebuilt: true to work on a rebuilt or patched ROM on purpose.",
						new JsonObject() { ["path"] = file, ["sha1"] = fileSha1s.First(), ["originalSha1"] = originalSha1, ["game"] = game, ["region"] = region });
				}
				bool sameAsLoaded = romRunning && loadedPath != null && string.Equals(Path.GetFullPath(loadedPath), file, StringComparison.OrdinalIgnoreCase) && fileSha1s.Overlaps(loadedSha1s);
				if(!sameAsLoaded || reload) {
					if(romRunning && loadedPath != null && !sameAsLoaded) {
						rom["replaced"] = new JsonObject() { ["path"] = loadedPath, ["sha1"] = GetCurrentRomIdentity()?.FileSha1 ?? loadedSha1s.FirstOrDefault() };
					}
					LoadRomInternal(file, null, null, requireRomMatch: true, lenientWhenNoSidecar: true, resume: !paused);
					if(paused) {
						rom["boot"] = ResetConsole(true);
					}
					action = "loaded";
				}
			}

			GaiaRomCheck check = CheckGaiaRom(gameJson, region);
			bool isOriginal = check.IsOriginal == true;
			rom["path"] = EmuApi.GetRomInfo().RomPath;
			rom["sha1"] = check.LoadedSha1;
			rom["originalSha1"] = originalSha1;
			rom["isOriginal"] = isOriginal;
			rom["action"] = action;
			rom["source"] = source;
			if(!isOriginal) {
				warnings.Add((JsonNode)("This ROM is not the region's original (rebuilt: true): what runs here is not evidence of what the original game does, " +
					"and save states made here do not load on the original."));
			}

			JsonObject map;
			bool mapLoaded;
			try {
				map = LoadGaiaDbCore(root, game!, region, gameJson, notes, true);
				map.Remove("warning");
				mapLoaded = true;
			} catch(Exception ex) {
				map = new JsonObject() { ["error"] = ex.Message };
				mapLoaded = false;
				warnings.Add((JsonNode)("The map did not load: " + ex.Message));
			}
			map["loaded"] = mapLoaded;

			JsonArray scripts = new JsonArray(_scriptIds.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => (JsonNode?)JsonValue.Create(k)).ToArray());
			if(scripts.Count > 0) {
				warnings.Add((JsonNode)("Scripts are loaded: a mapping session must run none. Unload them with unload_script (list_scripts names them)."));
			}

			CpuType cpu = GetPrimaryCpuType();
			JsonObject result = new JsonObject() {
				["ok"] = (isOriginal || rebuilt) && mapLoaded && scripts.Count == 0,
				["game"] = game,
				["region"] = region,
				["title"] = regions[region]?["title"]?.DeepClone(),
				["rom"] = rom,
				["sha1Matches"] = isOriginal,
				["rebuilt"] = !isOriginal,
				["map"] = map,
				["scriptsLoaded"] = scripts,
				["mappingSession"] = _mappingRecorder?.IsRunning == true,
				["serverVersion"] = ServerVersion,
				["frame"] = Num(GetFrameCount(cpu)),
				["paused"] = EmuApi.IsPaused(),
				["warnings"] = warnings
			};
			return Json(result);
		}

		// ---------------------------------------------------------------------------------------------
		// call
		// ---------------------------------------------------------------------------------------------

		/// <summary>8 or 16 (or true = 8-bit, false = 16-bit); null when not given.</summary>
		private static bool? ParseWidthArg(JsonElement args, string name)
		{
			if(!TryGetProperty(args, name, out JsonElement v) || v.ValueKind == JsonValueKind.Null) {
				return null;
			}
			string text = v.ValueKind switch {
				JsonValueKind.True => "8",
				JsonValueKind.False => "16",
				JsonValueKind.Number => v.GetInt32().ToString(CultureInfo.InvariantCulture),
				JsonValueKind.String => (v.GetString() ?? "").Trim(),
				_ => ""
			};
			return text switch {
				"8" or "1" => true,
				"16" or "0" => false,
				_ => throw new McpToolException("invalid_argument", $"{name} must be 8 or 16 (or true for 8-bit, false for 16-bit).")
			};
		}

		private static string Hex4(int value) => "0x" + (value & 0xFFFF).ToString("X4", CultureInfo.InvariantCulture);
		private static string Hex2(int value) => "0x" + (value & 0xFF).ToString("X2", CultureInfo.InvariantCulture);

		private static string FlagsText(byte p)
		{
			const string names = "NVMXDIZC";
			StringBuilder sb = new StringBuilder(8);
			for(int i = 0; i < 8; i++) {
				bool set = (p & (0x80 >> i)) != 0;
				sb.Append(set ? names[i] : char.ToLowerInvariant(names[i]));
			}
			return sb.ToString();
		}

		private JsonObject CallRegisters(CpuType cpu, SnesCpuState s)
		{
			byte p = (byte)s.PS;
			return new JsonObject() {
				["a"] = Hex4(s.A),
				["x"] = Hex4(s.X),
				["y"] = Hex4(s.Y),
				["d"] = Hex4(s.D),
				["dbr"] = Hex2(s.DBR),
				["sp"] = Hex4(s.SP),
				["pc"] = FormatCodeAddress(cpu, (s.K << 16) | s.PC),
				["p"] = Hex2(p),
				["flags"] = FlagsText(p),
				["m"] = (p & SnesFlagM) != 0 ? 8 : 16,
				["xflag"] = (p & SnesFlagX) != 0 ? 8 : 16,
				["carry"] = (p & 0x01) != 0
			};
		}

		/// <summary>A CPU address from a number, a "0x..."/"$..."/"BB:AAAA" string or a label. Label length in labelLength (1 for addresses).</summary>
		private int ResolveDataAddress(JsonElement value, CpuType cpu, out string? label, out int labelLength)
		{
			if(value.ValueKind == JsonValueKind.String) {
				return ResolveDataAddress(value.GetString() ?? "", cpu, out label, out labelLength);
			}
			label = null;
			labelLength = 1;
			return ParseCpuAddress(value);
		}

		private int ResolveDataAddress(string key, CpuType cpu, out string? label, out int labelLength)
		{
			label = null;
			labelLength = 1;
			{
				string text = key.Trim();
				CodeLabel? found = text.Length > 0 && !text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("$") ? LabelManager.GetLabel(text) : null;
				if(found != null) {
					AddressInfo rel = DebugApi.GetRelativeAddress(found.GetAbsoluteAddress(), cpu);
					if(rel.Address < 0) {
						throw new McpToolException("unmapped", $"Label {text} is not mapped into the {cpu} address space right now.");
					}
					label = found.Label;
					labelLength = Math.Max(1, (int)found.Length);
					return rel.Address;
				}
				try {
					return ParseCpuAddress(text);
				} catch(InvalidOperationException) {
					throw new McpToolException("unknown_label", $"'{text}' is neither a label (load_gaia_db or open first) nor an address.");
				}
			}
		}

		private void RefuseRomWrite(CpuType cpu, int address, int length, string what)
		{
			MemoryType prg = cpu.GetPrgRomMemoryType();
			for(int i = 0; i < length; i++) {
				AddressInfo abs = DebugApi.GetAbsoluteAddress(new AddressInfo() { Address = address + i, Type = cpu.ToMemoryType() });
				if(abs.Type == prg && abs.Address >= 0) {
					throw new McpToolException("invalid_argument", $"mem {what} ({FormatCodeAddress(cpu, address + i)}) is ROM: a save state does not undo ROM writes, so call does not write it. Use assemble to patch code.");
				}
			}
		}

		private static byte[] CallMemValue(JsonElement value, string key)
		{
			switch(value.ValueKind) {
				case JsonValueKind.Number: {
					int b = value.GetInt32();
					if(b < 0 || b > 0xFF) {
						throw new McpToolException("invalid_argument", $"mem {key}: a number is one byte (0-255). For a word use {{\"value\": {b}, \"size\": 2}} or a byte array.");
					}
					return new[] { (byte)b };
				}
				case JsonValueKind.Array:
					return value.EnumerateArray().Select(e => {
						int b = e.GetInt32();
						if(b < 0 || b > 0xFF) {
							throw new McpToolException("invalid_argument", $"mem {key}: array items are bytes (0-255).");
						}
						return (byte)b;
					}).ToArray();
				case JsonValueKind.Object: {
					int v = ParseOffsetArg(value, "value") ?? throw new McpToolException("invalid_argument", $"mem {key}: an object needs value (and size 1-4).");
					int size = Math.Clamp(GetOptionalInt(value, "size") ?? 1, 1, 4);
					byte[] bytes = new byte[size];
					for(int i = 0; i < size; i++) {
						bytes[i] = (byte)((v >> (8 * i)) & 0xFF);
					}
					return bytes;
				}
				default:
					throw new McpToolException("invalid_argument", $"mem {key}: give a byte, a byte array or {{value, size}}.");
			}
		}

		private sealed class CallRead
		{
			public required int Address;
			public required int Length;
			public string? Label;
			public byte[] Before = Array.Empty<byte>();
		}

		private static JsonObject ReadNode(CpuType cpu, CallRead r, byte[] after)
		{
			JsonObject node = new JsonObject() {
				["address"] = FormatCodeAddress(cpu, r.Address),
				["label"] = r.Label,
				["length"] = r.Length,
				["before"] = BytesText(r.Before),
				["after"] = BytesText(after),
				["changed"] = !r.Before.SequenceEqual(after)
			};
			if(r.Length <= 4) {
				long before = 0, value = 0;
				for(int i = r.Length - 1; i >= 0; i--) {
					before = (before << 8) | r.Before[i];
					value = (value << 8) | after[i];
				}
				node["valueBefore"] = before;
				node["value"] = value;
			}
			return node;
		}

		private byte[] ReadCpuBytes(CpuType cpu, int address, int length)
		{
			return DebugApi.GetMemoryValues(cpu.ToMemoryType(), (uint)address, (uint)(address + length - 1));
		}

		private McpToolResult ToolCall(JsonElement args)
		{
			CpuType cpu = GetPrimaryCpuType();
			if(cpu != CpuType.Snes) {
				throw new McpToolException("unsupported", "call runs 65816 routines of the main CPU: SNES games only.");
			}
			bool hasTarget = TryGetProperty(args, "label", out _) || TryGetProperty(args, "address", out _) || TryGetProperty(args, "prgOffset", out _);
			if(!hasTarget) {
				throw new McpToolException("invalid_argument", "Give the routine: label, address or prgOffset.");
			}
			int target = ResolveCodeStart(args, cpu, out _);
			int maxInstructions = Math.Clamp(GetOptionalInt(args, "maxInstructions") ?? 1000000, 1, 100000000);
			int timeoutMs = Math.Clamp(GetOptionalInt(args, "timeoutMs") ?? 10000, 100, 600000);

			// Parse everything before the state is touched.
			bool? m8 = ParseWidthArg(args, "m");
			bool? x8 = ParseWidthArg(args, "xflag");
			bool? carry = GetOptionalBool(args, "carry");
			int? a = ParseOffsetArg(args, "a");
			int? x = ParseOffsetArg(args, "x");
			int? y = ParseOffsetArg(args, "y");
			int? dbr = ParseOffsetArg(args, "dbr");
			int? d = ParseOffsetArg(args, "d");

			List<(int Address, byte[] Bytes, string Key, string? Label)> writes = new List<(int, byte[], string, string?)>();
			if(TryGetProperty(args, "mem", out JsonElement mem) && mem.ValueKind != JsonValueKind.Null) {
				if(mem.ValueKind != JsonValueKind.Object) {
					throw new McpToolException("invalid_argument", "mem is an object: {address or label: byte | [bytes] | {value, size}}.");
				}
				foreach(JsonProperty item in mem.EnumerateObject()) {
					int address = ResolveDataAddress(item.Name, cpu, out string? label, out _);
					byte[] bytes = CallMemValue(item.Value, item.Name);
					RefuseRomWrite(cpu, address, bytes.Length, item.Name);
					writes.Add((address, bytes, item.Name, label));
				}
			}
			List<CallRead> reads = new List<CallRead>();
			if(TryGetProperty(args, "read", out JsonElement read) && read.ValueKind != JsonValueKind.Null) {
				if(read.ValueKind != JsonValueKind.Array) {
					throw new McpToolException("invalid_argument", "read is an array: addresses, labels or {address|label, length}.");
				}
				foreach(JsonElement item in read.EnumerateArray()) {
					int address, length;
					string? label;
					if(item.ValueKind == JsonValueKind.Object) {
						JsonElement where = TryGetProperty(item, "label", out JsonElement l) ? l : TryGetProperty(item, "address", out JsonElement ad) ? ad
							: throw new McpToolException("invalid_argument", "A read item object needs address or label.");
						address = ResolveDataAddress(where, cpu, out label, out int labelLength);
						length = GetOptionalInt(item, "length") ?? labelLength;
					} else {
						address = ResolveDataAddress(item, cpu, out label, out int labelLength);
						length = labelLength;
					}
					if(length < 1 || length > CallMaxReadBytes) {
						throw new McpToolException("invalid_argument", $"A read is 1 to {CallMaxReadBytes} bytes.");
					}
					reads.Add(new CallRead() { Address = address, Length = length, Label = label });
				}
			}

			bool wasPaused = EmuApi.IsPaused();
			EnsurePaused(2000);
			SnesCpuState paused = DebugApi.GetCpuState<SnesCpuState>(cpu);
			if(paused.EmulationMode) {
				throw new McpToolException("emulation_mode", "The CPU is in 6502 emulation mode (the console has just been reset): let the game boot first.");
			}

			string restoreState = Path.Combine(McpInstance.TempDir, $"mcp_call_{Guid.NewGuid():N}.mss");
			string entryState = Path.Combine(McpInstance.TempDir, $"mcp_call_{Guid.NewGuid():N}_entry.mss");
			EmuApi.SaveStateFile(restoreState);
			JsonObject result = new JsonObject() {
				["routine"] = CodeName(cpu, target),
				["address"] = FormatCodeAddress(cpu, target)
			};
			// A frame step pauses inside an instruction; a save state holds the console at the end of that instruction.
			// Load it back first, so the routine starts at an instruction boundary and "before" is the state that is put back.
			EmuApi.LoadStateFile(restoreState);
			SnesCpuState before = DebugApi.GetCpuState<SnesCpuState>(cpu);
			if(before.PC != paused.PC || before.K != paused.K || before.CycleCount != paused.CycleCount) {
				result["pausedMidInstruction"] = $"The emulator was paused inside an instruction (a frame step stops there; PC read {FormatCodeAddress(cpu, (paused.K << 16) | paused.PC)}); " +
					$"the state put back is the one at the end of that instruction ({FormatCodeAddress(cpu, (before.K << 16) | before.PC)}), where it would have gone on anyway.";
			}
			long frameBefore = GetFrameCount(cpu);
			MappingNoteCpuStateWrite();

			try {
				// Memory first: the JSL frame below may lie in the same page.
				JsonArray written = new JsonArray();
				foreach((int address, byte[] bytes, string key, string? label) in writes) {
					DebugApi.SetMemoryValues(cpu.ToMemoryType(), (uint)address, bytes, bytes.Length);
					written.Add((JsonNode)new JsonObject() { ["address"] = FormatCodeAddress(cpu, address), ["label"] = label, ["bytes"] = BytesText(bytes) });
				}

				SnesCpuState s = before;
				JsonObject given = new JsonObject();
				JsonObject left = new JsonObject();
				byte p = (byte)s.PS;
				if(m8 != null) { p = (byte)(m8.Value ? p | SnesFlagM : p & ~SnesFlagM); given["m"] = m8.Value ? 8 : 16; } else { left["m"] = (p & SnesFlagM) != 0 ? 8 : 16; }
				if(x8 != null) { p = (byte)(x8.Value ? p | SnesFlagX : p & ~SnesFlagX); given["xflag"] = x8.Value ? 8 : 16; } else { left["xflag"] = (p & SnesFlagX) != 0 ? 8 : 16; }
				if(carry != null) { p = (byte)(carry.Value ? p | 0x01 : p & ~0x01); given["carry"] = carry.Value; } else { left["carry"] = (p & 0x01) != 0; }
				bool index8 = (p & SnesFlagX) != 0;
				if(a != null) { s.A = (ushort)(a.Value & 0xFFFF); given["a"] = Hex4(s.A); } else { left["a"] = Hex4(s.A); }
				if(x != null) { s.X = (ushort)(x.Value & 0xFFFF); given["x"] = Hex4(s.X); } else { left["x"] = Hex4(s.X); }
				if(y != null) { s.Y = (ushort)(y.Value & 0xFFFF); given["y"] = Hex4(s.Y); } else { left["y"] = Hex4(s.Y); }
				if(index8) {
					// With 8-bit index registers the CPU keeps their high bytes at zero.
					s.X &= 0xFF;
					s.Y &= 0xFF;
				}
				if(dbr != null) { s.DBR = (byte)(dbr.Value & 0xFF); given["dbr"] = Hex2(s.DBR); } else { left["dbr"] = Hex2(s.DBR); }
				if(d != null) { s.D = (ushort)(d.Value & 0xFFFF); given["d"] = Hex4(s.D); } else { left["d"] = Hex4(s.D); }
				left["otherFlags"] = FlagsText(p).Remove(2, 2).Remove(5, 1); // n v d i z as they were (m, x and c are listed on their own)
				left["sp"] = Hex4(s.SP);
				s.PS = (SnesCpuFlags)p;

				// A JSL frame with the current PC as the return address: RTL pops three bytes, RTS the lower two.
				ushort sp0 = s.SP;
				int returnPc = before.PC;
				int pushed = (returnPc - 1) & 0xFFFF;
				MemoryType bus = cpu.ToMemoryType();
				DebugApi.SetMemoryValue(bus, sp0, before.K);
				DebugApi.SetMemoryValue(bus, (uint)((sp0 - 1) & 0xFFFF), (byte)(pushed >> 8));
				DebugApi.SetMemoryValue(bus, (uint)((sp0 - 2) & 0xFFFF), (byte)pushed);
				ushort spEntry = (ushort)(sp0 - 3);
				s.SP = spEntry;
				s.K = (byte)((target >> 16) & 0xFF);
				s.PC = (ushort)(target & 0xFFFF);
				s.StopState = SnesCpuStopState.Running;
				DebugApi.SetCpuState(s, cpu);

				foreach(CallRead r in reads) {
					r.Before = ReadCpuBytes(cpu, r.Address, r.Length);
				}
				SnesCpuState entry = DebugApi.GetCpuState<SnesCpuState>(cpu);
				EmuApi.SaveStateFile(entryState);

				string condition = $"sp > ${spEntry:X4}";
				DebugApi.EvaluateExpression(condition, cpu, out EvalResultType conditionType, false);
				if(conditionType == EvalResultType.Invalid) {
					throw new McpToolException("internal", $"The return condition '{condition}' is not a valid expression.");
				}
				InteropBreakpoint returnBreak = MakeExecBreakpoint(cpu, 0);
				returnBreak.StartAddress = 0;
				returnBreak.EndAddress = 0xFFFFFF;
				byte[] conditionBytes = Encoding.UTF8.GetBytes(condition);
				Array.Copy(conditionBytes, returnBreak.Condition, conditionBytes.Length);

				bool Returned(SnesCpuState st) => st.SP > spEntry;

				using(new TempBreakpointScope(this, returnBreak)) {
					StepOutcome run = RunStep(cpu, maxInstructions, StepType.Step, timeoutMs);
					SnesCpuState after = DebugApi.GetCpuState<SnesCpuState>(cpu);
					bool returned = Returned(after);
					int popped = after.SP - spEntry;

					result["returned"] = returned;
					if(returned) {
						result["returnKind"] = popped == 2 ? "rts" : popped == 3 ? "rtl" : $"stack (+{popped} bytes)";
						bool backHome = after.PC == returnPc && (popped == 2 || after.K == before.K);
						result["returnedTo"] = FormatCodeAddress(cpu, (after.K << 16) | after.PC);
						if(!backHome) {
							result["note"] = "The routine left by another way than RTS/RTL to the pushed address (it pulled the return address itself, or jumped elsewhere): returnedTo is where the stack level was regained.";
						}
					} else {
						result["stopReason"] = run.StopReason == "done" ? "maxInstructions" : run.StopReason;
						result["stoppedAt"] = FormatCodeAddress(cpu, (after.K << 16) | after.PC);
						result["stoppedIn"] = CodeName(cpu, (after.K << 16) | after.PC);
					}
					if(run.StopReason == "break" && run.HasBreak) {
						result["break"] = run.Break.Source.ToString();
					}
					result["registers"] = CallRegisters(cpu, after);
					result["given"] = given;
					result["leftAsItWas"] = left;
					result["entry"] = CallRegisters(cpu, entry);
					result["memWritten"] = written;
					JsonArray readNodes = new JsonArray();
					foreach(CallRead r in reads) {
						readNodes.Add((JsonNode)ReadNode(cpu, r, ReadCpuBytes(cpu, r.Address, r.Length)));
					}
					result["read"] = readNodes;
					result["cycles"] = Num((long)(after.CycleCount - entry.CycleCount));
					result["framesCrossed"] = Num(GetFrameCount(cpu) - frameBefore);
					result["elapsedMs"] = Num(run.ElapsedMs);

					// The exact instruction count: from the entry state, the smallest step count after which the stack level is regained.
					if(returned) {
						Stopwatch countWatch = Stopwatch.StartNew();
						int budgetMs = Math.Max(2000, timeoutMs);
						bool Probe(int n)
						{
							EmuApi.LoadStateFile(entryState);
							int remaining = Math.Max(1, budgetMs - (int)countWatch.ElapsedMilliseconds);
							StepOutcome o = RunStep(cpu, n, StepType.Step, remaining);
							if(o.StopReason == "timeout") {
								throw new TimeoutException();
							}
							return Returned(DebugApi.GetCpuState<SnesCpuState>(cpu));
						}
						try {
							int low = 0, high = 1;
							while(!Probe(high)) {
								low = high;
								high = (int)Math.Min((long)high * 2, maxInstructions);
							}
							while(high - low > 1) {
								int mid = low + (high - low) / 2;
								if(Probe(mid)) high = mid; else low = mid;
							}
							result["instructions"] = high;
						} catch(TimeoutException) {
							result["instructions"] = null;
							result["instructionsNote"] = "The count did not finish within timeoutMs.";
						}
					} else {
						result["instructions"] = null;
					}
				}
			} finally {
				try { EmuApi.LoadStateFile(restoreState); } catch { }
				try { File.Delete(restoreState); } catch { }
				try { File.Delete(entryState); } catch { }
			}

			SnesCpuState restored = DebugApi.GetCpuState<SnesCpuState>(cpu);
			result["stateRestored"] = restored.PC == before.PC && restored.K == before.K && restored.SP == before.SP && restored.A == before.A &&
				restored.X == before.X && restored.Y == before.Y && restored.PS == before.PS && GetFrameCount(cpu) == frameBefore;
			if(!wasPaused) {
				DebugApi.ResumeExecution();
				EmuApi.Resume();
			}
			return Json(result);
		}
	}
}
