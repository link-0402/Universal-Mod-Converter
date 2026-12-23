using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

internal sealed partial class CustomizationPlanner
{
    /// <summary>
    /// The changes a conversion makes to the mod's definition, in the order they are found in it, and the
    /// target's paths that more than one file would take.
    /// </summary>
    /// <param name="keepSource">
    /// Add the target's paths beside the source's instead of moving them, and add the target's
    /// own metadata beside the source's instead of editing it.
    /// </param>
    /// <param name="skeletonFor">The skeleton the target's EST entry names in place of the one the source's names, or null to keep it.</param>
    private sealed class JsonPlan(ConversionTask task, ModFolder folder,
        CustomizationKindDescriptor descriptor, CustomizationPathEndpoint source,
        CustomizationPathEndpoint target, ModResourceIndex resources,
        IReadOnlyDictionary<string, Dictionary<string, string>> materialDependencies, Fallbacks fallbacks,
        IReadOnlyDictionary<(string Key, string Swap), string> swapCopies, KeyRules keys, bool keepSource,
        Func<ushort, ushort?> skeletonFor)
    {
        private readonly Dictionary<string, string> _renameMap = task.PlannedRenames.ToDictionary(
            rename => Normalize(Path.GetRelativePath(folder.Root, rename.OldPath)),
            rename => Normalize(Path.GetRelativePath(folder.Root, rename.NewPath)),
            StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _copied = task.PlannedRenames.Where(rename => rename.KeepsOriginal)
            .Select(rename => Normalize(Path.GetRelativePath(folder.Root, rename.OldPath)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        private readonly (string Race, string Gender) _sourceNames = GenderRaces.Names(source.GenderRace);
        private readonly (string Race, string Gender) _targetNames = GenderRaces.Names(target.GenderRace);

        /// <summary>Paths of the target's that the mod redirects itself.</summary>
        private readonly SortedSet<string> _occupied = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Paths of the target's that different files of the source's would take.</summary>
        private readonly SortedSet<string> _clashing = new(StringComparer.OrdinalIgnoreCase);

        // Skeleton entries name the model, which both clans of a race share.
        private readonly CustomizationPathEndpoint _modelSource = CustomizationPaths.Owner(source);
        private readonly CustomizationPathEndpoint _modelTarget = CustomizationPaths.Owner(target);

        public void Run()
        {
            foreach (var jsonFile in PenumbraMod.DefinitionFiles(folder.Root).Where(File.Exists))
            {
                var node = CustomizationExecutor.ParseJson(File.ReadAllText(jsonFile));
                if (node == null) continue;
                var changes = new List<JsonFieldChange>();
                Walk(node, "<root>", changes);
                AddFallbacks(fallbacks.Files, JsonChangeTypes.DependencyFiles, changes);
                AddFallbacks(fallbacks.Swaps, JsonChangeTypes.DependencySwaps, changes);
                if (changes.Count == 0) continue;
                var file = new PlannedJsonChange { FilePath = jsonFile };
                file.Changes.AddRange(changes);
                task.PlannedJsonChanges.Add(file);
            }

            // Renaming onto a path the mod already redirects replaces the mod's own file (another
            // hair of a pack at the target ID, say), which the gear planner refuses as well.
            if (_occupied.Count > 0)
                task.Diagnostics.Add(new PlanDiagnostic("target_conflict",
                    $"The mod already redirects {_occupied.Count} of the target's path(s) itself, such as {_occupied.First()}; " +
                    "converting would replace them. Choose another target, or remove those from the mod first.", true));
            if (_clashing.Count > 0)
                task.Diagnostics.Add(new PlanDiagnostic("target_conflict",
                    $"Different files of the source would take the same path of the target, such as {_clashing.First()}; " +
                    "only one of them would be left. Remove one from the mod, or give each its own option.", true));
        }

        /// <summary>The full path of a redirect's file, or null when it leads out of the mod folder and is no file of the mod's.</summary>
        private string? Inside(string local)
        {
            try { return folder.Resolve(GamePath.ToLocal(local)); }
            catch (InvalidDataException) { return null; }
        }

        private bool SameContent(bool files, string? a, string? b)
        {
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            if (!files || a == null || b == null) return false;
            var (first, second) = (Path.Combine(folder.Root, GamePath.ToLocal(a)), Path.Combine(folder.Root, GamePath.ToLocal(b)));
            return File.Exists(first) && File.Exists(second) && File.ReadAllBytes(first).AsSpan().SequenceEqual(File.ReadAllBytes(second));
        }

        private void AddFallbacks(Dictionary<string, string> added, string changeType, List<JsonFieldChange> changes)
        {
            if (added.Count == 0) return;
            task.CustomizationOutputKeys.UnionWith(added.Keys.Select(Normalize));
            changes.Add(new JsonFieldChange { JsonPath = "<root>.DefaultData", ChangeType = changeType,
                NewValue = JsonSerializer.Serialize(added) });
        }

        private void Walk(JsonNode? node, string path, List<JsonFieldChange> changes)
        {
            if (node is JsonObject obj)
            {
                var additions = Additions(obj);
                if (additions.Count > 0)
                {
                    task.CustomizationOutputKeys.UnionWith(additions.Keys.Select(Normalize));
                    changes.Add(new JsonFieldChange { JsonPath = path, ChangeType = JsonChangeTypes.DependencyFiles,
                        NewValue = JsonSerializer.Serialize(additions) });
                }
                if (descriptor.SupportsEst &&
                    string.Equals(Json.GetString(obj["Type"]), "Est", StringComparison.OrdinalIgnoreCase) &&
                    obj["Manipulation"] is JsonObject est)
                    Retarget(obj, path, EstEdits(est), changes);
                if (Json.GetString(obj["Type"]) is { } shapeType &&
                    (shapeType.Equals("Shp", StringComparison.OrdinalIgnoreCase) || shapeType.Equals("Atr", StringComparison.OrdinalIgnoreCase)) &&
                    obj["Manipulation"] is JsonObject shape)
                    Retarget(obj, path, ShapeEdits(shape), changes);

                foreach (var (key, value) in obj.ToList())
                {
                    if (key is "Files" or "FileSwaps" && value is JsonObject dict)
                    {
                        var produced = new HashSet<string>(dict.Select(p => Normalize(p.Key)), StringComparer.OrdinalIgnoreCase);
                        // Keys this conversion leaves where they are, which a moved key must not land on.
                        // Adding beside the source leaves every key where it is.
                        var staying = dict.Where(p => keepSource || keys.Target(p.Key) == null)
                            .Select(p => Normalize(p.Key))
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        // What each converted path gets, to find two of the source's going to one (a shared hair root's).
                        var taken = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                        var added = new JsonObject();
                        var variantAdditions = new JsonObject();
                        foreach (var (dictKey, dictValue) in dict.ToList())
                        {
                            var newKey = keys.Target(dictKey);
                            if (newKey != null && !taken.TryAdd(Normalize(newKey), Json.GetString(dictValue)) &&
                                !SameContent(key == "Files", taken[Normalize(newKey)], Json.GetString(dictValue)))
                                _clashing.Add(Normalize(newKey));
                            // A copy is the target's alone: a path that stays keeps loading the original.
                            var isCopied = key == "Files" && dictValue is JsonValue original && original.TryGetValue<string>(out var originalLocal) &&
                                           _copied.Contains(Normalize(originalLocal));
                            var isAdded = keepSource || isCopied && keys.IsShared(dictKey);
                            // A hair skeleton rebuilt for the target race: its key loads the new file, beside the source's.
                            if (newKey != null && key == "Files" && dictValue is JsonValue sourceValue &&
                                sourceValue.TryGetValue<string>(out var sourceLocal) && !Path.IsPathRooted(sourceLocal) &&
                                Inside(sourceLocal) is { } sourceFile && keys.BuiltFor(dictKey, sourceFile) is { } built)
                            {
                                produced.Add(Normalize(newKey));
                                task.CustomizationOutputKeys.Add(Normalize(newKey));
                                added[newKey] = built;
                                continue;
                            }
                            if (newKey != null)
                            {
                                if (staying.Contains(Normalize(newKey))) _occupied.Add(Normalize(newKey));
                                produced.Add(Normalize(newKey));
                                task.CustomizationOutputKeys.Add(Normalize(newKey));
                                if (key == "FileSwaps" && SwapCopy(dictKey, dictValue) != null)
                                {
                                    // The target loads the copy of the swapped material instead (see Additions).
                                    if (!keepSource && !keys.IsShared(dictKey))
                                        changes.Add(new JsonFieldChange { JsonPath = $"{path}.{key}[key]", OldValue = dictKey,
                                            ChangeType = JsonChangeTypes.PathKeyRemove });
                                    continue;
                                }
                                if (!isAdded)
                                    changes.Add(new JsonFieldChange { JsonPath = $"{path}.{key}[key]", OldValue = dictKey, NewValue = newKey,
                                        ChangeType = keys.IsShared(dictKey) ? JsonChangeTypes.PathKeyCopy : JsonChangeTypes.PathKey });
                            }

                            if (dictValue is not JsonValue dv || !dv.TryGetValue<string>(out var valueText)) continue;
                            var normalized = Normalize(valueText);
                            string replacement;
                            if (key == "Files")
                                replacement = _renameMap.TryGetValue(normalized, out var mapped) && (newKey != null || !isCopied) ? mapped : valueText;
                            else
                                // Penumbra looks a swap up once and loads what it names from the game, whatever the mod
                                // has at that path, so it stays however the mod's own file moves.
                                replacement = valueText;
                            if (isAdded)
                            {
                                if (newKey != null) added[newKey] = replacement;
                            }
                            else if (replacement != valueText)
                                changes.Add(new JsonFieldChange { JsonPath = $"{path}.{key}[{dictKey}]", OldValue = valueText, NewValue = replacement,
                                    ChangeType = JsonChangeTypes.PathValue });
                            if (newKey != null)
                                foreach (var extra in keys.ExtraTargetVariants(newKey))
                                    variantAdditions[extra] = replacement;
                        }
                        foreach (var (extra, extraValue) in variantAdditions.ToList())
                            if (produced.Contains(Normalize(extra))) variantAdditions.Remove(extra);
                            else
                            {
                                task.CustomizationOutputKeys.Add(Normalize(extra));
                                variantAdditions.Remove(extra);
                                added[extra] = extraValue;
                            }
                        if (added.Count > 0)
                            changes.Add(new JsonFieldChange { JsonPath = path,
                                ChangeType = key == "Files" ? JsonChangeTypes.DependencyFiles : JsonChangeTypes.DependencySwaps,
                                NewValue = added.ToJsonString() });
                        continue;
                    }
                    Walk(value, path + "." + key, changes);
                }
            }
            else if (node is JsonArray array)
                for (var i = 0; i < array.Count; i++) Walk(array[i], $"{path}[{i}]", changes);
            // Beside the source, every other mention of it stays the source's.
            else if (!keepSource && node is JsonValue value && value.TryGetValue<string>(out var text))
            {
                var replacement = CustomizationPaths.Rewrite(text, source, target);
                if (replacement != text)
                    changes.Add(new JsonFieldChange { JsonPath = path, OldValue = text, NewValue = replacement,
                        ChangeType = JsonChangeTypes.PathString });
            }
        }

        // The files a container gets for the target beside those it has: the game's materials its models
        // load, and the copies of those it swaps in.
        private Dictionary<string, string> Additions(JsonObject container)
        {
            var additions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var own = container["Files"] as JsonObject ?? [];
            foreach (var (modelKey, value) in own)
            {
                if (!keys.LoadsTarget(modelKey) || value is not JsonValue v || !v.TryGetValue<string>(out var local)) continue;
                if (Inside(local) is not { } full || !materialDependencies.TryGetValue(full, out var dependencies)) continue;
                foreach (var (gamePath, destination) in dependencies) additions[gamePath] = destination;
            }
            var copies = (container["FileSwaps"] as JsonObject ?? [])
                .Select(s => (Moved: keys.Target(s.Key), Copy: SwapCopy(s.Key, s.Value)))
                .Where(s => s is { Moved: not null, Copy: not null })
                .ToList();
            foreach (var (moved, copy) in copies) additions[moved!] = copy!;
            foreach (var (moved, copy) in copies)
                foreach (var extra in keys.ExtraTargetVariants(moved!))
                    if (!resources.Files.ContainsKey(Normalize(extra)) && !resources.FileSwaps.ContainsKey(Normalize(extra)))
                        additions.TryAdd(extra, copy!);
            if (additions.Count == 0) return additions;

            // The container may have a file at such a path itself. One the conversion moves there is what
            // the source loads, so it stays; one that was there already is another item's.
            foreach (var (ownKey, _) in own)
            {
                var moved = keys.Target(ownKey);
                if (moved != null)
                    foreach (var gamePath in keys.ExtraTargetVariants(moved).Prepend(moved)) additions.Remove(Normalize(gamePath));
                if ((keepSource || moved == null) && additions.Remove(Normalize(ownKey))) _occupied.Add(Normalize(ownKey));
            }
            return additions;
        }

        private string? SwapCopy(string key, JsonNode? swapped)
            => swapped is JsonValue value && value.TryGetValue<string>(out var path)
                ? swapCopies.GetValueOrDefault((Normalize(key), Normalize(path)))
                : null;

        // A manipulation of the source's becomes the target's: edited where it is when converting in
        // place, or copied and the copy added to the same option when the source keeps its own.
        private void Retarget(JsonObject manipulation, string path, List<JsonFieldChange> edits, List<JsonFieldChange> changes)
        {
            if (edits.Count == 0) return;
            if (!keepSource)
            {
                foreach (var edit in edits)
                {
                    edit.JsonPath = $"{path}.Manipulation.{edit.JsonPath}";
                    changes.Add(edit);
                }
                return;
            }

            var copy = (JsonObject)manipulation.DeepClone();
            var fields = (JsonObject)copy["Manipulation"]!;
            foreach (var edit in edits)
                fields[edit.JsonPath] = edit.ChangeType == JsonChangeTypes.NumericId
                    ? JsonValue.Create(int.Parse(edit.NewValue))
                    : JsonValue.Create(edit.NewValue);
            changes.Add(new JsonFieldChange
            {
                JsonPath   = ManipulationsEntry().Replace(path, string.Empty),
                ChangeType = JsonChangeTypes.ManipulationInsert,
                OldValue   = GearManipulations.Describe(manipulation),
                NewValue   = copy.ToJsonString(),
            });
        }

        // Shape (Shp) and attribute (Atr) switches name a hair or face by slot and ID, and the race it is
        // for by GenderRaceCondition. One for this very ID is the converted item's own and moves with it;
        // one without an ID applies to every hair or face of its race, which this conversion is not about.
        // Penumbra compares the ID with the character's own (101 for a Xaela face), not with the model's.
        // Each edit's JsonPath is the field it changes.
        private List<JsonFieldChange> ShapeEdits(JsonObject shape)
        {
            var edits = new List<JsonFieldChange>();
            var slot = source.Kind switch { AssetKind.Hair => "Hair", AssetKind.Face => "Face", _ => null };
            if (slot == null || !string.Equals(Json.GetString(shape["Slot"]), slot, StringComparison.OrdinalIgnoreCase)) return edits;
            if (!Json.TryGetInt(shape["Id"], out var id) || id != source.ModelId) return edits;
            var hasRace = Json.TryGetInt(shape["GenderRaceCondition"], out var race) && race != 0;
            if (hasRace && race != source.GenderRace) return edits;

            if (source.ModelId != target.ModelId)
                edits.Add(IdChange(shape, "Id", source.ModelId.ToString(), target.ModelId.ToString()));
            if (hasRace && source.GenderRace != target.GenderRace)
                edits.Add(IdChange(shape, "GenderRaceCondition", source.GenderRace.ToString(), target.GenderRace.ToString()));
            return edits;
        }

        private List<JsonFieldChange> EstEdits(JsonObject est)
        {
            var edits = new List<JsonFieldChange>();
            if (!Json.TryGetInt(est["SetId"], out var setId) || setId != _modelSource.ModelId) return edits;
            // Hair and face share the same identifier space; the slot tells them apart.
            if (!string.Equals(Json.GetString(est["Slot"]), source.Kind.ToString(), StringComparison.OrdinalIgnoreCase)) return edits;
            if (Json.GetString(est["Race"]) is { } race && !race.Equals(_sourceNames.Race, StringComparison.OrdinalIgnoreCase)) return edits;
            if (Json.GetString(est["Gender"]) is { } gender && !gender.Equals(_sourceNames.Gender, StringComparison.OrdinalIgnoreCase)) return edits;
            if (_modelSource.ModelId != _modelTarget.ModelId)
                edits.Add(IdChange(est, "SetId", _modelSource.ModelId.ToString("D4"), _modelTarget.ModelId.ToString("D4")));
            if (Json.TryGetInt(est["Entry"], out var entry) && skeletonFor((ushort)entry) is { } replacement && replacement != entry)
                edits.Add(IdChange(est, "Entry", entry.ToString(), replacement.ToString()));
            // Only real edits: an unchanged value would count as a failed change at apply time.
            if (est["Race"] is not null && _sourceNames.Race != _targetNames.Race)
                edits.Add(new JsonFieldChange { JsonPath = "Race", OldValue = _sourceNames.Race, NewValue = _targetNames.Race,
                    ChangeType = JsonChangeTypes.PathString });
            if (est["Gender"] is not null && _sourceNames.Gender != _targetNames.Gender)
                edits.Add(new JsonFieldChange { JsonPath = "Gender", OldValue = _sourceNames.Gender, NewValue = _targetNames.Gender,
                    ChangeType = JsonChangeTypes.PathString });
            return edits;
        }

        /// <summary>Another ID in a manipulation's field, written as a number or as text like the one there.</summary>
        private static JsonFieldChange IdChange(JsonObject fields, string field, string oldId, string newId) => new()
        {
            JsonPath   = field,
            ChangeType = fields[field]?.GetValueKind() == JsonValueKind.String ? JsonChangeTypes.NumericIdString : JsonChangeTypes.NumericId,
            OldValue   = oldId,
            NewValue   = newId,
        };
    }

    /// <summary>The end of a manipulation's JSON path that names it within its option.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\.Manipulations\[\d+\]$")]
    private static partial System.Text.RegularExpressions.Regex ManipulationsEntry();
}
