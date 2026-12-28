using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mesen.Mcp
{
	/// <summary>
	/// SNES expansion chips (DSP-1..4, ST010/011/018, SA-1, Super FX, Cx4) and the firmware dumps some of them need.
	///
	/// The core emulates every chip; this part makes them usable from MCP:
	/// - a missing firmware dump fails load_rom with code missing_firmware (the core would otherwise run the game with no
	///   chip, which looks like a hang);
	/// - install_firmware copies a dump into this host's own instance Firmware folder (never the user's Mesen folder);
	/// - list_firmware shows the files each chip needs and which are installed;
	/// - get_rom_info / get_coprocessor_info name the chip and, for NEC DSP chips, identify the firmware in use.
	/// </summary>
	internal sealed partial class McpToolService
	{
		private readonly object _missingFirmwareLock = new object();
		private readonly List<JsonObject> _missingFirmware = new List<JsonObject>();

		/// <summary>CPU types that belong to a cartridge chip (not the console's main CPU or the SPC).</summary>
		private static readonly CpuType[] ChipCpuTypes = { CpuType.NecDsp, CpuType.Sa1, CpuType.Gsu, CpuType.Cx4, CpuType.St018 };

		/// <summary>Firmware types that belong to SNES expansion chips, with the chip name shown to agents.</summary>
		private static readonly (FirmwareType Type, string Chip, string Games)[] ChipFirmware = {
			(FirmwareType.DSP1, "DSP-1", "Pilotwings"),
			(FirmwareType.DSP1B, "DSP-1B", "Super Mario Kart, most other DSP-1 games"),
			(FirmwareType.DSP2, "DSP-2", "Dungeon Master"),
			(FirmwareType.DSP3, "DSP-3", "SD Gundam GX"),
			(FirmwareType.DSP4, "DSP-4", "Top Gear 3000"),
			(FirmwareType.ST010, "ST010", "F1 ROC II"),
			(FirmwareType.ST011, "ST011", "Hayazashi Nidan Morita Shougi"),
			(FirmwareType.ST018, "ST018", "Hayazashi Nidan Morita Shougi 2"),
		};

		private void OnMissingFirmwareNotification(IntPtr parameter)
		{
			if(parameter == IntPtr.Zero) {
				return;
			}
			MissingFirmwareMessage msg = Marshal.PtrToStructure<MissingFirmwareMessage>(parameter);
			string fileName = Marshal.PtrToStringUTF8(msg.Filename) ?? "";
			JsonObject row = new JsonObject() {
				["type"] = msg.Firmware.ToString(),
				["fileName"] = fileName,
				["sizeBytes"] = (long)msg.Size
			};
			if(msg.AltSize != 0) {
				row["altSizeBytes"] = (long)msg.AltSize;
			}
			lock(_missingFirmwareLock) {
				_missingFirmware.Add(row);
			}
		}

		/// <summary>
		/// Loads a ROM and fails with missing_firmware when the game needs a firmware dump that is not installed. The
		/// user's Mesen Firmware folder is checked for new files first, so a dump added there after the host started is used.
		/// </summary>
		private void LoadRomOrThrow(string romPath, string failureMessage)
		{
			McpInstance.SeedFirmware();
			lock(_missingFirmwareLock) {
				_missingFirmware.Clear();
			}

			if(!EmuApi.LoadRom(romPath, string.Empty)) {
				throw new InvalidOperationException(failureMessage);
			}

			JsonObject[] missing;
			lock(_missingFirmwareLock) {
				missing = _missingFirmware.ToArray();
				_missingFirmware.Clear();
			}
			if(missing.Length == 0) {
				return;
			}

			//The core loaded the game without its chip: stop it, so nothing runs a game that cannot work.
			try { EmuApi.Stop(); } catch { }

			string names = string.Join(", ", missing.Select(m => $"{m["fileName"]} ({m["type"]}, {m["sizeBytes"]} bytes)"));
			throw new McpToolException("missing_firmware",
				$"This game needs firmware that is not installed: {names}. The ROM was not loaded. " +
				$"Install the dump with install_firmware (it goes into this host's folder {McpInstance.FirmwareDir}), " +
				"or put it in your Mesen Firmware folder, then call load_rom again. list_firmware shows what each chip needs.",
				new JsonObject() {
					["missing"] = new JsonArray(missing.Select(m => (JsonNode?)m).ToArray()),
					["firmwareDir"] = McpInstance.FirmwareDir,
					["userFirmwareDir"] = McpInstance.UserFirmwareDir
				});
		}

		private void AddChipTools(Dictionary<string, McpToolDefinition> tools)
		{
			AddTool(tools, "list_firmware",
				"List the firmware dumps that SNES expansion chips need (DSP-1/1B/2/3/4, ST010, ST011, ST018) and other BIOS files: file name, size, the games that use it, " +
				"and whether this host has it installed (with its SHA-256 and whether that matches a known good dump). " +
				"firmwareDir is this host's own folder, the one load_rom reads and install_firmware writes; files in your Mesen Firmware folder are copied into it before each load.",
				ObjectSchema(("all", BooleanSchema("Include non-SNES firmware (BIOS files of other consoles). Default false."), false)),
				ToolListFirmware);

			AddTool(tools, "install_firmware",
				"Copy a firmware dump into this host's own Firmware folder (the MCP instance folder, never your Mesen folder), under the file name the core looks for. " +
				"type is a firmware type from list_firmware (for example DSP1B for Super Mario Kart). The file size must match; a SHA-256 that differs from the known good dump is installed with a warning. " +
				"Takes effect on the next load_rom. Fails with code already_installed when a different file is there, unless overwrite is true.",
				ObjectSchema(
					("type", StringSchema("Firmware type, e.g. DSP1B, DSP1, DSP2, DSP3, DSP4, ST010, ST011, ST018"), true),
					("sourcePath", StringSchema("Path of the dump to copy (absolute, or relative to the host's working folder)"), true),
					("overwrite", BooleanSchema("Replace a different file that is already installed (default false)"), false)
				),
				ToolInstallFirmware);

			AddTool(tools, "get_coprocessor_info",
				"Describe the loaded game's expansion chip: chip name, its CPU type (use it as cpuType in get_emulator_state, set_cpu_state, step_instruction, get_disassembly, set_breakpoints), " +
				"its memory types, and for NEC DSP chips which firmware dump is in use. coprocessor is null when the game has no chip with its own CPU.",
				EmptySchema(),
				_ => Json(new JsonObject() { ["coprocessor"] = BuildCoprocessorNode() }));
		}

		private McpToolResult ToolListFirmware(JsonElement args)
		{
			bool all = GetOptionalBool(args, "all") ?? false;
			IEnumerable<(FirmwareType Type, string Chip, string Games)> rows = ChipFirmware;
			if(all) {
				rows = rows.Concat(Enum.GetValues<FirmwareType>()
					.Where(t => !ChipFirmware.Any(c => c.Type == t))
					.Select(t => (t, t.ToString(), "")));
			}

			JsonArray list = new JsonArray();
			foreach((FirmwareType type, string chip, string games) in rows) {
				FirmwareFiles info;
				try { info = type.GetFirmwareInfo(); } catch { continue; }

				JsonObject row = new JsonObject() {
					["type"] = type.ToString(),
					["chip"] = chip,
					["fileName"] = info.Names[0],
					["sizeBytes"] = new JsonArray(info.Select(f => (JsonNode?)JsonValue.Create(f.Size)).ToArray())
				};
				if(info.Names.Length > 1) {
					row["altFileNames"] = new JsonArray(info.Names.Skip(1).Select(n => (JsonNode?)n).ToArray());
				}
				if(games.Length > 0) {
					row["games"] = games;
				}

				string? installed = info.Names.Select(n => Path.Combine(McpInstance.FirmwareDir, n)).FirstOrDefault(File.Exists);
				row["installed"] = installed != null;
				if(installed != null) {
					string hash = Sha256OfFile(installed);
					row["path"] = installed;
					row["sha256"] = hash;
					row["knownGoodDump"] = info.Any(f => f.Hashes.Contains(hash, StringComparer.OrdinalIgnoreCase));
				} else if(!string.IsNullOrEmpty(McpInstance.UserFirmwareDir) && info.Names.Any(n => File.Exists(Path.Combine(McpInstance.UserFirmwareDir, n)))) {
					row["note"] = "In your Mesen Firmware folder; copied in on the next load_rom.";
				}
				list.Add((JsonNode)row);
			}

			return Json(new JsonObject() {
				["firmwareDir"] = McpInstance.FirmwareDir,
				["userFirmwareDir"] = McpInstance.UserFirmwareDir,
				["firmware"] = list,
				["note"] = "Chips without firmware (SA-1, Super FX, Cx4, S-DD1, SPC7110, OBC-1) need nothing. DSP chips also accept split files (<name>.program.rom + <name>.data.rom) placed by hand."
			});
		}

		private McpToolResult ToolInstallFirmware(JsonElement args)
		{
			string typeName = GetRequiredString(args, "type").Trim().Replace("-", "").Replace("_", "");
			string sourcePath = Path.GetFullPath(GetRequiredString(args, "sourcePath"));
			bool overwrite = GetOptionalBool(args, "overwrite") ?? false;

			if(!Enum.TryParse(typeName, true, out FirmwareType type) || !Enum.IsDefined(type)) {
				throw new McpToolException("invalid_argument", $"Unknown firmware type '{typeName}'. Use a type from list_firmware, for example DSP1B.");
			}
			FirmwareFiles info;
			try {
				info = type.GetFirmwareInfo();
			} catch {
				throw new McpToolException("invalid_argument", $"Firmware type {type} cannot be installed.");
			}
			if(!File.Exists(sourcePath)) {
				throw new FileNotFoundException("Firmware source file not found.", sourcePath);
			}

			long size = new FileInfo(sourcePath).Length;
			if(!info.Any(f => f.Size == size)) {
				throw new McpToolException("wrong_size",
					$"{Path.GetFileName(sourcePath)} is {size} bytes, but {type} firmware is {string.Join(" or ", info.Select(f => f.Size))} bytes. Nothing was installed.",
					new JsonObject() { ["sizeBytes"] = size });
			}

			string hash = Sha256OfFile(sourcePath);
			bool knownGood = info.Any(f => f.Hashes.Contains(hash, StringComparer.OrdinalIgnoreCase));

			//The destination is always this host's own Firmware folder: a plain file name from the firmware table, never a path from the caller.
			Directory.CreateDirectory(McpInstance.FirmwareDir);
			string destination = Path.Combine(McpInstance.FirmwareDir, info.Names[0]);
			bool replaced = false;
			if(File.Exists(destination)) {
				if(string.Equals(Sha256OfFile(destination), hash, StringComparison.OrdinalIgnoreCase)) {
					return Json(new JsonObject() {
						["installed"] = true,
						["unchanged"] = true,
						["type"] = type.ToString(),
						["path"] = destination,
						["sha256"] = hash,
						["knownGoodDump"] = knownGood
					});
				}
				if(!overwrite) {
					throw new McpToolException("already_installed",
						$"A different {info.Names[0]} is already installed in {McpInstance.FirmwareDir}. Pass overwrite=true to replace it.",
						new JsonObject() { ["path"] = destination });
				}
				replaced = true;
			}

			if(!string.Equals(sourcePath, destination, StringComparison.OrdinalIgnoreCase)) {
				File.Copy(sourcePath, destination, true);
			}

			JsonObject node = new JsonObject() {
				["installed"] = true,
				["type"] = type.ToString(),
				["path"] = destination,
				["sizeBytes"] = size,
				["sha256"] = hash,
				["knownGoodDump"] = knownGood,
				["replaced"] = replaced,
				["message"] = "Installed in this host's Firmware folder. It is used from the next load_rom."
			};
			if(!knownGood) {
				node["warning"] = $"The SHA-256 does not match the known good {type} dump ({info[0].Hashes[0]}). The game may not run correctly.";
			}
			return Json(node);
		}

		private static string Sha256OfFile(string path)
		{
			using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
			return Convert.ToHexString(SHA256.HashData(stream));
		}

		private static CpuType? CpuTypeOfMemory(MemoryType type)
		{
			try { return type.ToCpuType(); } catch { return null; }
		}

		/// <summary>The loaded game's chip CPU, or null when it has none.</summary>
		private static CpuType? GetChipCpuType()
		{
			try {
				RomInfo info = EmuApi.GetRomInfo();
				foreach(CpuType cpu in ChipCpuTypes) {
					if(info.CpuTypes.Contains(cpu)) {
						return cpu;
					}
				}
			} catch { }
			return null;
		}

		private JsonObject? BuildCoprocessorNode()
		{
			CpuType? chipCpu = GetChipCpuType();
			if(chipCpu == null) {
				return null;
			}

			CpuType cpu = chipCpu.Value;
			JsonObject node = new JsonObject() {
				["cpuType"] = cpu.ToString(),
				["chip"] = cpu switch {
					CpuType.NecDsp => "NEC DSP",
					CpuType.Sa1 => "SA-1",
					CpuType.Gsu => "Super FX (GSU)",
					CpuType.Cx4 => "Cx4",
					CpuType.St018 => "ST018",
					_ => cpu.ToString()
				}
			};

			JsonArray memTypes = new JsonArray();
			foreach(MemoryType type in Enum.GetValues<MemoryType>()) {
				if(type == MemoryType.None || CpuTypeOfMemory(type) != cpu) {
					continue;
				}
				int size;
				try { size = DebugApi.GetMemorySize(type); } catch { continue; }
				if(size > 0) {
					memTypes.Add((JsonNode)new JsonObject() { ["name"] = CamelName(type), ["sizeBytes"] = size });
				}
			}
			node["memoryTypes"] = memTypes;

			if(cpu == CpuType.NecDsp || cpu == CpuType.St018) {
				node["firmware"] = IdentifyLoadedFirmware(cpu);
			}
			return node;
		}

		/// <summary>Hashes the chip's program + data ROM as loaded (the same bytes as a combined dump) and matches it to a known dump.</summary>
		private static JsonObject IdentifyLoadedFirmware(CpuType cpu)
		{
			MemoryType[] parts = cpu == CpuType.St018
				? new[] { MemoryType.St018PrgRom, MemoryType.St018DataRom }
				: new[] { MemoryType.DspProgramRom, MemoryType.DspDataRom };

			byte[] data;
			try {
				data = parts.SelectMany(t => DebugApi.GetMemoryState(t)).ToArray();
			} catch {
				return new JsonObject() { ["identified"] = false };
			}
			string hash = Convert.ToHexString(SHA256.HashData(data));

			foreach((FirmwareType type, string chip, string _) in ChipFirmware) {
				FirmwareFiles info = type.GetFirmwareInfo();
				if(info.Any(f => f.Hashes.Contains(hash, StringComparer.OrdinalIgnoreCase))) {
					return new JsonObject() {
						["identified"] = true,
						["type"] = type.ToString(),
						["chip"] = chip,
						["fileName"] = info.Names[0],
						["sha256"] = hash
					};
				}
			}
			return new JsonObject() {
				["identified"] = false,
				["sizeBytes"] = data.Length,
				["sha256"] = hash,
				["note"] = "Not a known good dump (or a split/embedded firmware)."
			};
		}

		/// <summary>Throws when the loaded game has no such CPU (the native debugger has no state for it and would crash).</summary>
		private static void RequireCpuPresent(CpuType cpu)
		{
			RomInfo info = EmuApi.GetRomInfo();
			if(info.CpuTypes.Count == 0) {
				throw new InvalidOperationException("No ROM is loaded.");
			}
			if(!info.CpuTypes.Contains(cpu)) {
				throw new McpToolException("cpu_not_present",
					$"The loaded game has no {cpu} CPU. CPU types in this game: {string.Join(", ", info.CpuTypes.Select(c => c.ToString()))}.",
					new JsonObject() { ["cpuTypes"] = new JsonArray(info.CpuTypes.Select(c => (JsonNode?)c.ToString()).ToArray()) });
			}
		}
	}
}
