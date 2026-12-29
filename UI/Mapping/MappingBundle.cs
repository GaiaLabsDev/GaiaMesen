using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mesen.Mapping
{
	/// <summary>
	/// A playthrough mapping bundle (.gmap): a zip of plain files that gaia-kit (TypeScript) and the MCP host (C#) both read.
	/// Every offset is a ROM file offset; every range is [first, end] with end exclusive, as in gaia-kit traces.
	/// It never holds ROM bytes, screenshots or save states: Read refuses a bundle with any file not listed here.
	/// </summary>
	public sealed class MappingBundle
	{
		public const int Format = 1;
		public const string Kind = "gaiamesen-mapping";
		public const long MaxBundleBytes = 32L * 1024 * 1024;

		public static readonly string[] AllowedFiles = {
			"manifest.json", "session.cdl", "segments.json", "events.jsonl", "dma.jsonl", "indirect.jsonl", "suspects.jsonl"
		};

		public JsonObject Manifest { get; set; } = new JsonObject();
		/// <summary>CDLv2 log of the session: one flag byte per ROM byte (code, data, jump target, sub entry, M8, X8).</summary>
		public byte[] Cdl { get; set; } = Array.Empty<byte>();
		public uint CdlCrc32 { get; set; }
		public JsonArray Segments { get; set; } = new JsonArray();
		public List<JsonObject> Events { get; set; } = new List<JsonObject>();
		public List<JsonObject> Dma { get; set; } = new List<JsonObject>();
		public List<JsonObject> Indirect { get; set; } = new List<JsonObject>();
		public List<JsonObject> Suspects { get; set; } = new List<JsonObject>();

		private static readonly JsonSerializerOptions Indented = new JsonSerializerOptions() { WriteIndented = true };

		public string SessionId => Manifest["session"]?.GetValue<string>() ?? "";
		public string RomSha1 => Manifest["rom"]?["sha1"]?.GetValue<string>() ?? "";

		public void Write(string path)
		{
			string? dir = Path.GetDirectoryName(path);
			if(!string.IsNullOrEmpty(dir)) {
				Directory.CreateDirectory(dir);
			}
			string temp = path + ".tmp";
			using(FileStream stream = File.Create(temp))
			using(ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create)) {
				WriteText(zip, "manifest.json", Manifest.ToJsonString(Indented));
				using(Stream cdl = zip.CreateEntry("session.cdl", CompressionLevel.Optimal).Open()) {
					cdl.Write(Encoding.ASCII.GetBytes("CDLv2"));
					cdl.Write(BitConverter.GetBytes(CdlCrc32));
					cdl.Write(Cdl);
				}
				WriteText(zip, "segments.json", Segments.ToJsonString(Indented));
				WriteLines(zip, "events.jsonl", Events);
				WriteLines(zip, "dma.jsonl", Dma);
				WriteLines(zip, "indirect.jsonl", Indirect);
				WriteLines(zip, "suspects.jsonl", Suspects);
			}
			File.Move(temp, path, true);
		}

		private static void WriteText(ZipArchive zip, string name, string text)
		{
			using StreamWriter writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
			writer.Write(text);
		}

		private static void WriteLines(ZipArchive zip, string name, IEnumerable<JsonObject> lines)
		{
			using StreamWriter writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
			foreach(JsonObject line in lines) {
				writer.Write(line.ToJsonString());
				writer.Write('\n');
			}
		}

		/// <summary>Reads and checks a bundle: known files only, the right format, a CDL as long as the ROM it names.</summary>
		public static MappingBundle Read(string path)
		{
			FileInfo info = new FileInfo(path);
			if(!info.Exists) {
				throw new FileNotFoundException("No such bundle", path);
			}
			if(info.Length > MaxBundleBytes) {
				throw new InvalidDataException($"{path}: {info.Length} bytes is more than a bundle may hold ({MaxBundleBytes})");
			}
			using ZipArchive zip = ZipFile.OpenRead(path);
			HashSet<string> allowed = new HashSet<string>(AllowedFiles, StringComparer.Ordinal);
			foreach(ZipArchiveEntry entry in zip.Entries) {
				if(!allowed.Contains(entry.FullName)) {
					throw new InvalidDataException($"{path}: '{entry.FullName}' is not a bundle file (allowed: {string.Join(", ", AllowedFiles)})");
				}
			}

			MappingBundle bundle = new MappingBundle();
			bundle.Manifest = JsonNode.Parse(ReadText(zip, "manifest.json") ?? throw new InvalidDataException($"{path}: no manifest.json")) as JsonObject
				?? throw new InvalidDataException($"{path}: manifest.json is not an object");
			if(bundle.Manifest["kind"]?.GetValue<string>() != Kind) {
				throw new InvalidDataException($"{path}: not a {Kind} bundle");
			}
			int format = bundle.Manifest["format"]?.GetValue<int>() ?? 0;
			if(format != Format) {
				throw new InvalidDataException($"{path}: bundle format {format} is not supported (expected {Format})");
			}

			ZipArchiveEntry? cdlEntry = zip.GetEntry("session.cdl");
			if(cdlEntry != null) {
				using MemoryStream ms = new MemoryStream();
				using(Stream s = cdlEntry.Open()) {
					s.CopyTo(ms);
				}
				byte[] data = ms.ToArray();
				if(data.Length < 9 || Encoding.ASCII.GetString(data, 0, 5) != "CDLv2") {
					throw new InvalidDataException($"{path}: session.cdl is not a CDLv2 log");
				}
				bundle.CdlCrc32 = BitConverter.ToUInt32(data, 5);
				bundle.Cdl = data.AsSpan(9).ToArray();
				long romSize = bundle.Manifest["rom"]?["size"]?.GetValue<long>() ?? bundle.Cdl.Length;
				if(bundle.Cdl.Length != romSize) {
					throw new InvalidDataException($"{path}: session.cdl has {bundle.Cdl.Length} flags for a ROM of {romSize} bytes");
				}
			}

			bundle.Segments = JsonNode.Parse(ReadText(zip, "segments.json") ?? "[]") as JsonArray ?? new JsonArray();
			bundle.Events = ReadLines(zip, "events.jsonl");
			bundle.Dma = ReadLines(zip, "dma.jsonl");
			bundle.Indirect = ReadLines(zip, "indirect.jsonl");
			bundle.Suspects = ReadLines(zip, "suspects.jsonl");
			return bundle;
		}

		private static string? ReadText(ZipArchive zip, string name)
		{
			ZipArchiveEntry? entry = zip.GetEntry(name);
			if(entry == null) {
				return null;
			}
			using StreamReader reader = new StreamReader(entry.Open(), Encoding.UTF8);
			return reader.ReadToEnd();
		}

		private static List<JsonObject> ReadLines(ZipArchive zip, string name)
		{
			List<JsonObject> result = new List<JsonObject>();
			string? text = ReadText(zip, name);
			if(text == null) {
				return result;
			}
			foreach(string line in text.Split('\n')) {
				if(line.Trim().Length > 0 && JsonNode.Parse(line) is JsonObject obj) {
					result.Add(obj);
				}
			}
			return result;
		}

		/// <summary>[first, end) runs of the indexes where pick is true.</summary>
		public static JsonArray Ranges(int length, Func<int, bool> pick, int max = 20000)
		{
			JsonArray result = new JsonArray();
			int i = 0;
			while(i < length && result.Count < max) {
				if(!pick(i)) {
					i++;
					continue;
				}
				int start = i;
				while(i < length && pick(i)) {
					i++;
				}
				result.Add((JsonNode)new JsonArray(start, i));
			}
			return result;
		}

		public static IEnumerable<(int Start, int End)> ReadRanges(JsonNode? node)
		{
			if(node is not JsonArray array) {
				yield break;
			}
			foreach(JsonNode? item in array) {
				if(item is JsonArray pair && pair.Count >= 2) {
					yield return (pair[0]!.GetValue<int>(), pair[1]!.GetValue<int>());
				}
			}
		}

		private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n => {
			uint c = (uint)n;
			for(int k = 0; k < 8; k++) {
				c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
			}
			return c;
		}).ToArray();

		public static uint Crc32(byte[] data)
		{
			uint crc = 0xFFFFFFFF;
			foreach(byte b in data) {
				crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
			}
			return crc ^ 0xFFFFFFFF;
		}
	}
}
