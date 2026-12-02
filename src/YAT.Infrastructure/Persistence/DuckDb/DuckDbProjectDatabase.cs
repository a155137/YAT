using System.Globalization;
using System.Runtime.ExceptionServices;
using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;

namespace YAT.Infrastructure.Persistence.DuckDb;

// One open YAT project database (.yat file, or a temporary project). It owns the single DuckDB connection that the
// project's metadata repositories and raw data store share, and serializes their use of it: every operation runs
// alone on the connection. Each repository or raw store operation still commits its own transaction.
//
// Every database has a private working folder under the storage's temporary root: for a temporary project it holds
// the database file itself, for a project file it only receives DuckDB spill files, so no sidecar folder appears
// next to a user's .yat file (a .wal file does exist there while changes are not yet checkpointed).
public sealed class DuckDbProjectDatabase : IProjectDatabase
{
    private const string CopyAlias = "yat_copy";

    // DuckDB database files start with an 8-byte checksum followed by the magic bytes "DUCK".
    private static readonly byte[] DuckDbMagic = "DUCK"u8.ToArray();

    private static readonly string[] CopyCheckedTables = ["project", "worksheet", "worksheet_column", "raw_block", "raw_column"];

    private readonly DuckDbRawDataStoreSettings _settings;
    private readonly string _workingDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DuckDBConnection? _connection;
    private int _holderThreadId;
    private bool _disposed;
    private bool _faulted;
    private string? _faultMessage;

    private DuckDbProjectDatabase(DuckDbRawDataStoreSettings settings, bool isTemporary, string workingDirectory)
    {
        _settings = settings;
        IsTemporary = isTemporary;
        _workingDirectory = workingDirectory;
    }

    public string FilePath => _settings.DataSource;

    public bool IsTemporary { get; }

    internal bool IsFaulted => Volatile.Read(ref _faulted);

    // Test-only fault injection after a copy has been validated and before it is moved into place (receives the staging
    // file path). Always null in production.
    internal Action<string>? BeforeCopyMoveHook { get; set; }

    // Test-only fault injection right before File.Replace(staging, destination, backup) (receives staging, backup).
    // Always null in production.
    internal Action<string, string>? BeforeReplaceHook { get; set; }

    // Test-only fault injection right before COPY FROM DATABASE and DETACH yat_copy in CopyInto. Always null in production.
    internal Action<DuckDBConnection>? BeforeCopyHook { get; set; }
    internal Action<DuckDBConnection>? BeforeDetachHook { get; set; }

    // Creates a new database file with the version 1 YAT schema (metadata and raw catalog) and keeps it open.
    // The file must not exist; a partially created file is removed again when creation fails.
    internal static DuckDbProjectDatabase Create(DuckDbRawDataStoreSettings settings, bool isTemporary, string workingDirectory)
    {
        var filePath = settings.DataSource;
        if (File.Exists(filePath) || Directory.Exists(filePath))
        {
            throw new ProjectStorageException(ProjectStorageError.DestinationExists, "A file with this name already exists.");
        }

        if (!Directory.Exists(Path.GetDirectoryName(filePath)))
        {
            throw new ProjectStorageException(ProjectStorageError.CannotOpen, "The folder for the project file does not exist.");
        }

        var database = new DuckDbProjectDatabase(settings, isTemporary, workingDirectory);
        try
        {
            database.OpenConnection(initialize: true);
            return database;
        }
        catch (Exception exception)
        {
            database.Dispose();
            DeleteDatabaseFiles(filePath);
            throw Translate(exception, ProjectStorageError.CannotOpen, "The project file could not be created.");
        }
    }

    // Opens an existing YAT project file. The file is first validated through a read-only connection, so a file that
    // is not a YAT project of a supported version is never modified.
    internal static DuckDbProjectDatabase Open(DuckDbRawDataStoreSettings settings, string workingDirectory)
    {
        var filePath = settings.DataSource;
        if (!File.Exists(filePath))
        {
            throw new ProjectStorageException(ProjectStorageError.CannotOpen, "The project file does not exist.");
        }

        if (!HasDuckDbHeader(filePath))
        {
            throw new ProjectStorageException(ProjectStorageError.NotAYatProject, "The file is not a YAT project.");
        }

        try
        {
            using var validation = DuckDbConnections.Open(filePath, readOnly: true);
            DuckDbProjectSchema.Validate(validation);
        }
        catch (DuckDBException exception)
        {
            throw new ProjectStorageException(ProjectStorageError.CannotOpen, "The project file could not be opened.", exception);
        }

        var database = new DuckDbProjectDatabase(settings, isTemporary: false, workingDirectory);
        try
        {
            database.OpenConnection(initialize: false);
            return database;
        }
        catch (Exception exception)
        {
            database.Dispose();
            throw Translate(exception, ProjectStorageError.CannotOpen, "The project file could not be opened.");
        }
    }

    public Task CheckpointAsync(CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Execute(connection =>
            {
                RunStorageOperation(() => DuckDbRawCatalog.Execute(connection, "CHECKPOINT"));
                return true;
            }, cancellationToken);
            return Task.CompletedTask;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    // Copy sequence: checkpoint → ATTACH a staging file next to the destination → COPY FROM DATABASE → DETACH →
    // validate the staging file through its own read-only connection (schema, and table row counts against this
    // database) → move it to the destination without overwriting. Copying the open file itself is not possible on
    // Windows, so the copy is made by DuckDB from the live database. On failure the staging file is deleted and this
    // database is left open and unchanged.
    public Task SaveCopyAsync(string destinationPath, CancellationToken cancellationToken) =>
        SaveCopyAsync(destinationPath, overwrite: false, cancellationToken);

    public Task SaveCopyAsync(string destinationPath, bool overwrite, CancellationToken cancellationToken)
    {
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
            cancellationToken.ThrowIfCancellationRequested();
            SaveCopy(Path.GetFullPath(destinationPath), overwrite, cancellationToken);
            return Task.CompletedTask;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    public void DeleteTemporaryStorage()
    {
        if (!IsTemporary)
        {
            throw new InvalidOperationException("Only the storage of a temporary project can be deleted.");
        }

        _gate.Wait();
        try
        {
            if (!_disposed)
            {
                throw new InvalidOperationException("A temporary project must be disposed before its storage is deleted.");
            }
        }
        finally
        {
            _gate.Release();
        }

        if (Directory.Exists(_workingDirectory))
        {
            Directory.Delete(_workingDirectory, recursive: true);
        }
    }

    // Closes the database file. A project file's working folder (spill files only) is removed; a temporary project's
    // folder, which holds its database, stays until DeleteTemporaryStorage.
    public void Dispose()
    {
        _gate.Wait();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connection?.Dispose();
            _connection = null;
        }
        finally
        {
            _gate.Release();
        }

        if (!IsTemporary)
        {
            TryDeleteDirectory(_workingDirectory);
        }
    }

    // Runs an operation alone on the shared connection. Supports cancellation while waiting for the gate, rejects
    // same-thread re-entry to prevent nested-gate deadlocks, and blocks further use if a prior rollback failed.
    // DuckDB exceptions are left to the caller to translate.
    internal T Execute<T>(Func<DuckDBConnection, T> operation) => Execute(operation, CancellationToken.None);

    internal T Execute<T>(Func<DuckDBConnection, T> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var currentThread = Environment.CurrentManagedThreadId;
        if (Volatile.Read(ref _holderThreadId) == currentThread)
        {
            throw new InvalidOperationException(
                "Nested project database access is not allowed while a database operation is already active on this thread.");
        }

        _gate.Wait(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_faulted)
            {
                throw new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    _faultMessage ?? "The project database connection is in an unsafe state after a failed rollback and can no longer be used.");
            }

            Volatile.Write(ref _holderThreadId, currentThread);
            try
            {
                return operation(_connection!);
            }
            finally
            {
                Volatile.Write(ref _holderThreadId, 0);
                if (_faulted && _connection is not null)
                {
                    DisposeFaultedConnection();
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // Called only while holding _gate when a transaction rollback, appender cleanup, or DETACH fails and the connection can no longer be trusted.
    // Defers native connection disposal until the active Execute scope finishes unwinding transactions/appenders.
    internal void MarkFaulted(string reason)
    {
        _faulted = true;
        _faultMessage ??= reason;
        if (Volatile.Read(ref _holderThreadId) == 0)
        {
            DisposeFaultedConnection();
        }
    }

    private void DisposeFaultedConnection()
    {
        try
        {
            _connection?.Dispose();
        }
        catch
        {
            // Ignore disposal failure on an already tainted connection.
        }
        finally
        {
            _connection = null;
        }
    }

    internal static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void OpenConnection(bool initialize)
    {
        var connection = DuckDbConnections.Open(FilePath);
        try
        {
            DuckDbConnections.ApplyResourceLimits(connection, _settings);
            DuckDbRawCatalog.Execute(connection, $"SET temp_directory = {DuckDbConnections.Literal(Path.Combine(_workingDirectory, "spill"))}");

            if (initialize)
            {
                DuckDbProjectSchema.Initialize(connection);
            }
            else
            {
                DuckDbProjectSchema.Validate(connection);
            }

            DuckDbRawCatalog.Initialize(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        _connection = connection;
    }

    private void SaveCopy(string destination, bool overwrite, CancellationToken cancellationToken)
    {
        ValidateDestinationTarget(destination, overwrite);

        var directory = Path.GetDirectoryName(destination);
        if (directory is null || !Directory.Exists(directory))
        {
            throw new ProjectStorageException(ProjectStorageError.CopyFailed, "The destination folder does not exist.");
        }

        var staging = Path.Combine(directory, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        string? backup = null;
        var preserveBackup = false;
        try
        {
            var sourceCounts = Execute(connection => CopyInto(connection, staging), cancellationToken);
            ValidateCopy(staging, sourceCounts);
            BeforeCopyMoveHook?.Invoke(staging);
            ValidateDestinationTarget(destination, overwrite);

            if (overwrite && File.Exists(destination))
            {
                backup = Path.Combine(directory, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.bak");
                try
                {
                    BeforeReplaceHook?.Invoke(staging, backup);
                    File.Replace(staging, destination, backup, ignoreMetadataErrors: true);
                }
                catch (Exception replaceException)
                {
                    if (!File.Exists(destination) && File.Exists(backup))
                    {
                        try
                        {
                            File.Move(backup, destination, overwrite: false);
                        }
                        catch (IOException)
                        {
                            preserveBackup = true;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            preserveBackup = true;
                        }
                    }
                    else
                    {
                        TryDeleteFile(backup);
                    }

                    if (preserveBackup)
                    {
                        throw new ProjectStorageException(
                            ProjectStorageError.DestinationRestoreFailed,
                            $"Could not replace the destination file or restore the original backup. Do not delete the preserved backup file: {backup}",
                            replaceException)
                        {
                            RecoveryBackupPath = backup
                        };
                    }

                    if (replaceException is IOException or UnauthorizedAccessException)
                    {
                        throw new ProjectStorageException(
                            ProjectStorageError.DestinationInUse,
                            "The destination file is currently in use or cannot be replaced.",
                            replaceException);
                    }

                    throw;
                }

                TryDeleteFile(backup);
            }
            else
            {
                try
                {
                    File.Move(staging, destination, overwrite: false);
                }
                catch (IOException moveException) when (File.Exists(destination))
                {
                    throw new ProjectStorageException(
                        overwrite ? ProjectStorageError.DestinationInUse : ProjectStorageError.DestinationExists,
                        overwrite ? "The destination file is currently in use or cannot be replaced." : "A file with this name already exists.",
                        moveException);
                }
            }
        }
        catch (Exception exception)
        {
            DeleteDatabaseFiles(staging);
            if (backup is not null && !preserveBackup)
            {
                TryDeleteFile(backup);
            }

            // Any other failure, including a copy that does not validate, is a failed copy.
            throw exception is ProjectStorageException
                {
                    Error: ProjectStorageError.DestinationExists
                        or ProjectStorageError.DestinationInUse
                        or ProjectStorageError.DestinationUncertain
                        or ProjectStorageError.DestinationRestoreFailed
                        or ProjectStorageError.StorageFailure
                }
                or ObjectDisposedException
                or OperationCanceledException
                ? exception
                : new ProjectStorageException(ProjectStorageError.CopyFailed, "The project could not be copied.", exception);
        }
    }

    private void ValidateDestinationTarget(string destination, bool overwrite)
    {
        if (string.Equals(destination, FilePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new ProjectStorageException(ProjectStorageError.DestinationExists, "A file with this name already exists.");
        }

        if (Directory.Exists(destination))
        {
            throw new ProjectStorageException(ProjectStorageError.DestinationUncertain, "A folder with this name already exists.");
        }

        var directory = Path.GetDirectoryName(destination);
        if (directory is not null && IsReparsePoint(directory))
        {
            throw new ProjectStorageException(ProjectStorageError.DestinationUncertain, "The destination folder is a symbolic link or reparse point.");
        }

        var walPath = destination + ".wal";
        if (IsReparsePoint(destination) || IsReparsePoint(walPath))
        {
            throw new ProjectStorageException(ProjectStorageError.DestinationUncertain, "The destination target is a symbolic link or reparse point.");
        }

        if (!overwrite && File.Exists(destination))
        {
            throw new ProjectStorageException(ProjectStorageError.DestinationExists, "A file with this name already exists.");
        }

        if (overwrite && (File.Exists(walPath) || Directory.Exists(walPath)))
        {
            throw new ProjectStorageException(ProjectStorageError.DestinationUncertain, "The destination project has an active or unrecovered journal (.wal).");
        }

        if (overwrite && File.Exists(destination))
        {
            try
            {
                using var exclusiveProbe = new FileStream(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new ProjectStorageException(
                    ProjectStorageError.DestinationInUse,
                    "The destination file is currently in use or cannot be replaced.",
                    exception);
            }
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return Path.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // Returns the row counts of the checked tables at the time of the copy.
    private Dictionary<string, long> CopyInto(DuckDBConnection connection, string staging)
    {
        DuckDbRawCatalog.Execute(connection, "CHECKPOINT");
        var sourceName = Convert.ToString(DuckDbRawCatalog.Scalar(connection, "SELECT current_database()"), CultureInfo.InvariantCulture)!;
        var sourceCounts = CountRows(connection);

        DuckDbRawCatalog.Execute(connection, $"ATTACH {DuckDbConnections.Literal(staging)} AS {CopyAlias}");
        Exception? failure = null;
        try
        {
            BeforeCopyHook?.Invoke(connection);
            DuckDbRawCatalog.Execute(connection, $"COPY FROM DATABASE {DuckDbConnections.QuoteIdentifier(sourceName)} TO {CopyAlias}");
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        Exception? detachFailure = null;
        try
        {
            BeforeDetachHook?.Invoke(connection);
            DuckDbRawCatalog.Execute(connection, $"DETACH {CopyAlias}");
        }
        catch (Exception exception)
        {
            detachFailure = exception;
        }

        if (detachFailure is not null)
        {
            MarkFaulted($"The project database connection is unavailable because DETACH '{CopyAlias}' failed: {detachFailure.Message}");
            if (failure is not null)
            {
                throw new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    $"Project copy failed and DETACH '{CopyAlias}' also failed ({detachFailure.Message}). Original error: {failure.Message}",
                    new AggregateException("Project copy failed and DETACH also failed.", failure, detachFailure));
            }

            throw new ProjectStorageException(
                ProjectStorageError.StorageFailure,
                $"Project copy could not cleanly detach the staging database: {detachFailure.Message}",
                detachFailure);
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }

        return sourceCounts;
    }

    private static void ValidateCopy(string staging, Dictionary<string, long> sourceCounts)
    {
        using var connection = DuckDbConnections.Open(staging, readOnly: true);
        DuckDbProjectSchema.Validate(connection);

        var copyCounts = CountRows(connection);
        if (CopyCheckedTables.Any(table => copyCounts[table] != sourceCounts[table]))
        {
            throw new ProjectStorageException(ProjectStorageError.CopyFailed, "The project copy is incomplete.");
        }
    }

    private static Dictionary<string, long> CountRows(DuckDBConnection connection) =>
        CopyCheckedTables.ToDictionary(
            table => table,
            table => Convert.ToInt64(DuckDbRawCatalog.Scalar(connection, $"SELECT count(*) FROM {table}"), CultureInfo.InvariantCulture));

    private static T RunStorageOperation<T>(Func<T> operation)
    {
        try
        {
            return operation();
        }
        catch (DuckDBException exception)
        {
            throw new ProjectStorageException(ProjectStorageError.StorageFailure, "The project storage operation failed.", exception);
        }
    }

    private static void RunStorageOperation(Action operation) => RunStorageOperation(() =>
    {
        operation();
        return true;
    });

    private static bool HasDuckDbHeader(string filePath)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var header = new byte[12];
            return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
                && header.AsSpan(8, 4).SequenceEqual(DuckDbMagic);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ProjectStorageException(ProjectStorageError.CannotOpen, "The project file could not be read.", exception);
        }
    }

    private static Exception Translate(Exception exception, ProjectStorageError error, string message) => exception switch
    {
        ProjectStorageException => exception,
        DuckDBException or IOException or UnauthorizedAccessException or RawDataStorageException =>
            new ProjectStorageException(error, message, exception),
        _ => exception
    };

    private static void DeleteDatabaseFiles(string filePath)
    {
        foreach (var path in new[] { filePath, filePath + ".wal" })
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
