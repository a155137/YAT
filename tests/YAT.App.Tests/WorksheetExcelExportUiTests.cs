using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Export;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.Export;
using YAT.app.Lifecycle;
using YAT.app.Views;
using YAT.Domain.Enums;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class WorksheetExcelExportUiTests : IDisposable
{
    private readonly string _tempDir;

    public WorksheetExcelExportUiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ws-e01c-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact(Explicit = true)]
    public void WorksheetExcelExportUi_CapturesLightAndDarkScreenshots_ScopeAndProgress()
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

                var artifactDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "ws-e01c"));
                Directory.CreateDirectory(artifactDir);

                var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "proj"));
                using var workspace = comp.CreateProjectWorkspace();
                var clip = new StubClipboard();
                var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new StubLifecycleDialogs());
                RunAndPump(lifecycle.StartAsync());

                var session = lifecycle.CurrentSession!;
                var vm = lifecycle.Project!;
                RunAndPump(session.CreateWorksheetWithStreamingDataAsync(
                    "E320_LOT_A_FT1",
                    [new WorksheetColumnDefinition("Site", WorksheetDataType.String), new WorksheetColumnDefinition("Vdd", WorksheetDataType.Numeric)],
                    w => { for (var i = 0; i < 250; i++) { w.BeginRow(); w.WriteString($"0{i}"); w.WriteDouble(1.8 + i * 0.01); w.EndRow(); } }));
                RunAndPump(vm.LoadProjectAsync());

                var active = vm.Worksheets.Last();
                var exportVm = new WorksheetExcelExportViewModel(
                    session,
                    vm.CurrentProject!.Id,
                    vm.CurrentProject.Name,
                    vm.Worksheets.ToArray(),
                    active,
                    lockScopeToTarget: false,
                    () => null,
                    () => true,
                    new NoOpDialogs());

                AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Light;
                var win = new WorksheetExcelExportWindow
                {
                    DataContext = exportVm,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-20000, -20000)
                };
                win.Show();
                PumpFrames();
                SaveShot(win, Path.Combine(artifactDir, "01-export-dialog-current-light.png"));

                exportVm.IsAllScope = true;
                PumpFrames();
                SaveShot(win, Path.Combine(artifactDir, "02-export-dialog-all-light.png"));

                // Simulate active progress state visually
                var isExportingProp = typeof(WorksheetExcelExportViewModel).GetProperty(nameof(WorksheetExcelExportViewModel.IsExporting))!;
                isExportingProp.SetValue(exportVm, true);
                exportVm.ApplyProgress(0, new ExcelExportProgress(125, 250, 1, 2, "E320_LOT_A_FT1"));
                PumpFrames();
                SaveShot(win, Path.Combine(artifactDir, "03-export-dialog-progress-light.png"));

                AvaloniaApplication.Current.RequestedThemeVariant = ThemeVariant.Dark;
                PumpFrames();
                SaveShot(win, Path.Combine(artifactDir, "04-export-dialog-dark.png"));

                win.Close();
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

    private sealed class NoOpDialogs : IWorksheetExcelExportDialogs
    {
        public Task<string?> PickExcelAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmOverwriteAsync(string destinationPath) => Task.FromResult(false);
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
        public void OpenFile(string path) { }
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
        public void OpenFile(string path) { }
    }
}
