namespace WitchDrawer.Core.Services;

public sealed class UpdateCheckResult
{
    public bool HasUpdate { get; init; }

    public Version LatestVersion { get; init; } = new(0, 0, 0);

    public string ReleaseNotes { get; init; } = string.Empty;

    public string DownloadUrl { get; init; } = string.Empty;

    /// <summary>
    /// Optional lowercase hex SHA-256 of the download asset when published alongside the release.
    /// </summary>
    public string? ExpectedSha256 { get; init; }

    /// <summary>
    /// GitHub release page URL used as a fallback when self-update is unavailable.
    /// </summary>
    public string ReleasePageUrl { get; init; } = string.Empty;

    /// <summary>
    /// True only when a trusted .zip portable package asset was resolved for self-update.
    /// </summary>
    public bool CanSelfUpdate { get; init; }

    /// <summary>
    /// Friendly error message when the update check failed (timeout, network error, etc.).
    /// </summary>
    public string? ErrorMessage { get; init; }
}
