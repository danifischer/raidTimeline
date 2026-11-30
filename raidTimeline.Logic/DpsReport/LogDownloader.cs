#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using raidTimeline.Models.Models;

namespace raidTimeline.Logic.DpsReport;

/// <summary>
/// Loads the logs of a user from dps.report. The Elite Insights json of every log is fetched from the
/// getJson endpoint, the permalink of the log is used as link in the timeline.
/// </summary>
public class LogDownloader
{
    private const string BaseUrl = "https://dps.report/";

    private readonly HttpClient _httpClient;
    private readonly ILogger? _logger;

    public LogDownloader(ILogger<LogDownloader>? logger = null) : this(new HttpClient(), logger)
    {
    }

    internal LogDownloader(HttpClient httpClient, ILogger? logger = null)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    internal List<RaidModel> DownloadLogsForOneDay(string token, string day, CancellationToken cancellationToken)
    {
        return DownloadLogsForOneDayAsync(token, day, cancellationToken).GetAwaiter().GetResult();
    }

    internal async Task<List<RaidModel>> DownloadLogsForOneDayAsync(string token, string day,
        CancellationToken cancellationToken)
    {
        var models = new List<RaidModel>();
        var permalinks = await FetchPermalinksForOneDayAsync(day, token, cancellationToken);

        foreach (var permalink in permalinks)
        {
            if (cancellationToken.IsCancellationRequested) return models;

            _logger?.LogTrace("Loading log {Permalink}", permalink);
            var url = $"{BaseUrl}getJson?permalink={Uri.EscapeDataString(permalink)}";
            var json = await _httpClient.GetStringAsync(url, cancellationToken);

            var model = EiJsonParser.ParseJson(json, permalink, permalink, _logger);
            if (model == null)
            {
                _logger?.LogWarning("Log {Permalink} could not be parsed", permalink);
                continue;
            }

            models.Add(model);
        }

        return models;
    }

    /// <summary>
    /// Loads all logs of a user that match the filter (e.g. every try at one boss over several weeks).
    /// Only the upload list is used to select the logs; the json of a log is downloaded once and kept in
    /// <paramref name="cacheFolder"/> (when given), so running it again only loads the new logs.
    /// </summary>
    /// <param name="progress">Called with (done, total) while the logs are loaded.</param>
    internal async Task<List<RaidModel>> DownloadLogsAsync(string token, DpsReportFilter filter,
        string? cacheFolder, Action<int, int>? progress, CancellationToken cancellationToken, bool refresh = false)
    {
        var uploads = await FetchUploadsAsync(token, filter, cacheFolder, refresh, cancellationToken);
        var models = new List<RaidModel>();

        if (cacheFolder != null) Directory.CreateDirectory(cacheFolder);

        for (var i = 0; i < uploads.Count && !cancellationToken.IsCancellationRequested; i++)
        {
            progress?.Invoke(i, uploads.Count);
            var permalink = uploads[i]["permalink"]!.Value<string>()!;
            var cacheFile = cacheFolder == null ? null : Path.Combine(cacheFolder, CacheName(uploads[i], permalink));

            string json;
            if (cacheFile != null && File.Exists(cacheFile))
            {
                json = await File.ReadAllTextAsync(cacheFile, cancellationToken);
            }
            else
            {
                _logger?.LogTrace("Loading log {Permalink}", permalink);
                json = await GetStringAsync($"{BaseUrl}getJson?permalink={Uri.EscapeDataString(permalink)}",
                    cancellationToken);
                if (cacheFile != null) await File.WriteAllTextAsync(cacheFile, json, cancellationToken);
            }

            var model = EiJsonParser.ParseJson(json, permalink, permalink, _logger);
            if (model == null)
            {
                _logger?.LogWarning("Log {Permalink} could not be parsed", permalink);
                continue;
            }

            models.Add(model);
        }

        progress?.Invoke(uploads.Count, uploads.Count);
        return models;
    }

    private static string CacheName(JToken upload, string permalink)
    {
        var name = upload["id"]?.Value<string>() ?? permalink.Substring(permalink.LastIndexOf('/') + 1);
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name + ".json";
    }

    private const string IndexFileName = "uploads-index.json";

    /// <summary>
    /// Lists the uploads that match the filter. With a cache folder the (slimmed down) list of all uploads is kept
    /// there; the next run reads pages only until it meets an upload it already knows (the list is newest first).
    /// </summary>
    private async Task<List<JToken>> FetchUploadsAsync(string token, DpsReportFilter filter, string? cacheFolder,
        bool refresh, CancellationToken cancellationToken)
    {
        var useIndex = cacheFolder != null;
        var known = useIndex && !refresh ? LoadIndex(cacheFolder!, token) : new List<JToken>();
        var knownIds = known.Select(IdOf).ToHashSet();

        var fresh = new List<JToken>();
        var page = 1;
        var maxPage = 1;
        var reachedKnown = false;

        while (page <= maxPage && !reachedKnown && !cancellationToken.IsCancellationRequested)
        {
            var url = $"{BaseUrl}getUploads?userToken={Uri.EscapeDataString(token)}&page={page++}";
            var json = JObject.Parse(await GetStringAsync(url, cancellationToken));
            // dps.report only tells the number of pages on the first page, later pages say 0
            maxPage = Math.Max(maxPage, json["pages"]?.Value<int>() ?? 0);

            var uploads = (json["uploads"] ?? new JArray()).ToList();
            foreach (var upload in uploads)
            {
                if (knownIds.Contains(IdOf(upload))) reachedKnown = true;
                else fresh.Add(useIndex ? Slim(upload) : upload);
            }

            // Without an index nothing needs to be read that is older than the range. With one the list has to be
            // complete, otherwise the next run would think everything older is known.
            if (!useIndex && uploads.Count > 0 && uploads.All(filter.IsBeforeRange)) break;
        }

        if (cancellationToken.IsCancellationRequested) return new List<JToken>();

        var all = fresh.Concat(known).ToList();
        if (useIndex && fresh.Count > 0) SaveIndex(cacheFolder!, token, all);

        // oldest first, the timeline sorts by time anyway
        return all.Where(filter.Matches).OrderBy(u => u["encounterTime"]?.Value<long>() ?? 0).ToList();
    }

    private static string IdOf(JToken upload) =>
        upload["id"]?.Value<string>() ?? upload["permalink"]?.Value<string>() ?? string.Empty;

    /// <summary>Only what the filter and the summary need, the full upload list is several megabytes.</summary>
    private static JToken Slim(JToken upload) => new JObject
    {
        ["id"] = upload["id"],
        ["permalink"] = upload["permalink"],
        ["encounterTime"] = upload["encounterTime"],
        ["uploadTime"] = upload["uploadTime"],
        ["encounter"] = new JObject
        {
            ["boss"] = upload["encounter"]?["boss"],
            ["bossId"] = upload["encounter"]?["bossId"],
            ["isCm"] = upload["encounter"]?["isCm"],
            ["success"] = upload["encounter"]?["success"]
        }
    };

    /// <summary>The index belongs to one token; the token itself is not written, only a hash of it.</summary>
    private static string TokenHash(string token) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    private List<JToken> LoadIndex(string cacheFolder, string token)
    {
        var path = Path.Combine(cacheFolder, IndexFileName);
        try
        {
            if (!File.Exists(path)) return new List<JToken>();

            var index = JObject.Parse(File.ReadAllText(path));
            return index["token"]?.Value<string>() == TokenHash(token)
                ? (index["uploads"] ?? new JArray()).ToList()
                : new List<JToken>();
        }
        catch (Exception e) when (e is IOException or Newtonsoft.Json.JsonException)
        {
            _logger?.LogWarning("The upload index could not be read, reading all uploads again: {Message}", e.Message);
            return new List<JToken>();
        }
    }

    private void SaveIndex(string cacheFolder, string token, List<JToken> uploads)
    {
        try
        {
            Directory.CreateDirectory(cacheFolder);
            var path = Path.Combine(cacheFolder, IndexFileName);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary,
                new JObject { ["token"] = TokenHash(token), ["uploads"] = new JArray(uploads) }.ToString(Newtonsoft.Json.Formatting.None));
            File.Move(temporary, path, overwrite: true);
        }
        catch (IOException e)
        {
            _logger?.LogWarning("The upload index could not be saved: {Message}", e.Message);
        }
    }

    /// <summary>dps.report limits the requests; when it says so, wait and try again.</summary>
    private async Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
    {
        for (var attempt = 1;; attempt++)
        {
            using var response = await _httpClient.GetAsync(url, cancellationToken);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt >= 6)
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(cancellationToken);
            }

            var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 * attempt);
            _logger?.LogWarning("dps.report asked to slow down, waiting {Seconds}s", wait.TotalSeconds);
            await Task.Delay(wait, cancellationToken);
        }
    }

    private async Task<List<string>> FetchPermalinksForOneDayAsync(string day, string token,
        CancellationToken cancellationToken)
    {
        var page = 1;
        var maxPage = 1;
        var permalinks = new List<string>();

        while (page <= maxPage)
        {
            if (cancellationToken.IsCancellationRequested) return permalinks;

            var url = $"{BaseUrl}getUploads?userToken={Uri.EscapeDataString(token)}&page={page++}";
            var content = await _httpClient.GetStringAsync(url, cancellationToken);
            var json = JObject.Parse(content);

            // dps.report only tells the number of pages on the first page, later pages say 0
            maxPage = Math.Max(maxPage, json["pages"]?.Value<int>() ?? 0);

            foreach (var upload in json["uploads"] ?? new JArray())
            {
                var date = DateTimeOffset.FromUnixTimeSeconds(upload["encounterTime"]!.Value<long>())
                    .LocalDateTime;

                if ($"{date:yyyyMMdd}" == day)
                {
                    permalinks.Add(upload["permalink"]!.Value<string>()!);
                }
            }
        }

        return permalinks;
    }
}
