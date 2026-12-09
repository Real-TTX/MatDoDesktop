using ThixDo.Core.Infrastructure;
using ThixDo.Core.Models;
using ThixDo.Core.Sources;

namespace ThixDo.Core.Business;

/// <summary>The list that is open: its definition, where its records are (the source) and its index on this computer.</summary>
internal sealed class LibrarySession : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _changeGate = new(1, 1);

    public LibrarySession(Library library, ITaskSource source)
    {
        Library = library;
        Source = source;
        Index = new LibraryIndex(Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.json"));
    }

    public Library Library { get; }

    public ITaskSource Source { get; }

    public LibraryIndex Index { get; }

    public CancellationToken Stopping => _stop.Token;

    /// <summary>Runs one change after the other on this computer: each starts from what the one before wrote.</summary>
    public async Task<T> ChangeOneByOneAsync<T>(Func<Task<T>> change, CancellationToken cancellationToken = default)
    {
        await _changeGate.WaitAsync(cancellationToken);
        try
        {
            return await change();
        }
        finally
        {
            _changeGate.Release();
        }
    }

    /// <summary>Changes are allowed (checked by every service before it writes).</summary>
    public void EnsureWritable()
    {
        if (Source.ReadOnlyReason is { } reason)
        {
            throw new BusinessException(reason);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        Source.Dispose();
        _stop.Dispose();
        _changeGate.Dispose();
    }
}
