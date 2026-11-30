using System.Globalization;
using raidTimeline.Models.Models;

namespace raidTimeline.App.Services;

/// <summary>A short text summary of all tries at one boss, printed after the timeline was built.</summary>
internal static class BossSummary
{
    internal static IReadOnlyList<string> Create(IReadOnlyCollection<RaidModel> models)
    {
        var ci = CultureInfo.InvariantCulture;
        var lines = new List<string>();
        var tries = models.OrderBy(m => m.OccurenceStart).ToList();

        if (tries.Count == 0)
        {
            lines.Add("No logs found.");
            return lines;
        }

        var kills = tries.Where(m => m.Killed).ToList();
        lines.Add($"{tries[0].EncounterName}: {tries.Count} tries on {tries.Select(m => m.OccurenceStart.Date).Distinct().Count()} days, " +
                  $"{kills.Count} kill{(kills.Count == 1 ? "" : "s")} ({tries[0].OccurenceStart:dd.MM.yyyy} - {tries[^1].OccurenceStart:dd.MM.yyyy})");

        if (kills.Count > 0)
        {
            var fastest = kills.MinBy(Duration)!;
            lines.Add($"Fastest kill: {Format(Duration(fastest))} on {fastest.OccurenceStart:dd.MM.yyyy}");
        }

        var wipes = tries.Where(m => !m.Killed && m.HpLeft.Count > 0).ToList();
        if (wipes.Count > 0)
        {
            var best = wipes.MinBy(HpLeft)!;
            lines.Add($"Best wipe: {HpLeft(best).ToString("0.##", ci)}% boss health left on {best.OccurenceStart:dd.MM.yyyy}, " +
                      $"after {Format(Duration(best))}");
        }

        lines.Add(string.Empty);
        lines.Add("Day         Tries  Kills  Best try");
        foreach (var day in tries.GroupBy(m => m.OccurenceStart.Date).OrderBy(g => g.Key))
        {
            var dayKills = day.Count(m => m.Killed);
            var bestTry = day.Any(m => m.Killed)
                ? "kill"
                : day.Where(m => m.HpLeft.Count > 0).Select(HpLeft).DefaultIfEmpty(double.NaN).Min() is var hp &&
                  !double.IsNaN(hp)
                    ? $"{hp.ToString("0.##", ci)}% left"
                    : "-";
            lines.Add($"{day.Key:dd.MM.yyyy}  {day.Count(),5}  {dayKills,5}  {bestTry}");
        }

        return lines;
    }

    /// <summary>Health left of the boss; for several targets the one with the most left decides.</summary>
    private static double HpLeft(RaidModel model) => model.HpLeft.Max();

    private static TimeSpan Duration(RaidModel model) => model.OccurenceEnd - model.OccurenceStart;

    private static string Format(TimeSpan time) => $"{(int)time.TotalMinutes}:{time.Seconds:00}";
}
