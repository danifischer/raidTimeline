using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using raidTimeline.Logic.DpsReport;
using Xunit;

namespace raidTimeline.Logic.Tests;

public class LogDownloaderTests
{
    private const string Token = "test-token";
    private const string BaseUrl = "https://dps.report/";

    private static readonly DateTimeOffset LogTime = new(2021, 7, 15, 20, 14, 12, TimeSpan.FromHours(2));

    // The downloader compares against the local day of the upload timestamp.
    private static string Day(DateTimeOffset time) => time.ToLocalTime().ToString("yyyyMMdd");

    [Fact]
    public async Task DownloadLogsForOneDay_MatchingUploads_ReturnsParsedModelsWithPermalink()
    {
        var handler = new StubHandler()
            .WithUploads(Token, 1, 1, ("one", LogTime), ("two", LogTime))
            .WithLog("one").WithLog("two");

        var models = await Create(handler).DownloadLogsForOneDayAsync(Token, Day(LogTime), default);

        Assert.Equal(new[] { BaseUrl + "one", BaseUrl + "two" }, models.Select(m => m.LogUrl));
        Assert.All(models, m =>
        {
            Assert.Equal("Vale Guardian", m.EncounterName);
            Assert.Equal(10, m.Players.Count);
        });
    }

    [Fact]
    public async Task DownloadLogsForOneDay_FiltersUploadsOfOtherDays()
    {
        var handler = new StubHandler()
            .WithUploads(Token, 1, 1, ("today", LogTime), ("other", LogTime.AddDays(-3)))
            .WithLog("today");

        var models = await Create(handler).DownloadLogsForOneDayAsync(Token, Day(LogTime), default);

        Assert.Equal(new[] { BaseUrl + "today" }, models.Select(m => m.LogUrl));
        Assert.DoesNotContain(handler.Requests, r => r.Contains("other"));
    }

    [Fact]
    public async Task DownloadLogsForOneDay_MultiplePages_RequestsAllPages()
    {
        var handler = new StubHandler()
            .WithUploads(Token, 1, 2, ("p1", LogTime))
            .WithUploads(Token, 2, 2, ("p2", LogTime))
            .WithLog("p1").WithLog("p2");

        var models = await Create(handler).DownloadLogsForOneDayAsync(Token, Day(LogTime), default);

        Assert.Equal(2, models.Count);
        Assert.Equal(2, handler.Requests.Count(r => r.Contains("getUploads")));
    }

    [Fact]
    public async Task DownloadLogsForOneDay_UnparsableLog_IsSkipped()
    {
        var handler = new StubHandler()
            .WithUploads(Token, 1, 1, ("bad", LogTime), ("good", LogTime))
            .WithJson("bad", "{}").WithLog("good");

        var models = await Create(handler).DownloadLogsForOneDayAsync(Token, Day(LogTime), default);

        Assert.Equal(new[] { BaseUrl + "good" }, models.Select(m => m.LogUrl));
    }

    [Fact]
    public async Task DownloadLogsForOneDay_UserTokenIsUrlEncoded()
    {
        var handler = new StubHandler().WithUploads("a&b=c", 1, 1);

        await Create(handler).DownloadLogsForOneDayAsync("a&b=c", Day(LogTime), default);

        Assert.Contains("userToken=a%26b%3Dc", Assert.Single(handler.Requests));
    }

    [Fact]
    public async Task DownloadLogsForOneDay_AlreadyCancelled_ReturnsNothingWithoutRequests()
    {
        var handler = new StubHandler().WithUploads(Token, 1, 1, ("one", LogTime)).WithLog("one");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var models = await Create(handler).DownloadLogsForOneDayAsync(Token, Day(LogTime), cts.Token);

        Assert.Empty(models);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DownloadLogsForOneDay_ServerError_Throws()
    {
        var handler = new StubHandler();

        await Assert.ThrowsAsync<HttpRequestException>(
            () => Create(handler).DownloadLogsForOneDayAsync(Token, Day(LogTime), default));
    }

    private static object Upload(string id, DateTimeOffset time, string boss, bool isCm, DateTimeOffset? uploaded = null) =>
        new
        {
            id,
            permalink = BaseUrl + id,
            encounterTime = time.ToUnixTimeSeconds(),
            uploadTime = (uploaded ?? time).ToUnixTimeSeconds(),
            encounter = new { boss, isCm }
        };

    [Fact]
    public async Task DownloadLogs_BossAndCmFilter_OnlyLoadsMatchingLogs()
    {
        var handler = new StubHandler()
            .WithUploadList(Token, 1, 1,
                Upload("cm", LogTime, "Cairn the Indomitable", true),
                Upload("normal", LogTime, "Cairn the Indomitable", false),
                Upload("other", LogTime, "Samarog", true))
            .WithLog("cm");

        var models = await Create(handler).DownloadLogsAsync(Token, new DpsReportFilter(Boss: "cairn", ChallengeModeOnly: true),
            null, null, default);

        Assert.Equal(new[] { BaseUrl + "cm" }, models.Select(m => m.LogUrl));
        Assert.DoesNotContain(handler.Requests, r => r.Contains("normal") || r.Contains("other"));
    }

    [Fact]
    public async Task DownloadLogs_DateRange_StopsAtPagesBeforeTheRange()
    {
        var from = DateOnly.FromDateTime(LogTime.AddDays(-7).LocalDateTime);
        var handler = new StubHandler()
            .WithUploadList(Token, 1, 3, Upload("new", LogTime, "Cairn", true))
            .WithUploadList(Token, 2, 3, Upload("old", LogTime.AddDays(-30), "Cairn", true))
            .WithLog("new");

        var models = await Create(handler).DownloadLogsAsync(Token, new DpsReportFilter(From: from), null, null, default);

        Assert.Equal(new[] { BaseUrl + "new" }, models.Select(m => m.LogUrl));
        Assert.Equal(2, handler.Requests.Count(r => r.Contains("getUploads")));
    }

    [Fact]
    public async Task DownloadLogs_LaterPagesReportZeroPages_StillReadsAllPages()
    {
        var handler = new StubHandler()
            .WithUploadList(Token, 1, 3, Upload("p1", LogTime, "Cairn", true))
            .WithUploadList(Token, 2, 3, Upload("p2", LogTime, "Cairn", true))
            .WithUploadList(Token, 3, 3, Upload("p3", LogTime, "Cairn", true))
            .WithLog("p1").WithLog("p2").WithLog("p3");

        var models = await Create(handler).DownloadLogsAsync(Token, new DpsReportFilter(), null, null, default);

        Assert.Equal(3, models.Count);
    }

    [Theory]
    [InlineData("28106")]
    [InlineData("0x6DCA")]
    public async Task DownloadLogs_BossById_MatchesUnnamedBosses(string boss)
    {
        var unnamed = new
        {
            id = "new", permalink = BaseUrl + "new", encounterTime = LogTime.ToUnixTimeSeconds(),
            uploadTime = LogTime.ToUnixTimeSeconds(), encounter = new { boss = "DPS.Report", bossId = 28106, isCm = true }
        };
        var handler = new StubHandler()
            .WithUploadList(Token, 1, 1, unnamed, Upload("other", LogTime, "Cairn", true))
            .WithLog("new");

        var models = await Create(handler).DownloadLogsAsync(Token, new DpsReportFilter(Boss: boss), null, null, default);

        Assert.Equal(new[] { BaseUrl + "new" }, models.Select(m => m.LogUrl));
    }

    [Fact]
    public async Task DownloadLogs_UploadIndex_SecondRunOnlyReadsUntilTheFirstKnownUpload()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rta-index-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new StubHandler()
                .WithUploadList(Token, 1, 2, Upload("b", LogTime, "Cairn", true))
                .WithUploadList(Token, 2, 2, Upload("a", LogTime.AddHours(-1), "Cairn", true))
                .WithLog("a").WithLog("b");
            await Create(first).DownloadLogsAsync(Token, new DpsReportFilter(), folder, null, default);

            // page 2 does not exist anymore: reading it would fail, but the second run stops at the known "b"
            var second = new StubHandler()
                .WithUploadList(Token, 1, 2, Upload("c", LogTime.AddHours(1), "Cairn", true), Upload("b", LogTime, "Cairn", true))
                .WithLog("c");
            var models = await Create(second).DownloadLogsAsync(Token, new DpsReportFilter(), folder, null, default);

            Assert.Equal(new[] { BaseUrl + "a", BaseUrl + "b", BaseUrl + "c" }, models.Select(m => m.LogUrl));
            Assert.Single(second.Requests, r => r.Contains("getUploads"));

            // --refresh reads everything again (and fails here, as page 2 is gone)
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                Create(second).DownloadLogsAsync(Token, new DpsReportFilter(), folder, null, default, refresh: true));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task DownloadLogs_UploadIndex_OfAnotherTokenIsIgnored()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rta-index-" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new StubHandler()
                .WithUploadList(Token, 1, 1, Upload("a", LogTime, "Cairn", true)).WithLog("a")
                .WithUploadList("other", 1, 1, Upload("x", LogTime, "Cairn", true)).WithLog("x");
            await Create(handler).DownloadLogsAsync(Token, new DpsReportFilter(), folder, null, default);

            var models = await Create(handler).DownloadLogsAsync("other", new DpsReportFilter(), folder, null, default);

            Assert.Equal(new[] { BaseUrl + "x" }, models.Select(m => m.LogUrl));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task DownloadLogs_Cache_LoadsEachLogOnlyOnce()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rta-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new StubHandler()
                .WithUploadList(Token, 1, 1, Upload("one", LogTime, "Vale Guardian", false))
                .WithLog("one");
            var downloader = Create(handler);

            await downloader.DownloadLogsAsync(Token, new DpsReportFilter(), folder, null, default);
            var models = await downloader.DownloadLogsAsync(Token, new DpsReportFilter(), folder, null, default);

            Assert.Single(models);
            Assert.Equal(1, handler.Requests.Count(r => r.Contains("getJson")));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    private static LogDownloader Create(StubHandler handler) => new(new HttpClient(handler));

    /// <summary>Stands in for dps.report so tests never touch the network. Unknown urls return 404.</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, string> _responses = new();

        internal List<string> Requests { get; } = new();

        internal StubHandler WithUploads(string token, int page, int pages,
            params (string id, DateTimeOffset time)[] uploads)
        {
            var body = JsonConvert.SerializeObject(new
            {
                pages,
                uploads = uploads.Select(u => new
                {
                    permalink = BaseUrl + u.id,
                    encounterTime = u.time.ToUnixTimeSeconds()
                })
            });
            _responses[$"{BaseUrl}getUploads?userToken={Uri.EscapeDataString(token)}&page={page}"] = body;
            return this;
        }

        internal StubHandler WithUploadList(string token, int page, int pages, params object[] uploads)
        {
            _responses[$"{BaseUrl}getUploads?userToken={Uri.EscapeDataString(token)}&page={page}"] =
                JsonConvert.SerializeObject(new { pages = page == 1 ? pages : 0, uploads }); // like dps.report: only page 1 knows the count
            return this;
        }

        internal StubHandler WithLog(string id) => WithJson(id, File.ReadAllText(TestFiles.ValeGuardianLog));

        internal StubHandler WithJson(string id, string json)
        {
            _responses[$"{BaseUrl}getJson?permalink={Uri.EscapeDataString(BaseUrl + id)}"] = json;
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);

            return Task.FromResult(_responses.TryGetValue(url, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
