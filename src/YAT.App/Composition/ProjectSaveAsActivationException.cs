namespace YAT.app.Composition;

/// <summary>
/// Raised when Save As successfully published the destination project file,
/// but opening or activating the new session failed afterwards.
/// </summary>
internal sealed class ProjectSaveAsActivationException : Exception
{
    public ProjectSaveAsActivationException(string destinationPath, Exception innerException)
        : base($"The project was saved to '{destinationPath}', but opening the saved copy failed.", innerException)
    {
        DestinationPath = destinationPath;
    }

    public string DestinationPath { get; }
}
