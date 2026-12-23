using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using UniversalModConverter.Core;
using Dalamud.Plugin.Services;

namespace UniversalModConverter.Services.Animations;

/// <summary>
/// Reads skeleton files and writes a hair skeleton for another race with the game's Havok
/// runtime. May be called from any thread (planning runs on a background task): the native work
/// is marshalled onto the framework thread, and only managed data comes back.
/// </summary>
internal sealed unsafe class HavokSkeletonFiles(IFramework framework) : ISkeletonHierarchyReader, IHairSkeletonFiles
{
    private const float Tolerance = 1e-5f;

    public BoneHierarchy Read(ReadOnlyMemory<byte> sklbBytes) => Run(() => ReadHierarchy(sklbBytes));

    public SkeletonDescription Describe(byte[] sklb) => Run(() => HavokAnimation.DescribeMain(sklb));

    /// <remarks>The result is read back and must hold the bones.</remarks>
    public byte[] Write(byte[] source, byte[] template, ImmutableArray<SkeletonBone> bones)
        => Run(() => WriteOnFrameworkThread(source, template, bones));

    private T Run<T>(Func<T> action)
        => framework.IsInFrameworkUpdateThread ? action() : framework.RunOnFrameworkThread(action).GetAwaiter().GetResult();

    /// <summary>
    /// The parents of the main skeleton's bones. <see cref="HavokAnimation.DescribeMain"/> also refuses bones stored
    /// before their parent and damaged reference poses, which the hierarchy does not depend on.
    /// </summary>
    private static BoneHierarchy ReadHierarchy(ReadOnlyMemory<byte> sklbBytes)
    {
        using var document = new HavokAnimation.Document(SklbEnvelope.ExtractHavok(sklbBytes.Span));
        if (document.Container->Skeletons.Length == 0) throw new InvalidDataException("SKLB contains no animation skeleton.");
        var skeleton = document.Container->Skeletons[0].ptr;
        if (skeleton == null || skeleton->Bones.Length <= 0 || skeleton->Bones.Length > 16_384 ||
            skeleton->Bones.Data == null || skeleton->ParentIndices.Data == null ||
            skeleton->ParentIndices.Length != skeleton->Bones.Length)
            throw new InvalidDataException("SKLB skeleton bone arrays are invalid.");

        var names = new string[skeleton->Bones.Length];
        for (var index = 0; index < names.Length; index++)
            names[index] = skeleton->Bones[index].Name.String
                ?? throw new InvalidDataException($"SKLB bone {index} has no name.");

        var parents = new Dictionary<string, string?>(names.Length, StringComparer.Ordinal);
        for (var index = 0; index < names.Length; index++)
        {
            var parentIndex = skeleton->ParentIndices[index];
            if (parentIndex < -1 || parentIndex >= names.Length)
                throw new InvalidDataException($"SKLB bone '{names[index]}' has invalid parent {parentIndex}.");
            if (!parents.TryAdd(names[index], parentIndex < 0 ? null : names[parentIndex]))
                throw new InvalidDataException($"SKLB contains duplicate bone '{names[index]}'.");
        }
        return new BoneHierarchy(parents);
    }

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
