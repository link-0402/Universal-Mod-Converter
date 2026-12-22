using System;
using System.Numerics;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Components;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace UniversalModConverter.Windows;

/// <summary>Past conversions, each with its folder and a Revert button.</summary>
public sealed class HistoryWindow : LinkUi.ToolWindow, IDisposable
{
    private readonly ConverterSession _session;
    private readonly ConfirmDialog    _confirm = new();
    private readonly ResultView       _result;
    private readonly HistoryView      _history;

    /// <summary>A revert was started from here, so its outcome is shown here too.</summary>
    private bool _showResult;

    public HistoryWindow(Plugin plugin) : base("Conversion history###UMCHistory", ImGuiWindowFlags.NoCollapse)
    {
        _session = plugin.Session;
        _result  = new ResultView(_session, _confirm);
        _history = new HistoryView(_session, record =>
        {
            _showResult = true;
            _result.RequestRevert(record);
        });
        Size          = new Vector2(720, 480);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(460, 240),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Dispose() { }

    public override void OnOpen()
    {
        _showResult = false;
        _session.EnsureInitialized();
    }

    protected override void DrawContent()
    {
        if (_showResult) _result.Draw();
        _history.Draw();
        _confirm.Draw();
    }
}
