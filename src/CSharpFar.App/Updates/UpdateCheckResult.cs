namespace CSharpFar.App.Updates;

internal enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Unavailable,
}

internal sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    ReleaseVersion? CurrentVersion,
    ReleaseVersion? LatestVersion,
    Uri? ReleaseUri,
    bool IsRateLimited = false)
{
    public static UpdateCheckResult Unavailable(
        ReleaseVersion? currentVersion,
        bool isRateLimited = false) =>
        new(UpdateCheckStatus.Unavailable, currentVersion, null, null, isRateLimited);
}
