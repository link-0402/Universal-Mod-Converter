using System.Collections.Immutable;
using System.Security.Cryptography;

namespace UniversalModConverter.Core;

/// <summary>Rebuilds a PAP's body animations for another race's skeleton.</summary>
public interface IAnimationRetargeter
{
    /// <summary>Why retargeting cannot run in this game build, or null.</summary>
    string? UnavailableReason { get; }

    RetargetedPap Retarget(RetargetRequest request);
}

/// <summary>A race's base skeleton the converted mod itself replaces, and the option it is in.</summary>
public sealed record ModSkeleton(ushort Race, string Label, byte[] Bytes);

/// <summary>
/// One PAP to rebuild: made for <see cref="SourceRace"/>, rebuilt for <see cref="TargetRace"/>.
/// The retargeter finds the skeletons itself (see <see cref="SkeletonMatcher"/>); those the mod
/// replaces (<see cref="ModSkeletons"/>) are among them, and one it has for the target race is
/// the one the result plays on.
/// </summary>
public sealed record RetargetRequest(byte[] Pap, ushort SourceRace, ushort TargetRace)
{
    public ImmutableArray<ModSkeleton> ModSkeletons { get; init; } = [];

    /// <summary>The skeleton parent of a race, for finding the skeletons it inherits.</summary>
    public Func<ushort, ushort?> ParentRace { get; init; } = _ => null;
}

/// <param name="Source">
/// The skeleton the animation was found to be made for, in words, when it is not the game's own
/// for its race: "the Miqo'te Female skeleton from IVCS (168 bones)". Said once per file.
/// </param>
public sealed record RetargetedPap(byte[] Bytes, ImmutableArray<string> Notes, string? Source = null)
{
    /// <summary>What was done that changes nothing about how the animation looks, for the technical details.</summary>
    public ImmutableArray<string> Details { get; init; } = [];
}

/// <summary>A file the plan produces, used to verify the published mod.</summary>
public sealed record AnimationOutput(string Scope, string GamePath, string Local, string Hash);
public sealed class AnimationConversionPlan : ModFilePlan
{
    internal AnimationConversionPlan(AnimationConversionRequest request, PenumbraMod result) : base(result)
    {
        Request = request;
    }

    public AnimationConversionRequest Request { get; }

    public override ConversionOutputMode Mode => Request.Mode;

    public List<AnimationOutput> Outputs { get; } = [];

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}

/// <summary>Checks a published animation conversion: every planned output resolves to the planned bytes.</summary>
public static class AnimationConversionVerifier
{
    public static List<VerificationIssue> Verify(string modDirectory, AnimationConversionPlan plan)
    {
        var issues = new List<VerificationIssue>();
        var mod = PenumbraMod.Load(modDirectory);
        var mapped = mod.Containers.SelectMany(c => c.FileEntries().Select(e => (Path: GamePath.Normalize(e.Key), Local: GamePath.NormalizeLocal(e.Local))))
            .ToHashSet();
        // Races that share a file each have an output for it; it is read once for all of them.
        var read = new Dictionary<(string Local, bool Timeline), (string? Hash, string? Problem)>();
        foreach (var output in plan.Outputs)
        {
            if (!mapped.Contains((output.GamePath, GamePath.NormalizeLocal(output.Local))))
            {
                issues.Add(new VerificationIssue(true, $"{output.Scope}: {output.GamePath} does not point to {output.Local}."));
                continue;
            }
            var full = PathSafety.ResolveRelative(modDirectory, GamePath.ToLocal(output.Local));
            var key = (GamePath.NormalizeLocal(output.Local), output.GamePath.EndsWith(".tmb", StringComparison.Ordinal));
            if (!read.TryGetValue(key, out var file)) read[key] = file = Read(full, timeline: key.Item2);
            if (file.Hash == null)
            {
                issues.Add(new VerificationIssue(true, $"{output.Local} (for {output.GamePath}) does not exist."));
                continue;
            }
            if (file.Hash != output.Hash) issues.Add(new VerificationIssue(true, $"{output.Local} differs from the previewed output."));
            if (file.Problem != null) issues.Add(new VerificationIssue(true, $"{output.Local} cannot be read: {file.Problem}"));
        }
        return issues;
    }

    /// <summary>A file's hash, null when it does not exist, and why it is no PAP or timeline, if it isn't.</summary>
    private static (string? Hash, string? Problem) Read(string file, bool timeline)
    {
        if (!File.Exists(file)) return (null, null);
        var bytes = File.ReadAllBytes(file);
        string? problem = null;
        try
        {
            if (timeline) _ = TmbTimeline.Parse(bytes);
            else _ = new PapFile(bytes);
        }
        catch (InvalidDataException ex) { problem = ex.Message; }
        return (AnimationConversionPlan.Hash(bytes), problem);
    }
}
