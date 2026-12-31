using Mesen.Debugger;
using Mesen.Debugger.Labels;
using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mesen.Mcp
{
	/// <summary>
	/// Link to a GaiaLabs game database (the gaia-games checkout).
	///
	/// gaia-kit stays the one source of the documented asm: get_gaia_asm reads its extract (local/&lt;game&gt;/extracted/&lt;region&gt;,
	/// every instruction tagged "; {file offset}") instead of rendering the database a second time. load_gaia_db imports the
	/// names, RAM mnemonics and comments as Mesen labels, so breakpoints, call stacks, traces and the static disassembly speak
	/// the map's names. get_run_facts compares what the run (or a loaded code/data log) shows with the map: the M/X each
	/// instruction ran with against overrides.json, and the entry points the log saw. Nothing here writes the database.
	/// </summary>
	internal sealed partial class McpToolService
	{
		private string? _gaiaRoot;
		private string? _gaiaGame;
		private string? _gaiaRegion;
		private GaiaExtractIndex? _gaiaIndex;
		private static readonly Regex GaiaOffsetTag = new Regex(@";\s*\{(\d+)\}", RegexOptions.Compiled);

		private sealed class GaiaExtractIndex
		{
			public required string Directory;
			public required DateTime NewestWriteUtc;
			public required int FileCount;
			public required int[] Offsets;
			public required (int File, int Line)[] Places;
			public required string[] Files;
		}

		private void AddGaiaTools(Dictionary<string, McpToolDefinition> tools)
		{
			static JsonObject addressSchema() => new JsonObject() { ["description"] = "CPU address: number or \"BB:AAAA\" string" };

			AddTool(tools, "load_gaia_db",
				"Import a GaiaLabs game map (the gaia-games checkout) as labels: names (regions/<region>/names/*.json, ROM offset -> name), RAM and register names (mnemonics.json) " +
				"and inline comments (notes/<region>/comments/*.json); with notes also the part notes. game and region default to the map whose sha1 matches the loaded ROM. " +
				"root is the gaia-games folder (default: GAIA_GAMES_DIR, else the working directory or a parent of it). Labels then appear in disassemble, trace_code, " +
				"call stacks, breakpoints and resolve_address, and get_gaia_asm / get_run_facts use this game. Read-only: the map is never written. " +
				"The reply says whether the loaded ROM is the region's original (romIsOriginal, by the sha1 of game.json) and has a warning when it is not (a rebuilt or patched ROM): " +
				"to map, use open, which loads the original.",
				ObjectSchema(
					("root", StringSchema("gaia-games folder"), false),
					("game", StringSchema("Game id (folder under games/), default: matched by the ROM's sha1"), false),
					("region", StringSchema("Region (us, jp, ...), default: matched by the ROM's sha1"), false),
					("notes", BooleanSchema("Also put the part notes into the label comments (default false: they are long)"), false),
					("replace", BooleanSchema("Remove all existing labels first (default true)"), false)
				), ToolLoadGaiaDb);

			AddTool(tools, "get_gaia_asm",
				"The documented asm of the gaia extract (local/<game>/extracted/<region>) at an address: the routine (or part) around it, with its notes, names and comments, " +
				"exactly as gaia-kit wrote it, plus the file's defines. Give address, prgOffset or label (default: the current PC). " +
				"When the place is not in the extract (still Binary, or not extracted yet) it says so; then use disassemble or trace_code (format gaialabs). " +
				"It also says when the extract is older than the map (run npm run extract <game> <region> in gaia-games). Uses the game from load_gaia_db unless root/game/region are given.",
				ObjectSchema(
					("address", addressSchema(), false),
					("prgOffset", new JsonObject() { ["description"] = "ROM file offset (number, or \"0x...\")" }, false),
					("label", StringSchema("Label"), false),
					("lines", IntegerSchema("Return this many lines around the place instead of the whole routine"), false),
					("maxLines", IntegerSchema("Cap for a routine (default 400)"), false),
					("root", StringSchema("gaia-games folder"), false),
					("game", StringSchema("Game id"), false),
					("region", StringSchema("Region"), false),
					("extractDir", StringSchema("Extract folder, when it is not <root>/local/<game>/extracted/<region> (GAIA_LOCAL)"), false)
				), ToolGetGaiaAsm);

			AddTool(tools, "get_run_facts",
				"65816: what the run, or a loaded code/data log (load_cdl), shows about a ROM range, next to the gaia map: " +
				"each executed instruction's M/X (from the log) checked against overrides.json (agrees, differs, not run); " +
				"places where the logged M/X differs from what the instruction before would leave (after a call, or after a fall-through: an override candidate); " +
				"and the entry points and jump targets the log saw, with their names and M/X. A log merges every run: an instruction that ran 8-bit and 16-bit shows as 8-bit. " +
				"Candidates only: nothing is written to the map. Range: start/end as decimal ROM offsets (end exclusive), as in blocks.json, or a bank (\"bank\": \"0A\").",
				ObjectSchema(
					("start", new JsonObject() { ["description"] = "Start ROM offset (number or \"0x...\")" }, false),
					("end", new JsonObject() { ["description"] = "End ROM offset, exclusive" }, false),
					("bank", StringSchema("A 64 KB ROM bank in hex (00-3F), instead of start/end"), false),
					("max", IntegerSchema("Rows per list (default 200, max 2000)"), false),
					("root", StringSchema("gaia-games folder"), false),
					("game", StringSchema("Game id"), false),
					("region", StringSchema("Region"), false)
				), ToolGetRunFacts);
		}

		// ---------------------------------------------------------------------------------------------
		// Locating the map
		// ---------------------------------------------------------------------------------------------

		private static bool IsGaiaRoot(string dir) => Directory.Exists(Path.Combine(dir, "games")) && Directory.EnumerateFiles(Path.Combine(dir, "games"), "game.json", SearchOption.AllDirectories).Any();

		private string ResolveGaiaRoot(string? root)
		{
			if(!string.IsNullOrWhiteSpace(root)) {
				string full = Path.GetFullPath(root);
				if(!IsGaiaRoot(full)) {
					throw new McpToolException("not_found", $"{full} has no games/<game>/game.json: give the gaia-games folder.");
				}
				return full;
			}
			if(_gaiaRoot != null) {
				return _gaiaRoot;
			}
			string? env = Environment.GetEnvironmentVariable("GAIA_GAMES_DIR");
			if(!string.IsNullOrWhiteSpace(env) && IsGaiaRoot(env)) {
				return Path.GetFullPath(env);
			}
			for(DirectoryInfo? dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent) {
				if(IsGaiaRoot(dir.FullName)) {
					return dir.FullName;
				}
			}
			throw new McpToolException("not_found", "No gaia-games folder found: pass root (the gaia-games checkout), set GAIA_GAMES_DIR, or start the server in that folder.");
		}

		/// <summary>Finds game and region: the given ones, the ones loaded before, or the map whose sha1 matches the loaded ROM.</summary>
		private (string Game, string Region, JsonObject GameJson) ResolveGaiaGame(string root, string? game, string? region)
		{
			game ??= root == _gaiaRoot ? _gaiaGame : null;
			region ??= root == _gaiaRoot && game == _gaiaGame ? _gaiaRegion : null;

			if(game == null || region == null) {
				HashSet<string> romSha1 = CurrentRomSha1s();
				foreach(string gameJsonPath in Directory.EnumerateDirectories(Path.Combine(root, "games")).Select(d => Path.Combine(d, "game.json")).Where(File.Exists)) {
					JsonObject? json = JsonNode.Parse(File.ReadAllText(gameJsonPath)) as JsonObject;
					if(json?["regions"] is not JsonObject regions) {
						continue;
					}
					foreach(KeyValuePair<string, JsonNode?> r in regions) {
						string? sha1 = r.Value?["sha1"]?.GetValue<string>()?.ToLowerInvariant();
						string id = Path.GetFileName(Path.GetDirectoryName(gameJsonPath)!);
						if(sha1 != null && romSha1.Contains(sha1) && (game == null || game == id) && (region == null || region == r.Key)) {
							return (id, r.Key, json);
						}
					}
				}
				if(game == null) {
					throw new McpToolException("not_found", "No game in " + Path.Combine(root, "games") + " has the loaded ROM's sha1. Pass game and region.");
				}
			}

			string path = Path.Combine(root, "games", game, "game.json");
			if(!File.Exists(path)) {
				throw new McpToolException("not_found", $"No game '{game}' in {Path.Combine(root, "games")}.");
			}
			JsonObject gameJson = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
			if(region == null) {
				region = (gameJson["regions"] as JsonObject)?.Select(r => r.Key).FirstOrDefault() ?? throw new McpToolException("not_found", $"{path} lists no regions.");
			}
			return (game, region, gameJson);
		}

		private HashSet<string> CurrentRomSha1s()
		{
			HashSet<string> result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			string? fileSha1 = GetCurrentRomIdentity()?.FileSha1;
			if(fileSha1 != null) {
				result.Add(fileSha1);
			}
			try {
				CpuType cpu = GetPrimaryCpuType();
				MemoryType prg = cpu.GetPrgRomMemoryType();
				int size = DebugApi.GetMemorySize(prg);
				if(size > 0) {
					result.Add(Convert.ToHexString(SHA1.HashData(DebugApi.GetMemoryValues(prg, 0, (uint)size - 1))).ToLowerInvariant());
				}
			} catch(Exception) {
			}
			return result;
		}

		/// <summary>A file of the region, or of the region it extends (game.json "extends").</summary>
		private static string? GaiaRegionPath(string root, string game, string region, JsonObject gameJson, params string[] parts)
		{
			HashSet<string> seen = new HashSet<string>();
			string? current = region;
			while(current != null && seen.Add(current)) {
				string path = Path.Combine(new[] { root, "games", game, "regions", current }.Concat(parts).ToArray());
				if(File.Exists(path) || Directory.Exists(path)) {
					return path;
				}
				current = gameJson["regions"]?[current]?["extends"]?.GetValue<string>();
			}
			return null;
		}

		private static string? GaiaNotesPath(string root, string game, string region, JsonObject gameJson, string kind)
		{
			HashSet<string> seen = new HashSet<string>();
			string? current = region;
			while(current != null && seen.Add(current)) {
				string path = Path.Combine(root, "games", game, "notes", current, kind);
				if(Directory.Exists(path)) {
					return path;
				}
				current = gameJson["regions"]?[current]?["extends"]?.GetValue<string>();
			}
			return null;
		}

		private static IEnumerable<KeyValuePair<string, string>> ReadStringMap(string path)
		{
			JsonObject? obj = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
			if(obj == null) {
				yield break;
			}
			foreach(KeyValuePair<string, JsonNode?> item in obj) {
				if(item.Value is JsonValue value && value.TryGetValue(out string? text) && text != null) {
					yield return new KeyValuePair<string, string>(item.Key, text);
				}
			}
		}

		// ---------------------------------------------------------------------------------------------
		// load_gaia_db
		// ---------------------------------------------------------------------------------------------

		private McpToolResult ToolLoadGaiaDb(JsonElement args)
		{
			string root = ResolveGaiaRoot(GetOptionalString(args, "root"));
			(string game, string region, JsonObject gameJson) = ResolveGaiaGame(root, GetOptionalString(args, "game"), GetOptionalString(args, "region"));
			bool withNotes = GetOptionalBool(args, "notes") ?? false;
			bool replace = GetOptionalBool(args, "replace") ?? true;
			return Json(LoadGaiaDbCore(root, game, region, gameJson, withNotes, replace));
		}

		/// <summary>Imports the map of one game and region as labels (load_gaia_db, open). Warns when the loaded ROM is not the region's original.</summary>
		private JsonObject LoadGaiaDbCore(string root, string game, string region, JsonObject gameJson, bool withNotes, bool replace)
		{
			CpuType cpu = GetPrimaryCpuType();
			MemoryType prgType = cpu.GetPrgRomMemoryType();
			MemoryType ramType = cpu.GetSystemRamType();
			int prgSize = DebugApi.GetMemorySize(prgType);

			Dictionary<(MemoryType, uint), CodeLabel> byAddress = new Dictionary<(MemoryType, uint), CodeLabel>();
			HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
			int renamed = 0, duplicates = 0, outside = 0, skipped = 0, nameCount = 0, ramCount = 0, commentCount = 0, noteCount = 0;

			string Clean(string name)
			{
				string clean = LabelManager.InvalidLabelRegex.Replace(name.Trim(), "_");
				if(clean.Length == 0 || char.IsDigit(clean[0])) {
					clean = "_" + clean;
				}
				if(clean != name) {
					renamed++;
				}
				return clean;
			}

			CodeLabel Get(MemoryType type, uint address)
			{
				if(!byAddress.TryGetValue((type, address), out CodeLabel? label)) {
					label = new CodeLabel() { Address = address, MemoryType = type, Length = 1 };
					byAddress[(type, address)] = label;
				}
				return label;
			}

			void Name(MemoryType type, uint address, string name)
			{
				string clean = Clean(name);
				CodeLabel label = Get(type, address);
				if(label.Label.Length > 0) {
					return;
				}
				if(!names.Add(clean)) {
					duplicates++;
					return;
				}
				label.Label = clean;
			}

			// Names: ROM offset -> name.
			string? namesDir = GaiaRegionPath(root, game, region, gameJson, "names");
			if(namesDir != null) {
				foreach(string file in Directory.EnumerateFiles(namesDir, "*.json").OrderBy(f => f, StringComparer.Ordinal)) {
					foreach(KeyValuePair<string, string> item in ReadStringMap(file)) {
						if(!int.TryParse(item.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int offset) || item.Value.Length == 0) {
							skipped++;
							continue;
						}
						if(offset < 0 || offset >= prgSize) {
							outside++;
							continue;
						}
						Name(prgType, (uint)offset, item.Value);
						nameCount++;
					}
				}
			}

			// Mnemonics: RAM ($0000-$1FFF, $7E0000-$7FFFFF) and registers ($2000-$7FFF) -> name.
			string? mnemonicsPath = GaiaRegionPath(root, game, region, gameJson, "mnemonics.json");
			if(mnemonicsPath != null) {
				foreach(KeyValuePair<string, string> item in ReadStringMap(mnemonicsPath)) {
					if(!int.TryParse(item.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int address) || item.Value.Length == 0) {
						skipped++;
						continue;
					}
					if(address < 0x2000) {
						Name(ramType, (uint)address, item.Value);
					} else if(address >= 0x7E0000 && address < 0x800000) {
						Name(ramType, (uint)(address - 0x7E0000), item.Value);
					} else {
						AddressInfo abs = DebugApi.GetAbsoluteAddress(new AddressInfo() { Address = address, Type = cpu.ToMemoryType() });
						if(abs.Address < 0 || abs.Type == prgType) {
							outside++;
							continue;
						}
						Name(abs.Type, (uint)abs.Address, item.Value);
					}
					ramCount++;
				}
			}

			// Inline comments: ROM offset -> text.
			string? commentsDir = GaiaNotesPath(root, game, region, gameJson, "comments");
			if(commentsDir != null) {
				foreach(string file in Directory.EnumerateFiles(commentsDir, "*.json").OrderBy(f => f, StringComparer.Ordinal)) {
					foreach(KeyValuePair<string, string> item in ReadStringMap(file)) {
						if(!int.TryParse(item.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int offset) || offset < 0 || offset >= prgSize) {
							skipped++;
							continue;
						}
						Get(prgType, (uint)offset).Comment = item.Value;
						commentCount++;
					}
				}
			}

			// Part notes: name -> note (optional).
			if(withNotes) {
				string? partNotesDir = GaiaNotesPath(root, game, region, gameJson, "partNotes");
				Dictionary<string, CodeLabel> byName = byAddress.Values.Where(l => l.Label.Length > 0).ToDictionary(l => l.Label, StringComparer.Ordinal);
				if(partNotesDir != null) {
					foreach(string file in Directory.EnumerateFiles(partNotesDir, "*.json")) {
						foreach(KeyValuePair<string, string> item in ReadStringMap(file)) {
							if(byName.TryGetValue(item.Key, out CodeLabel? label)) {
								label.Comment = label.Comment.Length > 0 ? item.Value + "\n" + label.Comment : item.Value;
								noteCount++;
							}
						}
					}
				}
			}

			if(replace) {
				foreach(CodeLabel existing in LabelManager.GetAllLabels()) {
					LabelManager.DeleteLabel(existing, false);
				}
				DebugApi.ClearLabels();
			}
			List<CodeLabel> labels = byAddress.Values.Where(l => l.Label.Length > 0 || l.Comment.Length > 0).ToList();
			LabelManager.SetLabels(labels, false);

			_gaiaRoot = root;
			_gaiaGame = game;
			_gaiaRegion = region;
			_gaiaIndex = null;

			JsonObject result = new JsonObject() {
				["root"] = root,
				["game"] = game,
				["region"] = region,
				["names"] = nameCount,
				["ramAndRegisterNames"] = ramCount,
				["comments"] = commentCount,
				["partNotes"] = withNotes ? noteCount : null,
				["labelsLoaded"] = labels.Count,
				["renamed"] = renamed,
				["duplicateNames"] = duplicates,
				["outsideRom"] = outside,
				["skipped"] = skipped,
				["replaced"] = replace,
				["extractDir"] = GaiaExtractDir(root, game, region, null),
				["note"] = "Names are the map's as of its files on disk. Reload after the map changes."
			};
			GaiaRomCheck check = CheckGaiaRom(gameJson, region);
			result["romSha1"] = check.LoadedSha1;
			result["originalSha1"] = check.ExpectedSha1;
			result["romIsOriginal"] = check.IsOriginal;
			if(check.IsOriginal == false) {
				result["warning"] = $"The loaded ROM (sha1 {check.LoadedSha1 ?? "unknown"}) is not the original of {game} {region} (sha1 {check.ExpectedSha1}): a rebuilt, patched or other ROM. " +
					"The names are placed by ROM offset, so they fit it only where it keeps the original's layout. For mapping, load the original (the open tool does it).";
			}
			return result;
		}

		// ---------------------------------------------------------------------------------------------
		// get_gaia_asm
		// ---------------------------------------------------------------------------------------------

		private static string GaiaExtractDir(string root, string game, string region, string? extractDir)
		{
			if(!string.IsNullOrWhiteSpace(extractDir)) {
				return Path.GetFullPath(extractDir);
			}
			string local = Path.Combine(root, "local");
			string envFile = Path.Combine(root, ".env.local");
			if(File.Exists(envFile)) {
				foreach(string line in File.ReadLines(envFile)) {
					string t = line.Trim();
					if(t.StartsWith("GAIA_LOCAL=", StringComparison.Ordinal)) {
						string value = t.Substring("GAIA_LOCAL=".Length).Trim().Trim('"');
						if(value.Length > 0) {
							local = Path.IsPathRooted(value) ? value : Path.Combine(root, value);
						}
					}
				}
			}
			return Path.Combine(local, game, "extracted", region);
		}

		private GaiaExtractIndex GetGaiaIndex(string dir)
		{
			if(!Directory.Exists(dir)) {
				throw new McpToolException("not_found", $"No extract at {dir}. Run npm run extract <game> <region> in gaia-games first.");
			}
			string[] files = Directory.EnumerateFiles(dir, "*.asm", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).ToArray();
			DateTime newest = files.Length > 0 ? files.Max(f => File.GetLastWriteTimeUtc(f)) : DateTime.MinValue;
			if(_gaiaIndex != null && _gaiaIndex.Directory == dir && _gaiaIndex.NewestWriteUtc == newest && _gaiaIndex.FileCount == files.Length) {
				return _gaiaIndex;
			}

			List<(int Offset, int File, int Line)> entries = new List<(int, int, int)>();
			for(int f = 0; f < files.Length; f++) {
				int lineNo = 0;
				foreach(string line in File.ReadLines(files[f])) {
					Match m = GaiaOffsetTag.Match(line);
					if(m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int offset)) {
						entries.Add((offset, f, lineNo));
					}
					lineNo++;
				}
			}
			entries.Sort((a, b) => a.Offset.CompareTo(b.Offset));
			_gaiaIndex = new GaiaExtractIndex() {
				Directory = dir,
				NewestWriteUtc = newest,
				FileCount = files.Length,
				Offsets = entries.Select(e => e.Offset).ToArray(),
				Places = entries.Select(e => (e.File, e.Line)).ToArray(),
				Files = files
			};
			return _gaiaIndex;
		}

		private static DateTime NewestWrite(string path)
		{
			if(File.Exists(path)) {
				return File.GetLastWriteTimeUtc(path);
			}
			if(!Directory.Exists(path)) {
				return DateTime.MinValue;
			}
			DateTime newest = DateTime.MinValue;
			foreach(string file in Directory.EnumerateFiles(path, "*.json", SearchOption.AllDirectories)) {
				DateTime t = File.GetLastWriteTimeUtc(file);
				if(t > newest) newest = t;
			}
			return newest;
		}

		private McpToolResult ToolGetGaiaAsm(JsonElement args)
		{
			string root = ResolveGaiaRoot(GetOptionalString(args, "root"));
			(string game, string region, _) = ResolveGaiaGame(root, GetOptionalString(args, "game"), GetOptionalString(args, "region"));
			string dir = GaiaExtractDir(root, game, region, GetOptionalString(args, "extractDir"));
			CpuType cpu = GetPrimaryCpuType();

			int cpuAddress = -1;
			int offset;
			int? prg = ParseOffsetArg(args, "prgOffset") ?? ParseOffsetArg(args, "offset");
			if(prg != null) {
				offset = prg.Value;
			} else {
				cpuAddress = ResolveCodeStart(args, cpu, out _);
				AddressInfo abs = DebugApi.GetAbsoluteAddress(new AddressInfo() { Address = cpuAddress, Type = cpu.ToMemoryType() });
				if(abs.Address < 0 || abs.Type != cpu.GetPrgRomMemoryType()) {
					throw new McpToolException("not_rom", $"{FormatCodeAddress(cpu, cpuAddress)} is not in the ROM ({abs.Type}); the extract only covers ROM.");
				}
				offset = abs.Address;
			}

			GaiaExtractIndex index = GetGaiaIndex(dir);
			JsonObject result = new JsonObject() {
				["game"] = game,
				["region"] = region,
				["prgOffset"] = offset,
				["prgOffsetHex"] = $"{offset:X6}",
				["cpu"] = cpuAddress >= 0 ? FormatCodeAddress(cpu, cpuAddress) : null
			};

			DateTime mapTime = new[] {
				NewestWrite(Path.Combine(root, "games", game, "regions", region)),
				NewestWrite(Path.Combine(root, "games", game, "notes", region))
			}.Max();
			if(mapTime > index.NewestWriteUtc) {
				result["stale"] = $"The map changed after the extract was written ({mapTime:u} > {index.NewestWriteUtc:u}): run npm run extract {game} {region} in gaia-games for the current names and notes.";
			}

			int pos = Array.BinarySearch(index.Offsets, offset);
			bool exact = pos >= 0;
			if(!exact) {
				pos = ~pos - 1;
			}
			if(pos < 0 || offset - index.Offsets[pos] > 16) {
				result["found"] = false;
				result["message"] = "This place is not in the extract (still Binary, data without offset tags, or not extracted yet). Use disassemble or trace_code with format gaialabs.";
				if(pos >= 0) {
					result["nearestBefore"] = new JsonObject() { ["prgOffset"] = index.Offsets[pos], ["file"] = Path.GetRelativePath(dir, index.Files[index.Places[pos].File]) };
				}
				return Json(result);
			}

			(int fileIndex, int lineIndex) = index.Places[pos];
			string[] lines = File.ReadAllLines(index.Files[fileIndex]);
			int first, last;
			int? around = GetOptionalInt(args, "lines");
			if(around != null) {
				int half = Math.Max(1, around.Value) / 2;
				first = Math.Max(0, lineIndex - half);
				last = Math.Min(lines.Length - 1, lineIndex + half);
			} else {
				int maxLines = Math.Clamp(GetOptionalInt(args, "maxLines") ?? 400, 20, 5000);
				// The routine: from its "Name {" line (with the comment lines above it) to the closing "}".
				first = lineIndex;
				while(first > 0 && !Regex.IsMatch(lines[first], @"^\S.*\{\s*$") && !Regex.IsMatch(lines[first], @"^\S.*\[\s*$")) {
					first--;
				}
				while(first > 0 && lines[first - 1].TrimStart().StartsWith(";")) {
					first--;
				}
				last = lineIndex;
				while(last < lines.Length - 1 && !Regex.IsMatch(lines[last], @"^[\}\]]")) {
					last++;
				}
				if(last - first + 1 > maxLines) {
					first = Math.Max(first, lineIndex - maxLines / 2);
					last = Math.Min(last, first + maxLines - 1);
					result["truncated"] = true;
				}
			}

			result["found"] = true;
			result["exact"] = exact;
			result["file"] = Path.GetRelativePath(dir, index.Files[fileIndex]).Replace('\\', '/');
			result["line"] = lineIndex + 1;
			result["firstLine"] = first + 1;
			string[] defines = lines.TakeWhile(l => !Regex.IsMatch(l, @"^\S.*[\{\[]\s*$")).Where(l => l.StartsWith("!") || l.StartsWith("?")).ToArray();
			if(defines.Length > 0) {
				result["defines"] = string.Join("\n", defines);
			}
			result["asm"] = string.Join("\n", lines.Skip(first).Take(last - first + 1));
			return Json(result);
		}

		// ---------------------------------------------------------------------------------------------
		// get_run_facts
		// ---------------------------------------------------------------------------------------------

		private McpToolResult ToolGetRunFacts(JsonElement args)
		{
			CpuType cpu = GetPrimaryCpuType();
			if(!IsSnesCpu(cpu)) {
				throw new McpToolException("unsupported", "get_run_facts reads 65816 M/X state: SNES games only.");
			}
			MemoryType prgType = cpu.GetPrgRomMemoryType();
			int prgSize = DebugApi.GetMemorySize(prgType);
			int max = Math.Clamp(GetOptionalInt(args, "max") ?? 200, 1, 2000);

			int start, end;
			string? bank = GetOptionalString(args, "bank");
			if(bank != null) {
				int b = Convert.ToInt32(bank.Trim().TrimStart('$'), 16) & 0x3F;
				start = b << 16;
				end = Math.Min(prgSize, start + 0x10000);
			} else {
				start = ParseOffsetArg(args, "start") ?? throw new McpToolException("invalid_argument", "Give start and end (ROM offsets) or bank.");
				end = ParseOffsetArg(args, "end") ?? Math.Min(prgSize, start + 0x10000);
			}
			start = Math.Clamp(start, 0, prgSize);
			end = Math.Clamp(end, start, prgSize);
			if(end - start > 0x80000) {
				throw new McpToolException("invalid_argument", "The range is limited to 512 KB per call.");
			}

			// The map's overrides, when a gaia game is known.
			Dictionary<int, JsonObject> overrides = new Dictionary<int, JsonObject>();
			string? mapNote = null;
			try {
				string root = ResolveGaiaRoot(GetOptionalString(args, "root"));
				(string game, string region, JsonObject gameJson) = ResolveGaiaGame(root, GetOptionalString(args, "game"), GetOptionalString(args, "region"));
				string? path = GaiaRegionPath(root, game, region, gameJson, "overrides.json");
				if(path != null && JsonNode.Parse(File.ReadAllText(path)) is JsonObject obj) {
					foreach(KeyValuePair<string, JsonNode?> item in obj) {
						if(int.TryParse(item.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int o) && item.Value is JsonObject ov && (ov["M"] != null || ov["X"] != null)) {
							overrides[o] = ov;
						}
					}
				}
				mapNote = $"{game} {region}";
			} catch(McpToolException ex) {
				mapNote = "no gaia map: " + ex.Message;
			}

			CdlFlags[] cdl = DebugApi.GetCdlData((uint)start, (uint)(end - start), prgType);
			string State(byte f) => ((f & SnesFlagM) != 0 ? "M=1" : "M=0") + " " + ((f & SnesFlagX) != 0 ? "X=1" : "X=0");
			int? OverrideFlag(JsonObject ov, string key) => ov[key] is JsonValue v && v.TryGetValue(out int i) ? i : null;

			JsonArray agree = new JsonArray(), differ = new JsonArray(), notRun = new JsonArray(), candidates = new JsonArray(), entries = new JsonArray();
			int executed = 0, agreeCount = 0, differCount = 0, notRunCount = 0, candidateCount = 0, entryCount = 0;
			StaticInstructionData? previous = null;

			for(int offset = start; offset < end;) {
				CdlFlags flags = cdl[offset - start];
				if((flags & CdlFlags.Code) == 0) {
					previous = null;
					offset++;
					continue;
				}
				int cpuAddress;
				try {
					cpuAddress = PrgOffsetToCpu(cpu, offset);
				} catch(McpToolException) {
					offset++;
					continue;
				}
				StaticInstructionData? d = DebugApi.DisassembleStatic(cpu, (uint)cpuAddress, (byte)(flags & (CdlFlags.MemoryMode8 | CdlFlags.IndexMode8)), true);
				if(d == null || d.OpSize == 0 || !d.FlagsFromCache) {
					// A code byte that is not the start of a logged instruction (an operand byte).
					offset++;
					continue;
				}
				executed++;
				byte state = (byte)(d.FlagsIn & (SnesFlagM | SnesFlagX));
				string name = CodeName(cpu, cpuAddress);

				if(overrides.TryGetValue(offset, out JsonObject? ov)) {
					int? m = OverrideFlag(ov, "M");
					int? x = OverrideFlag(ov, "X");
					bool ok = (m == null || m.Value == ((state & SnesFlagM) != 0 ? 1 : 0)) && (x == null || x.Value == ((state & SnesFlagX) != 0 ? 1 : 0));
					JsonObject row = new JsonObject() { ["prgOffset"] = offset, ["name"] = name, ["override"] = ov.DeepClone(), ["ranWith"] = State(state) };
					if(ok) { agreeCount++; if(agree.Count < max) agree.Add((JsonNode)row); } else { differCount++; if(differ.Count < max) differ.Add((JsonNode)row); }
				}

				if((flags & (CdlFlags.SubEntryPoint | CdlFlags.JumpTarget)) != 0) {
					entryCount++;
					if(entries.Count < max) {
						entries.Add((JsonNode)new JsonObject() {
							["prgOffset"] = offset,
							["cpu"] = FormatCodeAddress(cpu, cpuAddress),
							["name"] = name,
							["named"] = !name.StartsWith("code_"),
							["kind"] = (flags & CdlFlags.SubEntryPoint) != 0 ? "subroutine" : "jumpTarget",
							["ranWith"] = State(state),
							["override"] = overrides.TryGetValue(offset, out JsonObject? eo) ? eo.DeepClone() : null
						});
					}
				}

				if(previous != null && NextCodeAddress(cpu, previous.CpuAddress, previous.OpSize) == cpuAddress && !previous.IsReturn && !(previous.IsUnconditionalJump && !previous.IsJumpToSub) && previous.ByteCode[0] != 0x28) {
					byte expected = (byte)(previous.FlagsOut & (SnesFlagM | SnesFlagX));
					if(expected != state) {
						candidateCount++;
						if(candidates.Count < max) {
							candidates.Add((JsonNode)new JsonObject() {
								["prgOffset"] = offset,
								["cpu"] = FormatCodeAddress(cpu, cpuAddress),
								["name"] = name,
								["kind"] = previous.IsJumpToSub ? "afterCall" : "fallThrough",
								["expected"] = State(expected),
								["ranWith"] = State(state),
								["override"] = overrides.TryGetValue(offset, out JsonObject? co) ? co.DeepClone() : null,
								["text"] = d.Text
							});
						}
					}
				}

				previous = d;
				offset += d.OpSize;
			}

			foreach(int o in overrides.Keys.Where(o => o >= start && o < end).OrderBy(o => o)) {
				if((cdl[o - start] & CdlFlags.Code) == 0) {
					notRunCount++;
					if(notRun.Count < max) notRun.Add((JsonNode)new JsonObject() { ["prgOffset"] = o, ["override"] = overrides[o].DeepClone() });
				}
			}

			return Json(new JsonObject() {
				["range"] = new JsonObject() { ["start"] = start, ["end"] = end, ["hex"] = $"{start:X6}-{end - 1:X6}" },
				["map"] = mapNote,
				["executedInstructions"] = executed,
				["overrides"] = new JsonObject() {
					["agree"] = agreeCount,
					["differ"] = differCount,
					["notRun"] = notRunCount,
					["differList"] = differ,
					["agreeList"] = agree,
					["notRunList"] = notRun
				},
				["stateCandidates"] = new JsonObject() { ["count"] = candidateCount, ["list"] = candidates },
				["entries"] = new JsonObject() { ["count"] = entryCount, ["list"] = entries },
				["note"] = "From the code/data log of this session (and any load_cdl). M=1 / X=1 = 8-bit, as in overrides.json. Candidates, not evidence: read the code before writing an override."
			});
		}
	}
}
