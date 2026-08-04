using Microsoft.Extensions.Hosting;

namespace WpblStats.Capture;

/// <summary>
/// Refuses to start a second capture against the same working copy. Two captures
/// subscribe to the same channels and both write every frame, so the Archive silently
/// gains duplicates — cheap to cause (a forgotten local run during a manual container
/// restart) and awkward to unpick afterwards, since frames carry no key to dedupe on.
/// </summary>
public sealed class WorkingCopyLock(WorkingCopy workingCopy) : IHostedService
{
    private FileStream? _lock;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(workingCopy.RootPath);
        var path = Path.Combine(workingCopy.RootPath, ".capture.lock");
        try
        {
            _lock = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex)
        {
            // Fail the host start: a duplicate capture must not reach the feed at all.
            throw new InvalidOperationException(
                $"Another capture is already running against {workingCopy.RootPath} (lock: {path})", ex);
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _lock?.Dispose();
        _lock = null;
        return Task.CompletedTask;
    }
}
