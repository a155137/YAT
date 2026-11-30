using YAT.app.Graphs.Export;

namespace YAT.App.Tests.TestDoubles;

// Records the presentations that would have been written, so the export workflow can be tested without a package.
internal sealed class FakePowerPointGraphExporter : IPowerPointGraphExporter, IBatchPowerPointGraphExporter
{
    public List<(string Path, PowerPointSlideImage Image)> Saved { get; } = [];

    public List<(string Path, BatchPowerPointOptions Options, List<PowerPointSlideImage> Images)> BatchSaved { get; } = [];

    public Exception? Failure { get; set; }

    public (string Path, PowerPointSlideImage Image) Last =>
        Saved.Count > 0 ? Saved[^1] : throw new InvalidOperationException("No presentation was saved.");

    public void Save(string path, PowerPointSlideImage image)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Saved.Add((path, image));
    }

    public void SaveBatch(
        string path,
        BatchPowerPointOptions options,
        IReadOnlyList<Func<PowerPointSlideImage>> imageProviders,
        Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        var images = new List<PowerPointSlideImage>(imageProviders.Count);
        for (var i = 0; i < imageProviders.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            images.Add(imageProviders[i]());
            onProgress?.Invoke(i + 1, imageProviders.Count);
        }

        BatchSaved.Add((path, options, images));
    }
}
