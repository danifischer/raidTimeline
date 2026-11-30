using Kurukuru;
using raidTimeline.App.Helpers;
using raidTimeline.App.Services.Interfaces;
using raidTimeline.Database.Interfaces;
using raidTimeline.Logic.DpsReport;
using raidTimeline.Logic.Interfaces;
using raidTimeline.Models.Models;

namespace raidTimeline.App.Services;

internal class ParserService : IParserService
{
    private readonly ITimelineCreator _timelineCreator;
    private readonly ConfigurationHelper _configurationHelper;
    private readonly IEliteInsightsService _eliteInsightsService;

    private readonly AppPaths _paths;

    public ParserService(ITimelineCreator timelineCreator,
        ConfigurationHelper configurationHelper,
        IEliteInsightsService eliteInsightsService,
        AppPaths paths)
    {
        _paths = paths;
        _timelineCreator = timelineCreator;
        _configurationHelper = configurationHelper;
        _eliteInsightsService = eliteInsightsService;
    }

    public void ParseLogsFromDisk(string? day, bool reverse, bool killOnly, bool filter,
        IEncounterService encounterService, CancellationToken cancellationToken, bool htmlOnly = false)
    {
        Spinner.Start(htmlOnly ? "Regenerating the timeline" : $"Parsing logs for {day}", spinner =>
        {
            day ??= $"{DateTime.Now:yyyyMMdd}";

            if (!htmlOnly)
            {
                if (!_configurationHelper.Configuration.EliteInsightsOptionsReadable)
                {
                    spinner.Fail("Elite Insights configuration could not be read.");
                }
                else if (!HasJsonOutput(spinner))
                {
                    return;
                }

                var files = Directory.GetFiles(_configurationHelper.Configuration.LogPath,
                    $"{day}*.zevtc", SearchOption.AllDirectories);

                var failed = 0;
                for (var i = 0; i < files.Length && !cancellationToken.IsCancellationRequested; i++)
                {
                    spinner.Text = $"Parsing logs for {day}: {i + 1}/{files.Length}";
                    if (!_eliteInsightsService.ParseEiFile(files[i],
                            _configurationHelper.Configuration.ConfigurationPath,
                            _configurationHelper.Configuration.EliteInsightsPath, cancellationToken))
                    {
                        failed++;
                    }
                }

                if (failed > 0 && !cancellationToken.IsCancellationRequested)
                {
                    spinner.Warn($"Elite Insights failed for {failed} of {files.Length} logs (see the log file).");
                }
            }

            spinner.Text = $"Parsing json files";
            var models = _timelineCreator.ParseFilesFromDisk(
                _configurationHelper.Configuration.OutputPath, cancellationToken);

            if (cancellationToken.IsCancellationRequested)
            {
                spinner.Info("Log parsing canceled.");
            }

            models = killOnly ? models.Where(model => model.Killed).ToList() : models;
            if (filter && !string.IsNullOrEmpty(_configurationHelper.Configuration.BossFilter))
            {
                models = models.Where(model => _configurationHelper.Configuration.BossFilter
                    .Contains(model.EncounterId.ToString("X4"))).ToList();
            }

            spinner.Text = $"Creating timeline";
            _timelineCreator.BuildTimelineFile(_configurationHelper.Configuration.OutputPath,
                "index.html", models, reverse, cancellationToken);

            foreach (var model in models)
            {
                encounterService?.AddRaidModel(model).Wait(cancellationToken);
            }

            spinner.Text = "Finished";
        });
    }

    public void ParseLogsFromDiskLive(bool reverse, bool killOnly, bool filter,
        CancellationToken cancellationToken)
    {
        Spinner.Start("Starting live parsing...", spinner =>
        {
            if (_configurationHelper.Configuration.EliteInsightsOptionsReadable && !HasJsonOutput(spinner))
            {
                return;
            }

            var arcdpsSpinner = new Spinner("arcdps watcher: starting...");
            var eliteInsightsSpinner = new Spinner("Elite Insights watcher: starting...");

            arcdpsSpinner.Start();
            eliteInsightsSpinner.Start();

            var arcDpsWatcher = WatchForArcDpsFiles(new List<string>(), arcdpsSpinner);
            var eiWatcher = WatchForEiFiles(new List<RaidModel>(), reverse, killOnly, filter,
                eliteInsightsSpinner);

            while (!cancellationToken.IsCancellationRequested)
            {
                spinner.Text = "Live parsing ... (press CTRL+C to stop)";
            }

            arcDpsWatcher.EnableRaisingEvents = false;
            eiWatcher.EnableRaisingEvents = false;

            eiWatcher.Dispose();
            arcDpsWatcher.Dispose();

            arcdpsSpinner.Info("arcdps watcher: stopped");
            eliteInsightsSpinner.Info("Elite Insights watcher: stopped");
            spinner.Info("Live parsing stopped.");
        });
    }

    /// <summary>The timeline is built from the Elite Insights json files, so Elite Insights has to write them.</summary>
    private bool HasJsonOutput(Spinner spinner)
    {
        if (!_configurationHelper.Configuration.EliteInsightsWritesJson)
        {
            spinner.Fail("Elite Insights does not write json files. Set SaveOutJSON=true in your Elite Insights " +
                         "settings (and keep SaveOutHTML=true if the timeline should link to the html logs).");
            return false;
        }

        if (!_configurationHelper.Configuration.EliteInsightsWritesHtml)
        {
            spinner.Warn("Elite Insights does not write html files (SaveOutHTML=false), " +
                         "the timeline will contain links to logs that do not exist.");
        }

        return true;
    }

    private FileSystemWatcher WatchForArcDpsFiles(ICollection<string> seenFiles, Spinner spinner)
    {
        var watcher = new FileSystemWatcher();
        watcher.Path = _configurationHelper.Configuration.LogPath;
        watcher.IncludeSubdirectories = true;
        watcher.Filter = "*.zevtc";

        watcher.Renamed += (_, e) =>
        {
            if (!seenFiles.Contains(e.FullPath))
            {
                seenFiles.Add(e.FullPath);
                spinner.Text = $"arcdps watcher: parsing {e.Name}...";
                _eliteInsightsService.ParseEiFile(e.FullPath,
                    _configurationHelper.Configuration.ConfigurationPath,
                    _configurationHelper.Configuration.EliteInsightsPath);
                spinner.Text = "arcdps watcher: idle...";
            }
        };
        watcher.EnableRaisingEvents = true;
        spinner.Text = "arcdps watcher: idle...";

        return watcher;
    }

    private FileSystemWatcher WatchForEiFiles(IList<RaidModel> models, bool reverse, bool killOnly,
        bool filter, Spinner spinner)
    {
        const string outputFileName = "index.html";
        models = ParseNewModels(models, reverse, killOnly, filter, outputFileName);

        var watcher = new FileSystemWatcher();
        watcher.Path = _configurationHelper.Configuration.OutputPath;
        watcher.Filter = "*.json";
        watcher.NotifyFilter = NotifyFilters.LastWrite;
        watcher.Changed += (_, _) =>
        {
            spinner.Text = "Elite Insights watcher: parsing new logs...";
            models = ParseNewModels(models, reverse, killOnly, filter, outputFileName);
            spinner.Text = "Elite Insights watcher: idle...";
        };
        watcher.EnableRaisingEvents = true;
        spinner.Text = "Elite Insights watcher: idle...";

        return watcher;
    }

    private IList<RaidModel> ParseNewModels(IList<RaidModel> models, bool reverse, bool killOnly, bool filter, string outputFileName)
    {
        // This updates the timeline regardless if the new model is filtered out or not.
        // Think of a better logic ...

        var numberOfModels = models.Count;
        models = _timelineCreator
            .ParseFilesFromDiskWhileWatching(_configurationHelper.Configuration.OutputPath, outputFileName, models);

        if (models.Count > numberOfModels)
        {
            var filteredModels = killOnly ? models.Where(model => model.Killed).ToList() : models;
            if (filter && !string.IsNullOrEmpty(_configurationHelper.Configuration.BossFilter))
            {
                filteredModels = filteredModels.Where(model => _configurationHelper.Configuration.BossFilter
                    .Contains(model.EncounterId.ToString("X4"))).ToList();
            }

            _timelineCreator.BuildTimelineFile(_configurationHelper.Configuration.OutputPath, outputFileName,
                filteredModels, reverse);
        }

        return models;
    }

    public void ParseBossFromDpsReport(string boss, bool challengeMode, DateOnly? from, DateOnly? to, bool killOnly,
        bool reverse, bool refresh, IReadOnlyList<double>? phases, CancellationToken cancellationToken)
    {
        var cmText = challengeMode ? " CM" : "";
        Spinner.Start($"Loading the logs of {boss}{cmText} from dps.report", spinner =>
        {
            if (string.IsNullOrWhiteSpace(_configurationHelper.Configuration.DpsReportToken))
            {
                spinner.Fail("There is no dpsReportToken in your settings (see rta config edit).");
                return;
            }

            IList<RaidModel> models;
            try
            {
                var filter = new DpsReportFilter(from, to, boss, challengeMode);
                models = _timelineCreator.ParseFilesFromWeb(_configurationHelper.Configuration.DpsReportToken, filter,
                    Path.Combine(_paths.LogDirectory, "dpsreport-cache"),
                    (done, total) => spinner.Text = $"Loading the logs of {boss}{cmText} from dps.report: {done}/{total}",
                    cancellationToken, refresh);
            }
            catch (HttpRequestException e)
            {
                spinner.Fail($"dps.report could not be reached: {e.Message}");
                return;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                spinner.Info("Log parsing canceled.");
                return;
            }

            if (killOnly) models = models.Where(model => model.Killed).ToList();

            if (models.Count == 0)
            {
                spinner.Warn($"No logs of {boss}{cmText} found.");
                return;
            }

            var slug = new string($"{boss}{cmText}".ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
            var fileName = $"boss-{slug}.html";
            var statsFileName = $"boss-{slug}-stats.html";

            spinner.Text = "Creating timeline and statistics";
            var outputPath = _configurationHelper.Configuration.OutputPath;
            _timelineCreator.BuildTimelineFile(outputPath, fileName, models, reverse, cancellationToken);
            _timelineCreator.BuildBossStatisticsFile(outputPath, statsFileName, models, phases, cancellationToken);

            spinner.Succeed($"{models.Count} logs");
            Console.WriteLine($"Statistics: {Path.Combine(outputPath, statsFileName)}");
            Console.WriteLine($"Timeline:   {Path.Combine(outputPath, fileName)}");
            Console.WriteLine();
            Console.WriteLine(string.Join(Environment.NewLine, BossSummary.Create(models.ToList())));
        });
    }

    public void ParseLogsFromDpsReport(string? day, bool reverse, bool killOnly, bool filter,
        CancellationToken cancellationToken)
    {
        Spinner.Start($"Parsing logs for {day}", spinner =>
        {
            day ??= $"{DateTime.Now:yyyyMMdd}";

            spinner.Text = $"Downloading logs from dps.report.";

            var models = _timelineCreator.ParseFileFromWeb(
                _configurationHelper.Configuration.DpsReportToken, day, cancellationToken);

            if (cancellationToken.IsCancellationRequested)
            {
                spinner.Info("Log parsing canceled.");
            }

            models = killOnly ? models.Where(model => model.Killed).ToList() : models;
            if (filter && !string.IsNullOrEmpty(_configurationHelper.Configuration.BossFilter))
            {
                models = models.Where(model => _configurationHelper.Configuration.BossFilter
                    .Contains(model.EncounterId.ToString("X4"))).ToList();
            }

            spinner.Text = $"Creating timeline";
            _timelineCreator.BuildTimelineFile(_configurationHelper.Configuration.OutputPath,
                "index.html", models, reverse, cancellationToken);

            spinner.Text = "Finished";
        });
    }
}