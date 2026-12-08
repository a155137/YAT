using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Export;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.Export;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.Domain.Enums;

namespace YAT.App.Tests;

public sealed class WorksheetExcelExportIntegrationTests : IDisposable
{
    private readonly string _tempDir;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public WorksheetExcelExportIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ws-e01c-" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task CurrentAllAndContextMenuInactiveTarget_ExportRealDuckDbToXlsx_WithoutProjectModified()
    {
        var (_, workspace, lifecycle, shell) = await CreateShellAsync("export_main");
        using var _ = workspace;
        var session = lifecycle.CurrentSession!;
        var vm = lifecycle.Project!;

        var ws1 = await session.CreateWorksheetWithStreamingDataAsync(
            "Lot_A",
            [new WorksheetColumnDefinition("Code", WorksheetDataType.String), new WorksheetColumnDefinition("Val", WorksheetDataType.Numeric)],
            w => { w.BeginRow(); w.WriteString("001"); w.WriteDouble(1.25); w.EndRow(); },
            Token);
        var ws2 = await session.CreateWorksheetWithStreamingDataAsync(
            "Lot_B",
            [new WorksheetColumnDefinition("Code", WorksheetDataType.String), new WorksheetColumnDefinition("Val", WorksheetDataType.Numeric)],
            w => { w.BeginRow(); w.WriteString("002"); w.WriteDouble(2.50); w.EndRow(); },
            Token);
        await vm.LoadProjectAsync();

        // Make Lot_B active, then right-click inactive Lot_A
        vm.SelectedWorksheet = vm.Worksheets.Single(w => w.Id == ws2.Worksheet.Id);
        var modCount = 0;
        session.ProjectModified += (_, _) => modCount++;

        var contextOut = Path.Combine(_tempDir, "context_lot_a.xlsx");
        var allOut = Path.Combine(_tempDir, "all_sheets.xlsx");

        var dialogs = new StubExportDialogs { NextPickPath = contextOut };
        shell.CreateExcelExportDialogs = () => dialogs;
        shell.ShowExcelExportDialogAsync = async expVm =>
        {
            Assert.True(expVm.IsCurrentScope);
            Assert.False(expVm.CanChooseScope);
            Assert.Contains("Lot_A", expVm.TargetDescription);
            await expVm.ExportCommand.ExecuteAsync(null);
        };

        var inactiveItem = vm.ProjectExplorer.WorksheetItems.Single(i => i.WorksheetId == ws1.Worksheet.Id);
        await shell.ExportWorksheetToExcelCommand.ExecuteAsync(inactiveItem);

        Assert.Equal(ws2.Worksheet.Id, vm.SelectedWorksheet?.Id); // Active selection unchanged!
        Assert.Equal(0, modCount);
        Assert.True(File.Exists(contextOut));
        Assert.Equal([contextOut], dialogs.OpenedPaths);
        using (var doc = SpreadsheetDocument.Open(contextOut, false))
        {
            Assert.Single(doc.WorkbookPart!.Workbook!.Sheets!.Elements<Sheet>());
            Assert.Equal("Lot_A", doc.WorkbookPart.Workbook.Sheets!.Elements<Sheet>().Single().Name!.Value);
        }

        // File > Export to Excel (All Worksheets)
        dialogs.NextPickPath = allOut;
        shell.ShowExcelExportDialogAsync = async expVm =>
        {
            Assert.True(expVm.IsCurrentScope); // Default Current when available
            Assert.True(expVm.CanChooseScope);
            expVm.IsAllScope = true;
            Assert.Equal(3, expVm.ExportedWorksheetCount); // Sheet1 (empty) + Lot_A + Lot_B
            await expVm.ExportCommand.ExecuteAsync(null);
        };
        await shell.ExportToExcelCommand.ExecuteAsync(null);

        Assert.Equal(0, modCount);
        Assert.Contains("Exported 3 worksheet(s)", shell.OperationStatusText);
        Assert.Equal([contextOut, allOut], dialogs.OpenedPaths);
        using (var docAll = SpreadsheetDocument.Open(allOut, false))
        {
            Assert.Equal(3, docAll.WorkbookPart!.Workbook!.Sheets!.Elements<Sheet>().Count());
        }
    }

    [Fact]
    public async Task OverwriteSafety_ActiveProjectProtection_LifecycleBusyAndEmptyStates_BehaveSafely()
    {
        var (comp, workspace, lifecycle, shell) = await CreateShellAsync("safety");
        using var _ = workspace;
        var session = lifecycle.CurrentSession!;
        var vm = lifecycle.Project!;

        // Save project to a real .yat path via lifecycle so active project path protection is testable
        var yatPath = Path.Combine(_tempDir, "active_project.yat");
        var lifecycleDialogs = new StubLifecycleDialogs { NextSavePath = yatPath };
        var lifecycle2 = comp.CreateProjectLifecycle(workspace, new StubClipboard(), new StubClipboard(), lifecycleDialogs);
        Assert.True(await lifecycle2.StartAsync());
        var shell2 = comp.CreateMainWindowShellViewModel(
            lifecycle2,
            comp.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
            comp.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            comp.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()));
        Assert.True(await lifecycle2.SaveAsAsync());
        session = lifecycle2.CurrentSession!;
        vm = lifecycle2.Project!;
        shell = shell2;

        // Empty worksheet (Sheet1) is eligible and exports cleanly
        Assert.True(shell.ExportToExcelCommand.CanExecute(null));

        var existingOut = Path.Combine(_tempDir, "existing.xlsx");
        await File.WriteAllTextAsync(existingOut, "KEEP_ME", Token);

        var dialogs = new StubExportDialogs();
        shell.CreateExcelExportDialogs = () => dialogs;

        // 1. Overwrite declined -> destination preserved
        dialogs.NextPickPath = existingOut;
        dialogs.NextConfirmOverwrite = false;
        shell.ShowExcelExportDialogAsync = expVm => expVm.ExportCommand.ExecuteAsync(null);
        await shell.ExportToExcelCommand.ExecuteAsync(null);
        Assert.Equal("KEEP_ME", await File.ReadAllTextAsync(existingOut, Token));

        // 2. Active project .yat / .wal / non-xlsx rejected before export starts
        dialogs.NextPickPath = yatPath;
        await shell.ExportToExcelCommand.ExecuteAsync(null);
        Assert.Contains(dialogs.Errors, e => e.Contains("active project", StringComparison.OrdinalIgnoreCase));

        dialogs.Errors.Clear();
        dialogs.NextPickPath = yatPath + ".wal";
        await shell.ExportToExcelCommand.ExecuteAsync(null);
        Assert.NotEmpty(dialogs.Errors);

        // 3. Busy-state gating: while export dialog is open, lifecycle & duplicate exports are blocked
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.ShowExcelExportDialogAsync = async _ =>
        {
            Assert.False(shell.NewProjectCommand.CanExecute(null));
            Assert.False(shell.ExportToExcelCommand.CanExecute(null));
            Assert.True(shell.IsBusy);
            await gate.Task;
        };
        var exportTask = shell.ExportToExcelCommand.ExecuteAsync(null);
        gate.TrySetResult();
        await exportTask;
        Assert.False(shell.IsBusy);
        Assert.True(shell.NewProjectCommand.CanExecute(null));

        // 4. Empty project (0 worksheets) disables ExportToExcelCommand
        vm.ConfirmDeleteWorksheetAsync = (_, _) => Task.FromResult(true);
        await vm.DeleteWorksheetCommand.ExecuteAsync(vm.ProjectExplorer.WorksheetItems.Single());
        Assert.Empty(vm.Worksheets);
        Assert.False(shell.ExportToExcelCommand.CanExecute(null));
    }

    [Fact]
    public async Task ProgressStaleCallbacks_AndWindowClosing_CancelAndCleanupSafely()
    {
        var (_, workspace, lifecycle, shell) = await CreateShellAsync("progress_close");
        using var _ = workspace;
        var session = lifecycle.CurrentSession!;
        var vm = lifecycle.Project!;

        await session.CreateWorksheetWithStreamingDataAsync(
            "BigSheet",
            [new WorksheetColumnDefinition("V", WorksheetDataType.Numeric)],
            w =>
            {
                for (var i = 0; i < 10_000; i++)
                {
                    w.BeginRow();
                    w.WriteDouble(i);
                    w.EndRow();
                }
            },
            Token);
        await vm.LoadProjectAsync();

        var existingOut = Path.Combine(_tempDir, "cancel_preserve.xlsx");
        await File.WriteAllTextAsync(existingOut, "PRESERVED", Token);

        var dialogs = new StubExportDialogs { NextPickPath = existingOut, NextConfirmOverwrite = true };
        var exportVm = new WorksheetExcelExportViewModel(
            session,
            vm.CurrentProject!.Id,
            vm.CurrentProject.Name,
            vm.Worksheets.ToArray(),
            vm.SelectedWorksheet,
            lockScopeToTarget: false,
            () => null,
            () => true,
            dialogs,
            action => { action(); return Task.CompletedTask; });

        // Stale generation callback is ignored
        exportVm.ApplyProgress(generation: 9999, new ExcelExportProgress(500, 10_000, 0, 1, "BigSheet"));
        Assert.Equal(0, exportVm.ExportedDataRows);

        // Window closing cancels active export and preserves destination
        var runTask = exportVm.ExportCommand.ExecuteAsync(null);
        exportVm.NotifyWindowClosing();
        await runTask;

        Assert.Null(exportVm.Result);
        Assert.Equal("PRESERVED", await File.ReadAllTextAsync(existingOut, Token));
        Assert.Empty(dialogs.OpenedPaths);
    }

    [Fact]
    public async Task BusyState_HeldUntilActiveExportTaskFinishesAfterWindowClose_AndWorkingDbAndAutoOpenHandledSafely()
    {
        var (comp, workspace, lifecycle, shell) = await CreateShellAsync("cr01_02_03");
        using var _ = workspace;
        var session = lifecycle.CurrentSession!;
        var vm = lifecycle.Project!;

        // Seed 20,000 rows so export runs asynchronously on background thread
        await session.CreateWorksheetWithStreamingDataAsync(
            "StreamWS",
            [new WorksheetColumnDefinition("V", WorksheetDataType.Numeric)],
            w =>
            {
                for (var i = 0; i < 20_000; i++)
                {
                    w.BeginRow();
                    w.WriteDouble(i);
                    w.EndRow();
                }
            },
            Token);
        await vm.LoadProjectAsync();

        var dialogs = new StubExportDialogs();
        shell.CreateExcelExportDialogs = () => dialogs;

        // 1. C-R02: Unsaved temporary project's actual working DB path & sidecar are protected before output creation
        Assert.NotNull(session.WorkingDatabaseFilePath);
        dialogs.NextPickPath = session.WorkingDatabaseFilePath;
        shell.ShowExcelExportDialogAsync = expVm => expVm.ExportCommand.ExecuteAsync(null);
        await shell.ExportToExcelCommand.ExecuteAsync(null);
        Assert.Contains(dialogs.Errors, e => e.Contains("active project database", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(dialogs.OpenedPaths);

        // 2. C-R01: Dialog closes early via NotifyWindowClosing while ActiveExportTask is still running -> busy remains held until ActiveExportTask finishes
        dialogs.Errors.Clear();
        dialogs.NextPickPath = Path.Combine(_tempDir, "early_close.xlsx");
        Task? capturedActiveTask = null;
        var dialogReturned = false;
        shell.ShowExcelExportDialogAsync = expVm =>
        {
            var runExportTask = expVm.ExportCommand.ExecuteAsync(null);
            capturedActiveTask = expVm.ActiveExportTask;
            expVm.NotifyWindowClosing();
            dialogReturned = true;
            return Task.CompletedTask;
        };

        var shellTask = shell.ExportToExcelCommand.ExecuteAsync(null);
        if (dialogReturned && capturedActiveTask is { IsCompleted: false })
        {
            Assert.True(shell.IsBusy);
            Assert.False(shell.NewProjectCommand.CanExecute(null));
        }

        await shellTask;
        Assert.True(capturedActiveTask is null || capturedActiveTask.IsCompleted);
        Assert.False(shell.IsBusy);
        Assert.True(shell.NewProjectCommand.CanExecute(null));
        Assert.Empty(dialogs.OpenedPaths); // Never opens cancelled export

        // 3. C-R03: Auto-open launch failure preserves export success and shows warning
        dialogs.Errors.Clear();
        var successOut = Path.Combine(_tempDir, "open_fail_success.xlsx");
        dialogs.NextPickPath = successOut;
        dialogs.OpenException = new InvalidOperationException("no-excel-app");
        WorksheetExcelExportViewModel? completedVm = null;
        shell.ShowExcelExportDialogAsync = async expVm =>
        {
            completedVm = expVm;
            await expVm.ExportCommand.ExecuteAsync(null);
        };

        await shell.ExportToExcelCommand.ExecuteAsync(null);
        Assert.NotNull(completedVm?.Result);
        Assert.True(File.Exists(successOut));
        Assert.Contains("Exported", shell.OperationStatusText);
        Assert.Contains(dialogs.Errors, e => e.Contains("could not be opened automatically", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<(CompositionRoot, ProjectWorkspace, ProjectLifecycleController, MainWindowShellViewModel)> CreateShellAsync(string name)
    {
        var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, name));
        var workspace = comp.CreateProjectWorkspace();
        var clip = new StubClipboard();
        var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());
        var shell = comp.CreateMainWindowShellViewModel(
            lifecycle,
            comp.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
            comp.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            comp.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()));
        return (comp, workspace, lifecycle, shell);
    }

    private sealed class StubExportDialogs : IWorksheetExcelExportDialogs
    {
        public string? NextPickPath { get; set; }
        public bool NextConfirmOverwrite { get; set; } = true;
        public List<string> Errors { get; } = [];
        public List<string> OpenedPaths { get; } = [];
        public Exception? OpenException { get; set; }

        public Task<string?> PickExcelAsync(string suggestedFileName) => Task.FromResult(NextPickPath);
        public Task<bool> ConfirmOverwriteAsync(string destinationPath) => Task.FromResult(NextConfirmOverwrite);
        public Task ShowErrorAsync(string message) { Errors.Add(message); return Task.CompletedTask; }
        public void OpenFile(string path)
        {
            if (OpenException is not null) throw OpenException;
            OpenedPaths.Add(path);
        }
    }

    private sealed class StubClipboard : IClipboardTextReader, IClipboardTextWriter
    {
        public Task<string?> ReadTextAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubLifecycleDialogs : IProjectLifecycleDialogs
    {
        public string? NextSavePath { get; set; }
        public Task<SaveChangesChoice> AskSaveChangesAsync(string projectName, bool closing) => Task.FromResult(SaveChangesChoice.Discard);
        public Task<string?> PickProjectToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveLocationAsync(string suggestedFileName) => Task.FromResult(NextSavePath);
        public Task<bool> ConfirmOverwriteAsync(string destinationPath) => Task.FromResult(true);
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
    }
}
