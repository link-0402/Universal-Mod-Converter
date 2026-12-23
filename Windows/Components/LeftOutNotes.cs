using System.Collections.Generic;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Services;
using UniversalModConverter.Windows.Ui;

namespace UniversalModConverter.Windows.Components;

/// <summary>The lines of an animation target list that say what it leaves out.</summary>
internal static class LeftOutNotes
{
    /// <summary>
    /// Says how many targets a swap would write nothing for, and so are not listed: the game has
    /// no animation there that any race the mod provides would load, its own or a borrowed one.
    /// </summary>
    public static void NotListed(AnimationSource source, int count, string what)
        => Widgets.MutedWrapped($"{count} {what} not listed: the game has no animation there for " +
                                $"{string.Join(", ", source.Races.Select(RaceNames.Name))}, so a swapped file would never load.");

    /// <summary>
    /// Says what "Hide modded" leaves out of a list, so that nothing just seems to be missing: the
    /// count, and in its tooltip the <paramref name="names"/> and the <paramref name="reason"/>.
    /// </summary>
    public static void HiddenNote(IReadOnlyList<string> names, string noun, string reason)
    {
        Widgets.Muted($"{names.Count} modded {noun} hidden.");
        Widgets.Tooltip($"{string.Join(", ", names)}\n\n{reason} Turn off \"Hide modded\" to list " +
                        $"{(names.Count == 1 ? "it" : "them")}.");
    }
}
