using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Tasks;

namespace UniversalModConverter.Session;

/// <summary>
/// Runs one long operation (scan, preview, apply, revert) at a time off the framework thread.
/// Completions and posted actions run in <see cref="Drain"/>, which <see cref="ConverterSession.Tick"/>
/// calls on the framework thread, so they may touch UI state and Penumbra IPC freely.
/// </summary>
public sealed class BackgroundRunner
{
    /// <summary>Why nothing else can start while an operation runs.</summary>
    public const string BusyReason = "Wait for the current operation to finish.";

    private readonly ConcurrentQueue<Action> _pending = new();
    private readonly Stopwatch _elapsed = new();

    /// <summary>Label of the running operation, e.g. "Planning"; null when idle.</summary>
    public string? CurrentLabel { get; private set; }

    public bool IsBusy => CurrentLabel != null;

    public TimeSpan Elapsed => _elapsed.Elapsed;

    /// <summary>
    /// Told when what follows an operation threw: its work is done, but not everything after it. On
    /// the framework thread.
    /// </summary>
    public event Action<string, Exception>? CompletionFailed;

    /// <summary>The running operation, when it is one that must not be cut off (see <see cref="TryRun"/>).</summary>
    private Task? _writing;

    /// <summary>How many operations have finished, so callers can tell when the disk may have changed.</summary>
    public int Finished { get; private set; }

    /// <summary>
    /// Starts <paramref name="work"/> unless another operation is running. Exactly one of
    /// <paramref name="onDone"/> or <paramref name="onError"/> runs on the framework thread.
    /// </summary>
    /// <param name="writes">
    /// The operation moves or writes mods, so unloading waits for it (see <see cref="FinishWriting"/>).
    /// Such work must never wait for the framework thread itself.
    /// </param>
    public bool TryRun<T>(string label, Func<T> work, Action<T> onDone, Action<Exception> onError, bool writes = false)
    {
        if (IsBusy) return false;
        CurrentLabel = label;
        _elapsed.Restart();
        var task = Task.Run(() =>
        {
            try
            {
                var result = work();
                _pending.Enqueue(() =>
                {
                    Finish();
                    try { onDone(result); }
                    catch (Exception ex)
                    {
                        Plugin.Log.Error(ex, "[UMC] What follows {0} failed", label);
                        CompletionFailed?.Invoke(label, ex);
                    }
                });
            }
            catch (Exception ex)
            {
                _pending.Enqueue(() => { Finish(); onError(ex); });
            }
        });
        if (writes) _writing = task;
        return true;
    }

    /// <summary>
    /// Waits for an operation that writes mods, <paramref name="patience"/> at most. Returns whether
    /// there was one that is done now, whose completion <see cref="Drain"/> then runs.
    /// </summary>
    public bool FinishWriting(TimeSpan patience) => _writing is { } writing && writing.Wait(patience);

    /// <summary>Whether an operation that writes mods is running.</summary>
    public bool IsWriting => _writing != null;

    /// <summary>Queues <paramref name="action"/> for the framework thread. Thread-safe.</summary>
    public void Post(Action action) => _pending.Enqueue(action);

    /// <summary>
    /// Runs everything queued so far. On the framework thread: every tick from <see cref="ConverterSession.Tick"/>,
    /// and while the plugin unloads.
    /// </summary>
    public void Drain()
    {
        while (_pending.TryDequeue(out var action))
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Plugin.Log.Error(ex, "[UMC] Background completion failed");
            }
        }
    }

    private void Finish()
    {
        CurrentLabel = null;
        _writing = null;
        _elapsed.Stop();
        Finished++;
    }
}
