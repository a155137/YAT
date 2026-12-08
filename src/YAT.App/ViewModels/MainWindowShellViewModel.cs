using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YAT.Application.FtImport.Verification;
using YAT.Application.Graphs;
using YAT.app.Analyses;
using YAT.app.Export;
using YAT.app.FtImport;
using YAT.app.Graphs;
using YAT.app.ImportProfiles;
using YAT.app.Lifecycle;
using YAT.app.Updates;

namespace YAT.app.ViewModels;

// The main window's view model: the File menu (project lifecycle) and window title, around the current project's
// MainWindowViewModel (Project), which is replaced whenever another project is shown (New, Open, Save As).
public sealed partial class MainWindowShellViewModel : ViewModelBase
{
    private const string ApplicationName = "YAT";

    private MainWindowViewModel? _observedProject;
    private string? _postOperationStatusText;
    private bool _isExcelExportBusy;

    internal Func<IWorksheetExcelExportDialogs>? CreateExcelExportDialogs { get; set; }
    internal Func<WorksheetExcelExportViewModel, Task>? ShowExcelExportDialogAsync { get; set; }

    public MainWindowShellViewModel(
        ProjectLifecycleController lifecycle,
        GraphSetupController graphs,
        DescriptiveStatisticsController statistics,
        CapabilityAnalysisController capability,
        UpdateCheckController? updates = null,
        OpenGraphsViewModel? openGraphs = null,
        ImportProfileManagerController? importProfiles = null,
        FtImportWizardController? ftImportWizard = null)
    {
        ArgumentNullException.ThrowIfNull(lifecycle);
        ArgumentNullException.ThrowIfNull(graphs);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(capability);
        Lifecycle = lifecycle;
        Graphs = graphs;
        Statistics = statistics;
        Capability = capability;
        Updates = updates;
        OpenGraphs = openGraphs ?? new OpenGraphsViewModel();
        ImportProfiles = importProfiles;
        FtImportWizard = ftImportWizard;
        Lifecycle.ProjectReplaced += OnProjectReplaced;
        Lifecycle.BusyStateChanged += OnLifecycleBusyStateChanged;
        ObserveProject();
    }

    public ProjectLifecycleController Lifecycle { get; }

    // Graph menu: set up a graph over the active worksheet of the current project.
    public GraphSetupController Graphs { get; }

    // Statistics menu: run an analysis over the active worksheet of the current project.
    public DescriptiveStatisticsController Statistics { get; }

    // Statistics menu: measure the active worksheet's variables against their specifications.
    public CapabilityAnalysisController Capability { get; }

    // Help menu: check for an update (Task #051.B); null when this composition has no update check.
    public UpdateCheckController? Updates { get; }

    // The Graphs list (Task #061): the graph windows open now, which the graph window presenter lists; empty when this
    // composition opens no graph windows.
    public OpenGraphsViewModel OpenGraphs { get; }

    // File > FT Import Profiles... (FT-02.1); null when this composition has no profile manager.
    public ImportProfileManagerController? ImportProfiles { get; }

    // File > Import FT Datalog... (FT-04); null when this composition has no FT import wizard.
    public FtImportWizardController? FtImportWizard { get; }

    public MainWindowViewModel? Project => Lifecycle.Project;

    // "YAT — <project name>"; never the file name, path or a modified marker.
    public string WindowTitle => Project?.CurrentProject is { } project ? $"{ApplicationName} — {project.Name}" : ApplicationName;

    public bool IsBusy => Lifecycle.IsBusy || _isExcelExportBusy;

    public bool HasOperationStatusText => IsBusy || !string.IsNullOrWhiteSpace(_postOperationStatusText);

    public string OperationStatusText =>
        Lifecycle.IsBusy
            ? Lifecycle.OperationStatusText
            : _isExcelExportBusy
                ? "Exporting to Excel..."
                : (_postOperationStatusText ?? string.Empty);

    private bool CanStartProjectLifecycle() => !Lifecycle.IsBusy && !_isExcelExportBusy && !(Project?.IsBusy ?? false);

    private bool CanUseActiveProject() => !Lifecycle.IsBusy && !_isExcelExportBusy && !(Project?.IsBusy ?? false);

    public Task<bool> StartAsync() => Lifecycle.StartAsync();

    // Whether the window may close (after the save prompt, if one was needed); the project is closed when it may.
    public Task<bool> RequestCloseAsync() => Lifecycle.CloseAsync();

    // Help > Check for Updates...: one update window at a time (asking again while one is open does nothing).
    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private Task CheckForUpdatesAsync() => Updates?.CheckForUpdatesAsync() ?? Task.CompletedTask;

    private bool CanCheckForUpdates() => Updates is not null;

    [RelayCommand(CanExecute = nameof(CanOpenImportProfileManager))]
    private Task OpenImportProfileManagerAsync() => ImportProfiles?.OpenAsync() ?? Task.CompletedTask;

    private bool CanOpenImportProfileManager() => ImportProfiles is not null;

    [RelayCommand(CanExecute = nameof(CanImportFtDatalog))]
    private async Task ImportFtDatalogAsync()
    {
        if (FtImportWizard is null)
        {
            return;
        }

        var result = await FtImportWizard.OpenAsync();
        if (result is { IsSuccess: true, Worksheet: not null }
            && result.VerificationResult is { Status: FtImportVerificationStatus.Passed } ver)
        {
            SetPostOperationStatus(
                $"Imported '{result.Worksheet.Name}' ({result.TotalRetainedRowCount:N0} rows) — Verification Passed ({ver.Metrics.Duration.TotalSeconds:F2}s, 0 discrepancies).");
        }
    }

    private bool CanImportFtDatalog() => !Lifecycle.IsBusy && !_isExcelExportBusy && !(Project?.IsBusy ?? false) && FtImportWizard is not null && Project?.CurrentProject is not null;

    [RelayCommand(CanExecute = nameof(CanExportToExcel))]
    private Task ExportToExcelAsync() =>
        OpenExcelExportAsync(targetWorksheet: Project?.SelectedWorksheet, lockScopeToTarget: false);

    private bool CanExportToExcel() =>
        !Lifecycle.IsBusy
        && !_isExcelExportBusy
        && !(Project?.IsBusy ?? false)
        && Project?.CurrentProject is not null
        && Project.Worksheets.Count > 0;

    [RelayCommand(CanExecute = nameof(CanExportWorksheetToExcel))]
    private Task ExportWorksheetToExcelAsync(ProjectExplorerItem? item)
    {
        if (item is not ProjectExplorerWorksheetItem wsItem)
        {
            return Task.CompletedTask;
        }

        var target = Project?.Worksheets.FirstOrDefault(w => w.Id == wsItem.WorksheetId);
        return target is null
            ? Task.CompletedTask
            : OpenExcelExportAsync(targetWorksheet: target, lockScopeToTarget: true);
    }

    private bool CanExportWorksheetToExcel(ProjectExplorerItem? item) =>
        !Lifecycle.IsBusy
        && !_isExcelExportBusy
        && !(Project?.IsBusy ?? false)
        && Project?.CurrentProject is not null
        && item is ProjectExplorerWorksheetItem wsItem
        && Project.Worksheets.Any(w => w.Id == wsItem.WorksheetId);

    private async Task OpenExcelExportAsync(Domain.Entities.Worksheet? targetWorksheet, bool lockScopeToTarget)
    {
        var session = Lifecycle.CurrentSession;
        var projectVm = Project;
        var project = projectVm?.CurrentProject;
        if (session is null || projectVm is null || project is null || projectVm.Worksheets.Count == 0)
        {
            return;
        }

        if (Lifecycle.IsBusy || _isExcelExportBusy || projectVm.IsBusy)
        {
            return;
        }

        if (CreateExcelExportDialogs?.Invoke() is not { } dialogs || ShowExcelExportDialogAsync is null)
        {
            return;
        }

        _isExcelExportBusy = true;
        _postOperationStatusText = null;
        projectVm.SetLifecycleBusy(true);
        NotifyShellCommandStates();
        WorksheetExcelExportViewModel? exportVm = null;

        try
        {
            exportVm = new WorksheetExcelExportViewModel(
                session,
                project.Id,
                project.Name,
                projectVm.Worksheets.ToArray(),
                targetWorksheet,
                lockScopeToTarget,
                () => Lifecycle.ProjectFilePath,
                () => ReferenceEquals(Lifecycle.CurrentSession, session) && Project?.CurrentProject?.Id == project.Id,
                dialogs);

            await ShowExcelExportDialogAsync(exportVm);
            if (exportVm.SuccessSummary is { } summary)
            {
                SetPostOperationStatus(summary);
            }
        }
        finally
        {
            if (exportVm?.ActiveExportTask is { } activeTask)
            {
                try
                {
                    await activeTask;
                }
                catch
                {
                    // Expected cancellation or handled export failure.
                }
            }

            _isExcelExportBusy = false;
            Project?.SetLifecycleBusy(Lifecycle.IsBusy);
            NotifyShellCommandStates();
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartProjectLifecycle))]
    private Task NewProjectAsync() => Lifecycle.NewProjectAsync();

    [RelayCommand(CanExecute = nameof(CanStartProjectLifecycle))]
    private Task OpenProjectAsync() => Lifecycle.OpenProjectAsync();

    [RelayCommand(CanExecute = nameof(CanStartProjectLifecycle))]
    private Task SaveAsync() => Lifecycle.SaveAsync();

    [RelayCommand(CanExecute = nameof(CanStartProjectLifecycle))]
    private Task SaveAsAsync() => Lifecycle.SaveAsAsync();

    [RelayCommand(CanExecute = nameof(CanUseActiveProject))]
    private Task ScatterPlotAsync() => ConfigureGraphAsync(GraphType.ScatterPlot);

    [RelayCommand(CanExecute = nameof(CanUseActiveProject))]
    private Task HistogramAsync() => ConfigureGraphAsync(GraphType.Histogram);

    [RelayCommand(CanExecute = nameof(CanUseActiveProject))]
    private Task BoxPlotAsync() => ConfigureGraphAsync(GraphType.BoxPlot);

    [RelayCommand(CanExecute = nameof(CanUseActiveProject))]
    private Task ProbabilityPlotAsync() => ConfigureGraphAsync(GraphType.ProbabilityPlot);

    [RelayCommand(CanExecute = nameof(CanUseActiveProject))]
    private Task EmpiricalCdfAsync() => ConfigureGraphAsync(GraphType.EmpiricalCdf);

    [RelayCommand(CanExecute = nameof(CanUseActiveProject))]
    private Task DescriptiveStatisticsAsync() =>
        Statistics.ConfigureAsync(Lifecycle.CurrentSession, Project?.SelectedWorksheet, CancellationToken.None);

    [RelayCommand(CanExecute = nameof(CanUseActiveProject))]
    private Task CapabilityAnalysisAsync() =>
        Capability.ConfigureAsync(Lifecycle.CurrentSession, Project?.SelectedWorksheet, CancellationToken.None);

    // Always the current project's session and its active worksheet, so a project switch is picked up automatically.
    private Task ConfigureGraphAsync(GraphType graphType) =>
        Graphs.ConfigureAsync(graphType, Lifecycle.CurrentSession, Project?.SelectedWorksheet, CancellationToken.None);

    private void OnLifecycleBusyStateChanged(object? sender, EventArgs e)
    {
        if (Lifecycle.IsBusy)
        {
            _postOperationStatusText = null;
        }

        Project?.SetLifecycleBusy(Lifecycle.IsBusy || _isExcelExportBusy);
        NotifyShellCommandStates();
    }

    private void NotifyShellCommandStates()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(HasOperationStatusText));
        OnPropertyChanged(nameof(OperationStatusText));
        NewProjectCommand.NotifyCanExecuteChanged();
        OpenProjectCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        ImportFtDatalogCommand.NotifyCanExecuteChanged();
        ExportToExcelCommand.NotifyCanExecuteChanged();
        ExportWorksheetToExcelCommand.NotifyCanExecuteChanged();
        ScatterPlotCommand.NotifyCanExecuteChanged();
        HistogramCommand.NotifyCanExecuteChanged();
        BoxPlotCommand.NotifyCanExecuteChanged();
        ProbabilityPlotCommand.NotifyCanExecuteChanged();
        EmpiricalCdfCommand.NotifyCanExecuteChanged();
        DescriptiveStatisticsCommand.NotifyCanExecuteChanged();
        CapabilityAnalysisCommand.NotifyCanExecuteChanged();
    }

    private void OnProjectReplaced(object? sender, EventArgs e)
    {
        _postOperationStatusText = null;
        ObserveProject();
        OnPropertyChanged(nameof(Project));
        OnPropertyChanged(nameof(WindowTitle));
        NotifyShellCommandStates();
    }

    private void SetPostOperationStatus(string statusText)
    {
        _postOperationStatusText = statusText;
        OnPropertyChanged(nameof(HasOperationStatusText));
        OnPropertyChanged(nameof(OperationStatusText));
    }

    private void ObserveProject()
    {
        if (_observedProject is not null)
        {
            _observedProject.PropertyChanged -= OnProjectPropertyChanged;
            _observedProject.Worksheets.CollectionChanged -= OnWorksheetsCollectionChanged;
            _observedProject.CountAssociatedGraphs = null;
            _observedProject.CloseAssociatedGraphs = null;
        }

        _observedProject = Project;
        if (_observedProject is not null)
        {
            _observedProject.SetLifecycleBusy(Lifecycle.IsBusy || _isExcelExportBusy);
            _observedProject.CountAssociatedGraphs = wsId => OpenGraphs.Items.Count(item => item.SourceWorksheetId == wsId);
            _observedProject.CloseAssociatedGraphs = wsId => OpenGraphs.CloseForWorksheet(wsId);
            _observedProject.PropertyChanged += OnProjectPropertyChanged;
            _observedProject.Worksheets.CollectionChanged += OnWorksheetsCollectionChanged;
        }
    }

    private void OnWorksheetsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        ExportToExcelCommand.NotifyCanExecuteChanged();
        ExportWorksheetToExcelCommand.NotifyCanExecuteChanged();
    }

    private void OnProjectPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.CurrentProject))
        {
            OnPropertyChanged(nameof(WindowTitle));
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.IsBusy))
        {
            NewProjectCommand.NotifyCanExecuteChanged();
            OpenProjectCommand.NotifyCanExecuteChanged();
            SaveCommand.NotifyCanExecuteChanged();
            SaveAsCommand.NotifyCanExecuteChanged();
            ImportFtDatalogCommand.NotifyCanExecuteChanged();
            ExportToExcelCommand.NotifyCanExecuteChanged();
            ExportWorksheetToExcelCommand.NotifyCanExecuteChanged();
            ScatterPlotCommand.NotifyCanExecuteChanged();
            HistogramCommand.NotifyCanExecuteChanged();
            BoxPlotCommand.NotifyCanExecuteChanged();
            ProbabilityPlotCommand.NotifyCanExecuteChanged();
            EmpiricalCdfCommand.NotifyCanExecuteChanged();
            DescriptiveStatisticsCommand.NotifyCanExecuteChanged();
            CapabilityAnalysisCommand.NotifyCanExecuteChanged();
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.SelectedWorksheet))
        {
            ExportToExcelCommand.NotifyCanExecuteChanged();
            ExportWorksheetToExcelCommand.NotifyCanExecuteChanged();
        }
    }
}
