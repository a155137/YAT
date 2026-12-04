using System.Collections.Concurrent;
using System.Diagnostics;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Graphs;
using YAT.app.Graphs.Export;
using YAT.app.Graphs.Rendering;
using YAT.app.ViewModels;
using P = DocumentFormat.OpenXml.Presentation;

namespace YAT.App.Tests;

public sealed class BatchPowerPointExportThreadSafetyTests
{
    private static GraphExportSnapshot MakeSnapshot(string title, GraphTheme? theme = null)
    {
        var model = new GraphRenderModel(
            title,
            new GraphAxisModel(new GraphAxisRange(0, 100), [new GraphAxisTick(0, "0"), new GraphAxisTick(50, "50"), new GraphAxisTick(100, "100")], "Voltage (mV)"),
            new GraphAxisModel(new GraphAxisRange(0, 20), [new GraphAxisTick(0, "0"), new GraphAxisTick(10, "10"), new GraphAxisTick(20, "20")], "Count"));
        return new GraphExportSnapshot(model, null, theme ?? GraphThemes.Light);
    }

    private static OpenGraphsViewModel MakeRegistry(int count)
    {
        var vm = new OpenGraphsViewModel();
        for (var i = 0; i < count; i++)
        {
            var snap = MakeSnapshot($"Graph {i + 1:D2}", i % 2 == 0 ? GraphThemes.Light : GraphThemes.Dark);
            vm.Add($"Graph {i + 1:D2}", () => { }, () => { }, null, () => snap, GraphType.Histogram, Guid.NewGuid(), $"Lot_{(i % 3) + 1}");
        }
        return vm;
    }

    [Fact]
    public async Task ExportAsync_DispatchesAllPropertyChangedAndDialogCallsOntoUiSynchronizationContext()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var dest = dir.File("ui_affinity.pptx");
        var registry = MakeRegistry(4);
        var dialogs = new ThreadRecordingDialogs(ui.ThreadId) { SavePath = dest };

        var observedPropertyThreads = new ConcurrentQueue<(string? PropertyName, int ThreadId)>();
        var observedCommandThreads = new ConcurrentQueue<int>();
        var observedExportedCounts = new ConcurrentQueue<int>();
        var requestCloseThreads = new ConcurrentQueue<int>();
        int workerThreadId = 0;

        var fakeExporter = new DelegatingBatchExporter((path, options, providers, onProgress, ct) =>
        {
            workerThreadId = Environment.CurrentManagedThreadId;
            for (var i = 0; i < providers.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                _ = providers[i]();
                onProgress?.Invoke(i + 1, providers.Count);
                Thread.Sleep(10);
            }
        });

        var vm = await ui.InvokeAsync(() =>
        {
            var instance = new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), fakeExporter, dialogs);
            instance.PropertyChanged += (_, e) =>
            {
                observedPropertyThreads.Enqueue((e.PropertyName, Environment.CurrentManagedThreadId));
                if (e.PropertyName == nameof(BatchPowerPointExportViewModel.ExportedCount))
                {
                    observedExportedCounts.Enqueue(instance.ExportedCount);
                }
            };
            instance.ExportCommand.CanExecuteChanged += (_, _) =>
                observedCommandThreads.Enqueue(Environment.CurrentManagedThreadId);
            instance.RequestClose += (_, _) =>
                requestCloseThreads.Enqueue(Environment.CurrentManagedThreadId);
            return instance;
        });

        await ui.InvokeAsync(() => vm.ExportCommand.ExecuteAsync(null));

        Assert.NotEqual(0, workerThreadId);
        Assert.NotEqual(ui.ThreadId, workerThreadId);
        Assert.NotEmpty(observedPropertyThreads);
        Assert.All(observedPropertyThreads, entry => Assert.Equal(ui.ThreadId, entry.ThreadId));
        Assert.All(observedCommandThreads, threadId => Assert.Equal(ui.ThreadId, threadId));
        Assert.Equal([ui.ThreadId], requestCloseThreads);
        Assert.All(dialogs.CallThreads, threadId => Assert.Equal(ui.ThreadId, threadId));

        var counts = observedExportedCounts.ToArray();
        Assert.Contains(4, counts);
        for (var i = 1; i < counts.Length; i++)
        {
            Assert.True(counts[i] >= counts[i - 1], "ExportedCount must never move backwards.");
        }

        Assert.Equal(dest, vm.LastExportedPath);
        Assert.Equal("Export complete.", vm.StatusText);
        Assert.False(vm.IsExporting);
    }

    [Fact]
    public async Task ExportAsync_MidBatchCancellation_LeavesExistingFileIntactAndAllowsSubsequentExport()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var dest = dir.File("cancel_target.pptx");
        byte[] sentinel = [9, 8, 7, 6, 5];
        File.WriteAllBytes(dest, sentinel);

        var registry = MakeRegistry(4);
        var dialogs = new ThreadRecordingDialogs(ui.ThreadId) { SavePath = dest };
        using var secondProviderEntered = new ManualResetEventSlim(false);
        using var allowFinish = new ManualResetEventSlim(false);

        var exporter = new PowerPointGraphExporter();
        var gatedExporter = new DelegatingBatchExporter((path, options, providers, onProgress, ct) =>
        {
            var wrapped = providers.Select<Func<PowerPointSlideImage>, Func<PowerPointSlideImage>>((p, idx) => () =>
            {
                if (idx == 1)
                {
                    secondProviderEntered.Set();
                    allowFinish.Wait(TimeSpan.FromSeconds(5));
                }
                return p();
            }).ToList();

            exporter.SaveBatch(path, options, wrapped, onProgress, ct);
        });

        var vm = await ui.InvokeAsync(() =>
            new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), gatedExporter, dialogs));

        var exportTask = await ui.InvokeAsync(() => vm.ExportCommand.ExecuteAsync(null), waitTask: false);
        Assert.True(secondProviderEntered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        await ui.InvokeAsync(() =>
        {
            vm.CancelCommand.Execute(null);
            vm.CancelCommand.Execute(null); // Repeated cancel must be safe
        });

        allowFinish.Set();
        await exportTask;

        Assert.False(vm.IsExporting);
        Assert.Equal("Export canceled.", vm.StatusText);
        Assert.Null(vm.LastExportedPath);
        Assert.Equal(sentinel, File.ReadAllBytes(dest));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(dest)!));

        // Subsequent export on the same ViewModel must succeed normally.
        var nextDest = dir.File("after_cancel.pptx");
        dialogs.SavePath = nextDest;
        await ui.InvokeAsync(() => vm.ExportCommand.ExecuteAsync(null));

        Assert.Equal(nextDest, vm.LastExportedPath);
        Assert.Equal("Export complete.", vm.StatusText);
        Assert.True(File.Exists(nextDest));
    }

    [Fact]
    public async Task NotifyWindowClosing_DuringActiveExport_CancelsDetachesLateCallbacksAndDisposesCtsSafely()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var dest = dir.File("window_close.pptx");
        var registry = MakeRegistry(4);
        var dialogs = new ThreadRecordingDialogs(ui.ThreadId) { SavePath = dest };

        using var exportEntered = new ManualResetEventSlim(false);
        using var closeSignaled = new ManualResetEventSlim(false);
        var tokenWasCanceled = false;
        var requestCloseCount = 0;

        var fakeExporter = new DelegatingBatchExporter((path, options, providers, onProgress, ct) =>
        {
            exportEntered.Set();
            onProgress?.Invoke(1, providers.Count);
            Assert.True(closeSignaled.Wait(TimeSpan.FromSeconds(5)));
            tokenWasCanceled = ct.IsCancellationRequested;
            // Simulate a late progress callback emitted right as/after window closes.
            onProgress?.Invoke(3, providers.Count);
            ct.ThrowIfCancellationRequested();
        });

        var vm = await ui.InvokeAsync(() =>
        {
            var instance = new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), fakeExporter, dialogs);
            instance.RequestClose += (_, _) => Interlocked.Increment(ref requestCloseCount);
            return instance;
        });

        var exportTask = await ui.InvokeAsync(() => vm.ExportCommand.ExecuteAsync(null), waitTask: false);
        Assert.True(exportEntered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        await ui.InvokeAsync(() => vm.NotifyWindowClosing());
        closeSignaled.Set();

        await exportTask;
        // Flush any queued UI callbacks after export finishes.
        await ui.InvokeAsync(() => { });

        Assert.True(tokenWasCanceled);
        Assert.False(vm.IsExporting);
        Assert.False(vm.CanExport);
        Assert.True(vm.ExportedCount < 3, "Late progress callback after NotifyWindowClosing must be ignored.");
        Assert.Equal(0, requestCloseCount);
        Assert.Null(dialogs.OpenedPath);
        Assert.Empty(dialogs.Errors);
    }

    [Fact]
    public async Task NotifyWindowClosing_WhenExportCompletesRightBeforeClose_SkipsOpenFileAndRequestClose()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var dest = dir.File("close_after_save.pptx");
        var registry = MakeRegistry(2);
        var dialogs = new ThreadRecordingDialogs(ui.ThreadId) { SavePath = dest };

        using var exportEntered = new ManualResetEventSlim(false);
        using var releaseExporter = new ManualResetEventSlim(false);
        var requestCloseCount = 0;

        var fakeExporter = new DelegatingBatchExporter((path, options, providers, onProgress, ct) =>
        {
            exportEntered.Set();
            Assert.True(releaseExporter.Wait(TimeSpan.FromSeconds(5)));
            // Exporter finishes without throwing (simulating File.Move completed just before cancel observed).
            onProgress?.Invoke(providers.Count, providers.Count);
        });

        var vm = await ui.InvokeAsync(() =>
        {
            var instance = new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), fakeExporter, dialogs);
            instance.RequestClose += (_, _) => Interlocked.Increment(ref requestCloseCount);
            return instance;
        });

        var exportTask = await ui.InvokeAsync(() => vm.ExportCommand.ExecuteAsync(null), waitTask: false);
        Assert.True(exportEntered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        await ui.InvokeAsync(() => vm.NotifyWindowClosing());
        releaseExporter.Set();

        await exportTask;
        await ui.InvokeAsync(() => { });

        Assert.Equal(dest, vm.LastExportedPath);
        Assert.Null(dialogs.OpenedPath);
        Assert.Equal(0, requestCloseCount);
        Assert.False(vm.IsExporting);
    }

    [Fact]
    public async Task ExportAsync_IoFailureOnLockedDestination_ResetsStateShowsErrorAndCleansTempFiles()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var dest = dir.File("locked.pptx");
        byte[] sentinel = [42, 43, 44];
        File.WriteAllBytes(dest, sentinel);

        using var lockStream = new FileStream(dest, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var registry = MakeRegistry(2);
        var dialogs = new ThreadRecordingDialogs(ui.ThreadId) { SavePath = dest };
        var vm = await ui.InvokeAsync(() =>
            new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), new PowerPointGraphExporter(), dialogs));

        await ui.InvokeAsync(() => vm.ExportCommand.ExecuteAsync(null));

        Assert.False(vm.IsExporting);
        Assert.Equal("Export failed.", vm.StatusText);
        Assert.Null(vm.LastExportedPath);
        Assert.Single(dialogs.Errors);
        Assert.All(dialogs.CallThreads, t => Assert.Equal(ui.ThreadId, t));

        lockStream.Dispose();
        Assert.Equal(sentinel, File.ReadAllBytes(dest));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(dest)!));
    }

    [Fact]
    public async Task ExportAsync_MultiGraphSmokeTest_12GraphsProducesValidOpenXmlPptxWithoutUiThreadViolations()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var dest = dir.File("smoke_12_graphs.pptx");
        var registry = MakeRegistry(12);
        var dialogs = new ThreadRecordingDialogs(ui.ThreadId) { SavePath = dest };
        var propertyThreads = new ConcurrentQueue<int>();

        var vm = await ui.InvokeAsync(() =>
        {
            var instance = new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), new PowerPointGraphExporter(), dialogs)
            {
                OpenAfterExport = false,
                SlideTitle = "AR-07 Smoke"
            };
            instance.PropertyChanged += (_, _) => propertyThreads.Enqueue(Environment.CurrentManagedThreadId);
            return instance;
        });

        var sw = Stopwatch.StartNew();
        await ui.InvokeAsync(() => vm.ExportCommand.ExecuteAsync(null));
        sw.Stop();

        Assert.Equal(dest, vm.LastExportedPath);
        Assert.Equal("Export complete.", vm.StatusText);
        Assert.Equal(12, vm.ExportedCount);
        Assert.Equal(12, vm.TotalToExport);
        Assert.All(propertyThreads, t => Assert.Equal(ui.ThreadId, t));
        Assert.Empty(dialogs.Errors);

        using var doc = PresentationDocument.Open(dest, false);
        var errors = new OpenXmlValidator().Validate(doc, TestContext.Current.CancellationToken).ToList();
        Assert.Empty(errors);

        var slides = doc.PresentationPart!.Presentation!.SlideIdList!.Elements<P.SlideId>().ToList();
        Assert.Equal(3, slides.Count);
        var totalPictures = doc.PresentationPart.SlideParts.Sum(sp => sp.Slide!.Descendants<P.Picture>().Count());
        Assert.Equal(12, totalPictures);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task CancelCommand_WhenIdle_RaisesRequestClose_AndNotifyWindowClosingDisablesFurtherExports()
    {
        using var ui = new DedicatedUiThread();
        var registry = MakeRegistry(2);
        var dialogs = new ThreadRecordingDialogs(ui.ThreadId);
        var requestCloseCount = 0;

        var vm = await ui.InvokeAsync(() =>
        {
            var instance = new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), new PowerPointGraphExporter(), dialogs);
            instance.RequestClose += (_, _) => Interlocked.Increment(ref requestCloseCount);
            return instance;
        });

        await ui.InvokeAsync(() =>
        {
            Assert.True(vm.CanExport);
            vm.CancelCommand.Execute(null);
            Assert.Equal(1, requestCloseCount);

            vm.NotifyWindowClosing();
            Assert.False(vm.CanExport);
            Assert.False(vm.ExportCommand.CanExecute(null));
            Assert.False(vm.SelectAllCommand.CanExecute(null));
            Assert.False(vm.ClearSelectionCommand.CanExecute(null));

            // Subsequent cancel after window closing must not raise RequestClose again.
            vm.CancelCommand.Execute(null);
            Assert.Equal(1, requestCloseCount);
        });
    }

    [Fact]
    public async Task ExportAsync_WhileDestinationPickerIsActive_BlocksDuplicateInvocationAndRestoresAvailabilityOnCancel()
    {
        using var ui = new DedicatedUiThread();
        var registry = MakeRegistry(2);
        var pickerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pickerCompletion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saveBatchCalls = 0;

        var dialogs = new ThreadRecordingDialogs(ui.ThreadId)
        {
            PickOverride = _ =>
            {
                pickerStarted.TrySetResult();
                return pickerCompletion.Task;
            }
        };

        var fakeExporter = new DelegatingBatchExporter((_, _, _, _, _) => Interlocked.Increment(ref saveBatchCalls));
        var vm = await ui.InvokeAsync(() =>
            new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), fakeExporter, dialogs));

        var firstExportTask = await ui.InvokeAsync(() => vm.ExportCommand.ExecuteAsync(null), waitTask: false);
        await pickerStarted.Task;

        await ui.InvokeAsync(async () =>
        {
            Assert.False(vm.CanExport);
            Assert.False(vm.ExportCommand.CanExecute(null));
            Assert.False(vm.SelectAllCommand.CanExecute(null));
            Assert.False(vm.ClearSelectionCommand.CanExecute(null));

            // Duplicate invocation while picker is active must be ignored.
            await vm.ExportCommand.ExecuteAsync(null);
        });

        Assert.Equal(1, dialogs.PickCount);

        pickerCompletion.SetResult(null);
        await firstExportTask;

        await ui.InvokeAsync(() =>
        {
            Assert.Equal(0, saveBatchCalls);
            Assert.False(vm.IsExporting);
            Assert.True(vm.CanExport);
            Assert.True(vm.ExportCommand.CanExecute(null));
            Assert.True(vm.SelectAllCommand.CanExecute(null));
            Assert.True(vm.ClearSelectionCommand.CanExecute(null));
        });
    }

    [Fact]
    public async Task ExportAsync_WindowClosedWhileDestinationPickerIsActive_DoesNotStartBackgroundExportEvenIfPickerReturnsPath()
    {
        using var dir = new TemporaryDirectory();
        using var ui = new DedicatedUiThread();
        var dest = dir.File("never_created.pptx");
        var registry = MakeRegistry(2);
        var pickerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pickerCompletion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saveBatchCalls = 0;

        var dialogs = new ThreadRecordingDialogs(ui.ThreadId)
        {
            PickOverride = _ =>
            {
                pickerStarted.TrySetResult();
                return pickerCompletion.Task;
            }
        };

        var fakeExporter = new DelegatingBatchExporter((_, _, _, _, _) => Interlocked.Increment(ref saveBatchCalls));
        var vm = await ui.InvokeAsync(() =>
            new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), fakeExporter, dialogs));

        var exportTask = await ui.InvokeAsync(() => vm.ExportCommand.ExecuteAsync(null), waitTask: false);
        await pickerStarted.Task;

        await ui.InvokeAsync(() => vm.NotifyWindowClosing());
        pickerCompletion.SetResult(dest);
        await exportTask;

        Assert.Equal(0, saveBatchCalls);
        Assert.False(File.Exists(dest));
        Assert.False(vm.IsExporting);
        Assert.False(vm.CanExport);
        Assert.Empty(dialogs.Errors);
    }

    [Fact]
    public async Task ExportAsync_DestinationPickerThrows_RestoresCommandAvailabilityAndShowsError()
    {
        using var ui = new DedicatedUiThread();
        var registry = MakeRegistry(2);
        var saveBatchCalls = 0;

        var dialogs = new ThreadRecordingDialogs(ui.ThreadId)
        {
            PickOverride = _ => Task.FromException<string?>(new InvalidOperationException("Picker failed"))
        };

        var fakeExporter = new DelegatingBatchExporter((_, _, _, _, _) => Interlocked.Increment(ref saveBatchCalls));
        var vm = await ui.InvokeAsync(() =>
            new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), fakeExporter, dialogs));

        await ui.InvokeAsync(() => vm.ExportCommand.ExecuteAsync(null));

        Assert.Equal(0, saveBatchCalls);
        Assert.False(vm.IsExporting);
        Assert.True(vm.CanExport);
        Assert.Equal("Export failed.", vm.StatusText);
        Assert.Single(dialogs.Errors);
    }

    [Fact]
    public async Task ExportAsync_ClosedViewModel_CannotStartExport()
    {
        using var ui = new DedicatedUiThread();
        var registry = MakeRegistry(2);
        var saveBatchCalls = 0;
        var dialogs = new ThreadRecordingDialogs(ui.ThreadId) { SavePath = "ignored.pptx" };
        var fakeExporter = new DelegatingBatchExporter((_, _, _, _, _) => Interlocked.Increment(ref saveBatchCalls));

        var vm = await ui.InvokeAsync(() =>
            new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), fakeExporter, dialogs));

        await ui.InvokeAsync(async () =>
        {
            vm.NotifyWindowClosing();
            await vm.ExportCommand.ExecuteAsync(null);
        });

        Assert.Equal(0, dialogs.PickCount);
        Assert.Equal(0, saveBatchCalls);
        Assert.False(vm.IsExporting);
        Assert.False(vm.CanExport);
    }

    private sealed class DelegatingBatchExporter(
        Action<string, BatchPowerPointOptions, IReadOnlyList<Func<PowerPointSlideImage>>, Action<int, int>?, CancellationToken> impl)
        : IBatchPowerPointGraphExporter
    {
        public void SaveBatch(
            string filePath,
            BatchPowerPointOptions options,
            IReadOnlyList<Func<PowerPointSlideImage>> slideImageProviders,
            Action<int, int>? onProgress = null,
            CancellationToken cancellationToken = default) =>
            impl(filePath, options, slideImageProviders, onProgress, cancellationToken);
    }

    private sealed class ThreadRecordingDialogs(int expectedThreadId) : IBatchPowerPointExportDialogs
    {
        private int _pickCount;

        public string? SavePath { get; set; }
        public Func<string, Task<string?>>? PickOverride { get; set; }
        public int PickCount => Volatile.Read(ref _pickCount);
        public string? OpenedPath { get; private set; }
        public List<string> Errors { get; } = [];
        public ConcurrentQueue<int> CallThreads { get; } = new();

        public Task<string?> PickPowerPointAsync(string suggestedFileName)
        {
            Interlocked.Increment(ref _pickCount);
            CallThreads.Enqueue(Environment.CurrentManagedThreadId);
            return PickOverride is not null ? PickOverride(suggestedFileName) : Task.FromResult(SavePath);
        }

        public Task ShowErrorAsync(string message)
        {
            CallThreads.Enqueue(Environment.CurrentManagedThreadId);
            Assert.Equal(expectedThreadId, Environment.CurrentManagedThreadId);
            Errors.Add(message);
            return Task.CompletedTask;
        }

        public void OpenFile(string path)
        {
            CallThreads.Enqueue(Environment.CurrentManagedThreadId);
            Assert.Equal(expectedThreadId, Environment.CurrentManagedThreadId);
            OpenedPath = path;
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
                Name = "AR07-Test-UI"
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

        public Task<Task> InvokeAsync(Func<Task> asyncAction, bool waitTask)
        {
            var tcs = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(_ =>
            {
                try
                {
                    var task = asyncAction();
                    if (waitTask)
                    {
                        _ = task.ContinueWith(t =>
                        {
                            if (t.IsFaulted)
                            {
                                tcs.TrySetException(t.Exception!.InnerExceptions);
                            }
                            else
                            {
                                tcs.TrySetResult(t);
                            }
                        }, TaskScheduler.Default);
                    }
                    else
                    {
                        tcs.SetResult(task);
                    }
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
