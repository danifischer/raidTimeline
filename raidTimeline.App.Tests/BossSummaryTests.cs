using raidTimeline.App.Services;
using raidTimeline.Models.Models;
using Xunit;

namespace raidTimeline.App.Tests;

public sealed class BossSummaryTests
{
    private static RaidModel Try(DateTime start, int seconds, bool killed, double hpLeft) =>
        new("log")
        {
            EncounterName = "Cairn",
            OccurenceStart = start,
            OccurenceEnd = start.AddSeconds(seconds),
            Killed = killed,
            HpLeft = { hpLeft }
        };

    [Fact]
    public void Create_SummarizesTriesKillsAndDays()
    {
        var lines = BossSummary.Create(new[]
        {
            Try(new DateTime(2026, 11, 2, 20, 0, 0), 120, false, 55.5),
            Try(new DateTime(2026, 11, 2, 20, 10, 0), 200, false, 12),
            Try(new DateTime(2026, 11, 9, 20, 0, 0), 180, true, 0),
            Try(new DateTime(2026, 11, 9, 20, 10, 0), 150, true, 0)
        });

        Assert.Contains("Cairn: 4 tries on 2 days, 2 kills (02.11.2026 - 09.11.2026)", lines);
        Assert.Contains("Fastest kill: 2:30 on 09.11.2026", lines);
        Assert.Contains("Best wipe: 12% boss health left on 02.11.2026, after 3:20", lines);
        Assert.Contains(lines, l => l.StartsWith("02.11.2026") && l.EndsWith("12% left"));
        Assert.Contains(lines, l => l.StartsWith("09.11.2026") && l.EndsWith("kill"));
    }

    [Fact]
    public void Create_NoLogs_SaysSo()
    {
        Assert.Equal(new[] { "No logs found." }, BossSummary.Create(Array.Empty<RaidModel>()));
    }
}
