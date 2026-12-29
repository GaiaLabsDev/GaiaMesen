using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Mesen.Mapping
{
	/// <summary>The ROM a session maps: hashes and size of the program ROM, and of the file when there is one.</summary>
	public sealed class MappingRomInfo
	{
		public string Sha1 { get; init; } = "";
		public string FileSha1 { get; init; } = "";
		public uint Crc32 { get; init; }
		public int Size { get; init; }
		public string Game { get; init; } = "";
		public string Region { get; init; } = "";

		/// <summary>Hashes the loaded program ROM (SNES only). Null when nothing that can be mapped is loaded.</summary>
		public static MappingRomInfo? FromLoadedRom(string? fileSha1)
		{
			int size = DebugApi.GetMemorySize(MemoryType.SnesPrgRom);
			if(size <= 0) {
				return null;
			}
			byte[] prg = DebugApi.GetMemoryValues(MemoryType.SnesPrgRom, 0, (uint)size - 1);
			return new MappingRomInfo() {
				Sha1 = Convert.ToHexString(SHA1.HashData(prg)).ToLowerInvariant(),
				FileSha1 = fileSha1 ?? "",
				Crc32 = MappingBundle.Crc32(prg),
				Size = size
			};
		}

		public MappingRomInfo WithGame(string game, string region) => new MappingRomInfo() {
			Sha1 = Sha1,
			FileSha1 = FileSha1,
			Crc32 = Crc32,
			Size = Size,
			Game = game,
			Region = region
		};
	}

	/// <summary>
	/// Records a playthrough for mapping, while the game runs normally. The same class serves the desktop app (in the
	/// background, on by default) and the MCP host (mapping_session), so players and agents produce the same bundles.
	///
	/// The session starts from an empty code/data log (the log from before is kept aside and merged back at the end), so the
	/// bundle's log holds only what this session ran. The run is cut into segments when a segment variable of the game's
	/// pack changes, when a save state is loaded and on reset; a game without a pack is cut every IntervalFrames instead, and
	/// MappingVariableFinder looks for the work RAM bytes that could serve as its pack's segment variables. At each cut the segment gets the code and data first seen in
	/// it, the routines (sub entry points) that ran with how often, the work RAM it read and wrote, and the watched RAM.
	/// Events of the pack (a value went down, a flag was set) note the moment and the code first seen since the last note.
	/// The core's mapping log adds indirect jumps with their pointer tables, DMA and HDMA setups, and BRK/STP/WDM hits.
	///
	/// All methods except Start/Stop are called on the emulation thread (frame notifications), so the state they read is
	/// consistent; nothing here blocks for long except a cut (a few milliseconds of copying).
	/// </summary>
	public sealed class MappingRecorder
	{
		public const int MaxSegments = 4000;
		public const int MaxEventsPerSegment = 200;
		public const int MaxWramRanges = 4000;
		/// <summary>Without segment variables (no pack), a segment is cut every this many frames (default 5 minutes).</summary>
		public int IntervalFrames { get; init; } = 18000;
		/// <summary>Work RAM is compared for scene variable candidates every this many frames.</summary>
		public const int VariableSampleFrames = 2;
		/// <summary>New code bytes, or DMA bytes (not HDMA), within one sample that count as a load (defaults 64 and 8 KB).</summary>
		public int LoadNewCode { get; init; } = 64;
		public int LoadDmaBytes { get; init; } = 8192;

		private readonly object _lock = new object();
		private readonly MappingPack _pack;
		private readonly MappingRomInfo _rom;
		private readonly string _recorderKind;
		private readonly string _sessionId = Guid.NewGuid().ToString("N");
		private readonly DateTime _startTime = DateTime.UtcNow;
		private readonly MemoryType _prg = MemoryType.SnesPrgRom;
		private readonly MemoryType _wram = MemoryType.SnesWorkRam;

		private CdlFlags[] _baselineCdl = Array.Empty<CdlFlags>();
		//ROM offsets first seen (code / data) in the current segment, in a candidate segment (a segment variable changed but has
		//not settled yet) and since the last pack event. The core reports them frame by frame (TakeMappingNewBytes).
		private List<int> _segCode = new List<int>(), _segData = new List<int>();
		private List<int> _candCode = new List<int>(), _candData = new List<int>();
		private readonly List<int> _eventCode = new List<int>();
		private readonly uint[] _newBytes = new uint[0x10000];
		private int _droppedNewBytes;
		private AddressCounters[] _segmentStartWram = Array.Empty<AddressCounters>();
		private Dictionary<int, uint> _segmentStartCalls = new Dictionary<int, uint>();
		//Counters when a segment variable first showed its new value: a cut for that change ends the segment there
		private (CdlFlags[] Cdl, Dictionary<int, uint> Calls, AddressCounters[] Wram, long Frame)? _candSnapshot;
		private Dictionary<int, uint> _suspectCounts = new Dictionary<int, uint>();
		private readonly MappingDmaLog _dma = new MappingDmaLog();
		private readonly JsonArray _segments = new JsonArray();
		private readonly List<JsonObject> _events = new List<JsonObject>();

		private bool _running;
		private bool _stopped;
		private long _frame;
		private readonly MappingVariableFinder _variables = new MappingVariableFinder();
		private int _sampleNewCode;
		private long _sampleDmaBytes;
		private long _segmentStartFrame;
		private int _segmentIndex;
		private string _segmentCause = "start";
		private int[] _segmentValues = Array.Empty<int>();
		private int[] _candidateValues = Array.Empty<int>();
		private int _candidateFrames;
		private readonly HashSet<string> _segmentTaint = new HashSet<string>();
		private readonly HashSet<string> _sessionFlags = new HashSet<string>();
		private JsonObject? _segmentState;
		private int _segmentEventCount;
		private int[] _eventPrev = Array.Empty<int>();
		private long[] _eventLastFrame = Array.Empty<long>();
		private int _logRestarts;

		/// <summary>Returns true while cheats are active (the desktop checks its cheat list; the MCP host has none).</summary>
		public Func<bool>? CheatsActive { get; set; }
		/// <summary>Returns true while something other than the game may be writing memory (open debug windows, MCP writes).</summary>
		public Func<bool>? ExternalWritesPossible { get; set; }
		/// <summary>Returns true while a user Lua script is loaded (the MCP host): it may write memory each frame.</summary>
		public Func<bool>? ScriptsActive { get; set; }

		public MappingRecorder(MappingPack pack, MappingRomInfo rom, string recorderKind)
		{
			_pack = pack;
			_rom = rom;
			_recorderKind = recorderKind;
		}

		public MappingPack Pack => _pack;
		public MappingRomInfo Rom => _rom;
		public string SessionId => _sessionId;
		public bool IsRunning => _running;
		public long Frames => _frame;
		public int SegmentCount => _segments.Count + (_running ? 1 : 0);

		public void Start()
		{
			lock(_lock) {
				if(_running || _stopped) {
					return;
				}
				DebugApi.InitializeDebugger();
				_baselineCdl = DebugApi.GetCdlData(0, (uint)_rom.Size, _prg);
				DebugApi.ResetCdl(_prg);
				DebugApi.ResetMemoryAccessCounts();
				DebugApi.ClearMappingLog();
				DebugApi.SetMappingLogEnabled(true);

				_segmentValues = ReadSegmentValues();
				_candidateValues = _segmentValues;
				_eventPrev = _pack.Events.Select(ReadEventValue).ToArray();
				_eventLastFrame = _pack.Events.Select(_ => long.MinValue / 2).ToArray();
				_segmentStartWram = new AddressCounters[0x20000];
				_segmentStartCalls = new Dictionary<int, uint>();
				_segmentStartFrame = 0;
				_running = true;
			}
		}

		private int ReadRam(int ram, int size, int mask)
		{
			int value = DebugApi.GetMemoryValue(_wram, (uint)ram);
			if(size > 1) {
				value |= DebugApi.GetMemoryValue(_wram, (uint)ram + 1) << 8;
			}
			return mask >= 0 ? value & mask : value;
		}

		private int[] ReadSegmentValues() => _pack.Segments.Select(s => ReadRam(s.Ram, s.Size, s.Mask)).ToArray();
		private int ReadEventValue(MappingPack.EventRule e) => ReadRam(e.Ram, e.Size, e.Mask);

		/// <summary>Called once per frame on the emulation thread.</summary>
		public void OnFrame()
		{
			lock(_lock) {
				if(!_running) {
					return;
				}
				_frame++;

				if(_frame % 300 == 0 && !DebugApi.IsMappingLogEnabled()) {
					//The debugger was released and started again: its log was reloaded from disk, so this segment's diffs are unreliable
					_logRestarts++;
					_segmentTaint.Add("logRestarted");
					DebugApi.SetMappingLogEnabled(true);
				}
				if(CheatsActive?.Invoke() == true) {
					_segmentTaint.Add("cheats");
				}
				if(ExternalWritesPossible?.Invoke() == true) {
					_segmentTaint.Add("debugger");
				}
				if(ScriptsActive?.Invoke() == true) {
					_segmentTaint.Add("script");
				}

				MappingDmaEvent[] dma = DebugApi.TakeMappingDmaEvents(out uint dropped);
				foreach(MappingDmaEvent d in dma) {
					if(!d.Flags.HasFlag(MappingDmaFlags.Hdma)) {
						_sampleDmaBytes += d.Size;
					}
				}
				if(dma.Length > 0 || dropped > 0) {
					_dma.Add(dma, _segmentIndex, dropped);
					if(dma.Length > 0) {
						_dma.ClassifyPending(DebugApi.GetPpuState<SnesPpuState>(CpuType.Snes));
					}
				}

				int[] values = _pack.Segments.Count > 0 ? ReadSegmentValues() : _segmentValues;
				bool same = values.SequenceEqual(_segmentValues);
				if(same) {
					if(_candidateFrames > 0) {
						//The change did not hold: what ran meanwhile belongs to this segment
						_segCode.AddRange(_candCode);
						_segData.AddRange(_candData);
						_candCode.Clear();
						_candData.Clear();
					}
					_candidateFrames = 0;
					_candidateValues = values;
					_candSnapshot = null;
					DrainNewBytes(_segCode, _segData);
				} else {
					if(_candidateFrames == 0 || !values.SequenceEqual(_candidateValues)) {
						if(_candidateFrames == 0) {
							_candSnapshot = TakeSnapshot();
						}
						_segCode.AddRange(_candCode);
						_segData.AddRange(_candData);
						_candCode.Clear();
						_candData.Clear();
						_candidateValues = values;
						_candidateFrames = 0;
					}
					//What ran in the frame the value changed already belongs to the new segment
					DrainNewBytes(_candCode, _candData);
					if(++_candidateFrames >= _pack.SettleFrames) {
						Cut("variable", values);
					}
				}

				CheckEvents();

				if(_frame % VariableSampleFrames == 0) {
					bool load = _sampleNewCode >= LoadNewCode || _sampleDmaBytes >= LoadDmaBytes;
					_variables.Observe(_frame, DebugApi.GetMemoryState(_wram), load);
					_sampleNewCode = 0;
					_sampleDmaBytes = 0;
				}
				if(_pack.Segments.Count == 0 && _frame - _segmentStartFrame >= IntervalFrames) {
					Cut("interval", _segmentValues);
				}
			}
		}

		private void DrainNewBytes(List<int> code, List<int> data)
		{
			while(true) {
				int count = DebugApi.TakeMappingNewBytes(_newBytes, out uint dropped);
				_droppedNewBytes += (int)dropped;
				for(int i = 0; i < count; i++) {
					uint v = _newBytes[i];
					if((v & 0x80000000) != 0) {
						data.Add((int)(v & 0x7FFFFFFF));
					} else {
						code.Add((int)v);
						_eventCode.Add((int)v);
						_sampleNewCode++;
					}
				}
				if(count < _newBytes.Length) {
					break;
				}
			}
		}

		private static JsonArray RangesOf(List<int> offsets, int max = 20000)
		{
			offsets.Sort();
			JsonArray result = new JsonArray();
			int i = 0;
			while(i < offsets.Count && result.Count < max) {
				int start = offsets[i], end = start + 1;
				i++;
				while(i < offsets.Count && offsets[i] <= end) {
					end = Math.Max(end, offsets[i] + 1);
					i++;
				}
				result.Add((JsonNode)new JsonArray(start, end));
			}
			return result;
		}

		private void CheckEvents()
		{
			for(int i = 0; i < _pack.Events.Count; i++) {
				MappingPack.EventRule rule = _pack.Events[i];
				int value = ReadEventValue(rule);
				int prev = _eventPrev[i];
				_eventPrev[i] = value;
				if(value == prev) {
					continue;
				}
				bool fire = rule.When switch {
					"change" => true,
					"increase" => value > prev,
					"decrease" => value < prev,
					"nonzero" => prev == 0 && value != 0,
					"zero" => prev != 0 && value == 0,
					"equals" => value == rule.Value,
					_ => false
				};
				if(!fire || _frame - _eventLastFrame[i] < rule.Cooldown || _segmentEventCount >= MaxEventsPerSegment) {
					continue;
				}
				_eventLastFrame[i] = _frame;
				_segmentEventCount++;

				JsonObject evt = new JsonObject() {
					["frame"] = _frame,
					["segment"] = _segmentIndex,
					["id"] = rule.Id,
					["label"] = rule.Label,
					["old"] = prev,
					["new"] = value,
					["newCode"] = RangesOf(_eventCode, 2000)
				};
				JsonObject watches = ReadWatches();
				if(watches.Count > 0) {
					evt["watches"] = watches;
				}
				_events.Add(evt);
				_eventCode.Clear();
			}
		}

		private JsonObject ReadWatches()
		{
			JsonObject result = new JsonObject();
			foreach(MappingPack.Watch watch in _pack.Watches) {
				byte[] bytes = DebugApi.GetMemoryValues(_wram, (uint)watch.Ram, (uint)(watch.Ram + watch.Length - 1));
				result[watch.Id] = Convert.ToHexString(bytes);
			}
			return result;
		}

		/// <summary>A save state was loaded: the run continues from another place, so a new segment starts.</summary>
		public void OnStateLoaded()
		{
			lock(_lock) {
				if(!_running) {
					return;
				}
				DrainNewBytes(_segCode, _segData);
				byte[] wram = DebugApi.GetMemoryValues(_wram, 0, 0x1FFFF);
				JsonObject state = new JsonObject() {
					["wramSha1"] = Convert.ToHexString(SHA1.HashData(wram)).ToLowerInvariant(),
					["cheatsActive"] = CheatsActive?.Invoke() == true
				};
				Cut("stateLoaded", ReadSegmentValues(), state);
				_eventPrev = _pack.Events.Select(ReadEventValue).ToArray();
			}
		}

		public void OnReset()
		{
			lock(_lock) {
				if(!_running) {
					return;
				}
				DrainNewBytes(_segCode, _segData);
				Cut("reset", ReadSegmentValues());
				_eventPrev = _pack.Events.Select(ReadEventValue).ToArray();
			}
		}

		/// <summary>Marks the current segment (cheats, debugger, ...): a merge leaves tainted segments out by default.</summary>
		public void Taint(string reason)
		{
			lock(_lock) {
				if(_running) {
					_segmentTaint.Add(reason);
				}
			}
		}

		public void Flag(string flag)
		{
			lock(_lock) {
				_sessionFlags.Add(flag);
			}
		}

		private JsonObject Labels(int[] values)
		{
			JsonObject labels = new JsonObject();
			for(int i = 0; i < _pack.Segments.Count && i < values.Length; i++) {
				labels[_pack.Segments[i].Id] = _pack.Segments[i].Name(values[i]);
			}
			return labels;
		}

		/// <summary>Ends the current segment and starts the next one.</summary>
		private void Cut(string cause, int[] newValues, JsonObject? newState = null)
		{
			//Bytes of a change that had not settled yet stay with this segment, unless the cut is for that change
			if(cause != "variable") {
				_segCode.AddRange(_candCode);
				_segData.AddRange(_candData);
				_candCode.Clear();
				_candData.Clear();
			}
			var snapshot = cause == "variable" && _candSnapshot != null ? _candSnapshot.Value : TakeSnapshot();
			_candSnapshot = null;
			CdlFlags[] cdl = snapshot.Cdl;
			AddressCounters[] wram = snapshot.Wram;
			AddressCounters[] wramStart = _segmentStartWram;
			long endFrame = snapshot.Frame;

			JsonObject segment = new JsonObject() {
				["index"] = _segmentIndex,
				["cause"] = _segmentCause,
				["startFrame"] = _segmentStartFrame,
				["endFrame"] = endFrame,
				["frames"] = endFrame - _segmentStartFrame,
				["label"] = string.Join("; ", Labels(_segmentValues).Select(l => $"{l.Key}={l.Value}")),
				["labels"] = Labels(_segmentValues),
				["values"] = new JsonArray(_segmentValues.Select(v => (JsonNode)v).ToArray()),
				["newCode"] = RangesOf(_segCode),
				["newData"] = RangesOf(_segData),
			};
			if(_segmentState != null) {
				segment["state"] = _segmentState;
			}

			//Routines that ran in this segment, with how often their first instruction ran (about how often they were called)
			Dictionary<int, uint> calls = snapshot.Calls;
			JsonArray routines = new JsonArray();
			foreach(KeyValuePair<int, uint> call in calls.OrderBy(c => c.Key)) {
				uint before = _segmentStartCalls.TryGetValue(call.Key, out uint b) ? b : 0;
				uint delta = Delta(call.Value, before);
				if(delta > 0) {
					routines.Add((JsonNode)new JsonArray(call.Key, (long)delta));
				}
			}
			segment["routines"] = routines;

			segment["wram"] = new JsonObject() {
				["written"] = WramRanges(wram, wramStart, c => c.WriteCounter),
				["read"] = WramRanges(wram, wramStart, c => c.ReadCounter)
			};

			JsonObject watches = ReadWatches();
			if(watches.Count > 0) {
				segment["watchesAtEnd"] = watches;
			}

			MappingSuspect[] suspects = DebugApi.GetMappingSuspects();
			JsonArray segmentSuspects = new JsonArray();
			foreach(MappingSuspect s in suspects) {
				uint before = _suspectCounts.TryGetValue(s.Offset, out uint b) ? b : 0;
				if(s.Count > before) {
					segmentSuspects.Add((JsonNode)new JsonObject() { ["offset"] = s.Offset, ["opcode"] = $"{s.OpCode:X2}", ["count"] = s.Count - before });
				}
				_suspectCounts[s.Offset] = s.Count;
			}
			if(segmentSuspects.Count > 0) {
				segment["suspects"] = segmentSuspects;
			}
			//Code where an earlier log of this session saw data: the CPU ran into data, or data and code share bytes
			int codeOverData = _segCode.Count(o => o < cdl.Length && cdl[o].HasFlag(CdlFlags.Data));
			if(codeOverData > 0) {
				segment["codeOverData"] = codeOverData;
			}
			bool suspect = segmentSuspects.Count > 0 || codeOverData > 16;
			if(suspect) {
				_segmentTaint.Add("suspect");
			}
			segment["taint"] = new JsonArray(_segmentTaint.OrderBy(t => t).Select(t => (JsonNode)t).ToArray());

			if(_segments.Count < MaxSegments) {
				_segments.Add((JsonNode)segment);
			} else {
				_sessionFlags.Add("segmentsTruncated");
			}

			_segmentIndex++;
			_segmentCause = cause;
			_segmentStartFrame = endFrame;
			_segmentValues = newValues;
			_candidateValues = newValues;
			_candidateFrames = 0;
			_segCode = _candCode;
			_segData = _candData;
			_candCode = new List<int>();
			_candData = new List<int>();
			_eventCode.Clear();
			_segmentStartWram = wram;
			_segmentStartCalls = calls;
			_segmentState = newState;
			_segmentEventCount = 0;
			_segmentTaint.Clear();
		}

		/// <summary>The code/data log, the call counts of every routine entry it knows, and the work RAM access counters, now.</summary>
		private (CdlFlags[] Cdl, Dictionary<int, uint> Calls, AddressCounters[] Wram, long Frame) TakeSnapshot()
		{
			CdlFlags[] cdl = DebugApi.GetCdlData(0, (uint)_rom.Size, _prg);
			List<int> entries = new List<int>();
			for(int o = 0; o < cdl.Length; o++) {
				if(cdl[o].HasFlag(CdlFlags.SubEntryPoint)) {
					entries.Add(o);
				}
			}
			Dictionary<int, uint> calls = new Dictionary<int, uint>();
			int next = 0;
			foreach((int spanStart, int spanEnd) in Spans(entries, 256)) {
				AddressCounters[] counts = DebugApi.GetMemoryAccessCounts((uint)spanStart, (uint)(spanEnd - spanStart), _prg);
				while(next < entries.Count && entries[next] < spanEnd) {
					calls[entries[next]] = counts[entries[next] - spanStart].ExecCounter;
					next++;
				}
			}
			AddressCounters[] wram = DebugApi.GetMemoryAccessCounts(0, 0x20000, _wram);
			return (cdl, calls, wram, _frame);
		}

		private static IEnumerable<(int Start, int End)> Spans(List<int> sorted, int gap)
		{
			int i = 0;
			while(i < sorted.Count) {
				int start = sorted[i];
				int end = start + 1;
				i++;
				while(i < sorted.Count && sorted[i] - end < gap) {
					end = sorted[i] + 1;
					i++;
				}
				yield return (start, end);
			}
		}

		//Counters only grow, unless someone reset them (then count from zero)
		private static uint Delta(uint now, uint before) => now >= before ? now - before : now;

		private static JsonArray WramRanges(AddressCounters[] now, AddressCounters[] before, Func<AddressCounters, uint> counter)
		{
			JsonArray result = new JsonArray();
			int i = 0;
			while(i < now.Length && result.Count < MaxWramRanges) {
				uint delta = Delta(counter(now[i]), counter(before[i]));
				if(delta == 0) {
					i++;
					continue;
				}
				int start = i;
				long total = 0;
				while(i < now.Length && (delta = Delta(counter(now[i]), counter(before[i]))) > 0) {
					total += delta;
					i++;
				}
				result.Add((JsonNode)new JsonArray(start, i, total));
			}
			return result;
		}

		/// <summary>Ends the session and returns its bundle. The log from before the session is merged back into the core's log.</summary>
		public MappingBundle Stop(string reason)
		{
			lock(_lock) {
				if(!_running) {
					throw new InvalidOperationException("The mapping session is not running");
				}
				DrainNewBytes(_segCode, _segData);
				Cut("end", _segmentValues);
				_running = false;
				_stopped = true;

				CdlFlags[] session = DebugApi.GetCdlData(0, (uint)_rom.Size, _prg);
				MappingIndirectJump[] jumps = DebugApi.GetMappingIndirectJumps();
				MappingSuspect[] suspects = DebugApi.GetMappingSuspects();
				DebugApi.SetMappingLogEnabled(false);
				DebugApi.ClearMappingLog();

				//Give the core its log back: what was there before, plus this session
				byte[] merged = new byte[session.Length];
				for(int i = 0; i < merged.Length; i++) {
					merged[i] = (byte)((i < _baselineCdl.Length ? (byte)_baselineCdl[i] : 0) | (byte)session[i]);
				}
				DebugApi.SetCdlData(_prg, merged, merged.Length);

				int taintedSegments = _segments.Count(s => (s?["taint"] as JsonArray)?.Count > 0);
				MappingBundle bundle = new MappingBundle() {
					Cdl = session.Select(f => (byte)f).ToArray(),
					CdlCrc32 = _rom.Crc32,
					Segments = _segments,
					Events = _events,
					Dma = _dma.Entries.Select(_dma.ToJson).ToList(),
					Indirect = jumps.OrderBy(j => j.SiteCpu).ThenBy(j => j.TargetCpu).Select(IndirectJson).ToList(),
					Suspects = suspects.OrderBy(s => s.Offset).Select(s => new JsonObject() {
						["offset"] = s.Offset,
						["cpu"] = $"{s.Cpu >> 16:X2}:{s.Cpu & 0xFFFF:X4}",
						["opcode"] = $"{s.OpCode:X2}",
						["count"] = s.Count
					}).ToList()
				};

				JsonArray flags = new JsonArray(_sessionFlags.OrderBy(f => f).Select(f => (JsonNode)f).ToArray());
				bundle.Manifest = new JsonObject() {
					["kind"] = MappingBundle.Kind,
					["format"] = MappingBundle.Format,
					["session"] = _sessionId,
					["recorder"] = _recorderKind,
					["emulator"] = new JsonObject() { ["name"] = "GaiaMesen", ["version"] = EmuApi.GetMesenVersion().ToString() },
					["started"] = _startTime.ToString("o"),
					["ended"] = DateTime.UtcNow.ToString("o"),
					["endReason"] = reason,
					["frames"] = _frame,
					["rom"] = new JsonObject() {
						["sha1"] = _rom.Sha1,
						["fileSha1"] = _rom.FileSha1,
						["crc32"] = _rom.Crc32.ToString("x8"),
						["size"] = _rom.Size
					},
					["game"] = _rom.Game,
					["region"] = _rom.Region,
					["pack"] = new JsonObject() { ["version"] = _pack.Version, ["source"] = _pack.Source },
					["flags"] = flags,
					//Work RAM bytes that changed rarely and mostly around loads: candidates for the pack's segment variables
					["variableCandidates"] = _variables.ToJson(),
					["loads"] = _variables.Loads,
					["counts"] = new JsonObject() {
						["segments"] = _segments.Count,
						["taintedSegments"] = taintedSegments,
						["events"] = _events.Count,
						["dma"] = bundle.Dma.Count,
						["dmaTransfers"] = _dma.Total,
						["dmaDropped"] = _dma.Dropped,
						["indirect"] = bundle.Indirect.Count,
						["suspects"] = bundle.Suspects.Count,
						["codeBytes"] = session.Count(f => f.HasFlag(CdlFlags.Code)),
						["dataBytes"] = session.Count(f => f.HasFlag(CdlFlags.Data)),
						["logRestarts"] = _logRestarts,
						["newBytesDropped"] = _droppedNewBytes
					}
				};
				return bundle;
			}
		}

		private static JsonObject IndirectJson(MappingIndirectJump j)
		{
			static string Cpu(uint a) => $"{a >> 16:X2}:{a & 0xFFFF:X4}";
			JsonObject o = new JsonObject() {
				["opcode"] = $"{j.OpCode:X2}",
				["site"] = j.SiteOffset >= 0 ? j.SiteOffset : null,
				["siteCpu"] = Cpu(j.SiteCpu),
				["table"] = j.TableOffset >= 0 ? j.TableOffset : null,
				["tableCpu"] = Cpu(j.TableCpu),
				["target"] = j.TargetOffset >= 0 ? j.TargetOffset : null,
				["targetCpu"] = Cpu(j.TargetCpu),
				["m8"] = (j.TargetFlags & (byte)CdlFlags.MemoryMode8) != 0,
				["x8"] = (j.TargetFlags & (byte)CdlFlags.IndexMode8) != 0,
				["count"] = j.Count
			};
			return o;
		}
	}
}
