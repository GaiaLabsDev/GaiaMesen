using Mesen.Debugger;
using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mesen.Mcp
{
	/// <summary>
	/// get_addressing_stats: how the code that ran addresses memory, as material for struct and table building.
	///
	/// It walks the instructions the code/data log saw run (with the M/X they ran with) and groups every memory operand by
	/// addressing mode: plain variables (direct, absolute, long), indexed accesses (an operand below $100 with ,X or ,Y is
	/// usually a field of a record whose address is in the index register), and pointer accesses ((dp),Y and [dp],Y, with
	/// the Y offset when an LDY #imm / INY / DEY before it in the same straight line gives it). Each entry says how often it
	/// ran, whether it was read or written, with which width, and from which routines. Statistics only: nothing is written.
	/// </summary>
	internal sealed partial class McpToolService
	{
		private static readonly HashSet<string> ReadOps = new HashSet<string>() { "LDA", "LDX", "LDY", "ADC", "SBC", "AND", "ORA", "EOR", "CMP", "CPX", "CPY", "BIT", "PEI" };
		private static readonly HashSet<string> WriteOps = new HashSet<string>() { "STA", "STX", "STY", "STZ" };
		private static readonly HashSet<string> RmwOps = new HashSet<string>() { "INC", "DEC", "ASL", "LSR", "ROL", "ROR", "TSB", "TRB" };
		private static readonly HashSet<string> IndexWidthOps = new HashSet<string>() { "LDX", "LDY", "STX", "STY", "CPX", "CPY" };

		private sealed class AccessAgg
		{
			public int Count, Reads, Writes, Rmw;
			public readonly SortedSet<int> Widths = new SortedSet<int>();
			public readonly List<string> Routines = new List<string>();
			public int RoutineCount;

			public void Add(string kind, int width, string? routine)
			{
				Count++;
				if(kind == "read") Reads++; else if(kind == "write") Writes++; else Rmw++;
				Widths.Add(width);
				if(routine != null && !Routines.Contains(routine)) {
					RoutineCount++;
					if(Routines.Count < 8) Routines.Add(routine);
				}
			}

			public void Fill(JsonObject o)
			{
				o["places"] = Count;
				o["reads"] = Reads;
				o["writes"] = Writes;
				o["readModifyWrites"] = Rmw;
				o["widths"] = new JsonArray(Widths.Select(w => (JsonNode)w).ToArray());
				o["routines"] = new JsonArray(Routines.Select(r => (JsonNode)r).ToArray());
				if(RoutineCount > Routines.Count) o["moreRoutines"] = RoutineCount - Routines.Count;
			}
		}

		private sealed class PointerAgg
		{
			public readonly AccessAgg All = new AccessAgg();
			public readonly SortedDictionary<int, AccessAgg> Fields = new SortedDictionary<int, AccessAgg>();
			public AccessAgg? UnknownY;
		}

		private void AddAddressingTools(Dictionary<string, McpToolDefinition> tools)
		{
			AddTool(tools, "get_addressing_stats",
				"65816: how the code that ran addresses memory, for building structs and tables. Walks the instructions the code/data log saw run " +
				"(this session, plus any load_cdl), with the M/X they ran with, and groups every memory operand by mode: " +
				"variables (direct, absolute, long: the places that read, write or read-modify-write it, width in bytes, routines, RAM name); " +
				"indexed (,X / ,Y: per operand; recordFields gathers the operands below $100 per index register, the usual sign of a record whose address is in X or Y); " +
				"pointers ((dp), (dp),Y, [dp], [dp],Y, (dp,X)) with the fields read through them, by the Y offset an LDY #imm / INY / DEY before it gives (y null = not known). " +
				"Direct page operands assume D = 0 for names; absolute ones below $8000 the WRAM mirror, above it the program bank (ROM tables get a prgOffset). " +
				"Range: start/end ROM offsets (end exclusive), a bank, or the whole ROM (default).",
				ObjectSchema(
					("start", new JsonObject() { ["description"] = "Start ROM offset (number or \"0x...\")" }, false),
					("end", new JsonObject() { ["description"] = "End ROM offset, exclusive" }, false),
					("bank", StringSchema("A 64 KB ROM bank in hex (00-3F), instead of start/end"), false),
					("modes", new JsonObject() { ["type"] = "array", ["items"] = new JsonObject() { ["type"] = "string" }, ["description"] = "Only these lists: variables, indexed, recordFields, pointers (default all)" }, false),
					("minCount", IntegerSchema("Leave out entries used at fewer places (default 1)"), false),
					("max", IntegerSchema("Rows per list (default 200, max 5000)"), false)
				), ToolGetAddressingStats);
		}

		private static string ModeName(SnesAddrMode mode) => mode switch {
			SnesAddrMode.Dir => "direct",
			SnesAddrMode.DirIdxX => "direct,X",
			SnesAddrMode.DirIdxY => "direct,Y",
			SnesAddrMode.Abs => "absolute",
			SnesAddrMode.AbsIdxX => "absolute,X",
			SnesAddrMode.AbsIdxY => "absolute,Y",
			SnesAddrMode.AbsLng => "long",
			SnesAddrMode.AbsLngIdxX => "long,X",
			SnesAddrMode.DirInd => "(dp)",
			SnesAddrMode.DirIndIdxY => "(dp),Y",
			SnesAddrMode.DirIndLng => "[dp]",
			SnesAddrMode.DirIndLngIdxY => "[dp],Y",
			SnesAddrMode.DirIdxIndX => "(dp,X)",
			SnesAddrMode.StkRel => "stack",
			SnesAddrMode.StkRelIndIdxY => "(stack),Y",
			_ => ""
		};

		private McpToolResult ToolGetAddressingStats(JsonElement args)
		{
			CpuType cpu = GetPrimaryCpuType();
			if(!IsSnesCpu(cpu)) {
				throw new McpToolException("unsupported", "get_addressing_stats reads 65816 code: SNES games only.");
			}
			MemoryType prgType = cpu.GetPrgRomMemoryType();
			int prgSize = DebugApi.GetMemorySize(prgType);
			int max = Math.Clamp(GetOptionalInt(args, "max") ?? 200, 1, 5000);
			int minCount = Math.Max(1, GetOptionalInt(args, "minCount") ?? 1);

			int start = 0, end = prgSize;
			string? bank = GetOptionalString(args, "bank");
			if(bank != null) {
				int b = Convert.ToInt32(bank.Trim().TrimStart('$'), 16) & 0x3F;
				start = b << 16;
				end = Math.Min(prgSize, start + 0x10000);
			} else if(ParseOffsetArg(args, "start") is int s) {
				start = s;
				end = ParseOffsetArg(args, "end") ?? Math.Min(prgSize, start + 0x10000);
			}
			start = Math.Clamp(start, 0, prgSize);
			end = Math.Clamp(end, start, prgSize);

			HashSet<string> lists = new HashSet<string>() { "variables", "indexed", "recordFields", "pointers" };
			if(args.ValueKind == JsonValueKind.Object && args.TryGetProperty("modes", out JsonElement modesEl) && modesEl.ValueKind == JsonValueKind.Array) {
				lists = new HashSet<string>(modesEl.EnumerateArray().Select(e => e.GetString() ?? ""));
			}

			CdlFlags[] cdl = end > start ? DebugApi.GetCdlData((uint)start, (uint)(end - start), prgType) : Array.Empty<CdlFlags>();

			Dictionary<string, int> byMode = new Dictionary<string, int>();
			Dictionary<(string Mode, int Operand), AccessAgg> variables = new Dictionary<(string, int), AccessAgg>();
			Dictionary<(string Mode, int Operand), AccessAgg> indexed = new Dictionary<(string, int), AccessAgg>();
			Dictionary<(char Index, int Offset), AccessAgg> recordFields = new Dictionary<(char, int), AccessAgg>();
			Dictionary<(string Mode, int Operand), PointerAgg> pointers = new Dictionary<(string, int), PointerAgg>();
			Dictionary<(string Mode, int Operand), int> programBanks = new Dictionary<(string, int), int>();

			int executed = 0, memoryOps = 0;
			string? routine = null;
			int? knownY = null;
			int expectedNext = -1;

			for(int offset = start; offset < end;) {
				CdlFlags flags = cdl[offset - start];
				if((flags & CdlFlags.Code) == 0) {
					knownY = null;
					routine = null; // code after a gap of data belongs to the place it starts at, until a name or entry says otherwise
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
					offset++;
					continue;
				}
				executed++;

				// Where we are: a subroutine entry or a named place starts a routine; a jump target or a gap ends what we know of Y.
				AddressInfo abs = new AddressInfo() { Address = offset, Type = prgType };
				if(routine == null || (flags & CdlFlags.SubEntryPoint) != 0 || LabelAt(abs) != null) {
					routine = CodeName(cpu, cpuAddress);
				}
				if(cpuAddress != expectedNext || (flags & (CdlFlags.SubEntryPoint | CdlFlags.JumpTarget)) != 0) {
					knownY = null;
				}

				byte[] b = d.ByteCode;
				byte opcode = b[0];
				string mnemonic = d.Text.Split(' ', 2)[0].ToUpperInvariant();
				SnesAddrMode mode = (SnesAddrMode)d.AddrMode;
				bool m8 = (d.FlagsIn & SnesFlagM) != 0;
				bool x8 = (d.FlagsIn & SnesFlagX) != 0;
				int operand = d.OpSize switch { 2 => b[1], 3 => b[1] | (b[2] << 8), 4 => b[1] | (b[2] << 8) | (b[3] << 16), _ => 0 };

				string kind = ReadOps.Contains(mnemonic) ? "read" : WriteOps.Contains(mnemonic) ? "write" : RmwOps.Contains(mnemonic) ? "rmw" : "";
				string modeName = ModeName(mode);
				if(kind.Length > 0 && modeName.Length > 0) {
					memoryOps++;
					int width = mnemonic == "PEI" ? 2 : IndexWidthOps.Contains(mnemonic) ? (x8 ? 1 : 2) : (m8 ? 1 : 2);
					byMode[modeName] = byMode.GetValueOrDefault(modeName) + 1;
					(string, int) key = (modeName, operand);
					switch(mode) {
						case SnesAddrMode.Dir:
						case SnesAddrMode.Abs:
						case SnesAddrMode.AbsLng:
							GetAgg(variables, key).Add(kind, width, routine);
							if(mode == SnesAddrMode.Abs) programBanks.TryAdd(key, cpuAddress & 0xFF0000);
							break;

						case SnesAddrMode.DirIdxX:
						case SnesAddrMode.DirIdxY:
						case SnesAddrMode.AbsIdxX:
						case SnesAddrMode.AbsIdxY:
						case SnesAddrMode.AbsLngIdxX:
							GetAgg(indexed, key).Add(kind, width, routine);
							if(mode == SnesAddrMode.AbsIdxX || mode == SnesAddrMode.AbsIdxY) programBanks.TryAdd(key, cpuAddress & 0xFF0000);
							if(operand < 0x100 && mode != SnesAddrMode.AbsLngIdxX) {
								char index = mode == SnesAddrMode.DirIdxY || mode == SnesAddrMode.AbsIdxY ? 'Y' : 'X';
								GetAgg(recordFields, (index, operand)).Add(kind, width, routine);
							}
							break;

						case SnesAddrMode.DirInd:
						case SnesAddrMode.DirIndIdxY:
						case SnesAddrMode.DirIndLng:
						case SnesAddrMode.DirIndLngIdxY:
						case SnesAddrMode.DirIdxIndX:
						case SnesAddrMode.StkRelIndIdxY:
							if(!pointers.TryGetValue(key, out PointerAgg? p)) {
								pointers[key] = p = new PointerAgg();
							}
							p.All.Add(kind, width, routine);
							bool yIndexed = mode == SnesAddrMode.DirIndIdxY || mode == SnesAddrMode.DirIndLngIdxY || mode == SnesAddrMode.StkRelIndIdxY;
							int? field = yIndexed ? knownY : 0;
							if(field is int f) {
								if(!p.Fields.TryGetValue(f, out AccessAgg? fa)) p.Fields[f] = fa = new AccessAgg();
								fa.Add(kind, width, routine);
							} else {
								(p.UnknownY ??= new AccessAgg()).Add(kind, width, routine);
							}
							break;
					}
				}

				// What is known of Y for the next instruction.
				int yMask = x8 ? 0xFF : 0xFFFF;
				if(opcode == 0xA0) {
					knownY = operand & yMask; // LDY #imm
				} else if(opcode == 0xC8) {
					knownY = knownY is int y1 ? (y1 + 1) & yMask : null; // INY
				} else if(opcode == 0x88) {
					knownY = knownY is int y2 ? (y2 - 1) & yMask : null; // DEY
				} else if(mnemonic is "LDY" or "TAY" or "TXY" or "PLY" or "MVN" or "MVP" || d.IsJumpToSub || d.IsReturn || opcode == 0x00 || opcode == 0x02) {
					knownY = null;
				} else if(knownY is int y3 && (d.FlagsOut & SnesFlagX) != 0) {
					knownY = y3 & 0xFF; // SEP #$10 drops the high byte
				}

				expectedNext = d.IsUnconditionalJump || d.IsReturn ? -1 : NextCodeAddress(cpu, cpuAddress, d.OpSize);
				offset += d.OpSize;
			}

			JsonObject OperandRow(string modeName, int operand, AccessAgg agg, int? programBank)
			{
				bool isLong = modeName.StartsWith("long");
				bool isDirect = modeName.StartsWith("direct");
				JsonObject row = new JsonObject() {
					["mode"] = modeName,
					["operand"] = "$" + operand.ToString(isLong ? "X6" : isDirect ? "X2" : "X4", CultureInfo.InvariantCulture)
				};
				int cpuAddr = isLong || isDirect || operand < 0x8000 ? operand : (programBank ?? 0) | operand;
				AddressInfo absAddr = DebugApi.GetAbsoluteAddress(new AddressInfo() { Address = cpuAddr, Type = cpu.ToMemoryType() });
				if(absAddr.Address >= 0) {
					if(absAddr.Type == prgType) {
						row["prgOffset"] = absAddr.Address;
						row["cpu"] = $"{cpuAddr >> 16:X2}:{cpuAddr & 0xFFFF:X4}";
					}
					string? name = LabelAt(absAddr);
					if(name != null) row["name"] = name;
				}
				agg.Fill(row);
				return row;
			}

			JsonArray variablesList = new JsonArray(), indexedList = new JsonArray(), recordList = new JsonArray(), pointerList = new JsonArray();
			int variablesCount = 0, indexedCount = 0, pointerCount = 0;
			if(lists.Contains("variables")) {
				foreach(KeyValuePair<(string Mode, int Operand), AccessAgg> v in variables.Where(v => v.Value.Count >= minCount).OrderByDescending(v => v.Value.Count).ThenBy(v => v.Key.Operand)) {
					variablesCount++;
					if(variablesList.Count < max) variablesList.Add((JsonNode)OperandRow(v.Key.Mode, v.Key.Operand, v.Value, programBanks.TryGetValue(v.Key, out int pb) ? pb : null));
				}
			}
			if(lists.Contains("indexed")) {
				foreach(KeyValuePair<(string Mode, int Operand), AccessAgg> v in indexed.Where(v => v.Value.Count >= minCount).OrderBy(v => v.Key.Mode, StringComparer.Ordinal).ThenBy(v => v.Key.Operand)) {
					indexedCount++;
					if(indexedList.Count < max) indexedList.Add((JsonNode)OperandRow(v.Key.Mode, v.Key.Operand, v.Value, programBanks.TryGetValue(v.Key, out int pb) ? pb : null));
				}
			}
			if(lists.Contains("recordFields")) {
				foreach(IGrouping<char, KeyValuePair<(char Index, int Offset), AccessAgg>> g in recordFields.Where(v => v.Value.Count >= minCount).GroupBy(v => v.Key.Index).OrderBy(g => g.Key)) {
					JsonArray fields = new JsonArray();
					foreach(KeyValuePair<(char Index, int Offset), AccessAgg> f in g.OrderBy(f => f.Key.Offset).Take(max)) {
						JsonObject row = new JsonObject() { ["offset"] = f.Key.Offset, ["hex"] = "$" + f.Key.Offset.ToString("X2", CultureInfo.InvariantCulture) };
						f.Value.Fill(row);
						fields.Add((JsonNode)row);
					}
					recordList.Add((JsonNode)new JsonObject() { ["index"] = g.Key.ToString(), ["fields"] = fields });
				}
			}
			if(lists.Contains("pointers")) {
				foreach(KeyValuePair<(string Mode, int Operand), PointerAgg> v in pointers.Where(v => v.Value.All.Count >= minCount).OrderByDescending(v => v.Value.All.Count).ThenBy(v => v.Key.Operand)) {
					pointerCount++;
					if(pointerList.Count >= max) continue;
					JsonObject row = new JsonObject() {
						["mode"] = v.Key.Mode,
						["pointer"] = "$" + v.Key.Operand.ToString("X2", CultureInfo.InvariantCulture)
					};
					if(!v.Key.Mode.Contains("stack")) {
						string? name = LabelAt(DebugApi.GetAbsoluteAddress(new AddressInfo() { Address = v.Key.Operand, Type = cpu.ToMemoryType() }));
						if(name != null) row["name"] = name;
					}
					v.Value.All.Fill(row);
					JsonArray fields = new JsonArray();
					foreach(KeyValuePair<int, AccessAgg> f in v.Value.Fields) {
						JsonObject fr = new JsonObject() { ["y"] = f.Key };
						f.Value.Fill(fr);
						fr.Remove("routines");
						fr.Remove("moreRoutines");
						fields.Add((JsonNode)fr);
					}
					if(v.Value.UnknownY != null) {
						JsonObject fr = new JsonObject() { ["y"] = null };
						v.Value.UnknownY.Fill(fr);
						fr.Remove("routines");
						fr.Remove("moreRoutines");
						fields.Add((JsonNode)fr);
					}
					row["fields"] = fields;
					pointerList.Add((JsonNode)row);
				}
			}

			JsonObject modes = new JsonObject();
			foreach(KeyValuePair<string, int> m in byMode.OrderByDescending(m => m.Value)) {
				modes[m.Key] = m.Value;
			}

			JsonObject result = new JsonObject() {
				["range"] = new JsonObject() { ["start"] = start, ["end"] = end, ["hex"] = end > start ? $"{start:X6}-{end - 1:X6}" : "" },
				["executedInstructions"] = executed,
				["memoryInstructions"] = memoryOps,
				["byMode"] = modes
			};
			if(lists.Contains("variables")) result["variables"] = new JsonObject() { ["count"] = variablesCount, ["list"] = variablesList };
			if(lists.Contains("indexed")) result["indexed"] = new JsonObject() { ["count"] = indexedCount, ["list"] = indexedList };
			if(lists.Contains("recordFields")) result["recordFields"] = recordList;
			if(lists.Contains("pointers")) result["pointers"] = new JsonObject() { ["count"] = pointerCount, ["list"] = pointerList };
			result["note"] = "places = instructions in the code/data log that use it (each place once, however often it ran), not run-time hits. Widths are in bytes, from the M/X each instruction ran with. " +
				"Direct page names assume D = 0; a routine that moves D to a record makes its direct operands fields of that record.";
			return Json(result);
		}

		private static AccessAgg GetAgg<TKey>(Dictionary<TKey, AccessAgg> map, TKey key) where TKey : notnull
		{
			if(!map.TryGetValue(key, out AccessAgg? agg)) {
				map[key] = agg = new AccessAgg();
			}
			return agg;
		}
	}
}
