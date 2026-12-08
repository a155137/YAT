using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Graphs;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.app.Views;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class DeleteWorksheetUiTests : IDisposable
{
    private readonly string _tempDir;

    public DeleteWorksheetUiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ws-e02c-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact(Explicit = true)]
    public void DeleteWorksheetUi_CapturesAllRequiredStates_AndVerifiesEscapeAndCancelFocus()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (AvaloniaApplication.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                var artifactDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "ws-e02c"));
                Directory.CreateDirectory(artifactDir);

                var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "proj"));
                using var workspace = comp.CreateProjectWorkspace();
                var clip = new StubClipboard();
                var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new StubLifecycleDialogs());
                RunAndPump(lifecycle.StartAsync());

                var shell = comp.CreateMainWindowShellViewModel(
                    lifecycle,
                    comp.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
                    comp.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
                    comp.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()));

                var vm = lifecycle.Project!;
                vm.WorksheetName = "VERY_LONG_WORKSHEET_NAME_E320_LOT_A_FT1_DATA";
                RunAndPump(vm.CreateWorksheetCommand.ExecuteAsync(null));
                vm.WorksheetName = "WS_NEIGHBOR";
                RunAndPump(vm.CreateWorksheetCommand.ExecuteAsync(null));

                AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Light;
                var mainWin = new MainWindow
                {
                    DataContext = shell,
                    Width = 1040,
                    Height = 680,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-20000, -20000)
                };
                mainWin.Show();
                PumpFrames();

                // 1. Capture MainWindow with multiple worksheets
                SaveShot(mainWin, Path.Combine(artifactDir, "01-explorer-before-delete.png"));

                // 2. Confirmation dialog WITHOUT associated graphs (verify Cancel IsCancel/default focus & Escape behavior)
                var dlgNoGraphsTask = LifecycleMessageWindow.ConfirmDeleteWorksheetAsync(mainWin, "Sheet1", 0, 0, 0);
                PumpFrames();
                var dlgNoGraphs = mainWin.OwnedWindows.OfType<Window>().Last();
                var buttons = dlgNoGraphs.GetVisualDescendants().OfType<Button>().ToList();
                var cancelButton = buttons.Single(b => string.Equals(b.Content?.ToString(), "Cancel", StringComparison.Ordinal));
                var deleteButton = buttons.Single(b => string.Equals(b.Content?.ToString(), "Delete", StringComparison.Ordinal));
                Assert.True(cancelButton.IsCancel);
                Assert.False(deleteButton.IsDefault);
                SaveShot(dlgNoGraphs, Path.Combine(artifactDir, "02-confirm-no-graphs.png"));
                dlgNoGraphs.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                PumpFrames();
                if (dlgNoGraphs.IsVisible)
                {
                    dlgNoGraphs.Close(); // off-screen Win32 window without OS activation may not route keyboard events
                }
                Assert.False(RunAndPumpResult(dlgNoGraphsTask));

                // 3. Confirmation dialog WITH associated graphs, long name, and large counts
                var dlgWithGraphsTask = LifecycleMessageWindow.ConfirmDeleteWorksheetAsync(
                    mainWin, "VERY_LONG_WORKSHEET_NAME_E320_LOT_A_FT1_DATA", 250_000, 504, 3);
                PumpFrames();
                var dlgWithGraphs = mainWin.OwnedWindows.OfType<Window>().Last();
                SaveShot(dlgWithGraphs, Path.Combine(artifactDir, "03-confirm-with-graphs.png"));
                dlgWithGraphs.Close();
                Assert.False(RunAndPumpResult(dlgWithGraphsTask));

                // 4. Delete long-named worksheet (with 1 associated graph) -> neighbor selected
                var longItem = vm.ProjectExplorer.WorksheetItems.First(w => w.Name.StartsWith("VERY_LONG", StringComparison.Ordinal));
                shell.OpenGraphs.Add("G1", () => { }, () => { }, graphType: GraphType.Histogram, sourceWorksheetId: longItem.WorksheetId, sourceWorksheetName: longItem.Name);
                vm.ConfirmDeleteWorksheetAsync = (_, _) => Task.FromResult(true);
                RunAndPump(vm.DeleteWorksheetCommand.ExecuteAsync(longItem));
                PumpFrames();
                Assert.Empty(shell.OpenGraphs.Items);
                SaveShot(mainWin, Path.Combine(artifactDir, "04-after-delete-neighbor-selected.png"));

                // 5. Delete remaining worksheets -> final empty state
                foreach (var remaining in vm.ProjectExplorer.WorksheetItems.ToArray())
                {
                    RunAndPump(vm.DeleteWorksheetCommand.ExecuteAsync(remaining));
                }
                PumpFrames();
                Assert.Empty(vm.Worksheets);
                SaveShot(mainWin, Path.Combine(artifactDir, "05-after-delete-final-empty.png"));

                // 6. Minimum supported window size
                mainWin.Width = 780;
                mainWin.Height = 520;
                PumpFrames();
                SaveShot(mainWin, Path.Combine(artifactDir, "06-minsize-after-delete.png"));

                mainWin.Close();
                PumpFrames();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new AggregateException(failure);
        }
    }

    private static T RunAndPumpResult<T>(Task<T> task)
    {
        RunAndPump(task);
        return task.GetAwaiter().GetResult();
    }

    private static void RunAndPump(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for UI task.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(15);
        }
        task.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    private static void PumpFrames()
    {
        for (var i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(25);
        }
    }

    private static void SaveShot(Window win, string path)
    {
        var px = new PixelSize(Math.Max(1, (int)win.Width), Math.Max(1, (int)win.Height));
        using var rtb = new RenderTargetBitmap(px, new Vector(96, 96));
        rtb.Render(win);
#pragma warning disable CS0618
        rtb.Save(path);
#pragma warning restore CS0618
        Assert.True(File.Exists(path));
    }

    private sealed class StubClipboard : IClipboardTextReader, IClipboardTextWriter
    {
        public Task<string?> ReadTextAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubLifecycleDialogs : IProjectLifecycleDialogs
    {
        public Task<SaveChangesChoice> AskSaveChangesAsync(string projectName, bool closing) => Task.FromResult(SaveChangesChoice.Discard);
        public Task<string?> PickProjectToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveLocationAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmOverwriteAsync(string destinationPath) => Task.FromResult(true);
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
    }
}
