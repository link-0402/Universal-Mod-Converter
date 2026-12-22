using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UniversalModConverter.Core;
using Dalamud.Plugin.Services;

namespace UniversalModConverter.Services;

/// <summary>
/// Shows the Parts window's choices on the player's character: while the preview is on, the
/// character wearing the source item shows the model with every unticked mesh group and part
/// hidden, and it is redrawn whenever a checkbox changes. A copy of the source model with those
/// parts hidden is handed to Penumbra as a temporary mod; turning the preview off, or closing
/// the window, takes it away again.
///
/// The source model is used, not the converted one: the character wears the source item, and
/// converting never reorders meshes or parts, so the indices of both agree. The models are
/// rebuilt in the background, one build at a time; everything else, Penumbra included, runs on
/// the framework thread.
///
/// Where options of the mod each have a model for one path, only the selected option's is shown.
/// Penumbra is asked which that is while the temporary mod does not cover the answer.
/// </summary>
public sealed class PartPreviewService : IDisposable
{
    private const string Tag = "Universal Mod Converter part preview";

    /// <summary>High enough to win over any ordinary mod that replaces the same model.</summary>
    private const int Priority = 9999;

    /// <summary>Clicks in quick succession are drawn once, after the last of them.</summary>
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>How long without a request (window closed, preview off) before the model is restored.</summary>
    private static readonly TimeSpan LeaveDelay = TimeSpan.FromMilliseconds(400);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "UniversalModConverter-preview");

    private (IReadOnlyList<GearOutputModel> Models, Dictionary<string, MeshRemoval> Removals)? _requested;
    private string? _requestedKey;
    private DateTime _requestedSince;
    private DateTime _lastRequest;

    private string? _shownKey;
    private bool _active;
    private List<string> _files = [];

    /// <summary>The temporary mod's files by game path, while it is active.</summary>
    private Dictionary<string, string> _paths = [];

    /// <summary>
    /// The file the character loads at each game path asked about, without the temporary mod; empty where
    /// Penumbra did not say. Let go when the preview ends.
    /// </summary>
    private Dictionary<string, string> _loaded = new(StringComparer.Ordinal);

    /// <summary>Counts up when <see cref="_loaded"/> changes, which calls for a new build.</summary>
    private int _loadedVersion;

    /// <summary>Set when a mod's settings changed, which can select another option; from any thread.</summary>
    private volatile bool _modsChanged;

    /// <summary>The choice being built in the background, or null.</summary>
    private string? _buildingKey;

    /// <summary>A finished build, handed from the background to <see cref="Tick"/>.</summary>
    private Build? _built;

    private volatile bool _disposed;

    /// <summary>
    /// Source models by file, so ticking one checkbox after another does not read them again.
    /// Let go when the preview ends.
    /// </summary>
    private readonly Dictionary<string, (DateTime Written, byte[] Bytes)> _sources = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Build(string Key, List<string> Files, Dictionary<string, string> Paths, int Failed, string? Note);

    private readonly PenumbraIpcService penumbra;
    private readonly IPluginLog log;

    public PartPreviewService(PenumbraIpcService penumbra, IPluginLog log)
    {
        this.penumbra = penumbra;
        this.log = log;
        penumbra.ModsChanged += OnModsChanged;
    }

    private void OnModsChanged() => _modsChanged = true;

    /// <summary>Which option's model the character shows, where the mod's options have several for one path; null otherwise.</summary>
    public string? Note { get; private set; }

    /// <summary>
    /// Why what the character shows is not the choices on screen, or null: a model that could not
    /// be built, or Penumbra refusing the temporary mod. Read and written on the framework thread.
    /// </summary>
    public string? Problem { get; private set; }

    /// <summary>Why the preview cannot show these models, or null.</summary>
    public string? UnavailableReason(IReadOnlyList<GearOutputModel> models)
    {
        if (!penumbra.IsAvailable) return "Penumbra is not available.";
        if (models.All(m => m.SourceFile == null || m.SourceGamePaths.IsDefaultOrEmpty))
            return "These models do not come from a file of the mod, so there is nothing to show on your character.";
        return null;
    }

    /// <summary>Call every frame while the preview is on, with the current removals by output model.</summary>
    public void Request(IReadOnlyList<GearOutputModel> models, IReadOnlyDictionary<string, MeshRemoval> removals)
    {
        var relevant = models
            .Where(m => removals.ContainsKey(m.Local))
            .ToDictionary(m => m.Local, m => removals[m.Local], StringComparer.Ordinal);
        var key = string.Join(";", models.Select(m => m.Local)) + "#" +
                  string.Join(";", relevant.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r =>
                      $"{r.Key}:{string.Join(",", r.Value.Groups)}/{string.Join(",", r.Value.PartsOrEmpty.Select(p => $"{p.Group}.{p.Part}"))}"));

        var now = DateTime.UtcNow;
        if (key != _requestedKey)
        {
            _requestedKey = key;
            _requested = (models, relevant);
            _requestedSince = now;
        }
        _lastRequest = now;
    }

    /// <summary>Called every framework tick: shows a finished build, starts one for a settled change, restores once requests stop.</summary>
    public void Tick()
    {
        var now = DateTime.UtcNow;
        if (_requested != null && now - _lastRequest > LeaveDelay)
        {
            _requested = null;
            _requestedKey = null;
        }
        if (_modsChanged) AskAgain();
        var wanted = $"{_requestedKey}@{_loadedVersion}";

        if (Interlocked.Exchange(ref _built, null) is { } built)
        {
            _buildingKey = null;
            // Only the latest choice is shown; a build the user has moved on from is thrown away.
            if (_requested != null && built.Key == wanted) Show(built);
            else Delete(built.Files);
        }

        if (_requested is not { } request)
        {
            if (_shownKey != null) Restore();
            _loaded.Clear();
            return;
        }
        if (_buildingKey != null || wanted == _shownKey || now - _requestedSince < SettleDelay) return;
        // The temporary mod only covers paths asked about before, so what is new here can be asked while it is on.
        Ask(_loaded, request.Models.Where(m => !m.SourceGamePaths.IsDefault).SelectMany(m => m.SourceGamePaths));
        StartBuild(wanted, PreviewModels.Choose(request.Models, _loaded), request.Removals);
    }

    /// <summary>Adds what the character loads at the paths not in <paramref name="loaded"/> yet.</summary>
    private void Ask(Dictionary<string, string> loaded, IEnumerable<string> gamePaths)
    {
        var paths = gamePaths.Where(p => !loaded.ContainsKey(p)).Distinct(StringComparer.Ordinal).ToArray();
        if (paths.Length == 0) return;
        var files = penumbra.GetCollectionForObject(0) is { } collection && collection.Id != Guid.Empty
            ? penumbra.ResolvePaths(collection.Id, paths)
            : null;
        for (var i = 0; i < paths.Length; i++)
            loaded[paths[i]] = files != null && i < files.Length ? files[i] : string.Empty;
    }

    /// <summary>
    /// Asks Penumbra again after a change to any mod. The temporary mod hides the answer, so it is taken out
    /// meanwhile and put back until a new build replaces it; the character is only redrawn for that build.
    /// </summary>
    private void AskAgain()
    {
        _modsChanged = false;
        if (_loaded.Count == 0) return;
        if (_active) penumbra.RemoveTemporaryModAll(Tag, Priority);
        var loaded = new Dictionary<string, string>(StringComparer.Ordinal);
        Ask(loaded, _loaded.Keys);
        if (_active && !penumbra.AddTemporaryModAll(Tag, _paths, Priority))
        {
            _active = false;
            penumbra.RedrawObject(0);
        }
        if (loaded.All(l => _loaded[l.Key] == l.Value)) return;
        _loaded = loaded;
        _loadedVersion++;
    }

    /// <summary>Says which option's model is shown where several share a path, or null.</summary>
    private static string? NoteFor(PreviewModels shown)
    {
        static string Options(IEnumerable<GearOutputModel> models) => string.Join(", ", models.SelectMany(m => m.Options).Distinct());
        if (shown.Guessed.Count > 0)
            return "Several options have a model for the same place, and your character seems to use none of them in Penumbra. " +
                   $"It shows your choices for: {Options(shown.Guessed)}.";
        return shown.Selected.Count > 0
            ? $"Your character shows your choices for the option selected in Penumbra: {Options(shown.Selected)}."
            : null;
    }

    private void StartBuild(string key, PreviewModels shown, Dictionary<string, MeshRemoval> removals)
    {
        _buildingKey = key;
        var note = NoteFor(shown);
        Task.Run(() =>
        {
            var files = new List<string>();
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            var failed = 0;
            foreach (var use in shown.ByPath.GroupBy(p => p.Value, p => p.Key))
            {
                if (_disposed) break;
                var model = use.Key;
                if (!removals.TryGetValue(model.Local, out var removal)) continue;
                try
                {
                    var bytes = MdlMeshGroups.Hide(Source(model.SourceFile!), removal);
                    Directory.CreateDirectory(_folder);
                    var file = Path.Combine(_folder, $"{Guid.NewGuid():N}.mdl");
                    File.WriteAllBytes(file, bytes);
                    files.Add(file);
                    foreach (var path in use) paths[path] = file;
                }
                catch (Exception ex)
                {
                    failed++;
                    log.Warning(ex, "[UMC] Could not build the mesh preview for {0}", model.SourceFile!);
                }
            }
            if (_disposed) Delete(files);
            else Volatile.Write(ref _built, new Build(key, files, paths, failed, note));
        });
    }

    /// <summary>The source model's bytes; <see cref="MdlMeshGroups.Hide"/> copies them, so they can be shared.</summary>
    private byte[] Source(string file)
    {
        var written = File.GetLastWriteTimeUtc(file);
        lock (_sources)
            if (_sources.TryGetValue(file, out var known) && known.Written == written) return known.Bytes;
        var bytes = File.ReadAllBytes(file);
        lock (_sources) _sources[file] = (written, bytes);
        return bytes;
    }

    private void Show(Build build)
    {
        _shownKey = build.Key;
        var previous = _files;
        _files = build.Files;
        _paths = build.Paths;
        Note = build.Note;

        Problem = build.Failed > 0
            ? $"{build.Failed} model(s) could not be prepared for the preview, so your character shows them unchanged. /xllog says why."
            : null;

        if (build.Paths.Count > 0 && penumbra.AddTemporaryModAll(Tag, build.Paths, Priority))
        {
            _active = true;
            penumbra.RedrawObject(0);
        }
        else if (build.Paths.Count > 0)
        {
            Problem = "Penumbra did not accept the preview, so your character shows the original item unchanged. /xllog says why.";
            if (_active)
            {
                penumbra.RemoveTemporaryModAll(Tag, Priority);
                penumbra.RedrawObject(0);
                _active = false;
            }
        }
        else if (_active)
        {
            // Everything is kept again: the original model is the preview.
            penumbra.RemoveTemporaryModAll(Tag, Priority);
            penumbra.RedrawObject(0);
            _active = false;
        }
        Delete(previous);
    }

    private void Restore()
    {
        _shownKey = null;
        Problem = null;
        Note = null;
        if (_active)
        {
            penumbra.RemoveTemporaryModAll(Tag, Priority);
            penumbra.RedrawObject(0);
            _active = false;
        }
        Delete(_files);
        _files = [];
        _paths = [];
        lock (_sources) _sources.Clear();
    }

    private static void Delete(List<string> files)
    {
        foreach (var file in files)
            try { File.Delete(file); }
            catch (IOException) { /* still loading; the folder is cleared on unload */ }
            catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _disposed = true;
        penumbra.ModsChanged -= OnModsChanged;
        if (_shownKey != null) Restore();
        try
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[UMC] Could not remove the mesh preview folder.");
        }
    }
}
