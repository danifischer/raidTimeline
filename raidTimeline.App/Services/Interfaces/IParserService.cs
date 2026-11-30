using raidTimeline.Database.Interfaces;

namespace raidTimeline.App.Services.Interfaces;

internal interface IParserService
{
    void ParseLogsFromDisk(string? day, bool reverse, bool killOnly, bool filter, 
        IEncounterService encounterService, CancellationToken cancellationToken, bool htmlOnly = false);
    void ParseLogsFromDiskLive(bool reverse, bool killOnly, bool filter, 
        CancellationToken cancellationToken);
    void ParseBossFromDpsReport(string boss, bool challengeMode, DateOnly? from, DateOnly? to, bool killOnly,
        bool reverse, bool refresh, IReadOnlyList<double>? phases, CancellationToken cancellationToken);
    void ParseLogsFromDpsReport(string? day, bool reverse, bool killOnly, bool filter, 
        CancellationToken cancellationToken);
}