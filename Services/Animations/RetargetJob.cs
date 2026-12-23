using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using UniversalModConverter.Core;
using FFXIVClientStructs.Havok.Animation.Animation;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using FFXIVClientStructs.Havok.Common.Base.Types;

namespace UniversalModConverter.Services.Animations;

/// <summary>All native state of one retarget. Every member runs on the framework thread.</summary>
internal sealed unsafe class RetargetJob : IDisposable
{
    public const string Root = "n_root";
    private const long BatchMilliseconds = 3;

    private readonly HavokAnimation _havok;
    private readonly HavokAnimation.Arena _arena = new();
    private readonly HavokAnimation.Document _document;
    private readonly SkeletonDescription _source;
    private readonly bool _convertsRace;
    private readonly hkaSkeleton* _sourceSkeleton;
    private SkeletonDescription? _target;
    private hkaSkeleton* _targetSkeleton;
    private readonly List<Clip> _clips = [];
    private readonly string[] _originalPrints;
    private readonly bool[] _moving;
    private HavokAnimation.Document? _verification;
    private int _clip;

    public RetargetJob(HavokAnimation havok, PapFile pap, IReadOnlyList<int> bindings, SkeletonDescription source, bool convertsRace)
    {
        _havok = havok;
        _source = source;
        _convertsRace = convertsRace;
        _moving = new bool[source.Bones.Length];
        try
        {
            _document = new HavokAnimation.Document(pap.Havok);
            var container = _document.Container;
            _originalPrints = Enumerable.Range(0, container->Bindings.Length)
                .Select(i => HavokAnimation.Fingerprint(container->Bindings[i].ptr)).ToArray();
            foreach (var index in bindings)
                if (index >= container->Bindings.Length || index >= container->Animations.Length ||
                    container->Animations[index].ptr != container->Bindings[index].ptr->Animation.ptr)
                    throw new InvalidDataException("The file's animation list and binding list disagree.");
            if (pap.Entries.Any(e => !e.IsBody))
                Details.Add($"{pap.Entries.Count(e => !e.IsBody)} facial animation(s) are kept unchanged; they use the face skeleton.");

            _sourceSkeleton = HavokAnimation.Materialize(source, _arena);
            foreach (var index in bindings)
                _clips.Add(new Clip(this, index, container->Bindings[index].ptr));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public List<string> Notes { get; } = [];

    /// <summary>See <see cref="RetargetedPap.Details"/>.</summary>
    public List<string> Details { get; } = [];

    public bool HadCompressedSource => _clips.Any(c => c.Compressed);

    /// <summary>The source bones some frame moves away from their reference pose, by name (see <see cref="ScanBatch"/>).</summary>
    public IReadOnlySet<string> MovingBones()
        => Enumerable.Range(0, _moving.Length).Where(i => _moving[i]).Select(i => _source.Bones[i].Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>Samples the source frames to find the bones that move; true once every clip is done.</summary>
    public bool ScanBatch()
    {
        if (!Batch(clip => clip.ScanNext(_moving))) return false;
        _clip = 0;
        return true;
    }

    /// <summary>Target bones the rebuilt animation leaves without a track, at rest (see <see cref="SkeletonMatcher.UnportableBones"/>).</summary>
    private readonly HashSet<int> _untracked = [];

    /// <summary>The untracked target bones whose source bone moves, by name; n_root, which the game never plays, is not one.</summary>
    public SortedSet<string> HeldAtRest { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Sets the skeleton to rebuild for; sampling (see <see cref="SampleBatch"/>) moves every
    /// frame onto it, except for the bones of <paramref name="untracked"/>, which stay at rest.
    /// </summary>
    public void Target(SkeletonDescription target, IReadOnlySet<string> untracked)
    {
        _target = target;
        _untracked.Clear();
        _untracked.UnionWith(Enumerable.Range(0, target.Bones.Length).Where(i => untracked.Contains(target.Bones[i].Name)));
        // Measured on the source (see ScanBatch): a race conversion leaves tracked bones off the target's rest even where
        // the source never moves them, so the rebuilt pose can't tell.
        HeldAtRest.Clear();
        foreach (var i in _untracked)
            if (target.Bones[i].Name is var name && name != Root && _source.IndexOf(name) is var s and >= 0 && _moving[s])
                HeldAtRest.Add(name);
        _targetSkeleton = HavokAnimation.Materialize(target, _arena);
        foreach (var clip in _clips) clip.Target();
        _clip = 0;
    }

    /// <summary>Saving the unchanged file must reproduce every animation exactly, or the output could not be trusted.</summary>
    public void CheckRoundTrip()
    {
        using var check = new HavokAnimation.Document(_document.Save());
        if (check.Container->Bindings.Length != _originalPrints.Length)
            throw new InvalidDataException("Saving the unchanged animation changed its animation count.");
        for (var i = 0; i < _originalPrints.Length; i++)
            if (HavokAnimation.Fingerprint(check.Container->Bindings[i].ptr) != _originalPrints[i])
                throw new InvalidDataException("Saving the unchanged animation changed it; it cannot be rebuilt safely.");
    }

    public bool SampleBatch() => Batch(clip => clip.SampleNext());

    public byte[] Build(bool compress)
    {
        foreach (var clip in _clips) clip.Build(compress);
        return _document.Save();
    }

    public void BeginValidation(byte[] saved)
    {
        _verification?.Dispose();
        _verification = new HavokAnimation.Document(saved);
        var container = _verification.Container;
        if (container->Bindings.Length != _originalPrints.Length)
            throw new InvalidDataException("Rebuilding changed the number of animations.");
        var rebuilt = _clips.Select(c => c.Index).ToHashSet();
        for (var i = 0; i < _originalPrints.Length; i++)
            if (!rebuilt.Contains(i) && HavokAnimation.Fingerprint(container->Bindings[i].ptr) != _originalPrints[i])
                throw new InvalidDataException("Rebuilding changed a facial animation.");
        foreach (var clip in _clips) clip.BeginValidation(container->Bindings[clip.Index].ptr);
        _clip = 0;
    }

    public bool ValidateBatch() => Batch(clip => clip.ValidateNext());

    /// <summary>
    /// Goes on through the clips for a few milliseconds, a frame at a time; true once every clip is done.
    /// <paramref name="next"/> takes the next frame of a clip and returns false when it has none left.
    /// </summary>
    private bool Batch(Func<Clip, bool> next)
    {
        var watch = Stopwatch.StartNew();
        while (_clip < _clips.Count && watch.ElapsedMilliseconds < BatchMilliseconds)
        {
            if (next(_clips[_clip])) continue;
            _clip++;
        }
        return _clip >= _clips.Count;
    }

    public void Dispose()
    {
        foreach (var clip in _clips) clip.Dispose();
        _clips.Clear();
        _verification?.Dispose();
        _verification = null;
        _document?.Dispose();
        _arena.Dispose();
    }

    /// <summary>One body animation: its samples on the source skeleton and its rebuilt replacement.</summary>
    private sealed class Clip : IDisposable
    {
        private readonly RetargetJob _job;
        private readonly hkaAnimationBinding* _binding;
        private readonly hkaAnimation* _animation;
        private readonly sbyte _blendHint;
        private readonly short[] _tracks;
        private readonly short[] _floatSlots;
        private readonly short[] _partitions;
        private readonly int _frames;
        private readonly float _duration;
        private readonly List<BoneTransform[]> _expected = [];
        private readonly List<float[]> _expectedFloats = [];
        private readonly List<float[]> _rawFloats = [];
        private readonly HashSet<int> _affected = [];
        private HavokAnimation.Sampler? _sampler, _rawSampler, _verifier;
        private hkaAnimation* _compressed;
        private bool _replaced, _outputCompressed;
        private int _scanned, _frame;

        public Clip(RetargetJob job, int index, hkaAnimationBinding* binding)
        {
            _job = job;
            Index = index;
            _binding = binding;
            _animation = binding->Animation.ptr;
            _blendHint = binding->BlendHint.Storage;
            _tracks = new ReadOnlySpan<short>(binding->TransformTrackToBoneIndices.Data, binding->TransformTrackToBoneIndices.Length).ToArray();
            _floatSlots = new ReadOnlySpan<short>(binding->FloatTrackToFloatSlotIndices.Data, binding->FloatTrackToFloatSlotIndices.Length).ToArray();
            _partitions = new ReadOnlySpan<short>(binding->PartitionIndices.Data, binding->PartitionIndices.Length).ToArray();
            Compressed = _animation->Type != hkaAnimation.AnimationType.InterleavedAnimation;
            _duration = _animation->Duration;
            _frames = HavokAnimation.SampleCount(_duration, HavokAnimation.SourceFrameCount(_animation));

            _sampler = new HavokAnimation.Sampler(job._sourceSkeleton, binding);
            // Additive animations sample onto the reference pose; their float tracks are
            // stored raw, so they are also read without blending.
            var raw = job._arena.CopyBinding(binding);
            raw->BlendHint.Storage = 0;
            _rawSampler = new HavokAnimation.Sampler(job._sourceSkeleton, raw);
        }

        public int Index { get; }

        public bool Compressed { get; }

        public SkeletonRetarget? Retarget { get; private set; }

        private float Time(int frame) => frame == _frames - 1 ? _duration : _duration * frame / Math.Max(1, _frames - 1);

        /// <summary>Samples the next frame and marks the bones it moves; false when every frame is done.</summary>
        public bool ScanNext(bool[] moving)
        {
            if (_scanned >= _frames) return false;
            _sampler!.Sample(Time(_scanned));
            var bones = _job._source.Bones;
            for (var i = 0; i < _sampler.BoneCount; i++)
                if (!moving[i] && SkeletonMatcher.Moves(HavokAnimation.Transform(_sampler.Transforms[i]), bones[i].Reference))
                    moving[i] = true;
            _scanned++;
            return true;
        }

        /// <summary>Prepares moving the frames onto the job's target skeleton.</summary>
        public void Target()
        {
            var target = _job._target!;
            Retarget = new SkeletonRetarget(_job._source, target, _floatSlots, _partitions, _tracks, _job._convertsRace, _blendHint);
            var perFrame = (long)target.Bones.Length * sizeof(hkQsTransformf) + (target.FloatNames.Length + _floatSlots.Length) * 4L;
            if (_frames * perFrame > PapFile.MaxFileSize) throw new InvalidDataException("The animation is too long to rebuild.");
        }

        /// <summary>Samples the next frame and moves it onto the target skeleton; false when every frame is done.</summary>
        public bool SampleNext()
        {
            if (_frame >= _frames) return false;
            var time = Time(_frame);
            _sampler!.Sample(time);
            _rawSampler!.Sample(time);
            var source = new BoneTransform[_sampler.BoneCount];
            for (var i = 0; i < source.Length; i++) source[i] = HavokAnimation.Transform(_sampler.Transforms[i]);
            var pose = Retarget!.Map(source);
            var target = _job._target!;
            for (var i = 0; i < pose.Length; i++)
            {
                if (!pose[i].IsFinite) throw new InvalidDataException($"Retargeting produced an invalid pose for {target.Bones[i].Name}.");
                if (_job._untracked.Contains(i)) pose[i] = target.Bones[i].Reference;
                // Keep quaternions on one hemisphere so interpolation takes the short way.
                if (_frame > 0 && Quaternion.Dot(_expected[^1][i].Rotation, pose[i].Rotation) < 0)
                    pose[i] = pose[i] with { Rotation = Quaternion.Negate(pose[i].Rotation) };
                if (!pose[i].Near(target.Bones[i].Reference, 1e-6f)) _affected.Add(i);
            }
            _expected.Add(pose);

            var floats = target.ReferenceFloats.ToArray();
            for (var t = 0; t < _floatSlots.Length; t++)
                floats[Retarget.FloatMap[t]] = SkeletonRetarget.MapFloat(_sampler.Floats[_floatSlots[t]],
                    _job._source.ReferenceFloats[_floatSlots[t]], target.ReferenceFloats[Retarget.FloatMap[t]], _blendHint);
            _expectedFloats.Add(floats);
            _rawFloats.Add(_floatSlots.Select(slot => _rawSampler.Floats[slot]).ToArray());
            _frame++;
            return true;
        }

        public void Build(bool compress)
        {
            Restore();
            var target = _job._target!;
            var tracks = Retarget!.MapTracks(_tracks).ToList();
            tracks.AddRange(_affected.Order().Where(i => !tracks.Contains((short)i)).Select(i => (short)i));
            // A track at one of these indices would move another bone on most players' skeletons.
            tracks.RemoveAll(t => _job._untracked.Contains(t));
            // A binding needs a track; never n_root's (see Root).
            if (tracks.Count == 0)
                tracks.Add((short)Enumerable.Range(0, target.Bones.Length).First(i => !_job._untracked.Contains(i)));

            var arena = _job._arena;
            var interleaved = arena.Alloc<HavokAnimation.Interleaved>();
            _job._havok.InitializeInterleaved(interleaved, _animation);
            interleaved->Animation.Duration = _duration;
            interleaved->Animation.NumberOfTransformTracks = tracks.Count;
            interleaved->Animation.NumberOfFloatTracks = _floatSlots.Length;
            interleaved->Transforms = arena.Array<hkQsTransformf>(checked(_frames * tracks.Count));
            interleaved->Floats = arena.Array<float>(checked(_frames * _floatSlots.Length));
            for (var f = 0; f < _frames; f++)
            {
                for (var t = 0; t < tracks.Count; t++)
                    interleaved->Transforms[f * tracks.Count + t] = HavokAnimation.Transform(
                        SkeletonRetarget.Encode(_expected[f][tracks[t]], target.Bones[tracks[t]].Reference, _blendHint));
                for (var t = 0; t < _floatSlots.Length; t++)
                    interleaved->Floats[f * _floatSlots.Length + t] = _rawFloats[f][t];
            }

            var binding = arena.CopyBinding(_binding);
            binding->OriginalSkeletonName = arena.String(target.Name);
            binding->TransformTrackToBoneIndices = arena.Copy<short>(tracks.ToArray());
            binding->FloatTrackToFloatSlotIndices = arena.Copy<short>(Retarget.FloatMap);
            binding->PartitionIndices = arena.Copy<short>(Retarget.PartitionMap);

            hkaAnimation* final = &interleaved->Animation;
            _outputCompressed = compress && Compressed;
            if (_outputCompressed)
            {
                // Compress only the tracks; the original's annotations and root motion are
                // attached afterwards and stay owned by the loaded file.
                interleaved->Animation.ExtractedMotion = default;
                interleaved->Animation.AnnotationTracks = default;
                final = _compressed = _job._havok.Compress(arena, interleaved);
            }
            final->ExtractedMotion = _animation->ExtractedMotion;
            final->AnnotationTracks = _animation->AnnotationTracks;
            binding->Animation = new hkRefPtr<hkaAnimation> { ptr = final };

            var container = _job._document.Container;
            container->Animations[Index] = new hkRefPtr<hkaAnimation> { ptr = final };
            container->Bindings[Index] = new hkRefPtr<hkaAnimationBinding> { ptr = binding };
            _replaced = true;
        }

        public void BeginValidation(hkaAnimationBinding* rebuilt)
        {
            if (rebuilt->Animation.ptr->Duration != _duration || rebuilt->BlendHint.Storage != _blendHint ||
                rebuilt->Animation.ptr->NumberOfFloatTracks != _floatSlots.Length ||
                rebuilt->Animation.ptr->AnnotationTracks.Length != _animation->AnnotationTracks.Length)
                throw new InvalidDataException("Rebuilding changed the animation's length, blending or annotations.");
            _verifier?.Dispose();
            _verifier = new HavokAnimation.Sampler(_job._targetSkeleton, rebuilt);
            _frame = 0;
        }

        /// <summary>Decodes the next frame of the rebuilt animation and compares it; false when done.</summary>
        public bool ValidateNext()
        {
            if (_frame >= _frames) return false;
            _verifier!.Sample(Time(_frame));
            var positionTolerance = _outputCompressed ? 0.01f : 0.002f;
            var rotationTolerance = _outputCompressed ? 0.001f : 0.0002f;
            var target = _job._target!;
            for (var i = 0; i < _verifier.BoneCount; i++)
            {
                var actual = HavokAnimation.Transform(_verifier.Transforms[i]);
                var expected = _expected[_frame][i];
                if (Vector3.Distance(actual.Position, expected.Position) > positionTolerance ||
                    Vector3.Distance(actual.Scale, expected.Scale) > positionTolerance ||
                    1 - Math.Abs(Quaternion.Dot(Quaternion.Normalize(actual.Rotation), Quaternion.Normalize(expected.Rotation))) > rotationTolerance)
                    throw new InvalidDataException($"frame {_frame}, bone {target.Bones[i].Name} differs after rebuilding");
            }
            for (var i = 0; i < _verifier.FloatCount; i++)
                if (!float.IsFinite(_verifier.Floats[i]) || Math.Abs(_verifier.Floats[i] - _expectedFloats[_frame][i]) > positionTolerance)
                    throw new InvalidDataException($"frame {_frame}, float channel {target.FloatNames[i]} differs after rebuilding");
            _frame++;
            return true;
        }

        /// <summary>Puts the original animation back so the loaded file owns only its own objects.</summary>
        private void Restore()
        {
            _verifier?.Dispose();
            _verifier = null;
            if (_replaced)
            {
                var container = _job._document.Container;
                container->Animations[Index] = new hkRefPtr<hkaAnimation> { ptr = _animation };
                container->Bindings[Index] = new hkRefPtr<hkaAnimationBinding> { ptr = _binding };
                _replaced = false;
            }
            if (_compressed != null)
            {
                // These point into the original file, which keeps ownership.
                _compressed->ExtractedMotion = default;
                _compressed->AnnotationTracks = default;
                _compressed->VirtDtor(0);
                _compressed = null;
            }
        }

        public void Dispose()
        {
            Restore();
            _rawSampler?.Dispose();
            _rawSampler = null;
            _sampler?.Dispose();
            _sampler = null;
        }
    }
}
