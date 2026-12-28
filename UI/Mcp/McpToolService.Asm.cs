using Mesen.Debugger;
using Mesen.Debugger.Labels;
using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mesen.Mcp
{
	/// <summary>
	/// Static disassembly, code tracing and assembly.
	///
	/// get_disassembly shows the debugger's view, which decodes only what has run (or what the code/data log marks as code).
	/// These tools decode any range on demand, with an M/X state the caller chooses:
	/// - disassemble: a straight listing of a range, for any CPU the debugger knows (65816, SPC700, DSP, GSU, Cx4, ...);
	/// - trace_code: 65816 / SA-1 only, follows branches, jumps and (optionally) calls from an entry point, with M/X carried
	///   along REP, SEP, PHP and PLP, and reports the ranges reached, the calls, the indirect jumps and the M/X conflicts;
	/// - assemble: Mesen's assembler, optionally writing the bytes (padded with NOPs) into memory.
	/// Labels come from the label manager (load_labels, load_gaia_db). Nothing here writes the code/data log: a traced byte
	/// is a reading, not evidence that it ran.
	/// </summary>
	internal sealed partial class McpToolService
	{
		private const int MaxDisassembleRows = 4000;
		private const int MaxTraceInstructions = 50000;

		/// <summary>Mirror of the core's SnesAddrMode (Core/SNES/Debugger/SnesDisUtils.h).</summary>
		private enum SnesAddrMode : byte
		{
			Sig8, Imm8, Imm16, ImmX, ImmM, Abs, AbsIdxXInd, AbsIdxX, AbsIdxY, AbsInd, AbsIndLng, AbsLngIdxX, AbsLng, AbsJmp, AbsLngJmp,
			Acc, BlkMov, DirIdxIndX, DirIdxX, DirIdxY, DirIndIdxY, DirIndLngIdxY, DirIndLng, DirInd, Dir, Imp, RelLng, Rel, Stk, StkRel, StkRelIndIdxY
		}

		private const byte SnesFlagX = 0x10;
		private const byte SnesFlagM = 0x20;

		private void AddAsmTools(Dictionary<string, McpToolDefinition> tools)
		{
			static JsonObject addressSchema() => new JsonObject() { ["description"] = "Start CPU address: number or \"BB:AAAA\" string" };

			AddTool(tools, "disassemble",
				"Decode a range as code, whether or not it has run (get_disassembly only decodes what ran). Any CPU type (65816, SPC700, NecDsp, Gsu, Cx4, ...). " +
				"Start with one of address (CPU address), prgOffset (ROM file offset, decimal as in gaia blocks.json; or \"0x...\") or label. " +
				"Stop at end/length (bytes) or count (instructions, default 64, max 4000), or at the first return or unconditional jump with stopAtEnd. " +
				"65816 / SA-1: m and x give the starting sizes (true or 1 = 8-bit, false or 0 = 16-bit; default: the CPU's current P); REP and SEP change them as the listing goes on. " +
				"With useRunState (default true) an instruction that has run is decoded with the M/X it ran with, and the row says so. " +
				"format: json (rows), text (a plain listing) or gaialabs (asm in the GaiaLabs style: {offset} tags, $& / $@ references, code_XXXXXX names, defines for RAM names). " +
				"For the documented asm of code a gaia map already covers, use get_gaia_asm.",
				ObjectSchema(
					("address", addressSchema(), false),
					("prgOffset", new JsonObject() { ["description"] = "ROM file offset (number, or \"0x...\" hex string)" }, false),
					("label", StringSchema("Start at this label"), false),
					("end", new JsonObject() { ["description"] = "End (exclusive), in the same kind as the start (CPU address or prgOffset)" }, false),
					("length", IntegerSchema("Bytes to decode"), false),
					("count", IntegerSchema("Instructions to decode (default 64, max 4000)"), false),
					("stopAtEnd", BooleanSchema("Stop after the first return (RTS/RTL/RTI) or unconditional jump/branch"), false),
					("m", BooleanSchema("65816: accumulator 8-bit (true) or 16-bit (false)"), false),
					("x", BooleanSchema("65816: index registers 8-bit (true) or 16-bit (false)"), false),
					("cpuFlags", IntegerSchema("Raw CPU flags byte for other CPUs (GBA/ST018: 0x20 = Thumb)"), false),
					("useRunState", BooleanSchema("Decode instructions that have run with the state they ran with (default true)"), false),
					("format", StringSchema("json (default) | text | gaialabs"), false),
					("cpuType", StringSchema("Optional CPU type (default: the main CPU; chip = the game's expansion chip)"), false)
				), ToolDisassemble);

			AddTool(tools, "trace_code",
				"65816 / SA-1: follow the code from one or more entry points without running it: branches (both ways), BRA/BRL/JMP/JML, and with followCalls the JSR/JSL targets. " +
				"M and X are carried along REP, SEP, PHP and PLP; a place reached with two different states is reported under conflicts. JSR/JSL are assumed to return with the state they got. " +
				"Reports the instructions (sorted), labels for the branch targets (the loaded label, else code_<ROM offset hex>), calls, indirect jumps it cannot follow (JMP (abs,X) tables), " +
				"and the ROM ranges reached as {start, end} decimal file offsets (end exclusive), the form of a gaia blocks.json part. Never writes the code/data log. " +
				"Games that use COP as a script call (the Quintet games) put operands after COP; stopAtCop ends a path there.",
				ObjectSchema(
					("address", addressSchema(), false),
					("prgOffset", new JsonObject() { ["description"] = "Entry ROM file offset (number, or \"0x...\")" }, false),
					("label", StringSchema("Entry label"), false),
					("entries", new JsonObject() { ["type"] = "array", ["description"] = "More entries: CPU addresses, \"BB:AAAA\" strings or {address|prgOffset|label, m?, x?}" }, false),
					("m", BooleanSchema("Accumulator 8-bit at the entry (default: the state it ran with, else the CPU's current P)"), false),
					("x", BooleanSchema("Index registers 8-bit at the entry"), false),
					("followCalls", BooleanSchema("Also trace the routines that JSR/JSL reach (default false: listed under calls)"), false),
					("stopAtCop", BooleanSchema("End a path at COP (default false)"), false),
					("useRunState", BooleanSchema("Where an instruction has run, use the M/X it ran with (default true)"), false),
					("maxInstructions", IntegerSchema("Limit (default 5000, max 50000)"), false),
					("format", StringSchema("json (default) | text | gaialabs"), false),
					("cpuType", StringSchema("Snes (default) or Sa1"), false)
				), ToolTraceCode);

			AddTool(tools, "assemble",
				"Assemble code with Mesen's assembler (65816, SA-1, SPC is not supported; also NES, PCE, Game Boy, SMS). One instruction per line, Mesen syntax: " +
				"immediate width from the operand (#$12 = 8-bit, #$1234 = 16-bit), labels from the label manager, local labels as name:. " +
				"Start with address, prgOffset or label. Returns the bytes per line and the errors. With write true the bytes are written into the CPU's memory " +
				"(ROM edits stay in memory: revert_rom_changes or a reload undoes them); replaceBytes N pads the code with NOPs to N bytes and refuses code longer than N. " +
				"The original bytes are returned so the change can be undone with write_memory.",
				ObjectSchema(
					("code", StringSchema("Assembly source, one instruction per line"), true),
					("address", addressSchema(), false),
					("prgOffset", new JsonObject() { ["description"] = "ROM file offset (number, or \"0x...\")" }, false),
					("label", StringSchema("Start at this label"), false),
					("write", BooleanSchema("Write the bytes into memory (default false: only assemble)"), false),
					("replaceBytes", IntegerSchema("Bytes being replaced: pad with NOPs up to this size; longer code is refused"), false),
					("cpuType", StringSchema("Optional CPU type (default: the main CPU)"), false)
				), ToolAssemble);

			AddGaiaTools(tools);
			AddAddressingTools(tools);
			AddMappingTools(tools);
		}

		// ---------------------------------------------------------------------------------------------
		// Shared helpers
		// ---------------------------------------------------------------------------------------------

		private static int? ParseOffsetArg(JsonElement element, string name)
		{
			if(!TryGetProperty(element, name, out JsonElement value) || value.ValueKind == JsonValueKind.Null) {
				return null;
			}
			if(value.ValueKind == JsonValueKind.Number) {
				return value.GetInt32();
			}
			string text = (value.GetString() ?? "").Trim();
			try {
				if(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || text.StartsWith("$")) {
					return Convert.ToInt32(text.TrimStart('$').Substring(text.StartsWith("$") ? 0 : 2), 16);
				}
				return int.Parse(text, CultureInfo.InvariantCulture);
			} catch(Exception) {
				throw new McpToolException("invalid_argument", $"{name} must be a number or a \"0x...\" hex string, not '{text}'.");
			}
		}

		/// <summary>Resolves the start of a range: address, prgOffset or label. Returns the CPU address; fromPrg says which kind was given.</summary>
		private int ResolveCodeStart(JsonElement args, CpuType cpu, out bool fromPrg)
		{
			fromPrg = false;
			int? address = GetAddressArg(args, "address");
			if(address != null) {
				return address.Value;
			}
			int? prg = ParseOffsetArg(args, "prgOffset") ?? ParseOffsetArg(args, "offset");
			if(prg != null) {
				fromPrg = true;
				return PrgOffsetToCpu(cpu, prg.Value);
			}
			string? label = GetOptionalString(args, "label");
			if(label != null) {
				CodeLabel found = LabelManager.GetLabel(label) ?? throw new McpToolException("unknown_label", $"Label not found: {label}");
				AddressInfo rel = DebugApi.GetRelativeAddress(found.GetAbsoluteAddress(), cpu);
				if(rel.Address < 0) {
					throw new McpToolException("unmapped", $"Label {label} is not mapped into the {cpu} address space right now.");
				}
				return rel.Address;
			}
			return (int)DebugApi.GetProgramCounter(cpu, true);
		}

		private static int PrgOffsetToCpu(CpuType cpu, int prgOffset)
		{
			MemoryType prgType = cpu.GetPrgRomMemoryType();
			int size = DebugApi.GetMemorySize(prgType);
			if(prgOffset < 0 || prgOffset >= size) {
				throw new McpToolException("invalid_argument", $"prgOffset {prgOffset} is outside the ROM (size {size}).");
			}
			AddressInfo rel = DebugApi.GetRelativeAddress(new AddressInfo() { Address = prgOffset, Type = prgType }, cpu);
			if(rel.Address < 0) {
				throw new McpToolException("unmapped", $"ROM offset 0x{prgOffset:X6} is not mapped into the {cpu} address space right now.");
			}
			return rel.Address;
		}

		private static bool IsSnesCpu(CpuType cpu) => cpu == CpuType.Snes || cpu == CpuType.Sa1;

		private static bool? GetFlagArg(JsonElement element, string name)
		{
			if(!TryGetProperty(element, name, out JsonElement value)) {
				return null;
			}
			return value.ValueKind switch {
				JsonValueKind.True => true,
				JsonValueKind.False => false,
				JsonValueKind.Number => value.GetInt32() != 0,
				JsonValueKind.String => (value.GetString() ?? "").Trim() switch { "8" or "1" or "true" => true, "16" or "0" or "false" => false, _ => null },
				_ => null
			};
		}

		/// <summary>The starting CPU flags: m/x for the 65816 (default the current P), cpuFlags for other CPUs.</summary>
		private static byte GetStartFlags(JsonElement args, CpuType cpu)
		{
			if(IsSnesCpu(cpu)) {
				byte flags = 0;
				try {
					SnesCpuState state = DebugApi.GetCpuState<SnesCpuState>(cpu);
					flags = (byte)((byte)state.PS & (SnesFlagM | SnesFlagX));
				} catch(Exception) {
					flags = SnesFlagM | SnesFlagX;
				}
				bool? m = GetFlagArg(args, "m");
				bool? x = GetFlagArg(args, "x");
				if(m != null) flags = (byte)(m.Value ? flags | SnesFlagM : flags & ~SnesFlagM);
				if(x != null) flags = (byte)(x.Value ? flags | SnesFlagX : flags & ~SnesFlagX);
				return flags;
			}
			return (byte)(GetOptionalInt(args, "cpuFlags") ?? 0);
		}

		private static string FormatCodeAddress(CpuType cpu, int address)
		{
			return IsSnesCpu(cpu) ? $"{(address >> 16) & 0xFF:X2}:{address & 0xFFFF:X4}" : address.ToString("X4", CultureInfo.InvariantCulture);
		}

		private static string BytesText(byte[] data) => string.Join(" ", data.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

		private static int NextCodeAddress(CpuType cpu, int address, int size)
		{
			// The 65816 program counter wraps inside its bank.
			return IsSnesCpu(cpu) ? (address & 0xFF0000) | ((address + size) & 0xFFFF) : address + size;
		}

		private static string? LabelAt(AddressInfo abs)
		{
			if(abs.Address < 0) {
				return null;
			}
			CodeLabel? label = LabelManager.GetLabel((uint)abs.Address, abs.Type);
			return label != null && label.Label.Length > 0 ? label.Label : null;
		}

		private static string? CommentAt(AddressInfo abs)
		{
			if(abs.Address < 0) {
				return null;
			}
			CodeLabel? label = LabelManager.GetLabel((uint)abs.Address, abs.Type);
			return label != null && label.Comment.Length > 0 ? label.Comment : null;
		}

		/// <summary>Name for a code address: the loaded label, else code_ + ROM offset (the gaia form), else loc_ + CPU address.</summary>
		private static string CodeName(CpuType cpu, int cpuAddress)
		{
			AddressInfo abs = DebugApi.GetAbsoluteAddress(new AddressInfo() { Address = cpuAddress, Type = cpu.ToMemoryType() });
			string? label = LabelAt(abs);
			if(label != null) {
				return label;
			}
			if(abs.Address >= 0 && abs.Type == cpu.GetPrgRomMemoryType()) {
				return $"code_{abs.Address:X6}";
			}
			return $"loc_{cpuAddress:X6}";
		}

		private sealed class DecodedRow
		{
			public required StaticInstructionData Data;
			public string? Note;
			public int? Target;
			public bool Ends;
		}

		private JsonObject RowJson(CpuType cpu, DecodedRow row)
		{
			StaticInstructionData d = row.Data;
			bool isPrg = d.AbsoluteAddress.Address >= 0 && d.AbsoluteAddress.Type == cpu.GetPrgRomMemoryType();
			JsonObject node = new JsonObject() {
				["address"] = FormatCodeAddress(cpu, d.CpuAddress),
				["cpu"] = d.CpuAddress,
				["prgOffset"] = isPrg ? Num(d.AbsoluteAddress.Address) : null,
				["bytes"] = BytesText(d.ByteCode),
				["text"] = d.Text
			};
			if(!isPrg && d.AbsoluteAddress.Address >= 0) {
				node["memoryType"] = d.AbsoluteAddress.Type.ToString();
				node["absAddress"] = d.AbsoluteAddress.Address;
			}
			if(IsSnesCpu(cpu)) {
				node["m8"] = (d.FlagsIn & SnesFlagM) != 0;
				node["x8"] = (d.FlagsIn & SnesFlagX) != 0;
			} else if(d.FlagsIn != 0) {
				node["cpuFlags"] = d.FlagsIn;
			}
			if(d.FlagsFromCache) {
				node["stateFromRun"] = true;
			}
			string? label = LabelAt(d.AbsoluteAddress);
			if(label != null) node["label"] = label;
			string? comment = CommentAt(d.AbsoluteAddress);
			if(comment != null) node["comment"] = comment;
			if(row.Target != null) {
				node["target"] = FormatCodeAddress(cpu, row.Target.Value);
				node["targetName"] = CodeName(cpu, row.Target.Value);
			}
			if(row.Note != null) node["note"] = row.Note;
			if(row.Ends) node["ends"] = true;
			return node;
		}

		private static string TextListing(CpuType cpu, IEnumerable<DecodedRow> rows)
		{
			StringBuilder sb = new StringBuilder();
			foreach(DecodedRow row in rows) {
				StaticInstructionData d = row.Data;
				string? label = LabelAt(d.AbsoluteAddress);
				if(label != null) {
					sb.Append(label).Append(":\n");
				}
				string prefix = FormatCodeAddress(cpu, d.CpuAddress);
				if(d.AbsoluteAddress.Address >= 0 && d.AbsoluteAddress.Type == cpu.GetPrgRomMemoryType()) {
					prefix += $" [{d.AbsoluteAddress.Address:X6}]";
				}
				string line = $"{prefix}  {BytesText(d.ByteCode),-12} {d.Text}";
				List<string> notes = new List<string>();
				if(IsSnesCpu(cpu)) notes.Add(((d.FlagsIn & SnesFlagM) != 0 ? "m8" : "m16") + " " + ((d.FlagsIn & SnesFlagX) != 0 ? "x8" : "x16") + (d.FlagsFromCache ? " ran" : ""));
				string? comment = CommentAt(d.AbsoluteAddress);
				if(comment != null) notes.Add(comment.Replace("\n", " / "));
				if(row.Note != null) notes.Add(row.Note);
				sb.Append(notes.Count > 0 ? $"{line,-48} ; {string.Join("; ", notes)}" : line).Append('\n');
			}
			return sb.ToString();
		}

		// ---------------------------------------------------------------------------------------------
		// disassemble
		// ---------------------------------------------------------------------------------------------

		private McpToolResult ToolDisassemble(JsonElement args)
		{
			CpuType cpu = ResolveCpuType(GetOptionalString(args, "cpuType")) ?? GetPrimaryCpuType();
			int start = ResolveCodeStart(args, cpu, out bool fromPrg);
			byte flags = GetStartFlags(args, cpu);
			bool useRunState = GetOptionalBool(args, "useRunState") ?? true;
			bool stopAtEnd = GetOptionalBool(args, "stopAtEnd") ?? false;
			string format = (GetOptionalString(args, "format") ?? "json").Trim().ToLowerInvariant();

			int? endCpu = null;
			int? length = GetOptionalInt(args, "length");
			if(TryGetProperty(args, "end", out JsonElement endElement) && endElement.ValueKind != JsonValueKind.Null) {
				endCpu = fromPrg ? PrgOffsetToCpu(cpu, ParseOffsetArg(args, "end")!.Value - 1) + 1 : ParseCpuAddress(endElement);
			} else if(length != null) {
				endCpu = start + Math.Max(1, length.Value);
			}
			int count = Math.Clamp(GetOptionalInt(args, "count") ?? (endCpu != null ? MaxDisassembleRows : 64), 1, MaxDisassembleRows);

			List<DecodedRow> rows = new List<DecodedRow>();
			int address = start;
			string stopReason = "count";
			while(rows.Count < count) {
				if(endCpu != null && address >= endCpu.Value) {
					stopReason = "end";
					break;
				}
				StaticInstructionData? d = DebugApi.DisassembleStatic(cpu, (uint)address, flags, useRunState);
				if(d == null || d.OpSize == 0) {
					stopReason = "outside the address space";
					break;
				}
				DecodedRow row = new DecodedRow() { Data = d };
				if(IsSnesCpu(cpu)) {
					row.Target = SnesJumpTarget(d);
					if(d.ByteCode[0] == 0x28) {
						row.Note = "PLP: the state after it comes from the stack; the listing keeps the one before";
					}
				}
				row.Ends = d.IsReturn || (d.IsUnconditionalJump && !d.IsJumpToSub);
				rows.Add(row);
				flags = d.FlagsOut;
				if(stopAtEnd && row.Ends) {
					stopReason = "end of routine";
					break;
				}
				// Linear listing: the next byte, also across a bank end (a range is a run of bytes).
				address = IsSnesCpu(cpu) && ((address & 0xFFFF) + d.OpSize) > 0xFFFF && endCpu == null ? NextCodeAddress(cpu, address, d.OpSize) : address + d.OpSize;
			}

			if(format == "text") {
				return McpToolResult.Text(TextListing(cpu, rows));
			}
			if(format == "gaialabs") {
				if(!IsSnesCpu(cpu)) {
					throw new McpToolException("unsupported", "format gaialabs is for the 65816 (Snes, Sa1). Use json or text for other CPUs.");
				}
				return McpToolResult.Text(GaiaFormat(cpu, rows, new HashSet<int>() { start }, $"Linear disassembly from {FormatCodeAddress(cpu, start)}"));
			}

			JsonArray outRows = new JsonArray();
			foreach(DecodedRow row in rows) {
				outRows.Add((JsonNode)RowJson(cpu, row));
			}
			return Json(new JsonObject() {
				["cpuType"] = cpu.ToString(),
				["start"] = FormatCodeAddress(cpu, start),
				["next"] = FormatCodeAddress(cpu, address),
				["stopReason"] = stopReason,
				["rowCount"] = rows.Count,
				["rows"] = outRows
			});
		}

		/// <summary>65816: the CPU address a branch or direct jump goes to (JSR/JMP absolute stay in the program bank), else null.</summary>
		private static int? SnesJumpTarget(StaticInstructionData d)
		{
			if(d.OperandAddress < 0 || d.ByteCode.Length == 0) {
				return null;
			}
			byte op = d.ByteCode[0];
			SnesAddrMode mode = (SnesAddrMode)d.AddrMode;
			if(op == 0x62) {
				return null; // PER pushes an address, it does not jump
			}
			return op switch {
				0x20 or 0x4C => (d.CpuAddress & 0xFF0000) | (d.OperandAddress & 0xFFFF), // JSR / JMP absolute: program bank
				0x22 or 0x5C => d.OperandAddress & 0xFFFFFF, // JSL / JML long
				_ => mode == SnesAddrMode.Rel || mode == SnesAddrMode.RelLng ? d.OperandAddress : null
			};
		}

		// ---------------------------------------------------------------------------------------------
		// trace_code
		// ---------------------------------------------------------------------------------------------

		private sealed record TraceWork(int Address, byte Flags, ImmutableFlagStack Php, int Routine, int From);

		/// <summary>A small persistent stack of P values pushed by PHP.</summary>
		private sealed class ImmutableFlagStack
		{
			public static readonly ImmutableFlagStack Empty = new ImmutableFlagStack(0, null, 0);
			public byte Top { get; }
			public ImmutableFlagStack? Rest { get; }
			public int Depth { get; }
			private ImmutableFlagStack(byte top, ImmutableFlagStack? rest, int depth) { Top = top; Rest = rest; Depth = depth; }
			public ImmutableFlagStack Push(byte value) => new ImmutableFlagStack(value, this, Depth + 1);
		}

		private McpToolResult ToolTraceCode(JsonElement args)
		{
			CpuType cpu = ResolveCpuType(GetOptionalString(args, "cpuType")) ?? GetPrimaryCpuType();
			if(!IsSnesCpu(cpu)) {
				throw new McpToolException("unsupported", "trace_code follows 65816 code (Snes, Sa1). For other CPUs use disassemble with stopAtEnd.");
			}
			bool followCalls = GetOptionalBool(args, "followCalls") ?? false;
			bool stopAtCop = GetOptionalBool(args, "stopAtCop") ?? false;
			bool useRunState = GetOptionalBool(args, "useRunState") ?? true;
			int maxInstructions = Math.Clamp(GetOptionalInt(args, "maxInstructions") ?? 5000, 1, MaxTraceInstructions);
			string format = (GetOptionalString(args, "format") ?? "json").Trim().ToLowerInvariant();

			List<(int Address, byte Flags)> entries = new List<(int, byte)>();
			bool hasMain = TryGetProperty(args, "address", out _) || TryGetProperty(args, "prgOffset", out _) || TryGetProperty(args, "offset", out _) || TryGetProperty(args, "label", out _);
			bool hasList = TryGetProperty(args, "entries", out JsonElement list) && list.ValueKind == JsonValueKind.Array;
			if(hasMain || !hasList) {
				int entry = ResolveCodeStart(args, cpu, out _);
				entries.Add((entry, EntryFlags(cpu, entry, args, args, useRunState)));
			}
			if(hasList) {
				foreach(JsonElement item in list.EnumerateArray()) {
					int entry = item.ValueKind == JsonValueKind.Object ? ResolveCodeStart(item, cpu, out _) : ParseCpuAddress(item);
					entries.Add((entry, EntryFlags(cpu, entry, item.ValueKind == JsonValueKind.Object ? item : args, args, useRunState)));
				}
			}

			Dictionary<int, DecodedRow> decoded = new Dictionary<int, DecodedRow>();
			Dictionary<int, byte> stateAt = new Dictionary<int, byte>();
			HashSet<int> routineEntries = new HashSet<int>();
			HashSet<int> branchTargets = new HashSet<int>();
			JsonArray calls = new JsonArray();
			JsonArray indirect = new JsonArray();
			JsonArray conflicts = new JsonArray();
			JsonArray notes = new JsonArray();
			HashSet<string> seenConflicts = new HashSet<string>();
			Stack<TraceWork> work = new Stack<TraceWork>();
			bool truncated = false;

			foreach((int address, byte flags) in entries.AsEnumerable().Reverse()) {
				routineEntries.Add(address);
				work.Push(new TraceWork(address, flags, ImmutableFlagStack.Empty, address, -1));
			}

			string StateText(byte f) => ((f & SnesFlagM) != 0 ? "M=1" : "M=0") + " " + ((f & SnesFlagX) != 0 ? "X=1" : "X=0");

			while(work.Count > 0) {
				TraceWork item = work.Pop();
				int address = item.Address;
				byte flags = item.Flags;
				ImmutableFlagStack php = item.Php;
				int from = item.From;

				while(true) {
					if(stateAt.TryGetValue(address, out byte known)) {
						if((known & (SnesFlagM | SnesFlagX)) != (flags & (SnesFlagM | SnesFlagX))) {
							string key = $"{address}:{flags}";
							if(seenConflicts.Add(key)) {
								conflicts.Add((JsonNode)new JsonObject() {
									["address"] = FormatCodeAddress(cpu, address),
									["readWith"] = StateText(known),
									["reachedWith"] = StateText(flags),
									["from"] = from >= 0 ? FormatCodeAddress(cpu, from) : null
								});
							}
						}
						break;
					}
					if(decoded.Count >= maxInstructions) {
						truncated = true;
						break;
					}

					StaticInstructionData? d = DebugApi.DisassembleStatic(cpu, (uint)address, flags, useRunState);
					if(d == null || d.OpSize == 0) {
						notes.Add((JsonNode)JsonValue.Create($"{FormatCodeAddress(cpu, address)}: outside the address space")!);
						break;
					}
					if(d.FlagsFromCache && (d.FlagsIn & (SnesFlagM | SnesFlagX)) != (flags & (SnesFlagM | SnesFlagX))) {
						notes.Add((JsonNode)JsonValue.Create($"{FormatCodeAddress(cpu, address)}: traced with {StateText(flags)}, but it ran with {StateText(d.FlagsIn)}; the run wins")!);
					}
					flags = d.FlagsIn;
					stateAt[address] = flags;
					DecodedRow row = new DecodedRow() { Data = d, Target = SnesJumpTarget(d) };
					decoded[address] = row;

					byte op = d.ByteCode[0];
					byte next = d.FlagsOut;
					int nextAddress = NextCodeAddress(cpu, address, d.OpSize);
					bool fallThrough = true;

					if(op == 0x08) {
						php = php.Push(flags);
					} else if(op == 0x28) {
						if(php.Depth > 0) {
							next = (byte)((next & ~(SnesFlagM | SnesFlagX)) | (php.Top & (SnesFlagM | SnesFlagX)));
							php = php.Rest!;
						} else {
							row.Note = "PLP without a PHP on this path: the state after it is unknown, the trace keeps the one before";
						}
					} else if(op == 0x60 || op == 0x6B || op == 0x40) {
						row.Ends = true;
						fallThrough = false;
					} else if(op == 0xDB) {
						row.Ends = true;
						row.Note = "STP";
						fallThrough = false;
					} else if(op == 0x20 || op == 0x22) {
						if(row.Target != null) {
							calls.Add((JsonNode)new JsonObject() {
								["from"] = FormatCodeAddress(cpu, address),
								["target"] = FormatCodeAddress(cpu, row.Target.Value),
								["name"] = CodeName(cpu, row.Target.Value),
								["kind"] = op == 0x22 ? "JSL" : "JSR"
							});
							if(followCalls && !stateAt.ContainsKey(row.Target.Value)) {
								routineEntries.Add(row.Target.Value);
								work.Push(new TraceWork(row.Target.Value, next, ImmutableFlagStack.Empty, row.Target.Value, address));
							}
						}
					} else if(op == 0xFC || op == 0x6C || op == 0x7C || op == 0xDC) {
						indirect.Add((JsonNode)new JsonObject() {
							["from"] = FormatCodeAddress(cpu, address),
							["text"] = d.Text,
							["kind"] = op == 0xFC ? "JSR (abs,X)" : op == 0x6C ? "JMP (abs)" : op == 0x7C ? "JMP (abs,X)" : "JML [abs]"
						});
						if(op != 0xFC) {
							row.Ends = true;
							fallThrough = false;
						}
					} else if(op == 0x00 || op == 0x02) {
						if(op == 0x02 && stopAtCop) {
							row.Ends = true;
							row.Note = "COP: the path ends here (stopAtCop)";
							fallThrough = false;
						}
					} else if(row.Target != null) {
						bool unconditional = op == 0x80 || op == 0x82 || op == 0x4C || op == 0x5C;
						branchTargets.Add(row.Target.Value);
						work.Push(new TraceWork(row.Target.Value, next, php, item.Routine, address));
						if(unconditional) {
							row.Ends = true;
							fallThrough = false;
						}
					}

					if(!fallThrough) {
						break;
					}
					from = address;
					address = nextAddress;
					flags = next;
				}
			}

			List<DecodedRow> rows = decoded.Values.OrderBy(r => r.Data.CpuAddress).ToList();

			// Instructions that overlap the next one: a branch into the middle of an instruction, or two states.
			for(int i = 0; i + 1 < rows.Count; i++) {
				int end = rows[i].Data.CpuAddress + rows[i].Data.OpSize;
				if(end > rows[i + 1].Data.CpuAddress) {
					rows[i + 1].Note = (rows[i + 1].Note != null ? rows[i + 1].Note + "; " : "") + $"overlaps the instruction at {FormatCodeAddress(cpu, rows[i].Data.CpuAddress)}";
				}
			}

			if(format == "text") {
				return McpToolResult.Text(TextListing(cpu, rows));
			}
			if(format == "gaialabs") {
				HashSet<int> starts = new HashSet<int>(routineEntries);
				return McpToolResult.Text(GaiaFormat(cpu, rows, starts, $"Traced from {string.Join(", ", entries.Select(e => FormatCodeAddress(cpu, e.Address)))}", branchTargets));
			}

			JsonArray ranges = new JsonArray();
			MemoryType prgType = cpu.GetPrgRomMemoryType();
			int rangeStart = -1, rangeEnd = -1;
			foreach(DecodedRow row in rows.Where(r => r.Data.AbsoluteAddress.Type == prgType && r.Data.AbsoluteAddress.Address >= 0).OrderBy(r => r.Data.AbsoluteAddress.Address)) {
				int s = row.Data.AbsoluteAddress.Address, e = s + row.Data.OpSize;
				if(rangeStart >= 0 && s <= rangeEnd) {
					rangeEnd = Math.Max(rangeEnd, e);
					continue;
				}
				if(rangeStart >= 0) ranges.Add((JsonNode)new JsonObject() { ["start"] = rangeStart, ["end"] = rangeEnd, ["hex"] = $"{rangeStart:X6}-{rangeEnd - 1:X6}" });
				rangeStart = s;
				rangeEnd = e;
			}
			if(rangeStart >= 0) ranges.Add((JsonNode)new JsonObject() { ["start"] = rangeStart, ["end"] = rangeEnd, ["hex"] = $"{rangeStart:X6}-{rangeEnd - 1:X6}" });

			JsonArray labels = new JsonArray();
			foreach(int target in branchTargets.Union(routineEntries).OrderBy(t => t)) {
				labels.Add((JsonNode)new JsonObject() { ["address"] = FormatCodeAddress(cpu, target), ["name"] = CodeName(cpu, target), ["routine"] = routineEntries.Contains(target) });
			}

			JsonArray outRows = new JsonArray();
			foreach(DecodedRow row in rows) {
				outRows.Add((JsonNode)RowJson(cpu, row));
			}
			return Json(new JsonObject() {
				["cpuType"] = cpu.ToString(),
				["entries"] = new JsonArray(entries.Select(e => (JsonNode?)new JsonObject() { ["address"] = FormatCodeAddress(cpu, e.Address), ["state"] = StateText(e.Flags) }).ToArray()),
				["instructionCount"] = rows.Count,
				["truncated"] = truncated,
				["ranges"] = ranges,
				["labels"] = labels,
				["calls"] = calls,
				["indirectJumps"] = indirect,
				["conflicts"] = conflicts,
				["notes"] = notes,
				["rows"] = outRows
			});
		}

		private static byte EntryFlags(CpuType cpu, int entry, JsonElement entryArgs, JsonElement args, bool useRunState)
		{
			byte flags = GetStartFlags(args, cpu);
			bool? m = GetFlagArg(entryArgs, "m");
			bool? x = GetFlagArg(entryArgs, "x");
			if(m != null) flags = (byte)(m.Value ? flags | SnesFlagM : flags & ~SnesFlagM);
			if(x != null) flags = (byte)(x.Value ? flags | SnesFlagX : flags & ~SnesFlagX);
			return flags;
		}

		// ---------------------------------------------------------------------------------------------
		// GaiaLabs-style output (65816)
		// ---------------------------------------------------------------------------------------------

		private string GaiaFormat(CpuType cpu, List<DecodedRow> rows, HashSet<int> routineStarts, string title, HashSet<int>? extraTargets = null)
		{
			HashSet<int> inListing = new HashSet<int>(rows.Select(r => r.Data.CpuAddress));
			HashSet<int> targets = new HashSet<int>(extraTargets ?? new HashSet<int>());
			foreach(DecodedRow row in rows) {
				if(row.Target != null && inListing.Contains(row.Target.Value)) {
					targets.Add(row.Target.Value);
				}
			}

			Dictionary<string, string> defines = new Dictionary<string, string>(StringComparer.Ordinal);
			StringBuilder body = new StringBuilder();
			bool open = false;
			int? previousEnd = null;
			MemoryType prgType = cpu.GetPrgRomMemoryType();

			foreach(DecodedRow row in rows) {
				StaticInstructionData d = row.Data;
				bool gap = previousEnd != null && previousEnd.Value != d.CpuAddress;
				bool isStart = routineStarts.Contains(d.CpuAddress) || gap || !open;
				string name = CodeName(cpu, d.CpuAddress);
				string? comment = CommentAt(d.AbsoluteAddress);

				if(isStart) {
					if(open) {
						body.Append("}\n\n");
					}
					if(comment != null && comment.Contains('\n')) {
						foreach(string line in comment.Split('\n')) body.Append("; ").Append(line.TrimEnd()).Append('\n');
						comment = null;
					}
					body.Append(name).Append(" {\n");
					open = true;
				} else if(targets.Contains(d.CpuAddress) || LabelAt(d.AbsoluteAddress) != null) {
					body.Append('\n');
					if(comment != null && comment.Contains('\n')) {
						foreach(string line in comment.Split('\n')) body.Append("; ").Append(line.TrimEnd()).Append('\n');
						comment = null;
					}
					body.Append("  ").Append(name).Append(":\n");
				}

				string instruction = GaiaInstruction(cpu, d, inListing, defines);
				string tag = d.AbsoluteAddress.Type == prgType && d.AbsoluteAddress.Address >= 0 ? $"; {{{d.AbsoluteAddress.Address}}}" : $"; {{{FormatCodeAddress(cpu, d.CpuAddress)}}}";
				string trailing = comment != null ? " " + comment.Replace("\n", " ") : "";
				if(row.Note != null) trailing += $" [{row.Note}]";
				body.Append("    ").Append(instruction.PadRight(21)).Append(' ').Append(tag).Append(trailing).Append('\n');
				previousEnd = NextCodeAddress(cpu, d.CpuAddress, d.OpSize);
			}
			if(open) {
				body.Append("}\n");
			}

			StringBuilder sb = new StringBuilder();
			sb.Append("; ").Append(title).Append(" (GaiaMesen static disassembly: names from the loaded labels; not checked against a gaia map)\n");
			sb.Append("---------------------------------------------\n\n");
			if(defines.Count > 0) {
				foreach(KeyValuePair<string, string> def in defines.OrderBy(d => d.Value).ThenBy(d => d.Key)) {
					sb.Append('!').Append(def.Key.PadRight(31)).Append(def.Value).Append('\n');
				}
				sb.Append("\n---------------------------------------------\n\n");
			}
			sb.Append(body);
			return sb.ToString();
		}

		/// <summary>One 65816 instruction in the GaiaLabs syntax.</summary>
		private string GaiaInstruction(CpuType cpu, StaticInstructionData d, HashSet<int> inListing, Dictionary<string, string> defines)
		{
			byte[] b = d.ByteCode;
			string mnemonic = d.Text.Split(' ', 2)[0].ToUpperInvariant();
			SnesAddrMode mode = (SnesAddrMode)d.AddrMode;
			int size = d.OpSize;
			int value = size switch { 2 => b[1], 3 => b[1] | (b[2] << 8), 4 => b[1] | (b[2] << 8) | (b[3] << 16), _ => 0 };
			int programBank = d.CpuAddress & 0xFF0000;
			string Hex(int v, int digits) => "$" + v.ToString("X" + digits, CultureInfo.InvariantCulture);

			// A ROM label at a CPU address: (label, offset) or null.
			string? RomRef(int cpuAddress)
			{
				AddressInfo abs = DebugApi.GetAbsoluteAddress(new AddressInfo() { Address = cpuAddress, Type = cpu.ToMemoryType() });
				if(abs.Address < 0 || abs.Type != cpu.GetPrgRomMemoryType()) {
					return null;
				}
				string? exact = LabelAt(abs);
				if(exact != null) {
					return exact;
				}
				CodeLabel? covering = LabelManager.GetAllLabels().FirstOrDefault(l => l.MemoryType == abs.Type && l.Label.Length > 0 && l.Length > 1 && abs.Address > l.Address && abs.Address < l.Address + l.Length);
				return covering != null ? $"{covering.Label}+{abs.Address - covering.Address}" : null;
			}

			// A RAM / register name, as a file define with the operand as encoded.
			string RamRef(int cpuAddress, int encoded, int digits)
			{
				AddressInfo abs = DebugApi.GetAbsoluteAddress(new AddressInfo() { Address = cpuAddress, Type = cpu.ToMemoryType() });
				string? name = abs.Address >= 0 && abs.Type != cpu.GetPrgRomMemoryType() ? LabelAt(abs) : null;
				if(name == null) {
					return Hex(encoded, digits);
				}
				string definedValue = encoded.ToString("X" + digits, CultureInfo.InvariantCulture);
				if(defines.TryGetValue(name, out string? existing) && existing != definedValue) {
					return Hex(encoded, digits);
				}
				defines[name] = definedValue;
				return "$" + name;
			}

			string Abs16()
			{
				// Data bank unknown here: low addresses are the WRAM mirror, $2000-$7FFF registers, the rest the program bank.
				int cpuAddress = value < 0x8000 ? value : programBank | value;
				if(value >= 0x8000) {
					string? rom = RomRef(cpuAddress);
					if(rom != null) return "$&" + rom;
				}
				return RamRef(cpuAddress, value, 4);
			}

			string Long24()
			{
				string? rom = RomRef(value);
				return rom != null ? "$@" + rom : RamRef(value, value, 6);
			}

			string BranchTarget(int target) => CodeName(cpu, target);

			string operand = b[0] switch {
				0x20 or 0x4C => (RomRef(programBank | value) is string j ? "$&" + j : "$&" + CodeName(cpu, programBank | value)),
				0x22 or 0x5C => (RomRef(value) is string jl ? "$@" + jl : "$@" + CodeName(cpu, value)),
				0xF4 => RomRef(programBank | value) is string pea ? "$&" + pea : Hex(value, 4),
				0xD4 => "(" + Hex(value, 2) + ")",
				_ => ""
			};
			if(operand.Length == 0) operand = mode switch {
				SnesAddrMode.Sig8 or SnesAddrMode.Imm8 => "#" + Hex(value, 2),
				SnesAddrMode.Imm16 => "#" + Hex(value, 4),
				SnesAddrMode.ImmX or SnesAddrMode.ImmM => "#" + Hex(value, size == 2 ? 2 : 4),
				SnesAddrMode.Abs => Abs16(),
				SnesAddrMode.AbsIdxX => Abs16() + ", X",
				SnesAddrMode.AbsIdxY => Abs16() + ", Y",
				SnesAddrMode.AbsInd => "(" + (RomRef(programBank | value) is string p ? "$&" + p : RamRef(value, value, 4)) + ")",
				SnesAddrMode.AbsIdxXInd => "(" + (RomRef(programBank | value) is string t ? "$&" + t : Hex(value, 4)) + ", X)",
				SnesAddrMode.AbsIndLng => "[" + RamRef(value, value, 4) + "]",
				SnesAddrMode.AbsLng => Long24(),
				SnesAddrMode.AbsLngIdxX => Long24() + ", X",
				SnesAddrMode.Acc or SnesAddrMode.Imp or SnesAddrMode.Stk => "",
				SnesAddrMode.BlkMov => $"#{Hex(b[2], 2)}, #{Hex(b[1], 2)}",
				SnesAddrMode.Dir => Hex(value, 2),
				SnesAddrMode.DirIdxX => Hex(value, 2) + ", X",
				SnesAddrMode.DirIdxY => Hex(value, 2) + ", Y",
				SnesAddrMode.DirInd => "(" + Hex(value, 2) + ")",
				SnesAddrMode.DirIndLng => "[" + Hex(value, 2) + "]",
				SnesAddrMode.DirIndIdxY => "(" + Hex(value, 2) + "), Y",
				SnesAddrMode.DirIndLngIdxY => "[" + Hex(value, 2) + "], Y",
				SnesAddrMode.DirIdxIndX => "(" + Hex(value, 2) + ", X)",
				SnesAddrMode.StkRel => Hex(value, 2) + ", S",
				SnesAddrMode.StkRelIndIdxY => "(" + Hex(value, 2) + ", S), Y",
				SnesAddrMode.Rel or SnesAddrMode.RelLng => BranchTarget(d.OperandAddress),
				_ => d.Text.Contains(' ') ? d.Text.Split(' ', 2)[1] : ""
			};
			return operand.Length > 0 ? mnemonic + " " + operand : mnemonic;
		}

		// ---------------------------------------------------------------------------------------------
		// assemble
		// ---------------------------------------------------------------------------------------------

		private static readonly string[] AssemblerErrors = {
			"", "", "Invalid syntax", "Relative jump is out of range (-128 to 127)", "Cannot redefine an existing label", "Operand is missing",
			"Operand is out of range (invalid value)", "Hexadecimal string is invalid", "Operand cannot contain spaces", "Invalid text trailing at the end of line",
			"Unknown label", "Invalid instruction", "Invalid binary value", "Invalid operands for instruction", "Invalid label name"
		};

		private McpToolResult ToolAssemble(JsonElement args)
		{
			CpuType cpu = ResolveCpuType(GetOptionalString(args, "cpuType")) ?? GetPrimaryCpuType();
			if(!cpu.SupportsAssembler()) {
				throw new McpToolException("unsupported", $"Mesen has no assembler for {cpu}. It has one for Snes, Sa1, Nes, Pce, Gameboy and Sms.");
			}
			string code = GetRequiredString(args, "code");
			int start = ResolveCodeStart(args, cpu, out _);
			bool write = GetOptionalBool(args, "write") ?? false;
			int? replaceBytes = GetOptionalInt(args, "replaceBytes");

			// Mesen's syntax has no space after the comma of an index; accept the GaiaLabs spacing.
			string[] lines = code.Replace("\r", "").Split('\n').Select(l => System.Text.RegularExpressions.Regex.Replace(l.Trim(), @",\s+", ",")).ToArray();
			short[] output = DebugApi.AssembleCode(cpu, string.Join('\n', lines), (uint)start);

			List<byte> bytes = new List<byte>();
			JsonArray lineNodes = new JsonArray();
			JsonArray errors = new JsonArray();
			List<byte> lineBytes = new List<byte>();
			int lineIndex = 0;
			int lineAddress = start;

			void FinishLine(string? error)
			{
				if(lineIndex < lines.Length && (lines[lineIndex].Length > 0 || error != null)) {
					JsonObject node = new JsonObject() {
						["line"] = lineIndex + 1,
						["source"] = lines[lineIndex],
						["address"] = FormatCodeAddress(cpu, lineAddress),
						["bytes"] = BytesText(lineBytes.ToArray())
					};
					if(error != null) {
						node["error"] = error;
						errors.Add((JsonNode)new JsonObject() { ["line"] = lineIndex + 1, ["source"] = lines[lineIndex], ["message"] = error });
					}
					lineNodes.Add((JsonNode)node);
				}
				lineAddress += lineBytes.Count;
				lineBytes.Clear();
				lineIndex++;
			}

			foreach(short s in output) {
				if(s >= 0) {
					bytes.Add((byte)s);
					lineBytes.Add((byte)s);
				} else if(s == -1) {
					FinishLine(null);
				} else {
					int code2 = -s;
					FinishLine(code2 < AssemblerErrors.Length ? AssemblerErrors[code2] : $"assembler error {s}");
				}
			}
			if(lineBytes.Count > 0 || lineIndex < lines.Length) {
				FinishLine(null);
			}

			JsonObject result = new JsonObject() {
				["cpuType"] = cpu.ToString(),
				["address"] = FormatCodeAddress(cpu, start),
				["size"] = bytes.Count,
				["bytes"] = BytesText(bytes.ToArray()),
				["lines"] = lineNodes,
				["errors"] = errors,
				["written"] = false
			};

			if(replaceBytes != null && bytes.Count > replaceBytes.Value) {
				result["error"] = $"The code needs {bytes.Count} bytes, more than replaceBytes ({replaceBytes.Value}). Nothing was written.";
				return Json(result, write);
			}

			if(write) {
				if(errors.Count > 0) {
					result["error"] = "The code has errors. Nothing was written.";
					return Json(result, true);
				}
				List<byte> toWrite = new List<byte>(bytes);
				if(replaceBytes != null) {
					byte nop = cpu.GetNopOpCode();
					while(toWrite.Count < replaceBytes.Value) toWrite.Add(nop);
				}
				if(toWrite.Count == 0) {
					result["error"] = "No bytes to write.";
					return Json(result, true);
				}
				MemoryType memType = cpu.ToMemoryType();
				byte[] original = DebugApi.GetMemoryValues(memType, (uint)start, (uint)(start + toWrite.Count - 1));
				DebugApi.SetMemoryValues(memType, (uint)start, toWrite.ToArray(), toWrite.Count);
				MappingNoteMemoryWrite();
				byte[] after = DebugApi.GetMemoryValues(memType, (uint)start, (uint)(start + toWrite.Count - 1));
				AddressInfo abs = DebugApi.GetAbsoluteAddress(new AddressInfo() { Address = start, Type = memType });
				result["written"] = true;
				result["writtenBytes"] = BytesText(toWrite.ToArray());
				result["padding"] = toWrite.Count - bytes.Count;
				result["originalBytes"] = BytesText(original);
				result["verified"] = after.SequenceEqual(toWrite);
				result["memoryType"] = abs.Address >= 0 ? abs.Type.ToString() : memType.ToString();
				result["absAddress"] = abs.Address >= 0 ? Num(abs.Address) : null;
				result["undo"] = new JsonObject() { ["tool"] = "write_memory", ["address"] = start, ["type"] = "cpu", ["data"] = new JsonArray(original.Select(v => (JsonNode?)JsonValue.Create((int)v)).ToArray()) };
			}
			return Json(result);
		}
	}
}
