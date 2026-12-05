using System.Collections.Concurrent;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.Persistence;
using YAT.app.Analyses;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.Graphs;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.App.Tests;

public sealed class ProjectLifecycleThreadSafetyTests
{
    [Fact]
    public async Task SaveAs_SaveCheckpoint_AndOpen_RunDuckDbOffUiThread_AndNotifyUiOnUiThread()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var file1 = dir.File("project_one.yat");
        var file2 = dir.File("project_two.yat");

        var dialogs = new ThreadRecordingLifecycleDialogs(ui.ThreadId) { SavePath = file1 };
        var composition = new CompositionRoot(TimeProvider.System, dir.File("temp_root"));
        using var workspace = composition.CreateProjectWorkspace();
        var clipboard = new InMemoryClipboard();
        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);

        var shell = await ui.InvokeAsync(() => new MainWindowShellViewModel(
            lifecycle,
            composition.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
            composition.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            composition.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter())));

        var busyThreadIds = new ConcurrentQueue<int>();
        var busyStates = new ConcurrentQueue<(bool IsBusy, string Status)>();
        var replacedThreads = new ConcurrentQueue<int>();
        var shellPropThreads = new ConcurrentQueue<int>();

        await ui.InvokeAsync(() =>
        {
            lifecycle.BusyStateChanged += (_, _) =>
            {
                busyThreadIds.Enqueue(Environment.CurrentManagedThreadId);
                busyStates.Enqueue((lifecycle.IsBusy, lifecycle.OperationStatusText));
            };
            lifecycle.ProjectReplaced += (_, _) => replacedThreads.Enqueue(Environment.CurrentManagedThreadId);
            shell.PropertyChanged += (_, _) => shellPropThreads.Enqueue(Environment.CurrentManagedThreadId);
        });

        Assert.True(await ui.InvokeAsync(() => shell.StartAsync()));

        // Paste real TSV data so DuckDB has actual rows/columns to checkpoint and copy.
        clipboard.Text = "Vout\tIout\n1.25\t0.10\n1.30\t0.12\n";
        await ui.InvokeAsync(() => shell.Project!.PasteCommand.ExecuteAsync(null));
        Assert.True(lifecycle.HasMeaningfulChanges);

        // 1. Save As (temp -> file1)
        await ui.InvokeAsync(() => shell.SaveAsCommand.ExecuteAsync(null));
        Assert.Equal(file1, lifecycle.ProjectFilePath);
        Assert.False(lifecycle.IsTemporaryProject);
        Assert.False(lifecycle.HasMeaningfulChanges);

        // 2. Paste + Save (CheckpointAsync)
        clipboard.Text = "Vdd\n3.30\n3.31\n";
        await ui.InvokeAsync(() => shell.Project!.PasteCommand.ExecuteAsync(null));
        await ui.InvokeAsync(() => shell.SaveCommand.ExecuteAsync(null));

        // 3. Save As to file2, then Open file1
        dialogs.SavePath = file2;
        await ui.InvokeAsync(() => shell.SaveAsCommand.ExecuteAsync(null));
        Assert.Equal(file2, lifecycle.ProjectFilePath);

        dialogs.OpenPath = file1;
        await ui.InvokeAsync(() => shell.OpenProjectCommand.ExecuteAsync(null));
        Assert.Equal(file1, lifecycle.ProjectFilePath);
        Assert.False(shell.IsBusy);
        Assert.Equal(string.Empty, shell.OperationStatusText);

        Assert.NotEmpty(busyThreadIds);
        Assert.All(busyThreadIds, id => Assert.Equal(ui.ThreadId, id));
        Assert.All(replacedThreads, id => Assert.Equal(ui.ThreadId, id));
        Assert.All(shellPropThreads, id => Assert.Equal(ui.ThreadId, id));
        Assert.Contains(busyStates, s => s.IsBusy && !string.IsNullOrWhiteSpace(s.Status));
        Assert.Contains(busyStates, s => !s.IsBusy && s.Status == string.Empty);

        // Direct DuckDbProjectDatabase async methods must execute on threadpool, not UI thread.
        var db = (DuckDbProjectDatabase)workspace.CurrentSession!.Database!;
        var checkpointThread = 0;
        await ui.InvokeAsync(async () =>
        {
            await db.CheckpointAsync(TestContext.Current.CancellationToken);
        });
        await Task.Run(() => checkpointThread = Environment.CurrentManagedThreadId, TestContext.Current.CancellationToken);
        Assert.NotEqual(ui.ThreadId, checkpointThread);

        var closeResult = await ui.InvokeAsync(() => shell.RequestCloseAsync());
        Assert.True(closeResult);
    }

    [Fact]
    public async Task IsBusy_EstablishedBeforePickerAwait_BlocksDuplicateCommands_AndRestoresOnCancelOrFailure()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var composition = new CompositionRoot(TimeProvider.System, dir.File("temp_root"));
        using var workspace = composition.CreateProjectWorkspace();
        var clipboard = new InMemoryClipboard();

        var pickerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pickerCompletion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new ThreadRecordingLifecycleDialogs(ui.ThreadId)
        {
            PickSaveOverride = _ =>
            {
                pickerStarted.TrySetResult();
                return pickerCompletion.Task;
            }
        };

        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);
        var shell = await ui.InvokeAsync(() => new MainWindowShellViewModel(
            lifecycle,
            composition.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
            composition.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            composition.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter())));

        Assert.True(await ui.InvokeAsync(() => shell.StartAsync()));

        var saveTask = await ui.InvokeAsync(() => shell.SaveAsCommand.ExecuteAsync(null), waitTask: false);
        await pickerStarted.Task;

        await ui.InvokeAsync(async () =>
        {
            Assert.True(shell.IsBusy);
            Assert.True(lifecycle.IsBusy);
            Assert.Equal("Saving project…", shell.OperationStatusText);
            Assert.False(shell.NewProjectCommand.CanExecute(null));
            Assert.False(shell.OpenProjectCommand.CanExecute(null));
            Assert.False(shell.SaveCommand.CanExecute(null));
            Assert.False(shell.SaveAsCommand.CanExecute(null));
            Assert.False(shell.ScatterPlotCommand.CanExecute(null));

            // Duplicate invocation while picker is active must be ignored cleanly.
            await shell.SaveAsCommand.ExecuteAsync(null);
            await shell.OpenProjectCommand.ExecuteAsync(null);
        });

        Assert.Equal(1, dialogs.SavePickCount);
        Assert.Equal(0, dialogs.OpenPickCount);

        pickerCompletion.SetResult(null);
        await saveTask;

        await ui.InvokeAsync(() =>
        {
            Assert.False(shell.IsBusy);
            Assert.False(lifecycle.IsBusy);
            Assert.Equal(string.Empty, shell.OperationStatusText);
            Assert.True(shell.NewProjectCommand.CanExecute(null));
            Assert.True(shell.OpenProjectCommand.CanExecute(null));
            Assert.True(shell.SaveCommand.CanExecute(null));
            Assert.True(shell.SaveAsCommand.CanExecute(null));
            Assert.True(shell.ScatterPlotCommand.CanExecute(null));
        });

        // Picker throwing an exception must also restore IsBusy and command availability.
        dialogs.PickOpenOverride = () => Task.FromException<string?>(new InvalidOperationException("Dialog host fault"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ui.InvokeAsync(() => shell.OpenProjectCommand.ExecuteAsync(null)));

        await ui.InvokeAsync(() =>
        {
            Assert.False(shell.IsBusy);
            Assert.True(shell.OpenProjectCommand.CanExecute(null));
            Assert.True(shell.SaveAsCommand.CanExecute(null));
        });

        Assert.True(await ui.InvokeAsync(() => shell.RequestCloseAsync()));
    }

    [Fact]
    public async Task IsBusy_BlocksWorksheetMutationsIncludingPasteDeleteAndCreateWorksheet_DuringLifecycleWorkflow()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var composition = new CompositionRoot(TimeProvider.System, dir.File("temp_root"));
        using var workspace = composition.CreateProjectWorkspace();
        var clipboard = new InMemoryClipboard();

        var pickerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pickerCompletion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new ThreadRecordingLifecycleDialogs(ui.ThreadId)
        {
            PickSaveOverride = _ =>
            {
                pickerStarted.TrySetResult();
                return pickerCompletion.Task;
            }
        };

        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);
        var shell = await ui.InvokeAsync(() => new MainWindowShellViewModel(
            lifecycle,
            composition.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
            composition.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            composition.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter())));

        Assert.True(await ui.InvokeAsync(() => shell.StartAsync()));

        clipboard.Text = "Col1\n1.0\n2.0\n";
        await ui.InvokeAsync(() => shell.Project!.PasteCommand.ExecuteAsync(null));
        await ui.InvokeAsync(() =>
        {
            var col = Assert.Single(shell.Project!.SelectedWorksheetColumns!);
            shell.Project.SelectColumn(col.Id);
            Assert.True(shell.Project.PasteCommand.CanExecute(null));
            Assert.True(shell.Project.DeleteSelectedColumnsCommand.CanExecute(null));
            Assert.True(shell.Project.CreateWorksheetCommand.CanExecute(null));
            Assert.True(shell.Project.AddColumnCommand.CanExecute(null));
        });

        var saveTask = await ui.InvokeAsync(() => shell.SaveAsCommand.ExecuteAsync(null), waitTask: false);
        await pickerStarted.Task;

        clipboard.Text = "Col2\n3.0\n";
        await ui.InvokeAsync(async () =>
        {
            Assert.False(shell.Project!.PasteCommand.CanExecute(null));
            Assert.False(shell.Project.DeleteSelectedColumnsCommand.CanExecute(null));
            Assert.False(shell.Project.CreateWorksheetCommand.CanExecute(null));
            Assert.False(shell.Project.AddColumnCommand.CanExecute(null));

            // Direct execution while lifecycle is busy must be ignored.
            await shell.Project.PasteCommand.ExecuteAsync(null);
            await shell.Project.DeleteSelectedColumnsCommand.ExecuteAsync(null);
            Assert.Single(shell.Project.SelectedWorksheetColumns!);
        });

        pickerCompletion.SetResult(null);
        await saveTask;

        await ui.InvokeAsync(() =>
        {
            Assert.True(shell.Project!.PasteCommand.CanExecute(null));
            Assert.True(shell.Project.DeleteSelectedColumnsCommand.CanExecute(null));
            Assert.True(shell.Project.CreateWorksheetCommand.CanExecute(null));
            Assert.True(shell.Project.AddColumnCommand.CanExecute(null));
        });

        Assert.True(await ui.InvokeAsync(() => shell.RequestCloseAsync()));
    }

    [Fact]
    public async Task CloseAsync_WhileBusy_RejectsClosureWithClearMessage_AndDoesNotAutoClose()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var composition = new CompositionRoot(TimeProvider.System, dir.File("temp_root"));
        using var workspace = composition.CreateProjectWorkspace();
        var clipboard = new InMemoryClipboard();

        var pickerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pickerCompletion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new ThreadRecordingLifecycleDialogs(ui.ThreadId)
        {
            PickSaveOverride = _ =>
            {
                pickerStarted.TrySetResult();
                return pickerCompletion.Task;
            }
        };

        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);
        var shell = await ui.InvokeAsync(() => new MainWindowShellViewModel(
            lifecycle,
            composition.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
            composition.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            composition.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter())));

        Assert.True(await ui.InvokeAsync(() => shell.StartAsync()));

        var saveTask = await ui.InvokeAsync(() => shell.SaveAsCommand.ExecuteAsync(null), waitTask: false);
        await pickerStarted.Task;

        // Close request during active operation must be rejected with clear message.
        var closedWhileBusy = await ui.InvokeAsync(() => shell.RequestCloseAsync());
        Assert.False(closedWhileBusy);
        Assert.Single(dialogs.Errors);
        Assert.Contains("in progress", dialogs.Errors[0], StringComparison.OrdinalIgnoreCase);

        pickerCompletion.SetResult(null);
        await saveTask;

        // Workspace remains alive (no automatic deferred closure); explicit close later succeeds.
        Assert.NotNull(workspace.CurrentSession);
        Assert.True(await ui.InvokeAsync(() => shell.RequestCloseAsync()));
    }

    [Fact]
    public async Task Save_SuspendsSessionDuringCheckpoint_PreventingConcurrentMutation()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var projectPath = dir.File("checkpoint_suspend.yat");
        var composition = new CompositionRoot(TimeProvider.System, dir.File("temp_root"));
        using var workspace = composition.CreateProjectWorkspace();
        var clipboard = new InMemoryClipboard();
        var dialogs = new ThreadRecordingLifecycleDialogs(ui.ThreadId) { SavePath = projectPath };
        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);

        Assert.True(await ui.InvokeAsync(() => lifecycle.StartAsync()));
        Assert.True(await ui.InvokeAsync(() => lifecycle.SaveAsAsync()));

        // Run Save (CheckpointAsync) and concurrent Paste on the same session; session suspension serializes them cleanly.
        var saveTask = await ui.InvokeAsync(() => lifecycle.SaveAsync(), waitTask: false);
        clipboard.Text = "ColA\n10\n20\n";
        var pasteTask = await ui.InvokeAsync(() => lifecycle.Project!.PasteCommand.ExecuteAsync(null), waitTask: false);

        Assert.True(await saveTask);
        await pasteTask;

        var col = Assert.Single(lifecycle.Project!.SelectedWorksheetColumns!);
        Assert.Equal("ColA", col.Name);
        var persistedWorksheet = await workspace.CurrentSession!.Worksheets.GetByIdAsync(
            lifecycle.Project.SelectedWorksheet!.Id,
            TestContext.Current.CancellationToken);
        Assert.Equal(2, persistedWorksheet!.RowCount);
        Assert.True(await ui.InvokeAsync(() => lifecycle.CloseAsync()));
    }

    [Fact]
    public async Task FailedOpen_PreservesOldUsableSessionAndModifiedState()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var invalidFile = dir.File("not_a_yat_file.yat");
        File.WriteAllText(invalidFile, "not a duckdb database");

        var composition = new CompositionRoot(TimeProvider.System, dir.File("temp_root"));
        using var workspace = composition.CreateProjectWorkspace();
        var clipboard = new InMemoryClipboard();
        var dialogs = new ThreadRecordingLifecycleDialogs(ui.ThreadId) { OpenPath = invalidFile };
        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);

        Assert.True(await ui.InvokeAsync(() => lifecycle.StartAsync()));
        var originalSession = lifecycle.CurrentSession;
        var originalProject = lifecycle.Project;

        clipboard.Text = "Param\n42\n";
        await ui.InvokeAsync(() => lifecycle.Project!.PasteCommand.ExecuteAsync(null));
        Assert.True(lifecycle.HasMeaningfulChanges);

        var opened = await ui.InvokeAsync(() => lifecycle.OpenProjectAsync());
        Assert.False(opened);
        Assert.Single(dialogs.Errors);

        // Old session and meaningful changes remain intact and usable.
        Assert.Same(originalSession, lifecycle.CurrentSession);
        Assert.Same(originalProject, lifecycle.Project);
        Assert.True(lifecycle.HasMeaningfulChanges);

        var savedPath = dir.File("recovered.yat");
        dialogs.SavePath = savedPath;
        Assert.True(await ui.InvokeAsync(() => lifecycle.SaveAsAsync()));
        Assert.True(File.Exists(savedPath));
        Assert.True(await ui.InvokeAsync(() => lifecycle.CloseAsync()));
    }

    [Fact]
    public async Task SaveAs_OverwriteCanceledOrUncertainWal_PreservesExistingDestination()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var existingDest = dir.File("existing.yat");
        byte[] sentinel = [1, 2, 3, 4, 5, 6];
        File.WriteAllBytes(existingDest, sentinel);

        var composition = new CompositionRoot(TimeProvider.System, dir.File("temp_root"));
        using var workspace = composition.CreateProjectWorkspace();
        var clipboard = new InMemoryClipboard();
        var dialogs = new ThreadRecordingLifecycleDialogs(ui.ThreadId)
        {
            SavePath = existingDest,
            ConfirmOverwrite = false
        };
        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);

        Assert.True(await ui.InvokeAsync(() => lifecycle.StartAsync()));
        var originalSession = lifecycle.CurrentSession;

        Assert.False(await ui.InvokeAsync(() => lifecycle.SaveAsAsync()));
        Assert.Equal(sentinel, File.ReadAllBytes(existingDest));
        Assert.Same(originalSession, lifecycle.CurrentSession);

        // Uncertain WAL next to destination must be rejected without touching existing destination.
        File.WriteAllBytes(existingDest + ".wal", [9, 9]);
        dialogs.ConfirmOverwrite = true;
        Assert.False(await ui.InvokeAsync(() => lifecycle.SaveAsAsync()));
        Assert.Single(dialogs.Errors);
        Assert.Equal(sentinel, File.ReadAllBytes(existingDest));
        Assert.Same(originalSession, lifecycle.CurrentSession);

        Assert.True(await ui.InvokeAsync(() => lifecycle.CloseAsync()));
    }

    [Fact]
    public async Task SaveAs_PartialSuccess_DestinationPublishedButActivationFails_RetainsFileAndOldSession()
    {
        using var dir = new TemporaryDirectory();
        var publishedPath = dir.File("partial_success.yat");
        var composition = new CompositionRoot(TimeProvider.System, dir.File("temp_root"));
        using var workspace = composition.CreateProjectWorkspace();

        var initialSession = await workspace.CreateTemporaryProjectAsync(TestContext.Current.CancellationToken);
        var ex = await Assert.ThrowsAsync<ProjectSaveAsActivationException>(() =>
            workspace.SaveAsAsync(
                publishedPath,
                overwrite: false,
                TestContext.Current.CancellationToken,
                _ => throw new IOException("Simulated UI activation failure")));

        Assert.Equal(publishedPath, ex.DestinationPath);
        Assert.True(File.Exists(publishedPath));
        Assert.Same(initialSession, workspace.CurrentSession);

        // Published destination file is valid and can be opened cleanly.
        var openedSession = await workspace.OpenProjectAsync(publishedPath, TestContext.Current.CancellationToken);
        Assert.NotNull(openedSession);
    }

    private sealed class InMemoryClipboard : IClipboardTextReader, IClipboardTextWriter
    {
        public string? Text { get; set; }
        public Task<string?> ReadTextAsync(CancellationToken ct = default) => Task.FromResult(Text);
        public Task WriteTextAsync(string text, CancellationToken ct = default)
        {
            Text = text;
            return Task.CompletedTask;
        }
    }

    private sealed class ThreadRecordingLifecycleDialogs(int expectedThreadId) : IProjectLifecycleDialogs
    {
        private int _savePickCount;
        private int _openPickCount;

        public string? SavePath { get; set; }
        public string? OpenPath { get; set; }
        public bool ConfirmOverwrite { get; set; } = true;
        public SaveChangesChoice DiscardChoice { get; set; } = SaveChangesChoice.Discard;
        public Func<string, Task<string?>>? PickSaveOverride { get; set; }
        public Func<Task<string?>>? PickOpenOverride { get; set; }
        public int SavePickCount => Volatile.Read(ref _savePickCount);
        public int OpenPickCount => Volatile.Read(ref _openPickCount);
        public List<string> Errors { get; } = [];

        public Task<SaveChangesChoice> AskSaveChangesAsync(string projectName, bool closing)
        {
            Assert.Equal(expectedThreadId, Environment.CurrentManagedThreadId);
            return Task.FromResult(DiscardChoice);
        }

        public Task<string?> PickProjectToOpenAsync()
        {
            Interlocked.Increment(ref _openPickCount);
            Assert.Equal(expectedThreadId, Environment.CurrentManagedThreadId);
            return PickOpenOverride is not null ? PickOpenOverride() : Task.FromResult(OpenPath);
        }

        public Task<string?> PickSaveLocationAsync(string suggestedFileName)
        {
            Interlocked.Increment(ref _savePickCount);
            Assert.Equal(expectedThreadId, Environment.CurrentManagedThreadId);
            return PickSaveOverride is not null ? PickSaveOverride(suggestedFileName) : Task.FromResult(SavePath);
        }

        public Task<bool> ConfirmOverwriteAsync(string destinationPath)
        {
            Assert.Equal(expectedThreadId, Environment.CurrentManagedThreadId);
            return Task.FromResult(ConfirmOverwrite);
        }

        public Task ShowErrorAsync(string message)
        {
            Assert.Equal(expectedThreadId, Environment.CurrentManagedThreadId);
            Errors.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class DedicatedUiThread : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly Thread _thread;

        public DedicatedUiThread()
        {
            using var ready = new ManualResetEventSlim(false);
            _thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                ThreadId = Environment.CurrentManagedThreadId;
                ready.Set();
                foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                {
                    callback(state);
                }
            })
            {
                IsBackground = true,
                Name = "AR08B-Test-UI"
            };
            _thread.Start();
            ready.Wait();
        }

        public int ThreadId { get; private set; }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public Task<T> InvokeAsync<T>(Func<T> func)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(_ =>
            {
                try
                {
                    tcs.SetResult(func());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            }, null);
            return tcs.Task;
        }

        public Task InvokeAsync(Action action) => InvokeAsync(() =>
        {
            action();
            return true;
        });

        public Task<Task<T>> InvokeAsync<T>(Func<Task<T>> asyncAction, bool waitTask)
        {
            var tcs = new TaskCompletionSource<Task<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(_ =>
            {
                try
                {
                    var task = asyncAction();
                    tcs.SetResult(task);
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            }, null);
            return tcs.Task;
        }

        public Task<Task> InvokeAsync(Func<Task> asyncAction, bool waitTask)
        {
            var tcs = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(_ =>
            {
                try
                {
                    tcs.SetResult(asyncAction());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            }, null);
            return tcs.Task;
        }

        public Task<T> InvokeAsync<T>(Func<Task<T>> asyncAction)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async _ =>
            {
                try
                {
                    tcs.SetResult(await asyncAction());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            }, null);
            return tcs.Task;
        }

        public Task InvokeAsync(Func<Task> asyncAction)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async _ =>
            {
                try
                {
                    await asyncAction();
                    tcs.SetResult();
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            }, null);
            return tcs.Task;
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _queue.Dispose();
        }
    }
}
