using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using jellyfin_ani_sync.Configuration;
using Microsoft.Extensions.Logging;

namespace jellyfin_ani_sync.Helpers {
    public class AnimeOfflineDatabaseHelpers {
        public static async Task<OfflineDatabaseResponse> GetProviderIdsFromMetadataProvider(HttpClient httpClient, ILogger logger, int metadataId, Source source) {
            // See https://arm.haglund.dev/docs#tag/v2/operation/v2-getIds
            string baseUrl = "https://arm.haglund.dev"; // fallback value, the public API
            string customArmServerBaseUrl = Plugin.Instance?.Configuration.armServerBaseUrl;
            if (!string.IsNullOrEmpty(customArmServerBaseUrl)) {
                if (Uri.TryCreate(customArmServerBaseUrl, UriKind.Absolute, out Uri baseUri) && (baseUri.Scheme == Uri.UriSchemeHttp || baseUri.Scheme == Uri.UriSchemeHttps)) {
                    baseUrl = baseUri.AbsoluteUri.TrimEnd('/');
                } else {
                    logger.LogWarning($"ARM server base URL ({customArmServerBaseUrl}) could not be parsed. Confirm the URL is valid. Falling back to public API...");
                }
            }

            HttpResponseMessage response;
            try {
                response = await httpClient.GetAsync($"{baseUrl}/api/v2/ids?source={source.ToString().ToLower()}&id={metadataId}");
            } catch (Exception e) {
                logger.LogError("Error encountered while retrieving provider IDs: {Message}\n{StackTrace}", e.Message, e.StackTrace);
                return null;
            }
            StreamReader streamReader = new StreamReader(await response.Content.ReadAsStreamAsync());
            string streamText = await streamReader.ReadToEndAsync();

            // FIX 8: the previous code reported success whenever the payload merely
            // deserialised, which hid the case of a row that exists but carries no
            // usable provider ID. ARM returns literal `null` for an unknown ID and a
            // partially-populated object when the offline database has the entry but
            // not yet the cross-references. Those are very different situations and
            // both used to log "Retrieved provider IDs".
            logger.LogDebug($"[ani-sync-diag] ARM {(int)response.StatusCode} for {source.ToString().ToLower()}={metadataId}, body: {(streamText.Length > 400 ? streamText.Substring(0, 400) + "..." : streamText)}");
            if (!response.IsSuccessStatusCode) {
                logger.LogWarning($"ARM server returned {(int)response.StatusCode}; treating as no result");
                return null;
            }

            OfflineDatabaseResponse deserializedResponse;
            try {
                deserializedResponse = JsonSerializer.Deserialize<OfflineDatabaseResponse>(streamText);
            } catch (JsonException e) {
                logger.LogError($"Could not parse ARM server response: {e.Message}");
                return null;
            }

            if (deserializedResponse == null) return null;

            logger.LogDebug($"[ani-sync-diag] ARM parsed -> anidb={Fmt(deserializedResponse.AniDb)}, anilist={Fmt(deserializedResponse.Anilist)}, myanimelist={Fmt(deserializedResponse.MyAnimeList)}, kitsu={Fmt(deserializedResponse.Kitsu)}");

            // FIX 11: the public ARM endpoint occasionally serves a stale/mismatched
            // record (for example the same unrelated anime for every id). Trusting it
            // silently gave the lookup a wrong MAL id, which made the Shikimori search
            // match nothing and the episode never synced. The record we asked for must
            // at least contain the id we queried by; otherwise treat it as no result so
            // callers fall back to their title-based lookup.
            int? requestedSourceId = source switch {
                Source.Anidb => deserializedResponse.AniDb,
                Source.Anilist => deserializedResponse.Anilist,
                Source.Myanimelist => deserializedResponse.MyAnimeList,
                Source.Kitsu => deserializedResponse.Kitsu,
                _ => null
            };
            if (requestedSourceId != metadataId) {
                logger.LogWarning($"ARM server returned a mismatched record for {source.ToString().ToLower()}={metadataId} (record says {source.ToString().ToLower()}={Fmt(requestedSourceId)}, anidb={Fmt(deserializedResponse.AniDb)}, myanimelist={Fmt(deserializedResponse.MyAnimeList)}); ignoring response");
                return null;
            }

            return deserializedResponse;
        }

        private static string Fmt(int? value) => value?.ToString() ?? "<none>";

        public class OfflineDatabaseResponse {
            [JsonPropertyName("anilist")] public int? Anilist { get; set; }
            [JsonPropertyName("anidb")] public int? AniDb { get; set; }
            [JsonPropertyName("myanimelist")] public int? MyAnimeList { get; set; }
            [JsonPropertyName("kitsu")] public int? Kitsu { get; set; }
        }
        
        public enum Source {
            Anidb,
            Anilist,
            Myanimelist,
            Kitsu
        }

        public static Source MapFromApiName(ApiName apiName) {
            switch (apiName) {
                case ApiName.Mal:
                    return Source.Myanimelist;
                case ApiName.AniList:
                    return Source.Anilist;
                case ApiName.Kitsu:
                    return Source.Kitsu;
                default:
                    throw new ArgumentOutOfRangeException(nameof(apiName), apiName, null);
            }
        }
    }
}
