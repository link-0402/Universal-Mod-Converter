using System;
using System.Linq;
using System.Numerics;
using UniversalModConverter.Models;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Components;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace UniversalModConverter.Windows;

/// <summary>The parts of one planned conversion's models, opened with the Parts button on its plan row.</summary>
public sealed class PartsWindow : LinkUi.ToolWindow, IDisposable
{
    private readonly ConverterSession _session;
    private readonly MeshGroupsView   _meshes;
    private Guid? _entry;

    public PartsWindow(Plugin plugin) : base("Model parts###UMCParts", ImGuiWindowFlags.NoCollapse)
    {
        _session = plugin.Session;
        _meshes  = new MeshGroupsView(_session, plugin);
        Size          = new Vector2(620, 480);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420, 240),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Dispose() { }

    /// <summary>Whether the conversion has models whose parts can be listed.</summary>
    internal bool HasModels(QueuedConversion entry) => _meshes.HasModels(entry);

    /// <summary>How many mesh groups and single parts of the conversion's models are left out.</summary>
    internal int LeftOut(QueuedConversion entry) => _meshes.LeftOut(entry);

    /// <summary>Opens the window for a plan entry, or closes it when it already shows that one.</summary>
    internal void Toggle(QueuedConversion entry)
    {
        if (IsOpen && _entry == entry.Id)
        {
            IsOpen = false;
            return;
        }
        _entry = entry.Id;
        IsOpen = true;
        BringToFront();
    }

    protected override void DrawContent()
    {
        if (_session.Queue.FirstOrDefault(e => e.Id == _entry) is not { } entry)
        {
            // Removed from the plan, or another mod was chosen.
            IsOpen = false;
            return;
        }
        Subtitle = $"{entry.Source.Name} → {entry.Target.Name}";
        if (!entry.Enabled) Widgets.MutedWrapped("Tick this conversion in the plan to choose its parts.");
        else _meshes.Draw(entry);
    }
}
