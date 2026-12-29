using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mesen.Mapping
{
	/// <summary>
	/// DMA and HDMA setups of a session, counted by source, destination and size, and classified like the dma_census
	/// recipe: what VRAM range a transfer fills (BG tilemap, BG tiles with bpp, sprite tiles, mode 7), or palette, OAM,
	/// WRAM. A transfer is classified with the PPU registers at the end of its frame (games often load VRAM in forced
	/// blank before they point a layer at it). Sources are ROM offsets or WRAM offsets: no bytes are kept.
	/// </summary>
	public sealed class MappingDmaLog
	{
		public const int MaxDistinct = 4000;

		private static readonly int[,] Bpp = {
			{ 2, 2, 2, 2 }, { 4, 4, 2, 0 }, { 4, 4, 0, 0 }, { 8, 4, 0, 0 },
			{ 8, 2, 0, 0 }, { 4, 2, 0, 0 }, { 4, 0, 0, 0 }, { 8, 0, 0, 0 },
		};

		public sealed class Entry
		{
			public required MappingDmaEvent First;
			public int Count;
			public uint FirstFrame;
			public uint LastFrame;
			public readonly SortedSet<int> Segments = new SortedSet<int>();
			public string Class = "";
			public string Detail = "";
			public List<string>? AlsoMatches;
			public bool Classified;
		}

		private readonly Dictionary<(uint Source, byte Port, uint Size, MappingDmaFlags Flags, ushort Vram), Entry> _entries = new();
		private readonly List<Entry> _order = new List<Entry>();
		private readonly List<Entry> _pending = new List<Entry>();
		public int Total { get; private set; }
		public int Dropped { get; private set; }
		public bool Truncated { get; private set; }

		public IReadOnlyList<Entry> Entries => _order;

		public void Add(MappingDmaEvent[] events, int segment, uint dropped)
		{
			Dropped += (int)dropped;
			foreach(MappingDmaEvent evt in events) {
				Total++;
				bool hdma = evt.Flags.HasFlag(MappingDmaFlags.Hdma);
				var key = (evt.SourceCpu, evt.Port, evt.Size, evt.Flags, IsVram(evt.Port) && !hdma ? evt.VramAddress : (ushort)0);
				if(_entries.TryGetValue(key, out Entry? entry)) {
					entry.Count++;
					entry.LastFrame = evt.Frame;
					if(entry.Segments.Count < 64) {
						entry.Segments.Add(segment);
					}
					continue;
				}
				if(_order.Count >= MaxDistinct) {
					Truncated = true;
					continue;
				}
				entry = new Entry() { First = evt, Count = 1, FirstFrame = evt.Frame, LastFrame = evt.Frame };
				entry.Segments.Add(segment);
				_entries[key] = entry;
				_order.Add(entry);
				_pending.Add(entry);
			}
		}

		private static bool IsVram(byte port) => port == 0x18 || port == 0x19;

		/// <summary>Classifies the transfers that started since the last call, with the PPU state at the end of the frame.</summary>
		public void ClassifyPending(SnesPpuState ppu)
		{
			foreach(Entry entry in _pending) {
				Classify(entry, ppu);
			}
			_pending.Clear();
		}

		private static void Classify(Entry entry, SnesPpuState ppu)
		{
			MappingDmaEvent evt = entry.First;
			entry.Classified = true;
			if(evt.Flags.HasFlag(MappingDmaFlags.Hdma)) {
				entry.Class = "hdma";
				entry.Detail = $"HDMA table for $21{evt.Port:X2}" + (evt.Flags.HasFlag(MappingDmaFlags.HdmaIndirect) ? " (indirect)" : "");
				return;
			}
			if(IsVram(evt.Port)) {
				int words = evt.TransferMode == 1 ? (int)evt.Size / 2 : (int)evt.Size;
				int lo = evt.VramAddress, hi = evt.VramAddress + Math.Max(1, words) - 1;
				(entry.Class, entry.Detail, entry.AlsoMatches) = ClassifyVram(ppu, lo, hi, evt.TransferMode == 1 ? 0 : evt.Port);
				return;
			}
			switch(evt.Port) {
				case 0x22: entry.Class = "palette"; entry.Detail = $"CGRAM from color {evt.CgramAddress}"; break;
				case 0x04: entry.Class = "oam"; entry.Detail = "sprite table (OAM)"; break;
				case 0x80: entry.Class = "wram"; entry.Detail = "WRAM through $2180"; break;
				default: entry.Class = "register"; entry.Detail = $"PPU register $21{evt.Port:X2}"; break;
			}
		}

		private static (string, string, List<string>?) ClassifyVram(SnesPpuState ppu, int lo, int hi, int port)
		{
			int mode = ppu.BgMode & 0x07;
			bool Overlaps(int a, int b) => lo < b && hi >= a;
			if(mode == 7) {
				if(port == 0x18) {
					return ("mode7Tilemap", "BG1 mode 7 map (low bytes)", null);
				}
				if(port == 0x19) {
					return ("mode7Tiles", "BG1 mode 7 tiles, 8bpp (high bytes)", null);
				}
				if(Overlaps(0, 0x4000)) {
					return ("mode7MapAndTiles", "BG1 mode 7 map and tiles (interleaved)", null);
				}
			}
			List<(string, string)> found = new List<(string, string)>();
			for(int i = 0; i < 4; i++) {
				if(Bpp[mode, i] == 0 || ppu.Layers == null || i >= ppu.Layers.Length) {
					continue;
				}
				LayerConfig layer = ppu.Layers[i];
				int size = 0x400 * (layer.DoubleWidth ? 2 : 1) * (layer.DoubleHeight ? 2 : 1);
				if(Overlaps(layer.TilemapAddress, layer.TilemapAddress + size)) {
					found.Add(("tilemap", $"BG{i + 1} tilemap (mode {mode})"));
				}
			}
			string? best = null;
			int bestBase = -1;
			for(int i = 0; i < 4; i++) {
				int bpp = Bpp[mode, i];
				if(bpp == 0 || ppu.Layers == null || i >= ppu.Layers.Length) {
					continue;
				}
				int chr = ppu.Layers[i].ChrAddress;
				int size = 1024 * bpp * 4;
				if(Overlaps(chr, chr + size) && chr > bestBase) {
					best = $"BG{i + 1} tiles, {bpp}bpp (mode {mode})";
					bestBase = chr;
				}
			}
			if(best != null) {
				found.Add(("bgTiles", best));
			}
			int objBase = ppu.OamBaseAddress, objGap = ppu.OamAddressOffset;
			if(Overlaps(objBase, objBase + 0x1000) || Overlaps(objBase + 0x1000 + objGap, objBase + 0x2000 + objGap)) {
				found.Add(("spriteTiles", "sprite tiles, 4bpp"));
			}
			if(found.Count == 0) {
				return ("unused", $"no BG or sprite of mode {mode} points here", null);
			}
			List<string>? others = found.Count > 1 ? found.Skip(1).Select(f => f.Item1 + ": " + f.Item2).ToList() : null;
			return (found[0].Item1, found[0].Item2, others);
		}

		public static JsonObject Source(int prgOffset, int wram, uint cpu)
		{
			JsonObject o = new JsonObject() { ["cpu"] = $"{cpu >> 16:X2}:{cpu & 0xFFFF:X4}" };
			if(prgOffset >= 0) {
				o["prgOffset"] = prgOffset;
			} else if(wram >= 0) {
				o["wram"] = wram;
			}
			return o;
		}

		public JsonObject ToJson(Entry entry)
		{
			MappingDmaEvent evt = entry.First;
			bool hdma = evt.Flags.HasFlag(MappingDmaFlags.Hdma);
			JsonObject o = new JsonObject() {
				["kind"] = hdma ? "hdma" : "dma",
				["channel"] = evt.Channel,
				["port"] = $"$21{evt.Port:X2}",
				["transferMode"] = evt.TransferMode,
				["direction"] = evt.Flags.HasFlag(MappingDmaFlags.ToCpu) ? "ppuToCpu" : "cpuToPpu",
				["source"] = Source(evt.SourceOffset, evt.SourceWram, evt.SourceCpu),
				["count"] = entry.Count,
				["firstFrame"] = entry.FirstFrame,
				["lastFrame"] = entry.LastFrame,
				["segments"] = new JsonArray(entry.Segments.Select(s => (JsonNode)s).ToArray()),
				["class"] = entry.Classified ? entry.Class : "unclassified",
				["detail"] = entry.Detail
			};
			if(!hdma) {
				o["size"] = evt.Size;
			}
			if(evt.Flags.HasFlag(MappingDmaFlags.Fixed)) {
				o["fixedSource"] = true;
			}
			if(IsVram(evt.Port) && !hdma) {
				int words = evt.TransferMode == 1 ? (int)evt.Size / 2 : (int)evt.Size;
				o["vramWord"] = evt.VramAddress.ToString("X4");
				o["vramWords"] = words;
			}
			if(entry.AlsoMatches != null) {
				o["alsoMatches"] = new JsonArray(entry.AlsoMatches.Select(a => (JsonNode)a).ToArray());
			}
			return o;
		}
	}
}
