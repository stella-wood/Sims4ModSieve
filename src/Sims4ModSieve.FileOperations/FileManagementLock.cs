using System.Diagnostics;

namespace Sims4ModSieve.FileOperations;

// Child tasks inherit Held. Run nested writes sequentially and await them before releasing the lock.
internal sealed class FileManagementLock(string? directory)
{
    private const int RetryDelayMilliseconds = 25;
    private const string BusyMessage = "另一个 Sieve 操作正在使用文件管理记录，请稍后重试";
    private static readonly TimeSpan RetryTimeout = TimeSpan.FromSeconds(2);
    private static readonly AsyncLocal<Lease?> Held = new();
    private readonly string? path = directory is null ? null : Path.GetFullPath(Path.Combine(directory, ".file-management.lock"));

    public IDisposable? Enter()
    {
        if (path is null || IsHeld(path)) return null;

        var stream = OpenWriter(path, FileMode.OpenOrCreate, FileShare.None, BusyMessage);
        return new Lease(path, stream).ActivateInCurrentContext();
    }

    public async ValueTask<Lease?> EnterAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (path is null || IsHeld(path)) return null;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new Lease(path, new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None)); }
            catch (IOException exception) when (IsSharingViolation(exception))
            {
                if (Stopwatch.GetElapsedTime(start) >= RetryTimeout)
                    throw new IOException(BusyMessage, exception);
                await Task.Delay(RetryDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsHeld(string path)
    {
        for (var lease = Held.Value; lease is not null; lease = lease.Parent)
            if (lease.IsActive && StringComparer.OrdinalIgnoreCase.Equals(lease.Path, path)) return true;
        return false;
    }

    internal static FileStream OpenWriter(string path, FileMode mode, FileShare share, string busyMessage)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            try { return new FileStream(path, mode, FileAccess.Write, share); }
            catch (IOException exception) when (IsSharingViolation(exception))
            {
                if (Stopwatch.GetElapsedTime(start) >= RetryTimeout)
                    throw new IOException(busyMessage, exception);
                Thread.Sleep(RetryDelayMilliseconds);
            }
        }
    }

    private static bool IsSharingViolation(IOException exception) => (exception.HResult & 0xffff) is 32 or 33;

    // A file handle can span awaits and Windows releases it if the process exits.
    internal sealed class Lease(string path, FileStream stream) : IDisposable
    {
        private volatile bool active;
        public string Path { get; } = path;
        public Lease? Parent { get; private set; }
        public bool IsActive => active;

        // AsyncLocal writes inside EnterAsync don't flow back to its caller.
        public Lease ActivateInCurrentContext()
        {
            Parent = Held.Value;
            active = true;
            return Held.Value = this;
        }

        public void Dispose()
        {
            active = false;
            Held.Value = Parent;
            stream.Dispose();
        }
    }
}
