using System;
using System.Collections.Generic;
using System.Linq;
using UniversalModConverter.Session;

namespace UniversalModConverter.Windows.Ui;

/// <summary>
/// The mods whose name holds a filter box's text (or, with <paramref name="folders"/>, whose folder's does), kept
/// until the text or the mod list changes: a list of every installed mod asks each frame.
/// </summary>
internal sealed class ModFilter(bool folders = false)
{
    private IReadOnlyList<ModEntry>? _mods;
    private string _text = string.Empty;
    private List<ModEntry> _matching = [];

    public List<ModEntry> Apply(IReadOnlyList<ModEntry> mods, string text)
    {
        if (ReferenceEquals(_mods, mods) && _text == text) return _matching;
        _mods = mods;
        _text = text;
        var q = text.Trim();
        return _matching = mods.Where(m => m.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                           folders && m.Folder.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
