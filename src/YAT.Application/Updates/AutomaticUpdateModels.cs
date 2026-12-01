namespace YAT.Application.Updates;

// Tracks the local calendar date of the last successful automatic startup update check per installed version
// so YAT checks at most once per day per version.
public interface IAutomaticUpdateCheckStateStore
{
    DateOnly? ReadLastCheckedDate(string installedVersion);

    void WriteLastCheckedDate(string installedVersion, DateOnly date);
}

// Fetches plain-text release notes corresponding to a specific UpdateOffer (never an unversioned "latest" endpoint).
// Failures return null so an unavailable release notes endpoint never blocks update notification.
public interface IReleaseNotesSource
{
    Task<string?> FetchAsync(UpdateOffer offer, CancellationToken cancellationToken);
}
