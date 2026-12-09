namespace YAT.Application.Abstractions.Settings;

/// <summary>
/// Persists the last successfully applied and validated Force Lot ID regex pattern per ImportProfile Id.
/// </summary>
public interface IForceLotIdPatternStore
{
    string? GetPattern(Guid profileId);

    void SavePattern(Guid profileId, string? pattern);
}
