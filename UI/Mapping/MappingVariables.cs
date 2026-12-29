using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mesen.Mapping
{
	/// <summary>
	/// Finds work RAM bytes that behave like a scene or mode variable, for games without a mapping pack (and to check a pack).
	/// A scene variable changes rarely, and when it changes the game loads: new code runs or large DMA transfers fill VRAM.
	/// Every sample (a few frames apart) compares work RAM with the last sample; a change is "near a load" when it falls
	/// within LoadWindow frames of one. The best candidates go into the bundle's manifest (variableCandidates), so an agent
	/// can name them from the game's mnemonics and write the game's pack. Only addresses and counts, never RAM contents
	/// beyond the few values a candidate took.
	/// </summary>
	public sealed class MappingVariableFinder
	{
		public const int LoadWindow = 90;
		public const int MaxValues = 8;
		private const int MaxPending = 8192;

		private readonly int _size;
		private byte[]? _prev;
		private readonly int[] _changes;
		private readonly int[] _nearLoads;
		private readonly byte[] _values;
		private readonly byte[] _valueCount;
		private readonly Queue<(int Address, long Frame)> _pending = new Queue<(int, long)>();
		private long _firstFrame = -1, _lastFrame, _lastLoad = long.MinValue / 2;
		private int _loads;

		public MappingVariableFinder(int size = 0x20000)
		{
			_size = size;
			_changes = new int[size];
			_nearLoads = new int[size];
			_values = new byte[size * MaxValues];
			_valueCount = new byte[size];
		}

		public int Loads => _loads;

		/// <summary>A sample of work RAM at a frame, with whether a load (new code or a large DMA) happened since the last one.</summary>
		public void Observe(long frame, byte[] wram, bool load)
		{
			if(wram.Length < _size) {
				return;
			}
			if(_prev == null) {
				_prev = (byte[])wram.Clone();
				_firstFrame = frame;
				for(int a = 0; a < _size; a++) {
					AddValue(a, wram[a]);
				}
				return;
			}
			_lastFrame = frame;
			if(load) {
				if(frame - _lastLoad > LoadWindow) {
					_loads++;
				}
				_lastLoad = frame;
				//Changes shortly before the load were part of it
				while(_pending.Count > 0) {
					(int address, long at) = _pending.Dequeue();
					if(frame - at <= LoadWindow) {
						_nearLoads[address]++;
					}
				}
			}
			while(_pending.Count > 0 && frame - _pending.Peek().Frame > LoadWindow) {
				_pending.Dequeue();
			}

			byte[] prev = _prev;
			for(int a = 0; a < _size; a++) {
				byte value = wram[a];
				if(value == prev[a]) {
					continue;
				}
				prev[a] = value;
				int changes = ++_changes[a];
				if(changes > 256) {
					continue; //Changes all the time: a timer, a buffer, the stack
				}
				AddValue(a, value);
				if(frame - _lastLoad <= LoadWindow) {
					_nearLoads[a]++;
				} else if(_pending.Count < MaxPending) {
					_pending.Enqueue((a, frame));
				}
			}
		}

		private void AddValue(int address, byte value)
		{
			int count = _valueCount[address];
			if(count > MaxValues) {
				return;
			}
			for(int i = 0; i < count; i++) {
				if(_values[address * MaxValues + i] == value) {
					return;
				}
			}
			if(count < MaxValues) {
				_values[address * MaxValues + count] = value;
			}
			_valueCount[address] = (byte)(count + 1);
		}

		/// <summary>The best candidates: few changes (at most about 6 a minute), most of them near a load, the highest score first.</summary>
		public JsonArray ToJson(int max = 16)
		{
			JsonArray result = new JsonArray();
			if(_prev == null) {
				return result;
			}
			long frames = Math.Max(1, _lastFrame - _firstFrame);
			int maxChanges = (int)Math.Max(8, Math.Min(256, frames / 600));
			var found = new List<(int Address, double Score, double Share)>();
			for(int a = 0; a < _size; a++) {
				int changes = _changes[a];
				if(changes < 2 || changes > maxChanges || _valueCount[a] < 2) {
					continue;
				}
				double share = (double)_nearLoads[a] / changes;
				if(share < 0.6) {
					continue;
				}
				found.Add((a, _nearLoads[a] * share, share));
			}
			foreach(var f in found.OrderByDescending(f => f.Score).ThenBy(f => f.Address).Take(max)) {
				int count = _valueCount[f.Address];
				JsonObject o = new JsonObject() {
					["ram"] = f.Address,
					["hex"] = $"${f.Address:X4}",
					["changes"] = _changes[f.Address],
					["nearLoads"] = _nearLoads[f.Address],
					["share"] = Math.Round(f.Share, 3),
					["distinctValues"] = count > MaxValues ? $">{MaxValues}" : count.ToString()
				};
				if(count <= MaxValues) {
					o["values"] = new JsonArray(Enumerable.Range(0, count).Select(i => (JsonNode)(int)_values[f.Address * MaxValues + i]).ToArray());
				}
				result.Add((JsonNode)o);
			}
			return result;
		}
	}
}
