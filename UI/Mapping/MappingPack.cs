using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mesen.Mapping
{
	/// <summary>
	/// A game's mapping pack (gaia-games: games/&lt;game&gt;/regions/&lt;region&gt;/mapping.json): which work RAM values name the
	/// moment of play (segments), which changes are worth a note (events) and which RAM ranges to keep per segment (watches).
	/// Addresses are work RAM offsets (0 to $1FFFF). Packs are written by agents from the game's mnemonics, not by players.
	/// </summary>
	public sealed class MappingPack
	{
		public const int Format = 1;

		public string Game { get; init; } = "";
		public string Region { get; init; } = "";
		public int Version { get; init; }
		/// <summary>Where the pack came from: "local" (a gaia-games checkout), "download" (the gaia-games repo) or "none".</summary>
		public string Source { get; init; } = "none";
		/// <summary>Frames a segment variable must keep a new value before it cuts a segment (default 2).</summary>
		public int SettleFrames { get; init; } = 2;
		public List<SegmentVariable> Segments { get; init; } = new List<SegmentVariable>();
		public List<EventRule> Events { get; init; } = new List<EventRule>();
		public List<Watch> Watches { get; init; } = new List<Watch>();

		public sealed class SegmentVariable
		{
			public string Id { get; init; } = "";
			public string Label { get; init; } = "";
			public int Ram { get; init; }
			public int Size { get; init; } = 1;
			public int Mask { get; init; } = -1;
			public Dictionary<int, string> Values { get; init; } = new Dictionary<int, string>();
			public string Name(int value) => Values.TryGetValue(value, out string? name) ? name : "0x" + value.ToString(Size > 1 ? "X4" : "X2");
		}

		public sealed class EventRule
		{
			public string Id { get; init; } = "";
			public string Label { get; init; } = "";
			public int Ram { get; init; }
			public int Size { get; init; } = 1;
			public int Mask { get; init; } = -1;
			/// <summary>change, increase, decrease, nonzero (becomes non-zero), zero (becomes zero), equals (becomes Value)</summary>
			public string When { get; init; } = "change";
			public int Value { get; init; }
			/// <summary>Fire at most once per this many frames (default 30).</summary>
			public int Cooldown { get; init; } = 30;
		}

		public sealed class Watch
		{
			public string Id { get; init; } = "";
			public string Label { get; init; } = "";
			public int Ram { get; init; }
			public int Length { get; init; } = 1;
		}

		public static MappingPack Empty(string game, string region, string source) => new MappingPack() { Game = game, Region = region, Source = source };

		public static int ParseNumber(JsonNode? node, int fallback)
		{
			if(node is not JsonValue value) {
				return fallback;
			}
			if(value.TryGetValue(out int number)) {
				return number;
			}
			if(value.TryGetValue(out string? text) && text != null) {
				text = text.Trim();
				if(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) {
					return int.Parse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
				}
				if(text.StartsWith("$")) {
					return int.Parse(text.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
				}
				return int.Parse(text, CultureInfo.InvariantCulture);
			}
			return fallback;
		}

		private static void CheckRam(int ram, int length, string what)
		{
			if(ram < 0 || length < 1 || ram + length > 0x20000) {
				throw new FormatException($"{what}: work RAM range 0x{ram:X}+{length} is outside 0-0x1FFFF");
			}
		}

		/// <summary>Reads a pack. Throws FormatException when it does not follow format 1.</summary>
		public static MappingPack Parse(string json, string game, string region, string source)
		{
			JsonObject root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("mapping pack: not a JSON object");
			int format = ParseNumber(root["format"], 0);
			if(format != Format) {
				throw new FormatException($"mapping pack: format {format} is not supported (expected {Format})");
			}

			List<SegmentVariable> segments = new List<SegmentVariable>();
			foreach(JsonNode? node in root["segments"] as JsonArray ?? new JsonArray()) {
				if(node is not JsonObject o) {
					continue;
				}
				Dictionary<int, string> values = new Dictionary<int, string>();
				if(o["values"] is JsonObject map) {
					foreach(KeyValuePair<string, JsonNode?> v in map) {
						string? name = v.Value?.GetValue<string>();
						if(name != null) {
							values[ParseNumber(JsonValue.Create(v.Key), 0)] = name;
						}
					}
				}
				SegmentVariable variable = new SegmentVariable() {
					Id = o["id"]?.GetValue<string>() ?? throw new FormatException("mapping pack: a segment has no id"),
					Label = o["label"]?.GetValue<string>() ?? "",
					Ram = ParseNumber(o["ram"], -1),
					Size = Math.Clamp(ParseNumber(o["size"], 1), 1, 2),
					Mask = ParseNumber(o["mask"], -1),
					Values = values
				};
				CheckRam(variable.Ram, variable.Size, "segment " + variable.Id);
				segments.Add(variable);
			}

			List<EventRule> events = new List<EventRule>();
			HashSet<string> whens = new HashSet<string>() { "change", "increase", "decrease", "nonzero", "zero", "equals" };
			foreach(JsonNode? node in root["events"] as JsonArray ?? new JsonArray()) {
				if(node is not JsonObject o) {
					continue;
				}
				EventRule rule = new EventRule() {
					Id = o["id"]?.GetValue<string>() ?? throw new FormatException("mapping pack: an event has no id"),
					Label = o["label"]?.GetValue<string>() ?? "",
					Ram = ParseNumber(o["ram"], -1),
					Size = Math.Clamp(ParseNumber(o["size"], 1), 1, 2),
					Mask = ParseNumber(o["mask"], -1),
					When = o["when"]?.GetValue<string>() ?? "change",
					Value = ParseNumber(o["value"], 0),
					Cooldown = Math.Max(0, ParseNumber(o["cooldown"], 30))
				};
				if(!whens.Contains(rule.When)) {
					throw new FormatException($"mapping pack: event {rule.Id} has an unknown 'when' ({rule.When})");
				}
				CheckRam(rule.Ram, rule.Size, "event " + rule.Id);
				events.Add(rule);
			}

			List<Watch> watches = new List<Watch>();
			foreach(JsonNode? node in root["watches"] as JsonArray ?? new JsonArray()) {
				if(node is not JsonObject o) {
					continue;
				}
				Watch watch = new Watch() {
					Id = o["id"]?.GetValue<string>() ?? throw new FormatException("mapping pack: a watch has no id"),
					Label = o["label"]?.GetValue<string>() ?? "",
					Ram = ParseNumber(o["ram"], -1),
					Length = Math.Clamp(ParseNumber(o["length"], 1), 1, 256)
				};
				CheckRam(watch.Ram, watch.Length, "watch " + watch.Id);
				watches.Add(watch);
			}

			return new MappingPack() {
				Game = root["game"]?.GetValue<string>() ?? game,
				Region = root["region"]?.GetValue<string>() ?? region,
				Version = ParseNumber(root["version"], 0),
				Source = source,
				SettleFrames = Math.Clamp(ParseNumber(root["settleFrames"], 2), 1, 600),
				Segments = segments,
				Events = events,
				Watches = watches
			};
		}
	}

	/// <summary>Which game a ROM is, by its SHA-1, in a gaia-games checkout.</summary>
	public static class GaiaGamesIndex
	{
		public static bool IsGaiaRoot(string dir) => File.Exists(Path.Combine(dir, "package.json")) && Directory.Exists(Path.Combine(dir, "games"));

		/// <summary>The game and region whose sha1 (game.json) is one of the given hashes, with the game.json object.</summary>
		public static (string Game, string Region, JsonObject GameJson)? FindBySha1(string root, IEnumerable<string> sha1s)
		{
			HashSet<string> wanted = new HashSet<string>(sha1s.Where(s => !string.IsNullOrEmpty(s)), StringComparer.OrdinalIgnoreCase);
			string games = Path.Combine(root, "games");
			if(!Directory.Exists(games) || wanted.Count == 0) {
				return null;
			}
			foreach(string dir in Directory.EnumerateDirectories(games)) {
				string path = Path.Combine(dir, "game.json");
				if(!File.Exists(path)) {
					continue;
				}
				JsonObject? json;
				try {
					json = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
				} catch(Exception) {
					continue;
				}
				if(json?["regions"] is not JsonObject regions) {
					continue;
				}
				foreach(KeyValuePair<string, JsonNode?> r in regions) {
					string? sha1 = r.Value?["sha1"]?.GetValue<string>();
					if(sha1 != null && wanted.Contains(sha1)) {
						return (Path.GetFileName(dir), r.Key, json);
					}
				}
			}
			return null;
		}

		/// <summary>regions/&lt;region&gt;/mapping.json, or that of the region it extends when it shares its RAM map.</summary>
		public static string? FindPackFile(string root, string game, string region, JsonObject gameJson)
		{
			HashSet<string> seen = new HashSet<string>();
			string? current = region;
			while(current != null && seen.Add(current)) {
				string path = Path.Combine(root, "games", game, "regions", current, "mapping.json");
				if(File.Exists(path)) {
					return path;
				}
				//A region with its own RAM map (mnemonics) or its own pack does not take the addresses of the region it extends
				if(gameJson["regions"]?[current]?["own"] is JsonArray own && own.Any(o => o?.GetValue<string>() is "mnemonics" or "mapping")) {
					return null;
				}
				current = gameJson["regions"]?[current]?["extends"]?.GetValue<string>();
			}
			return null;
		}
	}
}
