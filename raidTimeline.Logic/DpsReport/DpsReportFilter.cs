#nullable enable
using System;
using Newtonsoft.Json.Linq;

namespace raidTimeline.Logic.DpsReport;

/// <summary>Selects the logs of dps.report that are downloaded, using only the metadata of the upload list.</summary>
/// <param name="From">First day (local time, inclusive), null for no limit.</param>
/// <param name="To">Last day (local time, inclusive), null for no limit.</param>
/// <param name="Boss">Part of the boss name (case insensitive) or the boss id, null for all bosses.</param>
/// <param name="ChallengeModeOnly">Only logs of challenge mode encounters.</param>
public sealed record DpsReportFilter(DateOnly? From = null, DateOnly? To = null, string? Boss = null,
    bool ChallengeModeOnly = false)
{
    internal bool Matches(JToken upload)
    {
        var encounter = upload["encounter"];

        if (ChallengeModeOnly && encounter?["isCm"]?.Type != JTokenType.Boolean) return false;
        if (ChallengeModeOnly && !encounter!["isCm"]!.Value<bool>()) return false;

        if (!string.IsNullOrWhiteSpace(Boss))
        {
            var wanted = Boss.Trim();
            if (TryParseBossId(wanted, out var bossId))
            {
                // dps.report does not know the name of new bosses ("DPS.Report"), only the id
                if (encounter?["bossId"]?.Value<int>() != bossId) return false;
            }
            else
            {
                var name = encounter?["boss"]?.Value<string>();
                if (name == null || !name.Contains(wanted, StringComparison.OrdinalIgnoreCase)) return false;
            }
        }

        var time = upload["encounterTime"]?.Value<long>();
        if (time == null) return From == null && To == null;

        var day = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(time.Value).LocalDateTime);
        return (From == null || day >= From) && (To == null || day <= To);
    }

    /// <summary>A boss can be given by id, decimal (28106) or hexadecimal as in the arcdps.ini (0x6DCA).</summary>
    private static bool TryParseBossId(string text, out int id) =>
        text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? int.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out id)
            : int.TryParse(text, out id);

    /// <summary>The upload list is sorted by upload time, newest first, and a log is never uploaded before it was
    /// played: when an upload is older than <see cref="From"/>, so is everything on the later pages.</summary>
    internal bool IsBeforeRange(JToken upload)
    {
        var time = upload["uploadTime"]?.Value<long>();
        if (From == null || time == null) return false;

        return DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(time.Value).LocalDateTime) < From;
    }
}
