using System;
using System.Collections.Immutable;
using System.IO;
using UniversalModConverter.Core;
using UniversalModConverter.Services.Animations;
using Dalamud.Plugin.Services;

namespace UniversalModConverter.Services;

/// <summary>
/// Reads skeleton files and writes a hair skeleton for another race with the game's Havok
/// runtime. May be called from any thread (planning runs on a background task): the native work
/// is marshalled onto the framework thread.
/// </summary>
internal sealed unsafe class HavokHairSkeletons(IFramework framework)
{
    private const float Tolerance = 1e-5f;

    /// <summary>The main skeleton of a skeleton file.</summary>
    public SkeletonDescription Describe(byte[] sklb) => Run(() => HavokAnimation.DescribeMain(sklb));

    /// <summary>
    /// <paramref name="source"/> with <paramref name="bones"/> as its reference pose, behind the
    /// header of <paramref name="template"/>, a hair skeleton of the race the file is for (Instant
    /// Edit builds its hair skeletons on such a header too). The bones must be the source's, in
    /// its order. The result is read back and must hold them.
    /// </summary>
    public byte[] Write(byte[] source, byte[] template, ImmutableArray<SkeletonBone> bones)
        => Run(() => WriteOnFrameworkThread(source, template, bones));

    private T Run<T>(Func<T> action)
        => framework.IsInFrameworkUpdateThread ? action() : framework.RunOnFrameworkThread(action).GetAwaiter().GetResult();

    private static byte[] WriteOnFrameworkThread(byte[] source, byte[] template, ImmutableArray<SkeletonBone> bones)
    {
        byte[] havok;
        using (var document = new HavokAnimation.Document(SklbEnvelope.ExtractHavok(source)))
        {
            var skeleton = document.Container->Skeletons.Length > 0 ? document.Container->Skeletons[0].ptr : null;
            if (skeleton == null) throw new InvalidDataException("The skeleton file holds no skeleton.");
            var current = HavokAnimation.Describe(skeleton).Bones;
            if (current.Length != bones.Length)
                throw new InvalidDataException($"The skeleton has {current.Length} bones, not {bones.Length}.");
            for (var i = 0; i < bones.Length; i++)
                if (current[i].Name != bones[i].Name || current[i].Parent != bones[i].Parent)
                    throw new InvalidDataException($"The skeleton's bone {i} is {current[i].Name}, not {bones[i].Name}.");
            // The resource owns the pose array; only its values change.
            for (var i = 0; i < bones.Length; i++) skeleton->ReferencePose[i] = HavokAnimation.Transform(bones[i].Reference);
            havok = document.Save();
        }

        byte[] result = [.. template.AsSpan(0, SklbEnvelope.GetHavokOffset(template)), .. havok];
        var written = HavokAnimation.DescribeMain(result).Bones;
        if (written.Length != bones.Length)
            throw new InvalidDataException($"The written skeleton has {written.Length} bones, not {bones.Length}.");
        for (var i = 0; i < bones.Length; i++)
            if (written[i].Name != bones[i].Name || written[i].Parent != bones[i].Parent ||
                !written[i].Reference.Near(bones[i].Reference, Tolerance))
                throw new InvalidDataException($"The written skeleton's bone {i} ({written[i].Name}) does not match {bones[i].Name}.");
        return result;
    }
}
