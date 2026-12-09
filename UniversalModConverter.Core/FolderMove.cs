using System;
using System.IO;
using System.Threading;

namespace UniversalModConverter.Core;

/// <summary>
/// Moving a folder that was just written. Windows refuses to move a folder while a file in it is
/// open, and a virus scanner or the search indexer opens new files for a moment after they are
/// written: on 2026-12-09, moving a stage folder 1 s after writing ~2,600 animations into it was
/// refused with "Access to the path ... is denied". A refused move is tried again for a while.
/// </summary>
public static class FolderMove
{
    /// <summary>How long a refused move keeps being tried, all tries together.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Moves <paramref name="from"/> to <paramref name="to"/>, trying again while the refusal may
    /// pass (the folder is there and the destination free) until <paramref name="patience"/> is
    /// spent. <paramref name="log"/> hears once that it is waiting.
    /// </summary>
    public static void Move(string from, string to, Action<string>? log = null, TimeSpan? patience = null)
    {
        var deadline = DateTime.UtcNow + (patience ?? Patience);
        var delay = 100;
        var said = false;
        while (true)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException &&
                                       Directory.Exists(from) && !Directory.Exists(to) && !File.Exists(to) &&
                                       DateTime.UtcNow < deadline)
            {
                if (!said)
                {
                    log?.Invoke($"{Path.GetFileName(from)} cannot be moved yet ({ex.Message}); something still has a file " +
                                "in it open, a virus scanner most likely. Trying again.");
                    said = true;
                }
                Thread.Sleep(delay);
                delay = Math.Min(delay * 2, 2000);
            }
        }
    }
}
