namespace YAT.App.Tests;

// Tests that initialize or touch Avalonia's process-wide Dispatcher.UIThread / Application.Current must not run
// concurrently with each other, while unrelated test classes continue running in parallel.
[CollectionDefinition(Name)]
public sealed class AvaloniaDispatcherCollection
{
    public const string Name = "Avalonia Dispatcher";
}
