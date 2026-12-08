using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YAT.Application.Exceptions;
using YAT.Application.Features.Worksheets.AddWorksheetColumn;
using YAT.app.Composition;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using CreateProjectRequest = YAT.Application.Features.Projects.CreateProject.CreateProjectCommand;
using CreateWorksheetRequest = YAT.Application.Features.Worksheets.CreateWorksheet.CreateWorksheetCommand;
using RenameProjectRequest = YAT.Application.Features.Projects.RenameProject.RenameProjectCommand;
using RenameWorksheetRequest = YAT.Application.Features.Worksheets.RenameWorksheet.RenameWorksheetCommand;

namespace YAT.app.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    private static readonly IReadOnlyList<WorksheetDataType> DataTypes = Enum.GetValues<WorksheetDataType>();

    private static readonly IReadOnlyList<SemanticTypeOption> SemanticTypes =
    [
        new(null, "None"),
        .. Enum.GetValues<ColumnSemanticType>().Select(type => new SemanticTypeOption(type, type.ToString())),
    ];

    public const string DefaultProjectName = ProjectWorkspace.DefaultProjectName;

    public const string DefaultWorksheetName = ProjectWorkspace.DefaultWorksheetName;

    private readonly MainWindowSession _session;

    // Column metadata added in this UI session, keyed by Worksheet Id. Never row data.
    // UI state only: columns are persisted through MainWindowSession, but selection does not re-read them yet.
    private readonly Dictionary<Guid, ObservableCollection<WorksheetColumn>> _columnsByWorksheet = [];
    private readonly HashSet<Guid> _loadedColumnWorksheetIds = [];

    // Identifies the latest grid load; results of superseded loads (e.g. after switching worksheets) are dropped.
    private int _gridLoadVersion;
    private CancellationTokenSource? _gridLoadCts;
    private string? _lastViewportErrorMessage;
    private bool _isDeletingWorksheet;

    internal Func<Guid, int>? CountAssociatedGraphs { get; set; }

    internal Func<Worksheet, int, Task<bool>>? ConfirmDeleteWorksheetAsync { get; set; }

    internal Func<Guid, bool>? CloseAssociatedGraphs { get; set; }

    public MainWindowViewModel(MainWindowSession session)
    {
        _session = session;
        ProjectExplorer = new ProjectExplorerViewModel(
            NewWorksheetCommand,
            worksheet => SelectedWorksheet = worksheet,
            RenameExplorerItemAsync);
    }

    internal MainWindowSession Session => _session;

    internal void ReportViewportError(string? message)
    {
        if (!string.IsNullOrEmpty(message))
        {
            _lastViewportErrorMessage = message;
            ErrorMessage = message;
        }
        else if (_lastViewportErrorMessage is not null)
        {
            if (string.Equals(ErrorMessage, _lastViewportErrorMessage, StringComparison.Ordinal))
            {
                ErrorMessage = null;
            }

            _lastViewportErrorMessage = null;
        }
    }

    // Left panel navigation tree: the current Project and its worksheets (metadata only).
    public ProjectExplorerViewModel ProjectExplorer { get; }

    // Shows the session's stored project: its worksheets in stored order with their column metadata, and selects the
    // worksheet preferredWorksheetId if the project has it, otherwise the first worksheet (its grid page then loads; see
    // GridLoadTask). Project lifecycle (ProjectLifecycleController) shows every created or opened project through this
    // method. Does nothing for a session without a stored project.
    public async Task LoadProjectAsync(Guid? preferredWorksheetId = null)
    {
        var metadata = await _session.LoadProjectAsync(CancellationToken.None);
        if (metadata is null)
        {
            return;
        }

        // Start from an empty workspace so the tree is rebuilt for the loaded project.
        CancelPendingGridLoad();
        SelectedWorksheet = null;
        CurrentProject = null;
        Worksheets.Clear();
        _columnsByWorksheet.Clear();
        _loadedColumnWorksheetIds.Clear();

        foreach (var worksheet in metadata.Worksheets)
        {
            Worksheets.Add(worksheet.Worksheet);
            _columnsByWorksheet[worksheet.Worksheet.Id] = new ObservableCollection<WorksheetColumn>(worksheet.Columns);
            _loadedColumnWorksheetIds.Add(worksheet.Worksheet.Id);
        }

        CurrentProject = metadata.Project;
        SelectedWorksheet = Worksheets.FirstOrDefault(worksheet => worksheet.Id == preferredWorksheetId) ?? Worksheets.FirstOrDefault();
    }

    // Publishes and activates a newly committed FT-imported worksheet without re-running the import.
    // If UI publication fails, recovers by refreshing project metadata from storage.
    internal async Task PublishImportedWorksheetAsync(Worksheet worksheet, IReadOnlyList<WorksheetColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(worksheet);
        ArgumentNullException.ThrowIfNull(columns);

        try
        {
            _columnsByWorksheet[worksheet.Id] = new ObservableCollection<WorksheetColumn>(columns);
            _loadedColumnWorksheetIds.Add(worksheet.Id);
            Worksheets.Add(worksheet);
            ProjectExplorer.AddWorksheet(worksheet);
            SelectedWorksheet = worksheet;
            ErrorMessage = null;
        }
        catch
        {
            await LoadProjectAsync(preferredWorksheetId: worksheet.Id);
        }
    }

    // Legacy startup for the in-memory test composition only (production startup uses LoadProjectAsync): an untitled
    // Project with Sheet1 selected, created through the same commands a user would run. Does nothing once a Project exists.
    public async Task CreateDefaultWorkspaceAsync()
    {
        if (CurrentProject is not null)
        {
            return;
        }

        ProjectName = DefaultProjectName;
        ProjectDescription = string.Empty;
        await CreateProjectCommand.ExecuteAsync(null);

        if (CurrentProject is null)
        {
            return;
        }

        WorksheetName = DefaultWorksheetName;
        await CreateWorksheetCommand.ExecuteAsync(null);
    }

    [ObservableProperty]
    public partial string ProjectName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProjectDescription { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentProject))]
    [NotifyCanExecuteChangedFor(nameof(CreateWorksheetCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewWorksheetCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteWorksheetCommand))]
    public partial Project? CurrentProject { get; private set; }

    public bool HasCurrentProject => CurrentProject is not null;

    [ObservableProperty]
    public partial string WorksheetName { get; set; } = string.Empty;

    // Worksheet metadata created in this session for the current Project only; never row data.
    public ObservableCollection<Worksheet> Worksheets { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedWorksheetSummary))]
    [NotifyCanExecuteChangedFor(nameof(AddColumnCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedColumnsCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopySelectedColumnsCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    public partial Worksheet? SelectedWorksheet { get; set; }

    // Column selection is UI state only. ActiveColumn is the Ctrl+V paste start and the Shift+Click anchor; when it is
    // null, paste appends after the last column. SelectedColumns (ordered by Index) is the Delete target set; it
    // contains ActiveColumn whenever ActiveColumn is set, and is empty when it is not.
    [ObservableProperty]
    public partial WorksheetColumn? ActiveColumn { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteSelectedColumnsMenuText))]
    [NotifyPropertyChangedFor(nameof(CopySelectedColumnsMenuText))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedColumnsCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopySelectedColumnsCommand))]
    public partial IReadOnlyList<WorksheetColumn> SelectedColumns { get; private set; } = [];

    // Header context menu texts: "Copy Column" / "Copy N Columns" and "Delete Column" / "Delete N Columns".
    public string CopySelectedColumnsMenuText =>
        SelectedColumns.Count <= 1 ? "Copy Column" : $"Copy {SelectedColumns.Count} Columns";

    public string DeleteSelectedColumnsMenuText =>
        SelectedColumns.Count <= 1 ? "Delete Column" : $"Delete {SelectedColumns.Count} Columns";

    [ObservableProperty]
    public partial bool IsPasteInProgress { get; private set; }

    // The selected Worksheet's column collection; its Count is the visible column count
    // (Worksheet.ColumnCount is intentionally not updated by AddWorksheetColumnHandler).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedWorksheetSummary))]
    public partial ObservableCollection<WorksheetColumn>? SelectedWorksheetColumns { get; private set; }

    // e.g. "3 rows · 1 column"; rows from the raw store's row count (TotalRowCount), columns from the visible column list.
    public string? SelectedWorksheetSummary => SelectedWorksheet is null
        ? null
        : $"{CountLabel(TotalRowCount, "row")} · {CountLabel(SelectedWorksheetColumns?.Count ?? 0, "column")}";

    // Grid state holds one bounded page only (at most MainWindowSession.GridPageSize rows of display text),
    // never the worksheet's whole dataset or typed raw columns.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGridColumns))]
    public partial IReadOnlyList<WorksheetGridColumn> GridColumns { get; private set; } = [];

    public bool HasGridColumns => GridColumns.Count > 0;

    // Logical row count of the selected worksheet, from the raw data store.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedWorksheetSummary))]
    [NotifyPropertyChangedFor(nameof(GridPageSummary))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    public partial long TotalRowCount { get; private set; }

    // Zero-based worksheet row of the first grid row.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GridPageSummary))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    public partial long GridRowOffset { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    public partial bool IsGridLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GridPageSummary))]
    public partial int GridPageRowCount { get; private set; }

    // e.g. "Rows 1–500 of 1,234".
    public string GridPageSummary => GridPageRowCount == 0
        ? "No rows"
        : $"Rows {GridRowOffset + 1:N0}–{GridRowOffset + GridPageRowCount:N0} of {TotalRowCount:N0}";

    // The most recently started grid page load; completes once its page (or error) has been applied.
    public Task GridLoadTask { get; private set; } = Task.CompletedTask;

    // Manual column-creation inputs and AddColumnCommand are not exposed in the Worksheet UI
    // (columns are expected to come from pasted data); retained for future ingestion/schema wiring and tests.
    [ObservableProperty]
    public partial string ColumnName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial WorksheetDataType SelectedColumnDataType { get; set; } = WorksheetDataType.Numeric;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSemanticTypeOption))]
    public partial ColumnSemanticType? SelectedColumnSemanticType { get; set; }

    [ObservableProperty]
    public partial string ColumnUnit { get; set; } = string.Empty;

    public IReadOnlyList<WorksheetDataType> DataTypeOptions => DataTypes;

    public IReadOnlyList<SemanticTypeOption> SemanticTypeOptions => SemanticTypes;

    public SemanticTypeOption SelectedSemanticTypeOption
    {
        get => SemanticTypes.First(option => option.Value == SelectedColumnSemanticType);
        set => SelectedColumnSemanticType = value?.Value;
    }

    [ObservableProperty]
    public partial bool IsProjectPanelVisible { get; internal set; } = true;

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    private bool _isLifecycleBusy;

    private bool IsOperationBusy => IsBusy || _isLifecycleBusy;

    internal void SetLifecycleBusy(bool isBusy)
    {
        if (_isLifecycleBusy == isBusy)
        {
            return;
        }

        _isLifecycleBusy = isBusy;
        CreateProjectCommand.NotifyCanExecuteChanged();
        CreateWorksheetCommand.NotifyCanExecuteChanged();
        NewWorksheetCommand.NotifyCanExecuteChanged();
        AddColumnCommand.NotifyCanExecuteChanged();
        PasteCommand.NotifyCanExecuteChanged();
        DeleteSelectedColumnsCommand.NotifyCanExecuteChanged();
        CopySelectedColumnsCommand.NotifyCanExecuteChanged();
        DeleteWorksheetCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateProjectCommand))]
    [NotifyCanExecuteChangedFor(nameof(CreateWorksheetCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewWorksheetCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddColumnCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedColumnsCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopySelectedColumnsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteWorksheetCommand))]
    public partial bool IsBusy { get; private set; }

    // A new instance of the same Project (a rename result) only refreshes its tree item; another Project rebuilds the tree.
    partial void OnCurrentProjectChanged(Project? oldValue, Project? newValue)
    {
        if (oldValue is not null && newValue is not null && oldValue.Id == newValue.Id)
        {
            ProjectExplorer.UpdateProject(newValue);
            return;
        }

        ProjectExplorer.ShowProject(newValue, Worksheets, SelectedWorksheet?.Id);
    }

    partial void OnSelectedWorksheetChanged(Worksheet? oldValue, Worksheet? newValue)
    {
        // A new instance of the same worksheet (a rename result) is still the same selection: the grid page, column
        // selection and error stay as they are.
        if (oldValue is not null && newValue is not null && oldValue.Id == newValue.Id)
        {
            return;
        }

        ProjectExplorer.SetActiveWorksheet(newValue?.Id);

        // An error raised for the previously selected Worksheet no longer applies.
        ErrorMessage = null;
        ClearColumnSelection();

        // Never show the previous worksheet's page while the new one loads.
        ClearGridMetadata();

        if (newValue is null)
        {
            SelectedWorksheetColumns = null;
            GridLoadTask = LoadGridPageAsync(0);
            return;
        }

        if (!_columnsByWorksheet.TryGetValue(newValue.Id, out var columns))
        {
            columns = [];
            _columnsByWorksheet[newValue.Id] = columns;
        }

        SelectedWorksheetColumns = columns;
        GridLoadTask = LoadGridPageAsync(0);
    }

    private void CancelPendingGridLoad()
    {
        var previous = _gridLoadCts;
        _gridLoadCts = null;
        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    // Loads the page starting at rowOffset for the selected worksheet (or clears the grid when none is selected).
    // Load failures surface through ErrorMessage; storage details stay out of the UI.
    private async Task LoadGridPageAsync(long rowOffset, string? postCommitRefreshErrorMessage = null)
    {
        var version = ++_gridLoadVersion;
        CancelPendingGridLoad();

        var worksheet = SelectedWorksheet;
        if (worksheet is null)
        {
            ClearGridMetadata();
            IsGridLoading = false;
            return;
        }

        var cts = new CancellationTokenSource();
        _gridLoadCts = cts;
        IsGridLoading = true;
        try
        {
            if (_loadedColumnWorksheetIds.Contains(worksheet.Id)
                && _columnsByWorksheet.TryGetValue(worksheet.Id, out var knownColumns))
            {
                var columnsSnapshot = knownColumns.ToArray();
                var totalRowCount = await _session.LoadWorksheetRowCountAsync(worksheet.Id, cts.Token);
                var pageRowCount = rowOffset >= totalRowCount
                    ? 0
                    : (int)Math.Min(MainWindowSession.GridPageSize, totalRowCount - rowOffset);
                if (version == _gridLoadVersion && ReferenceEquals(SelectedWorksheet, worksheet) && !cts.IsCancellationRequested)
                {
                    ApplyGridMetadata(columnsSnapshot, totalRowCount, rowOffset, pageRowCount);
                }
            }
            else
            {
                var metadata = await _session.LoadWorksheetPageMetadataAsync(worksheet.Id, rowOffset, cts.Token);
                if (version == _gridLoadVersion && ReferenceEquals(SelectedWorksheet, worksheet) && !cts.IsCancellationRequested)
                {
                    _loadedColumnWorksheetIds.Add(worksheet.Id);
                    ApplyGridMetadata(metadata);
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested || version != _gridLoadVersion)
        {
            // Superseded by a newer worksheet selection, page navigation, or project switch.
        }
        catch (Exception ex) when (ex is ValidationException or EntityNotFoundException)
        {
            if (version == _gridLoadVersion)
            {
                if (postCommitRefreshErrorMessage is not null)
                {
                    ClearGridMetadata();
                    ErrorMessage = postCommitRefreshErrorMessage;
                }
                else
                {
                    ErrorMessage = ex.Message;
                }
            }
        }
        catch (RawDataStorageException)
        {
            if (version == _gridLoadVersion)
            {
                if (postCommitRefreshErrorMessage is not null)
                {
                    ClearGridMetadata();
                    ErrorMessage = postCommitRefreshErrorMessage;
                }
                else
                {
                    ErrorMessage = "The worksheet data could not be loaded.";
                }
            }
        }
        catch (ProjectStorageException ex)
        {
            if (version == _gridLoadVersion)
            {
                if (postCommitRefreshErrorMessage is not null)
                {
                    ClearGridMetadata();
                    ErrorMessage = postCommitRefreshErrorMessage;
                }
                else
                {
                    ErrorMessage = ProjectStorageMessages.For(ex);
                }
            }
        }
        catch (ProjectSessionClosedException)
        {
            // The project was closed and this view model is no longer shown.
        }
        finally
        {
            if (ReferenceEquals(_gridLoadCts, cts))
            {
                _gridLoadCts = null;
            }

            cts.Dispose();
            if (version == _gridLoadVersion)
            {
                IsGridLoading = false;
            }
        }
    }

    private void ClearGridMetadata()
    {
        GridColumns = [];
        GridPageRowCount = 0;
        TotalRowCount = 0;
        GridRowOffset = 0;
    }

    private void ApplyGridMetadata(YAT.Application.Queries.WorksheetPageMetadata metadata) =>
        ApplyGridMetadata(metadata.Columns, metadata.TotalRowCount, metadata.RowOffset, metadata.RowCount);

    private void ApplyGridMetadata(IReadOnlyList<WorksheetColumn> columns, long totalRowCount, long rowOffset, int pageRowCount)
    {
        GridColumns = columns
            .Select(column => new WorksheetGridColumn(column.Id, column.Index, column.Name, column.DataType))
            .ToArray();
        GridPageRowCount = pageRowCount;
        TotalRowCount = totalRowCount;
        GridRowOffset = rowOffset;
    }

    private Task ReloadGridFromFirstPageAsync(string? postCommitRefreshErrorMessage = null)
    {
        GridLoadTask = LoadGridPageAsync(0, postCommitRefreshErrorMessage);
        return GridLoadTask;
    }

    [RelayCommand(CanExecute = nameof(CanGoToPreviousPage))]
    private Task PreviousPageAsync() =>
        NavigateToPageAsync(Math.Max(0, GridRowOffset - MainWindowSession.GridPageSize));

    private bool CanGoToPreviousPage() => !IsGridLoading && SelectedWorksheet is not null && GridRowOffset > 0;

    [RelayCommand(CanExecute = nameof(CanGoToNextPage))]
    private Task NextPageAsync() =>
        NavigateToPageAsync(GridRowOffset + MainWindowSession.GridPageSize);

    private Task NavigateToPageAsync(long rowOffset)
    {
        if (SelectedWorksheet is { } worksheet
            && _loadedColumnWorksheetIds.Contains(worksheet.Id)
            && GridColumns.Count > 0)
        {
            _gridLoadVersion++;
            CancelPendingGridLoad();
            GridRowOffset = rowOffset;
            GridPageRowCount = rowOffset >= TotalRowCount
                ? 0
                : (int)Math.Min(MainWindowSession.GridPageSize, TotalRowCount - rowOffset);
            IsGridLoading = false;
            GridLoadTask = Task.CompletedTask;
            return Task.CompletedTask;
        }

        GridLoadTask = LoadGridPageAsync(rowOffset);
        return GridLoadTask;
    }

    private bool CanGoToNextPage() =>
        !IsGridLoading && SelectedWorksheet is not null && GridRowOffset + MainWindowSession.GridPageSize < TotalRowCount;

    // Header click: that column alone becomes selected and active.
    public void SelectColumn(Guid columnId)
    {
        if (FindColumn(columnId) is { } column)
        {
            SetColumnSelection([column], column);
        }
    }

    // Ctrl+Click: adds the column (it becomes active) or removes it. Removing the active column makes the nearest
    // remaining selected column to its right active, otherwise the nearest one to its left, or none.
    public void ToggleColumnSelection(Guid columnId)
    {
        if (FindColumn(columnId) is not { } column)
        {
            return;
        }

        if (!SelectedColumns.Any(selected => selected.Id == columnId))
        {
            SetColumnSelection([.. SelectedColumns, column], column);
            return;
        }

        var remaining = SelectedColumns.Where(selected => selected.Id != columnId).ToArray();
        var active = ActiveColumn is not null && ActiveColumn.Id != columnId
            ? ActiveColumn
            : remaining.FirstOrDefault(selected => selected.Index > column.Index) ?? remaining.LastOrDefault();
        SetColumnSelection(remaining, active);
    }

    // Shift+Click: selects every column whose Index lies between the active column and this one; the active column
    // stays the anchor. Without an active column it acts like a plain click.
    public void ExtendColumnSelection(Guid columnId)
    {
        if (ActiveColumn is { } anchor)
        {
            SelectColumnRange(anchor.Id, columnId);
        }
        else
        {
            SelectColumn(columnId);
        }
    }

    // Header drag (and Shift+Click): selects every column whose Index lies between the anchor and the current column,
    // in either direction; the anchor becomes the active column.
    public void SelectColumnRange(Guid anchorColumnId, Guid currentColumnId)
    {
        if (FindColumn(anchorColumnId) is not { } anchor || FindColumn(currentColumnId) is not { } current)
        {
            return;
        }

        var (first, last) = (Math.Min(anchor.Index, current.Index), Math.Max(anchor.Index, current.Index));
        SetColumnSelection(SelectedWorksheetColumns!.Where(candidate => candidate.Index >= first && candidate.Index <= last), anchor);
    }

    // Right-click on a header: an unselected column becomes the only (active) selection; a selected column keeps the
    // whole selection, so the context menu acts on it.
    public void SelectColumnForContextMenu(Guid columnId)
    {
        if (!SelectedColumns.Any(selected => selected.Id == columnId))
        {
            SelectColumn(columnId);
        }
    }

    public void ClearColumnSelection() => SetColumnSelection([], null);

    private WorksheetColumn? FindColumn(Guid columnId) =>
        SelectedWorksheetColumns?.FirstOrDefault(candidate => candidate.Id == columnId);

    private void SetColumnSelection(IEnumerable<WorksheetColumn> selected, WorksheetColumn? active)
    {
        var ordered = selected.DistinctBy(column => column.Id).OrderBy(column => column.Index).ToArray();
        ActiveColumn = active;
        SelectedColumns = Array.AsReadOnly(ordered);
    }

    // After the column collection is reloaded (new instances with the same Ids), keeps the selection that still exists.
    private void RestoreColumnSelection(Guid? activeColumnId, IReadOnlyCollection<Guid> selectedColumnIds)
    {
        var selected = selectedColumnIds.Select(FindColumn).OfType<WorksheetColumn>().ToArray();
        var active = activeColumnId is { } id ? selected.FirstOrDefault(column => column.Id == id) : null;
        SetColumnSelection(active is null ? [] : selected, active);
    }

    partial void OnSelectedWorksheetColumnsChanged(
        ObservableCollection<WorksheetColumn>? oldValue,
        ObservableCollection<WorksheetColumn>? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.CollectionChanged -= OnSelectedWorksheetColumnsCollectionChanged;
        }

        if (newValue is not null)
        {
            newValue.CollectionChanged += OnSelectedWorksheetColumnsCollectionChanged;
        }
    }

    private void OnSelectedWorksheetColumnsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => OnPropertyChanged(nameof(SelectedWorksheetSummary));

    private static string CountLabel(long count, string singular)
        => count == 1 ? $"{count} {singular}" : $"{count} {singular}s";

    [RelayCommand(CanExecute = nameof(CanCreateProject))]
    private async Task CreateProjectAsync(CancellationToken cancellationToken)
    {
        if (IsOperationBusy)
        {
            return;
        }

        ErrorMessage = null;
        IsBusy = true;
        try
        {
            var description = string.IsNullOrWhiteSpace(ProjectDescription) ? null : ProjectDescription;
            var project = await _session.CreateProjectAsync(
                new CreateProjectRequest(ProjectName, description), cancellationToken);

            // One active Project at a time: switching clears the session Worksheet list and column state.
            CancelPendingGridLoad();
            Worksheets.Clear();
            SelectedWorksheet = null;
            _columnsByWorksheet.Clear();
            _loadedColumnWorksheetIds.Clear();
            CurrentProject = project;
            ProjectName = string.Empty;
            ProjectDescription = string.Empty;
        }
        catch (ValidationException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (ProjectStorageException ex)
        {
            ErrorMessage = ProjectStorageMessages.For(ex);
        }
        catch (ProjectSessionClosedException)
        {
            // The project was closed (New, Open, Save As or exit) and this view model is no longer shown.
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanCreateProject() => !IsOperationBusy;

    [RelayCommand(CanExecute = nameof(CanCreateWorksheet))]
    private async Task CreateWorksheetAsync(CancellationToken cancellationToken)
    {
        if (await CreateAndSelectWorksheetAsync(WorksheetName, cancellationToken))
        {
            WorksheetName = string.Empty;
        }
    }

    private bool CanCreateWorksheet() => !IsOperationBusy && CurrentProject is not null;

    // Project Explorer "New Worksheet": creates and selects the next default-named worksheet ("Sheet2", "Sheet3", ...).
    [RelayCommand(CanExecute = nameof(CanCreateWorksheet))]
    private Task NewWorksheetAsync(CancellationToken cancellationToken) =>
        CreateAndSelectWorksheetAsync(NextDefaultWorksheetName(), cancellationToken);

    // One past the highest "SheetN" number among the project's worksheets, so names never repeat; "Sheet1" when none exist.
    private string NextDefaultWorksheetName()
    {
        const string prefix = "Sheet";
        var highest = 0;
        foreach (var worksheet in Worksheets)
        {
            if (worksheet.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(worksheet.Name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                && number > highest
                && number < int.MaxValue)
            {
                highest = number;
            }
        }

        return $"{prefix}{highest + 1}";
    }

    // Returns whether the worksheet was created; failures surface through ErrorMessage.
    private async Task<bool> CreateAndSelectWorksheetAsync(string name, CancellationToken cancellationToken)
    {
        if (IsOperationBusy)
        {
            return false;
        }

        ErrorMessage = null;
        if (CurrentProject is null)
        {
            ErrorMessage = "Create a Project before adding Worksheets.";
            return false;
        }

        IsBusy = true;
        try
        {
            var worksheet = await _session.CreateWorksheetAsync(
                new CreateWorksheetRequest(CurrentProject.Id, name), cancellationToken);

            _columnsByWorksheet[worksheet.Id] = [];
            _loadedColumnWorksheetIds.Add(worksheet.Id);
            Worksheets.Add(worksheet);
            ProjectExplorer.AddWorksheet(worksheet);
            SelectedWorksheet = worksheet;
            return true;
        }
        catch (Exception ex) when (ex is ValidationException or EntityNotFoundException)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        catch (ProjectStorageException ex)
        {
            ErrorMessage = ProjectStorageMessages.For(ex);
            return false;
        }
        catch (ProjectSessionClosedException)
        {
            // The project was closed (New, Open, Save As or exit) and this view model is no longer shown.
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // Project Explorer inline rename: the session validates and stores the name; the UI then shows the returned entity
    // everywhere it appears (tree, breadcrumb, worksheet title). Returns false when the rename was rejected (the reason
    // is in ErrorMessage) or another operation is running.
    private async Task<bool> RenameExplorerItemAsync(ProjectExplorerItem item, string name)
    {
        if (IsOperationBusy)
        {
            return false;
        }

        ErrorMessage = null;
        IsBusy = true;
        try
        {
            switch (item)
            {
                case ProjectExplorerProjectItem projectItem:
                    var project = await _session.RenameProjectAsync(
                        new RenameProjectRequest(projectItem.Project.Id, name), CancellationToken.None);
                    if (CurrentProject?.Id == project.Id)
                    {
                        // Same Id: refreshes the tree item, breadcrumb and title without rebuilding the tree.
                        CurrentProject = project;
                    }

                    return true;

                case ProjectExplorerWorksheetItem worksheetItem:
                    var worksheet = await _session.RenameWorksheetAsync(
                        new RenameWorksheetRequest(worksheetItem.WorksheetId, name), CancellationToken.None);
                    ShowRenamedWorksheet(worksheet);
                    return true;

                default:
                    return false;
            }
        }
        catch (Exception ex) when (ex is ValidationException or EntityNotFoundException)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        catch (ProjectStorageException ex)
        {
            ErrorMessage = ProjectStorageMessages.For(ex);
            return false;
        }
        catch (ProjectSessionClosedException)
        {
            // The project was closed (New, Open, Save As or exit) and this view model is no longer shown.
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ShowRenamedWorksheet(Worksheet worksheet)
    {
        for (var index = 0; index < Worksheets.Count; index++)
        {
            if (Worksheets[index].Id == worksheet.Id)
            {
                Worksheets[index] = worksheet;
            }
        }

        ProjectExplorer.UpdateWorksheet(worksheet);
        if (SelectedWorksheet?.Id == worksheet.Id)
        {
            SelectedWorksheet = worksheet;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAddColumn))]
    private async Task AddColumnAsync(CancellationToken cancellationToken)
    {
        if (IsOperationBusy)
        {
            return;
        }

        ErrorMessage = null;
        if (SelectedWorksheet is null || SelectedWorksheetColumns is null)
        {
            ErrorMessage = "Select a Worksheet before adding columns.";
            return;
        }

        // Capture the target so a selection change during the await cannot misroute the result.
        var worksheet = SelectedWorksheet;
        var columns = SelectedWorksheetColumns;

        IsBusy = true;
        try
        {
            // Temporary policy: indices are assigned sequentially from the visible column list.
            var unit = string.IsNullOrWhiteSpace(ColumnUnit) ? null : ColumnUnit;
            var column = await _session.AddWorksheetColumnAsync(
                new AddWorksheetColumnCommand(
                    worksheet.Id, columns.Count, ColumnName, SelectedColumnDataType, SelectedColumnSemanticType, unit),
                cancellationToken);

            columns.Add(column);
            ColumnName = string.Empty;
            ColumnUnit = string.Empty;
            SelectedColumnSemanticType = null;

            // Not awaited: the column add itself is complete; the grid page follows (observable through GridLoadTask).
            if (ReferenceEquals(SelectedWorksheet, worksheet))
            {
                GridLoadTask = LoadGridPageAsync(0);
            }
        }
        catch (Exception ex) when (ex is ValidationException or EntityNotFoundException)
        {
            ErrorMessage = ex.Message;
        }
        catch (ProjectStorageException ex)
        {
            ErrorMessage = ProjectStorageMessages.For(ex);
        }
        catch (ProjectSessionClosedException)
        {
            // The project was closed (New, Open, Save As or exit) and this view model is no longer shown.
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanAddColumn() => !IsOperationBusy && SelectedWorksheet is not null;

    [RelayCommand(CanExecute = nameof(CanPaste))]
    private async Task PasteAsync(CancellationToken cancellationToken)
    {
        // One paste at a time, and never alongside another operation: a repeated Ctrl+V is ignored, not queued.
        if (IsOperationBusy || SelectedWorksheet is null || SelectedWorksheetColumns is null)
        {
            return;
        }

        // Capture the target so a selection change during the await cannot misroute the result.
        var worksheet = SelectedWorksheet;
        var columns = SelectedWorksheetColumns;
        var activeColumn = ActiveColumn;
        var selectedColumnIds = SelectedColumns.Select(column => column.Id).ToArray();

        IsBusy = true;
        IsPasteInProgress = true;
        var persisted = false;
        try
        {
            // Paste starts at the active column; the rest of the selection does not affect the pasted range.
            var result = await _session.PasteFromClipboardAsync(worksheet.Id, activeColumn?.Index, cancellationToken);
            if (!result.IsPasted)
            {
                return;
            }

            persisted = true;

            // Refresh from the metadata the session reloaded from the repository, never from pasted cells.
            columns.Clear();
            foreach (var column in result.WorksheetColumns)
            {
                columns.Add(column);
            }

            _loadedColumnWorksheetIds.Add(worksheet.Id);

            ErrorMessage = null;

            // The collection now holds new instances; restore the selection by Id, since pasting keeps column Ids.
            if (ReferenceEquals(SelectedWorksheetColumns, columns))
            {
                RestoreColumnSelection(activeColumn?.Id, selectedColumnIds);

                // Show the pasted values: grid columns, row count and the first page, all re-read from storage.
                await ReloadGridFromFirstPageAsync("The data was pasted, but the worksheet view could not be refreshed.");
            }
        }
        catch (OperationCanceledException) when (!persisted)
        {
            // Cancellation before commit is not an error; the UI state stays as it was.
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(SelectedWorksheetColumns, columns))
            {
                ClearGridMetadata();
            }

            ErrorMessage = "The data was pasted, but refreshing the worksheet view was canceled.";
        }
        catch (Exception ex) when (ex is ValidationException or EntityNotFoundException)
        {
            ErrorMessage = ex.Message;
        }
        catch (ProjectStorageException ex)
        {
            if (persisted)
            {
                if (ReferenceEquals(SelectedWorksheetColumns, columns))
                {
                    ClearGridMetadata();
                }

                ErrorMessage = "The data was pasted, but the worksheet view could not be refreshed.";
            }
            else
            {
                ErrorMessage = ProjectStorageMessages.For(ex);
            }
        }
        catch (ProjectSessionClosedException)
        {
            // The project was closed (New, Open, Save As or exit) and this view model is no longer shown.
        }
        catch (RawDataStorageException)
        {
            if (persisted)
            {
                if (ReferenceEquals(SelectedWorksheetColumns, columns))
                {
                    ClearGridMetadata();
                }

                ErrorMessage = "The data was pasted, but the worksheet view could not be refreshed.";
            }
            else
            {
                // Storage details stay out of the UI.
                ErrorMessage = "The pasted data could not be stored.";
            }
        }
        finally
        {
            IsPasteInProgress = false;
            IsBusy = false;
        }
    }

    private bool CanPaste() => !IsOperationBusy && SelectedWorksheet is not null;

    // Deletes all selected columns together as one batch (values and metadata); the remaining columns close the gaps.
    // Used by both the Delete key and the header context menu. With no selection this is a no-op.
    [RelayCommand(CanExecute = nameof(CanDeleteSelectedColumns))]
    private async Task DeleteSelectedColumnsAsync(CancellationToken cancellationToken)
    {
        if (IsOperationBusy || SelectedWorksheet is null || SelectedWorksheetColumns is null || SelectedColumns.Count == 0)
        {
            return;
        }

        // Capture the targets so a selection change during the await cannot misroute the result.
        var worksheet = SelectedWorksheet;
        var columns = SelectedWorksheetColumns;
        var deletedColumnIds = SelectedColumns.Select(column => column.Id).ToArray();

        IsBusy = true;
        var persisted = false;
        try
        {
            var remaining = await _session.DeleteColumnsAsync(worksheet.Id, deletedColumnIds, cancellationToken);
            persisted = true;

            columns.Clear();
            foreach (var column in remaining)
            {
                columns.Add(column);
            }

            _loadedColumnWorksheetIds.Add(worksheet.Id);

            ErrorMessage = null;

            if (ReferenceEquals(SelectedWorksheetColumns, columns))
            {
                ClearColumnSelection();

                // Show the result once: grid columns, row count and the first page, all re-read from storage.
                await ReloadGridFromFirstPageAsync(
                    deletedColumnIds.Length == 1
                        ? "The column was deleted, but the worksheet view could not be refreshed."
                        : "The columns were deleted, but the worksheet view could not be refreshed.");
            }
        }
        catch (OperationCanceledException) when (!persisted)
        {
            // Cancellation before commit is not an error; the UI state stays as it was.
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(SelectedWorksheetColumns, columns))
            {
                ClearGridMetadata();
            }

            ErrorMessage = deletedColumnIds.Length == 1
                ? "The column was deleted, but refreshing the worksheet view was canceled."
                : "The columns were deleted, but refreshing the worksheet view was canceled.";
        }
        catch (Exception ex) when (ex is ValidationException or EntityNotFoundException)
        {
            ErrorMessage = ex.Message;
        }
        catch (ProjectStorageException ex)
        {
            if (persisted && ReferenceEquals(SelectedWorksheetColumns, columns))
            {
                ClearGridMetadata();
            }

            ErrorMessage = persisted
                ? (deletedColumnIds.Length == 1
                    ? "The column was deleted, but the worksheet view could not be refreshed."
                    : "The columns were deleted, but the worksheet view could not be refreshed.")
                : ProjectStorageMessages.For(ex);
        }
        catch (ProjectSessionClosedException)
        {
            // The project was closed (New, Open, Save As or exit) and this view model is no longer shown.
        }
        catch (RawDataStorageException)
        {
            if (persisted && ReferenceEquals(SelectedWorksheetColumns, columns))
            {
                ClearGridMetadata();
            }

            // Storage details stay out of the UI.
            ErrorMessage = persisted
                ? (deletedColumnIds.Length == 1
                    ? "The column was deleted, but the worksheet view could not be refreshed."
                    : "The columns were deleted, but the worksheet view could not be refreshed.")
                : (deletedColumnIds.Length == 1 ? "The column could not be deleted." : "The columns could not be deleted.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanDeleteSelectedColumns() => !IsOperationBusy && SelectedWorksheet is not null && SelectedColumns.Count > 0;

    // Copies the selected columns (header + all values, in worksheet Index order) to the clipboard as tab-separated
    // text for spreadsheets. Used by both Ctrl+C and the header context menu. With no selection this is a no-op.
    // The values never pass through this ViewModel: the session builds the text and writes the clipboard.
    [RelayCommand(CanExecute = nameof(CanCopySelectedColumns))]
    private async Task CopySelectedColumnsAsync(CancellationToken cancellationToken)
    {
        if (IsOperationBusy || SelectedWorksheet is null || SelectedColumns.Count == 0)
        {
            return;
        }

        var worksheet = SelectedWorksheet;
        var copiedColumnIds = SelectedColumns.Select(column => column.Id).ToArray();

        IsBusy = true;
        try
        {
            await _session.CopyColumnsToClipboardAsync(worksheet.Id, copiedColumnIds, cancellationToken);
            ErrorMessage = null;
        }
        catch (OperationCanceledException)
        {
            // Cancellation is not an error; the clipboard is left unchanged.
        }
        catch (Exception ex) when (ex is ValidationException or EntityNotFoundException)
        {
            ErrorMessage = ex.Message;
        }
        catch (ProjectStorageException ex)
        {
            ErrorMessage = ProjectStorageMessages.For(ex);
        }
        catch (ProjectSessionClosedException)
        {
            // The project was closed (New, Open, Save As or exit) and this view model is no longer shown.
        }
        catch (RawDataStorageException)
        {
            // Storage details stay out of the UI.
            ErrorMessage = copiedColumnIds.Length == 1 ? "The column could not be copied." : "The columns could not be copied.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanCopySelectedColumns() => !IsOperationBusy && SelectedWorksheet is not null && SelectedColumns.Count > 0;

    [RelayCommand]
    private void ToggleProjectPanel() => IsProjectPanelVisible = !IsProjectPanelVisible;

    private bool CanDeleteWorksheet(ProjectExplorerWorksheetItem? item) =>
        !IsOperationBusy && !_isDeletingWorksheet && CurrentProject is not null && item is not null;

    // Deletes one worksheet (active, inactive, or final) by stable WorksheetId after mandatory confirmation.
    // All UI/cache/selection/graph cleanup runs strictly after database commit succeeds.
    [RelayCommand(CanExecute = nameof(CanDeleteWorksheet))]
    private async Task DeleteWorksheetAsync(ProjectExplorerWorksheetItem? item, CancellationToken cancellationToken = default)
    {
        if (IsOperationBusy || _isDeletingWorksheet || CurrentProject is null || item is null)
        {
            return;
        }

        var targetId = item.WorksheetId;
        var projectId = CurrentProject.Id;
        var target = Worksheets.FirstOrDefault(w => w.Id == targetId);
        if (target is null)
        {
            return;
        }

        _isDeletingWorksheet = true;
        DeleteWorksheetCommand.NotifyCanExecuteChanged();
        var persisted = false;
        try
        {
            var graphCount = CountAssociatedGraphs?.Invoke(targetId) ?? 0;
            if (ConfirmDeleteWorksheetAsync is not null)
            {
                var confirmed = await ConfirmDeleteWorksheetAsync(target, graphCount);
                if (!confirmed)
                {
                    return;
                }
            }

            // Revalidate active project and target worksheet after confirmation dialog returns.
            if (IsOperationBusy || CurrentProject is null || CurrentProject.Id != projectId)
            {
                return;
            }

            target = Worksheets.FirstOrDefault(w => w.Id == targetId);
            if (target is null)
            {
                return;
            }

            var targetName = target.Name;
            IsBusy = true;
            await _session.DeleteWorksheetAsync(projectId, targetId, cancellationToken);
            persisted = true;

            try
            {
                _columnsByWorksheet.Remove(targetId);
                _loadedColumnWorksheetIds.Remove(targetId);

                var oldIndex = Worksheets.IndexOf(target);
                var isActive = SelectedWorksheet?.Id == targetId;

                if (oldIndex >= 0)
                {
                    Worksheets.RemoveAt(oldIndex);
                }

                ProjectExplorer.RemoveWorksheet(targetId);

                var graphsClean = CloseAssociatedGraphs?.Invoke(targetId) ?? true;

                if (isActive)
                {
                    _gridLoadVersion++;
                    CancelPendingGridLoad();
                    var nextWorksheet = Worksheets.Count == 0
                        ? null
                        : oldIndex >= 0 && oldIndex < Worksheets.Count
                            ? Worksheets[oldIndex]
                            : Worksheets[^1];
                    SelectedWorksheet = nextWorksheet;
                }

                ErrorMessage = graphsClean
                    ? null
                    : $"Worksheet '{targetName}' was deleted, but one or more associated graph windows could not be closed cleanly.";
            }
            catch (Exception)
            {
                // Database commit already succeeded; never claim database deletion failed.
                ErrorMessage = $"Worksheet '{targetName}' was deleted, but the workspace view could not be fully refreshed.";
            }
        }
        catch (OperationCanceledException) when (!persisted)
        {
            // Cancellation before commit leaves worksheet and graphs unchanged.
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = $"Worksheet '{item.Name}' was deleted, but refreshing the workspace view was canceled.";
        }
        catch (Exception ex) when (ex is ValidationException or EntityNotFoundException)
        {
            ErrorMessage = ex.Message;
        }
        catch (ProjectStorageException ex)
        {
            ErrorMessage = ProjectStorageMessages.For(ex);
        }
        catch (ProjectSessionClosedException)
        {
            // Project was closed or replaced.
        }
        catch (Exception ex) when (ex is RawDataStorageException or NotSupportedException or InvalidOperationException)
        {
            ErrorMessage = ex is RawDataStorageException
                ? $"Worksheet '{item.Name}' could not be deleted."
                : ex.Message;
        }
        finally
        {
            IsBusy = false;
            _isDeletingWorksheet = false;
            DeleteWorksheetCommand.NotifyCanExecuteChanged();
        }
    }
}
