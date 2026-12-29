using Mesen.Config;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Mesen.Mapping
{
	/// <summary>Where playthrough mapping reads packs and writes bundles, and the ingest service bundles are sent to.</summary>
	public static class MappingEndpoints
	{
		/// <summary>The mapping packs published from the gaia-games repo (mapping/index.json lists them by ROM sha1).</summary>
		public const string PackIndexUrl = "https://raw.githubusercontent.com/GaiaLabsDev/gaia-games/main/mapping/index.json";
		public const string PackBaseUrl = "https://raw.githubusercontent.com/GaiaLabsDev/gaia-games/main/";
		/// <summary>The page that explains playthrough mapping to players.</summary>
		public const string InfoUrl = "https://gaialabsdev.github.io/mapping/";

		/// <summary>The gmap-ingest Worker (services/gmap-ingest, Cloudflare). Empty until it is deployed: bundles then wait in the outbox.</summary>
		public static string IngestUrl = Environment.GetEnvironmentVariable("GAIAMESEN_INGEST_URL") ?? "";
		/// <summary>Optional: a key the ingest endpoint wants, sent as the apikey and Bearer headers. The Worker needs none.</summary>
		public static string IngestKey = Environment.GetEnvironmentVariable("GAIAMESEN_INGEST_KEY") ?? "";
	}

	public static class MappingStorage
	{
		public static string HomeFolder => Path.Combine(ConfigManager.HomeFolder, "Mapping");
		public static string OutboxFolder => Path.Combine(HomeFolder, "Outbox");
		public static string PackCacheFolder => Path.Combine(HomeFolder, "Packs");

		/// <summary>The gaia-games checkout: the preference, else GAIA_GAMES_DIR. Null when neither is a gaia-games folder.</summary>
		public static string? GaiaGamesRoot()
		{
			foreach(string? candidate in new[] { ConfigManager.Config.Preferences.GaiaGamesFolder, Environment.GetEnvironmentVariable("GAIA_GAMES_DIR") }) {
				if(!string.IsNullOrWhiteSpace(candidate) && GaiaGamesIndex.IsGaiaRoot(candidate)) {
					return Path.GetFullPath(candidate);
				}
			}
			return null;
		}

		/// <summary>Finds the pack for a ROM: a gaia-games checkout first, then the cached download. Null when the game is not known (it is then recorded without a pack).</summary>
		public static (MappingPack Pack, MappingRomInfo Rom, string? GaiaRoot)? FindPack(MappingRomInfo rom)
		{
			string[] hashes = new[] { rom.Sha1, rom.FileSha1 };
			string? root = GaiaGamesRoot();
			if(root != null) {
				var found = GaiaGamesIndex.FindBySha1(root, hashes);
				if(found != null) {
					(string game, string region, JsonObject gameJson) = found.Value;
					string? file = GaiaGamesIndex.FindPackFile(root, game, region, gameJson);
					MappingPack pack = file != null
						? MappingPack.Parse(File.ReadAllText(file), game, region, "local")
						: MappingPack.Empty(game, region, "local");
					return (pack, rom.WithGame(game, region), root);
				}
			}

			JsonObject? index = ReadCachedIndex();
			foreach(string sha1 in hashes.Where(h => !string.IsNullOrEmpty(h))) {
				if(index?["packs"]?[sha1] is JsonObject entry) {
					string game = entry["game"]?.GetValue<string>() ?? "";
					string region = entry["region"]?.GetValue<string>() ?? "";
					string cached = CachedPackPath(game, region);
					MappingPack pack = File.Exists(cached)
						? MappingPack.Parse(File.ReadAllText(cached), game, region, "download")
						: MappingPack.Empty(game, region, "download");
					return (pack, rom.WithGame(game, region), null);
				}
			}
			return null;
		}

		private static string CachedPackPath(string game, string region) => Path.Combine(PackCacheFolder, $"{game}-{region}.json");

		private static JsonObject? ReadCachedIndex()
		{
			string path = Path.Combine(PackCacheFolder, "index.json");
			try {
				return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;
			} catch(Exception) {
				return null;
			}
		}

		private static readonly HttpClient Http = new HttpClient() { Timeout = TimeSpan.FromSeconds(30) };

		/// <summary>Downloads the pack index (at most once every 12 hours) and the packs it lists, into the cache. Returns true when something changed.</summary>
		public static async Task<bool> RefreshPacks(bool force = false)
		{
			Directory.CreateDirectory(PackCacheFolder);
			string indexPath = Path.Combine(PackCacheFolder, "index.json");
			if(!force && File.Exists(indexPath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(indexPath) < TimeSpan.FromHours(12)) {
				return false;
			}
			string text = await Http.GetStringAsync(MappingEndpoints.PackIndexUrl).ConfigureAwait(false);
			JsonObject index = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("mapping/index.json is not an object");
			bool changed = false;
			JsonObject? old = ReadCachedIndex();
			foreach(KeyValuePair<string, JsonNode?> entry in index["packs"] as JsonObject ?? new JsonObject()) {
				string game = entry.Value?["game"]?.GetValue<string>() ?? "";
				string region = entry.Value?["region"]?.GetValue<string>() ?? "";
				string? path = entry.Value?["path"]?.GetValue<string>();
				int version = entry.Value?["version"]?.GetValue<int>() ?? 0;
				if(game.Length == 0 || path == null || path.Contains("..") || !path.StartsWith("games/")) {
					continue;
				}
				string cached = CachedPackPath(game, region);
				int oldVersion = old?["packs"]?[entry.Key]?["version"]?.GetValue<int>() ?? -1;
				if(File.Exists(cached) && oldVersion == version) {
					continue;
				}
				string pack = await Http.GetStringAsync(MappingEndpoints.PackBaseUrl + path).ConfigureAwait(false);
				MappingPack.Parse(pack, game, region, "download");
				File.WriteAllText(cached, pack);
				changed = true;
			}
			File.WriteAllText(indexPath, text);
			return changed;
		}

		/// <summary>Writes a finished bundle: into the gaia-games checkout (local/&lt;game&gt;/sessions) when the game came from there, else into the Mesen folder.</summary>
		public static string SaveBundle(MappingBundle bundle, string? gaiaRoot)
		{
			string game = bundle.Manifest["game"]?.GetValue<string>() ?? "";
			string region = bundle.Manifest["region"]?.GetValue<string>() ?? "";
			if(string.IsNullOrEmpty(game)) {
				//A game gaia-games does not know yet: by the ROM's SHA-1
				game = "unknown";
				region = (bundle.Manifest["rom"]?["sha1"]?.GetValue<string>() ?? "rom").Substring(0, 8);
				gaiaRoot = null;
			}
			string folder = gaiaRoot != null
				? Path.Combine(gaiaRoot, "local", game, "sessions")
				: Path.Combine(HomeFolder, "Sessions", game);
			string name = $"{DateTime.Now:yyyyMMdd-HHmmss}-{region}-{bundle.SessionId.Substring(0, 8)}.gmap";
			string path = Path.Combine(folder, name);
			bundle.Write(path);
			return path;
		}

		public static void QueueUpload(string bundlePath)
		{
			Directory.CreateDirectory(OutboxFolder);
			File.Copy(bundlePath, Path.Combine(OutboxFolder, Path.GetFileName(bundlePath)), true);
		}

		private static int _uploading;

		/// <summary>Sends what waits in the outbox to the ingest service. Bundles that are refused for good are moved to Outbox/refused.</summary>
		public static async Task<int> UploadOutbox(CancellationToken cancel = default)
		{
			if(string.IsNullOrEmpty(MappingEndpoints.IngestUrl) || !Directory.Exists(OutboxFolder)) {
				return 0;
			}
			if(Interlocked.Exchange(ref _uploading, 1) == 1) {
				return 0;
			}
			int sent = 0;
			try {
				foreach(string file in Directory.GetFiles(OutboxFolder, "*.gmap").OrderBy(f => f)) {
					cancel.ThrowIfCancellationRequested();
					using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, MappingEndpoints.IngestUrl);
					request.Content = new ByteArrayContent(await File.ReadAllBytesAsync(file, cancel).ConfigureAwait(false));
					request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
					if(!string.IsNullOrEmpty(MappingEndpoints.IngestKey)) {
						request.Headers.Add("apikey", MappingEndpoints.IngestKey);
						request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MappingEndpoints.IngestKey);
					}
					using HttpResponseMessage response = await Http.SendAsync(request, cancel).ConfigureAwait(false);
					int status = (int)response.StatusCode;
					if(response.IsSuccessStatusCode || status == 409) {
						//409: already received
						File.Delete(file);
						sent++;
					} else if(status >= 400 && status < 500 && status != 408 && status != 429) {
						string refused = Path.Combine(OutboxFolder, "refused");
						Directory.CreateDirectory(refused);
						File.Move(file, Path.Combine(refused, Path.GetFileName(file)), true);
					} else {
						break;
					}
				}
			} catch(Exception) {
				//Offline or the service is down: try again after the next session
			} finally {
				Interlocked.Exchange(ref _uploading, 0);
			}
			return sent;
		}
	}
}
