using Cocona;
using raidTimeline.App.Helpers;
using raidTimeline.App.Services.Interfaces;

namespace raidTimeline.App.Commands;

internal static class ParserCommands
{
    private static IReadOnlyList<double>? ParsePhases(string? phases)
    {
        if (string.IsNullOrWhiteSpace(phases)) return null;

        var values = phases.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => double.TryParse(p.TrimEnd('%'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) && v is > 0 and < 100 ? v : double.NaN)
            .ToList();
        if (values.Count == 0 || values.Any(double.IsNaN))
        {
            throw new ArgumentException("--phases needs percentages between 0 and 100, e.g. 70,40,10.");
        }

        return values.Distinct().OrderByDescending(v => v).ToList();
    }

    private static DateOnly? ParseDay(string? day) =>
        day == null ? null : DateOnly.ParseExact(day, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);

    internal static CoconaApp RegisterParserCommands(this CoconaApp app)
    {
        app.AddSubCommand("parse", command =>
            {
                command.AddCommand("local",
                        ([FromService] IParserService parserService,
                            CoconaAppContext context, 
                            [Day][Option('d',
                                Description = "The day which should be parsed (format: yyyyMMdd). Default is today.")]
                            string? day,
                            [Option('r', Description = "Creates the timeline in reverse date order.")]
                            bool reverse,
                            [Option('k', Description = "Only uses the logs that killed the boss for the timeline.")]
                            bool killOnly,
                            [Option('f',
                                Description =
                                    "Only uses the logs that are in the list of boss ids (in the config.json file) for the timeline.")]
                            bool filter,
                            [Option('H', Description =
                                "Only regenerates the html timeline from the existing json files, Elite Insights is not run.")]
                            bool htmlOnly
                        ) =>
                        {
                            parserService.ParseLogsFromDisk(day, reverse, killOnly, filter, null!,
                                context.CancellationToken, htmlOnly);
                        })
                    .WithDescription("Parses local log files with Elite Insights.");
                
                command.AddCommand("live",
                        ([FromService] IParserService parserService,
                            CoconaAppContext context, 
                            [Option('r', Description = "Creates the timeline in reverse date order.")]
                            bool reverse,
                            [Option('k', Description = "Only uses the logs that killed the boss for the timeline.")]
                            bool killOnly,
                            [Option('f',
                                Description =
                                    "Only uses the logs that are in the list of boss ids (in the config.json file) for the timeline.")]
                            bool filter
                        ) =>
                        {
                            parserService.ParseLogsFromDiskLive(reverse, killOnly, filter, context.CancellationToken);
                        })
                    .WithDescription("Parses local log files with Elite Insights and keeps watching for new logs.");

                command.AddCommand("boss",
                        ([FromService] IParserService parserService,
                            CoconaAppContext context,
                            [Argument(Description = "Part of the boss name (e.g. \"Cairn\") or the boss id (e.g. 28106 or 0x6DCA).")]
                            string boss,
                            [Option('c', Description = "Only logs of the challenge mode.")]
                            bool cm,
                            [Day][Option("from",
                                Description = "First day (format: yyyyMMdd). Default is all days.")]
                            string? from,
                            [Day][Option("to",
                                Description = "Last day (format: yyyyMMdd). Default is all days.")]
                            string? to,
                            [Option('r', Description = "Creates the timeline in reverse date order.")]
                            bool reverse,
                            [Option('k', Description = "Only uses the logs that killed the boss.")]
                            bool killOnly,
                            [Option("refresh", Description = "Reads the whole list of uploads from dps.report again instead of only the new ones.")]
                            bool refresh,
                            [Option("phases", Description = "Boss health in percent where a new phase starts, comma separated, e.g. 70,40,10. Shown in the statistics.")]
                            string? phases
                        ) =>
                        {
                            parserService.ParseBossFromDpsReport(boss, cm, ParseDay(from), ParseDay(to), killOnly,
                                reverse, refresh, ParsePhases(phases), context.CancellationToken);
                        })
                    .WithDescription(
                        "Loads all logs of one boss (e.g. every try at a challenge mode over weeks) from dps.report " +
                        "and creates a statistics page (boss-<name>-stats.html) and a timeline (boss-<name>.html). " +
                        "Uploads and logs are kept locally, so later runs only load the new ones.");

                command.AddCommand("report",
                        ([FromService] IParserService parserService,
                            CoconaAppContext context, 
                            [Day][Option('d',
                                Description = "The day which should be parsed (format: yyyyMMdd). Default is today.")]
                            string? day,
                            [Option('r', Description = "Creates the timeline in reverse date order.")]
                            bool reverse,
                            [Option('k', Description = "Only parses the logs that killed the boss.")]
                            bool killOnly,
                            [Option('f',
                                Description =
                                    "Only uses the logs that are in the list of boss ids (in the config.json file) for the timeline.")]
                            bool filter
                        ) =>
                        {
                            parserService.ParseLogsFromDpsReport(day, reverse, killOnly, filter, context.CancellationToken);
                        })
                    .WithDescription("Parses remote log files from dps.report.");
            })
            .WithDescription("Commands for parsing log files.");

        return app;
    }
}