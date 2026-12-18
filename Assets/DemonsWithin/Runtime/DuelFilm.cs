using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    // A film contains final visual poses, not inputs. Seeking never steps combat or the planner.
    internal sealed class DuelFilm
    {
        internal const int Limit = 3;
        private const int OriginalFormat = 0x314D5744; // DWM1
        private const int ReasonsFormat = 0x324D5744;
        private const int LessonsFormat = 0x334D5744;
        private const int Format = 0x344D5744; // DWM4 can verify that both actions used the same asset.
        private const int MetadataBytes = 139;
        private bool hasReasons, hasLessons, hasActions;
        private const int MaxSamples = 4500;
        private const int MaxBones = 2048;
        private const int MaxBytes = 24 * 1024 * 1024;

        internal sealed class Frame
        {
            internal float time, fov;
            internal Pose left, right, camera;
            internal int hpLeft, hpRight;
            internal FighterPhase stateLeft, stateRight;
            internal byte hidden;
            internal DuelTacticMove intent;
            internal int node;
            internal StrikeResult hitLeft, hitRight;
            internal DuelSlideSource slide;
            internal OpponentTactic tactic;
            internal int demonstration, learnedFrom, exampleNumber;
            internal int step, sourceLaunch;
            internal ushort leftAction, rightAction;
            internal byte leftForm;
            internal MoveKind leftKind;
            internal DuelTacticMove imitation;
            internal byte[] joints;
            internal bool Highlight => hitLeft != StrikeResult.None || hitRight != StrikeResult.None;
        }

        internal enum MoveKind : byte { Idle, Ground, Launch, Air, Dive, Thrust, Delayed, Blink, Slide }

        // File-local identities. A key is assigned to an actual action asset,
        // never inferred from matching pose names, goals, timing, or damage.
        private readonly Dictionary<DuelActionAsset, ushort> actionIds = new();
        internal ushort ActionId(DuelActionAsset action)
        {
            if (action == null) return 0;
            if (actionIds.TryGetValue(action, out ushort id)) return id;
            if (actionIds.Count >= ushort.MaxValue) return 0;
            id = (ushort)(actionIds.Count + 1);
            actionIds.Add(action, id);
            return id;
        }

        internal static MoveKind Describe(DuelActionAsset action) => action == null ? MoveKind.Idle :
            action.Action == DuelAction.AirDive ? MoveKind.Dive :
            action.Space == ActionSpace.GroundLaunch ? MoveKind.Launch :
            action.Space == ActionSpace.Air ? MoveKind.Air :
            action.IsThrust ? MoveKind.Thrust :
            action.Action == DuelAction.Delayed ? MoveKind.Delayed :
            action.Action == DuelAction.BlinkStrike ? MoveKind.Blink : MoveKind.Ground;

        // Use a stable traversal of the model, including skirt and hair bones.
        // Track translations for the avatar attachments and the entire chain to the hips.
        internal sealed class Skeleton
        {
            private readonly List<Transform> joints = new();
            private readonly List<Transform> translations = new();
            private readonly int leftJoints, leftTranslations;
            private uint signature = 2166136261u;
            internal uint Signature => signature;
            internal int Size => joints.Count * 8 + translations.Count * 12;

            internal Skeleton(DuelFighter left, DuelFighter right)
            {
                Add(left);
                leftJoints = joints.Count;
                leftTranslations = translations.Count;
                Add(right);
                if (joints.Count > MaxBones || translations.Count > 128)
                    throw new InvalidDataException("Unsupported replay skeleton");
            }

            private void Add(DuelFighter fighter)
            {
                var animator = fighter.GetComponentInChildren<FighterPresentation>().VisualAnimator;
                var root = animator.transform;
                var used = new HashSet<Transform>();
                var moved = new HashSet<Transform>();
                void Include(Transform t, bool translated)
                {
                    while (t != null && t != fighter.transform)
                    {
                        if (translated) moved.Add(t);
                        used.Add(t);
                        t = t.parent;
                    }
                }
                Include(root, true);
                if (animator.isHuman)
                    Include(animator.GetBoneTransform(HumanBodyBones.Hips), true);
                foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    foreach (var bone in skin.bones) Include(bone, false);
                // Hash names and hierarchy, never instance IDs or process-randomized string hashes.
                void Visit(Transform t)
                {
                    foreach (Transform child in t)
                    {
                        if (!used.Contains(child)) continue;
                        joints.Add(child);
                        foreach (char c in child.name) Mix(c);
                        Mix(moved.Contains(child) ? 1u : 2u);
                        if (moved.Contains(child)) translations.Add(child);
                        Visit(child);
                        Mix(3);
                    }
                }
                Visit(fighter.transform);
                Mix(4);
            }

            private void Mix(uint c) => signature = unchecked((signature ^ c) * 16777619u);

            internal void Capture(byte[] buffer)
            {
                int i = 0;
                foreach (var t in joints)
                {
                    var q = t.localRotation;
                    Put(q.x); Put(q.y); Put(q.z); Put(q.w);
                }
                foreach (var t in translations)
                {
                    var p = t.localPosition;
                    Float(p.x); Float(p.y); Float(p.z);
                }
                void Put(float x)
                {
                    int value = Mathf.RoundToInt(x * 32767f);
                    buffer[i++] = (byte)value;
                    buffer[i++] = (byte)(value >> 8);
                }
                void Float(float x)
                {
                    int value = BitConverter.SingleToInt32Bits(x);
                    for (int shift = 0; shift < 32; shift += 8) buffer[i++] = (byte)(value >> shift);
                }
            }

            internal void Apply(byte[] a, byte[] b, float t) => ApplyPair(a,b,t,a,b,t);

            // Both streams are original samples. Each keeps the actor's own
            // bones, clothing, root offsets and interpolation clock.
            internal void ApplyPair(byte[] a, byte[] b, float t, byte[] c, byte[] d, float u)
            {
                int i = 0;
                for (int n = 0; n < joints.Count; n++)
                {
                    joints[n].localRotation = n < leftJoints ?
                        Quaternion.Slerp(ReadRotation(a, i), ReadRotation(b, i), t) :
                        Quaternion.Slerp(ReadRotation(c, i), ReadRotation(d, i), u);
                    i += 8;
                }
                for (int n = 0; n < translations.Count; n++)
                {
                    translations[n].localPosition = n < leftTranslations ?
                        Vector3.Lerp(ReadPosition(a, i), ReadPosition(b, i), t) :
                        Vector3.Lerp(ReadPosition(c, i), ReadPosition(d, i), u);
                    i += 12;
                }
            }

            private static float Part(byte[] v, int i) => (short)(v[i] | v[i + 1] << 8) / 32767f;
            private static Quaternion ReadRotation(byte[] v, int i) =>
                new Quaternion(Part(v,i), Part(v,i+2), Part(v,i+4), Part(v,i+6)).normalized;
            private static Vector3 ReadPosition(byte[] v, int i) =>
                new(BitConverter.ToSingle(v,i), BitConverter.ToSingle(v,i+4), BitConverter.ToSingle(v,i+8));
        }

        internal sealed class Entry
        {
            internal string path;
            internal DateTime date;
            internal bool bots, complete, clipped, demo;
            internal int left, right;
            internal float duration;
            internal bool EchoDemo => demo && Path.GetFileName(path) == "Echo.dwm";
            internal string DemoTitle => Path.GetFileName(path) switch
            {
                "Echo.dwm" => "空连回敬",
                "Bait.dwm" => "后撤诱招",
                _ => "连招模仿"
            };
            internal string Result => !complete ? "未结束" : left == right ? "平局" :
                bots ? left > right ? "左方胜" : "右方胜" : left > right ? "胜利" : "落败";
        }

        internal readonly Entry info = new();
        internal readonly List<Frame> frames = new();
        internal int maxLeft, maxRight;
        private int head, capacity, stride;
        private uint signature;
        private static string Folder
        {
            get
            {
#if DEMONS_FILM_CHECK && UNITY_STANDALONE_WIN
                if (DuelFilmCheck.Output != null) return Path.Combine(DuelFilmCheck.Output, "Replays");
#endif
                return Path.Combine(Application.persistentDataPath, "Replays");
            }
        }
        private DuelFilm() { }

        internal DuelFilm(Skeleton rig, bool bots, int left, int right)
        {
            signature = rig.Signature;
            stride = rig.Size;
            capacity = Mathf.Min(MaxSamples, MaxBytes / (stride + MetadataBytes));
            info.bots = bots;
            maxLeft = left;
            maxRight = right;
        }

        internal Frame Append()
        {
            if (frames.Count < capacity)
            {
                var frame = new Frame { joints = new byte[stride] };
                frames.Add(frame);
                return frame;
            }
            info.clipped = true;
            var recycled = frames[head];
            head = (head + 1) % capacity;
            return recycled;
        }

        internal static List<Entry> ListFilms(bool demosOnly = false) => ListFilms(Folder, demosOnly);

        private static List<Entry> ListFilms(string folder, bool demosOnly)
        {
            var entries = new List<Entry>();
            try
            {
                if (!demosOnly && Directory.Exists(folder))
                    foreach (string path in Directory.GetFiles(folder, "*.dwm"))
                    {
                        ReadEntry(path, false);
                    }
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                if (demosOnly)
                {
                    foreach (string name in new[] { "Echo.dwm", "Sample.dwm", "Bait.dwm" })
                    {
                        var demo = Path.Combine(Path.GetDirectoryName(Application.dataPath), name);
                        if (File.Exists(demo)) ReadEntry(demo, true);
                    }
                }
#endif
            }
            catch (Exception e) { Debug.LogWarning(e.Message); }
            entries.Sort((a, b) => b.date.CompareTo(a.date));
            return entries;

            void ReadEntry(string path, bool demo)
            {
                try
                {
                    using var reader = new BinaryReader(File.OpenRead(path));
                    var film = new DuelFilm();
                    film.ReadHeader(reader, path);
                    film.info.demo = demo;
                    entries.Add(film.info);
                }
                catch (Exception e) { Debug.LogWarning("Replay skipped: " + e.Message); }
            }
        }

        // Once recording ends, index the same contiguous window that a
        // subsequent load will see. No joint buffer needs to be duplicated.
        internal void CloseRing()
        {
            if (head == 0) return;
            frames.Reverse(0, head);
            frames.Reverse(head, frames.Count - head);
            frames.Reverse();
            head = 0;
        }

        internal string Save(bool complete) => WriteRecording(Folder, complete);

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        internal System.Threading.Tasks.Task<string> SaveInBackground(bool complete)
        {
            // Resolve Unity's persistentDataPath on the gameplay thread. The
            // closed ring is immutable. Only the worker writes and rotates it.
            string folder = Folder;
            return System.Threading.Tasks.Task.Run(() => WriteRecording(folder, complete));
        }
#endif

        private string WriteRecording(string folder, bool complete)
        {
            int count = frames.Count;
            if (count < 2) return null;
            var last = frames[(head + count - 1) % count];
            float first = frames[head].time;
            if (last.time - first < 1f && !complete) return null;
            Directory.CreateDirectory(folder);
            var now = DateTime.UtcNow;
            string path = Path.Combine(folder, now.Ticks + ".dwm");
            using (var stream = new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 65536, FileOptions.SequentialScan))
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8))
            {
                writer.Write(Format);
                writer.Write(now.Ticks);
                writer.Write(info.bots); writer.Write(complete); writer.Write(info.clipped);
                writer.Write(last.hpLeft); writer.Write(last.hpRight); writer.Write(last.time - first);
                writer.Write(maxLeft); writer.Write(maxRight);
                writer.Write(signature); writer.Write(stride); writer.Write(count);
                for (int i = 0; i < count; i++)
                {
                    Frame f = frames[(head+i)%count];
                    writer.Write(f.time-first); writer.Write(f.fov);
                    WritePose(writer, f.left); WritePose(writer, f.right); WritePose(writer, f.camera);
                    writer.Write(f.hpLeft); writer.Write(f.hpRight);
                    writer.Write((byte)f.stateLeft); writer.Write((byte)f.stateRight);
                    writer.Write(f.hidden); writer.Write((byte)f.intent);
                    writer.Write(f.node); writer.Write((byte)f.hitLeft); writer.Write((byte)f.hitRight);
                    writer.Write((byte)f.slide); writer.Write((byte)f.tactic);
                    writer.Write(f.demonstration); writer.Write(f.learnedFrom);
                    writer.Write(f.exampleNumber); writer.Write((byte)f.imitation);
                    writer.Write(f.step); writer.Write(f.leftAction); writer.Write(f.rightAction);
                    writer.Write(f.leftForm); writer.Write((byte)f.leftKind);
                    writer.Write(f.sourceLaunch);
                    writer.Write(f.joints);
                }
            }
            File.Move(path + ".tmp", path);
            var entries = ListFilms(folder, false);
            for (int i = Limit; i < entries.Count; i++) File.Delete(entries[i].path);
#if UNITY_WEBGL && !UNITY_EDITOR
            DuelWebFlushSpectator();
#endif
            return path;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void DuelWebFlushSpectator();
#endif

        private static void WritePose(BinaryWriter w, Pose pose)
        {
            var p = pose.position;
            var q = pose.rotation;
            w.Write(p.x); w.Write(p.y); w.Write(p.z);
            w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w);
        }

        private static Pose ReadPose(BinaryReader r)
        {
            var p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (!(p.sqrMagnitude < 1e10f && Quaternion.Dot(q,q) > .9f && Quaternion.Dot(q,q) < 1.1f))
                throw new InvalidDataException();
            return new Pose(p,q);
        }

        private int ReadHeader(BinaryReader r, string path)
        {
            int version = r.ReadInt32();
            if (version != Format && version != LessonsFormat && version != ReasonsFormat && version != OriginalFormat)
                throw new InvalidDataException("Unsupported film");
            hasReasons = version != OriginalFormat;
            hasLessons = version == Format || version == LessonsFormat;
            hasActions = version == Format;
            info.path = path;
            info.date = new DateTime(r.ReadInt64(), DateTimeKind.Utc).ToLocalTime();
            info.bots = r.ReadBoolean(); info.complete = r.ReadBoolean(); info.clipped = r.ReadBoolean();
            info.left = r.ReadInt32(); info.right = r.ReadInt32(); info.duration = r.ReadSingle();
            maxLeft = r.ReadInt32(); maxRight = r.ReadInt32();
            signature = r.ReadUInt32(); stride = r.ReadInt32();
            int count = r.ReadInt32();
            int metadata = hasActions ? MetadataBytes : hasLessons ? 125 : hasReasons ? 112 : 110;
            if (count < 2 || count > MaxSamples || stride < 1 || stride > MaxBones*8+128*12 ||
                count*(stride+Math.Max(metadata,128)) > MaxBytes || !(info.duration > 0f && info.duration < 86400f) ||
                maxLeft < 1 || maxRight < 1 || r.BaseStream.Length-r.BaseStream.Position != count*(metadata+stride))
                throw new InvalidDataException("Invalid replay header");
            return count;
        }

        internal static DuelFilm Load(string path, Skeleton rig)
        {
            using var r = new BinaryReader(File.OpenRead(path));
            var film = new DuelFilm();
            int count = film.ReadHeader(r, path);
            if (film.signature != rig.Signature || film.stride != rig.Size)
                throw new InvalidDataException("Character rig changed");
            float previous = -1f;
            for (int i = 0; i < count; i++)
            {
                var f = new Frame {
                    time = r.ReadSingle(), fov = r.ReadSingle(),
                    left = ReadPose(r), right = ReadPose(r), camera = ReadPose(r),
                    hpLeft = r.ReadInt32(), hpRight = r.ReadInt32(),
                    stateLeft = (FighterPhase)r.ReadByte(), stateRight = (FighterPhase)r.ReadByte(),
                    hidden = r.ReadByte(), intent = (DuelTacticMove)r.ReadByte(), node = r.ReadInt32(),
                    hitLeft = (StrikeResult)r.ReadByte(), hitRight = (StrikeResult)r.ReadByte(),
                    slide = film.hasReasons ? (DuelSlideSource)r.ReadByte() : DuelSlideSource.None,
                    tactic = film.hasReasons ? (OpponentTactic)r.ReadByte() : OpponentTactic.Baseline,
                    demonstration = film.hasLessons ? r.ReadInt32() : 0,
                    learnedFrom = film.hasLessons ? r.ReadInt32() : 0,
                    exampleNumber = film.hasLessons ? r.ReadInt32() : 0,
                    imitation = film.hasLessons ? (DuelTacticMove)r.ReadByte() : DuelTacticMove.None,
                    step = film.hasActions ? r.ReadInt32() : 0,
                    leftAction = film.hasActions ? r.ReadUInt16() : (ushort)0,
                    rightAction = film.hasActions ? r.ReadUInt16() : (ushort)0,
                    leftForm = film.hasActions ? r.ReadByte() : (byte)0,
                    leftKind = film.hasActions ? (MoveKind)r.ReadByte() : MoveKind.Idle,
                    sourceLaunch = film.hasActions ? r.ReadInt32() : 0,
                    joints = r.ReadBytes(film.stride)
                };
                if (!(f.time > previous && f.time <= film.info.duration && f.fov > 0f && f.fov < 180f) ||
                    f.hpLeft < 0 || f.hpLeft > film.maxLeft || f.hpRight < 0 || f.hpRight > film.maxRight ||
                    f.joints.Length != film.stride || (i == 0 && f.time != 0f) ||
                    f.step < 0 || i > 0 && f.step < film.frames[i-1].step ||
                    f.leftForm > 4 || (byte)f.leftKind > (byte)MoveKind.Slide ||
                    f.sourceLaunch < 0 || f.sourceLaunch > 0 && (f.sourceLaunch >= f.learnedFrom ||
                        f.learnedFrom >= f.step || f.tactic != OpponentTactic.Continuation))
                    throw new InvalidDataException("Invalid replay sample");
                previous = f.time;
                film.frames.Add(f);
            }
            if (previous != film.info.duration) throw new InvalidDataException();
            return film;
        }

        internal int IndexAt(float time)
        {
            int lo = 0, hi = frames.Count;
            while (lo + 1 < hi)
            {
                int mid = (lo+hi)/2;
                if (frames[mid].time <= time) lo = mid; else hi = mid;
            }
            return lo;
        }

        internal static string Clock(float seconds) =>
            $"{(int)seconds/60:00}:{(int)seconds%60:00}";
    }
}
