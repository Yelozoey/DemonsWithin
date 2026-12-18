using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using static UnityEngine.Mathf;

namespace DemonsWithin
{
    // One short-lived stroke per authored swing window, plus a separate burst for confirmed contact.
    internal sealed partial class DuelStyleEffects
    {
        internal enum Form { None, Fist, Snap, Spin, Sweep, Common }
        internal enum Beat : byte
        {
            None, Open, Link, Turn, Drive, End, Launch, AirStart, AirTurn, AirEnd,
            Branch, BranchEnd, Left, Right, AirBranch, AirLeft, AirRight
        }

        // An action can be a different beat in two styles (notably Air_Attack_02).
        // Use asset identity, independent of display names and the AI's input timing.
        private readonly Dictionary<DuelLoadout, Dictionary<DuelActionAsset, Beat[]>> routes = new(2);

        internal Form Resolve(DuelFighter fighter, DuelActionAsset move)
        {
            var loadout = fighter.Loadout;
            if (loadout == null || loadout.Styles == null || move == null)
                return Form.None;
            if (!routes.TryGetValue(loadout, out var forms))
                routes.Add(loadout, forms = MapMoves(loadout));
            if (!forms.TryGetValue(move, out var beats))
                return Form.Common;

            // Most clips belong to a single tree, even if the selection changed mid-attack.
            // Shared aerial finishers inherit the launch that actually led into them.
            var route = fighter.AirStyle ?? fighter.ActiveAttackStyle;
            Form found = Form.None;
            for (int i = 0; i < Min(4, loadout.Styles.Length); i++)
            {
                if (beats[i] == Beat.None) continue;
                if (loadout.Styles[i] == route) return (Form)(i + 1);
                found = found == Form.None ? (Form)(i + 1) : Form.Common;
            }
            return found;
        }

        internal Beat BeatOf(DuelFighter fighter, DuelActionAsset move, Form form)
            => form is Form.Common or Form.None ? Beat.None : routes[fighter.Loadout][move][(int)form - 1];

        private static Dictionary<DuelActionAsset, Beat[]> MapMoves(DuelLoadout loadout)
        {
            var map = new Dictionary<DuelActionAsset, Beat[]>(48);
            var queue = new Queue<DuelActionAsset>();
            var links = loadout.StyleChains?.Links;
            for (int i = 0; i < Min(4, loadout.Styles.Length); i++)
            {
                var style = loadout.Styles[i];
                MainLine(style?.Ground, false);
                MainLine(style?.Launch, true);
                // Map branches after both spines. Rejoining a primary move always
                // restores its original visual, including the direction of the arc.
                while (queue.TryDequeue(out var from))
                    if (links != null)
                        foreach (var link in links)
                        {
                            if (link.From != from || !link.IsValid) continue;
                            bool air = link.To.Space == ActionSpace.Air;
                            Beat branch = link.Input switch
                            {
                                DuelAction.BranchLeft => air ? Beat.AirLeft : Beat.Left,
                                DuelAction.BranchRight => air ? Beat.AirRight : Beat.Right,
                                DuelAction.Branch => air ? Beat.AirBranch : Beat.Branch,
                                _ => air ? Beat.AirEnd : Beat.BranchEnd
                            };
                            // The implicit right leg also has an explicit alternate input.
                            if (link.Input == DuelAction.Quick && HasRightTwin(link)) branch = Beat.Right;
                            Visit(link.To, branch);
                        }

                bool HasRightTwin(ComboLink first)
                {
                    foreach (var link in links)
                        if (link.From == first.From && link.To == first.To && link.Input == DuelAction.BranchRight)
                            return true;
                    return false;
                }

                void MainLine(DuelActionAsset asset, bool sky)
                {
                    for (int n = 0; asset != null; n++)
                    {
                        DuelActionAsset next = null;
                        if (links != null)
                            foreach (var link in links)
                                if (link.From == asset && link.Input == DuelAction.Quick && link.IsValid)
                                {
                                    next = link.To;
                                    break;
                                }
                        Beat beat = sky ? n == 0 ? Beat.Launch : next == null ? Beat.AirEnd :
                            n == 1 ? Beat.AirStart : Beat.AirTurn :
                            n == 0 ? Beat.Open : next == null ? Beat.End :
                            n == 1 ? Beat.Link : n == 2 ? Beat.Turn : Beat.Drive;
                        if (!Visit(asset, beat)) return;
                        asset = next;
                    }
                }

                bool Visit(DuelActionAsset asset, Beat beat)
                {
                    if (!map.TryGetValue(asset, out var beats))
                        map.Add(asset, beats = new Beat[4]);
                    if (beats[i] != Beat.None) return false;
                    beats[i] = beat;
                    queue.Enqueue(asset);
                    return true;
                }
            }
            return map;
        }

        private struct Stroke
        {
            public Form Form;
            public Beat Beat;
            public Cue Cue;
            public DuelFighter Source;
            public int Version, Strike;
            public float Released, Dissolve;
            public Vector3 Origin, Point, Forward, Side;
            public Transform Joint, Toe;
            public Vector3 Wake, Tail;
            public float Started, Life, Size;
            public bool Contact, Second, Air, Foot, Landed;
            public bool Finish => Beat is Beat.End or Beat.AirEnd or Beat.BranchEnd;
            public bool Rising => Beat == Beat.Launch;
            public float Phase => (int)Beat * .71f + (Second ? 1.73f : 0f);
        }

        private const int Capacity = 16;
        private readonly List<Stroke> strokes = new(Capacity);
        private readonly Transform camera;
        private readonly UniversalAdditionalCameraData cameraData;
        private readonly Mesh mesh;
        private readonly Material material;
        private readonly MeshRenderer renderer;
        private readonly List<Vector3> vertices = new(12288);
        private readonly List<Color> colors = new(12288);
        private readonly List<Vector4> uv = new(12288);
        private readonly List<int> indices = new(36864);
        private Matrix4x4 toLocal;
        private Vector3 screenX, screenY, screenZ;
        private bool bounceEnabled;
        private float fade;

        internal static DuelStyleEffects Create(Transform parent, Camera view)
        {
            var shader = Resources.Load<Shader>("DuelStyleEffects");
            if (shader != null && shader.isSupported)
                return new DuelStyleEffects(parent, view, shader);
            Debug.LogWarning("Style shader unavailable. Using the standard combat wind.", parent);
            return null;
        }

        private DuelStyleEffects(Transform parent, Camera view, Shader shader)
        {
            camera = view.transform;
            cameraData = view.GetComponent<UniversalAdditionalCameraData>();
            material = new Material(shader) { name = "Duel style brush", renderQueue = 3024 };
            mesh = new Mesh { name = "Duel style strokes" };
            mesh.MarkDynamic();
            var item = new GameObject("Style strokes");
            item.transform.SetParent(parent, false);
            item.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = item.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.enabled = false;
        }

        internal void Swing(Form form, DuelFighter fighter, Pose pose, Vector3 limb, StrikeWind wind, int index)
        {
            if (fighter.Move == null) return;
            if (form == Form.Common)
            {
                CommonSwing(fighter, pose, limb, wind, index);
                return;
            }
            Beat beat = BeatOf(fighter, fighter.Move, form);
            Vector3 forward = pose.rotation * Vector3.forward;
            Vector3 side = pose.rotation * Vector3.right;
            Vector3 root = pose.position;
            bool air = fighter.IsAirborne || fighter.Move?.Space == ActionSpace.Air;
            if (form == Form.Sweep && !air && fighter.TryGetSurfaceAt(root, out float floor))
                root.y = floor;
            Vector3 offset = limb - root;
            bool foot = wind is StrikeWind.Kick or StrikeWind.Heel;
            // Wind is emitted two frames before contact. Keep a tucked foot from hiding the stroke inside the torso.
            Vector3 tip = root + forward * Clamp(Vector3.Dot(offset, forward), foot ? .69f : .49f, 1.27f)
                + side * Clamp(Vector3.Dot(offset, side), -.29f, .29f)
                + Vector3.up * Clamp(offset.y, foot ? .56f : 1.06f, 1.80f);
            tip.y = Max(tip.y, OpenerHeight(form, fighter, fighter.Move, root));
            var stroke = new Stroke
            {
                Source = fighter, Version = fighter.ActionVersion, Foot = foot, Strike = index,
                Form = form, Beat = beat, Origin = root, Point = tip, Forward = forward,
                Side = index % 2 == 0 ? side : -side, Air = air, Second = index > 0,
                Life = form switch { Form.Fist => .20f, Form.Snap => .285f, Form.Spin => .32f, _ => .39f },
                Size = index > 0 ? 1.07f : 1f
            };
            Accent(ref stroke);
            if (form == Form.Sweep)
                BindSweep(ref stroke, limb);
            Add(stroke);
        }

        // The swing is already visible before extension. Only the approach
        // needs a predicted height. Contact reads the actual pose.
        private static float OpenerHeight(Form form, DuelFighter fighter, DuelActionAsset move, Vector3 root)
        {
            if (fighter.Loadout.Styles[(int)form - 1].Ground != move) return float.NegativeInfinity;
            return root.y + (form switch { Form.Fist => 1.23f, Form.Snap => 1.21f, _ => .80f });
        }

        private static void FollowExtension(ref Stroke s, float age)
        {
            if (s.Form == Form.Sweep && !s.Contact)
            {
                FollowSweep(ref s, age);
                return;
            }
            if (s.Contact || s.Landed || age > .48f || s.Source == null || s.Source.ActionVersion != s.Version ||
                !DuelCombatEffects.TryStrikeLimb(s.Source, s.Foot, s.Forward, out var limb)) return;
            // Leave the stroke hanging at full reach rather than dragging it back on recovery.
            s.Point.y = Max(s.Point.y, limb.y);
            if (s.Form is Form.Snap or Form.Fist)
            {
                float extension = Vector3.Dot(limb - s.Point, s.Forward);
                if (extension > 0f) s.Point += s.Forward * extension;
            }
        }

        internal void Dissipate(DuelFighter actor, int version, int strike, StrikeResult result)
        {
            for (int i=strokes.Count-1; i>=0; --i)
            {
                var s = strokes[i];
                if (s.Contact || s.Landed || s.Source!=actor || s.Version!=version || s.Strike!=strike) continue;
                // Leave the type of the departing stroke recognizable, but
                // reserve the bright centre for a genuine hit or defence.
                s.Released = Time.time;
                s.Dissolve = result == StrikeResult.Miss ? .116f : .078f;
                strokes[i]=s;
            }
        }

        internal bool Impact(DuelFighter attacker, DuelActionAsset move, Vector3 point, Vector3 origin, bool heavy, int strike)
        {
            // The ground wave also plays on a miss. Only a confirmed landing hit
            // adds this short shower of hot stone at the opponent's contact point.
            if (move != null && move == attacker.Loadout?.Air?.DiveLanding)
            {
                Emit(Cue.Delayed, point, attacker.transform.forward, 1.04f, true);
                return true;
            }
            Form form = Resolve(attacker, move);
            if (form == Form.None || move.ResolveWind() == StrikeWind.Off)
                return false;
            if (form == Form.Common)
            {
                CommonContact(attacker, move, point, heavy);
                return true;
            }
            if (form is Form.Fist or Form.Snap)
            {
                for (int i = strokes.Count - 1; i >= 0; i--)
                {
                    Stroke wind = strokes[i];
                    if (wind.Contact || wind.Form != form || wind.Source != attacker ||
                        wind.Version != attacker.ActionVersion || wind.Strike != strike) continue;
                    wind.Landed = true;
                    wind.Point = point;
                    strokes[i] = wind;
                    break;
                }
            }
            var stroke = new Stroke
            {
                Form = form, Beat = BeatOf(attacker, move, form), Contact = true, Second = strike > 0,
                Origin = origin, Point = point, Forward = attacker.transform.forward,
                Side = attacker.transform.right, Size = heavy ? 1f : .82f,
                Life = form switch { Form.Fist => .24f, Form.Snap => .32f, Form.Spin => .26f, _ => .34f }
            };
            Accent(ref stroke);
            Add(stroke);
            return true;
        }

        private void Add(Stroke stroke)
        {
            if (strokes.Count == Capacity)
            {
                int oldest = 0;
                for (int i = 0; i < strokes.Count; i++)
                    if (strokes[i].Cue is Cue.Slide or Cue.Step) { oldest = i; break; }
                strokes.RemoveAt(oldest);
            }
            stroke.Started = Time.time;
            strokes.Add(stroke);
        }

        internal void Clear()
        {
            strokes.Clear();
            renderer.enabled = false;
        }

        internal void Release()
        {
            Object.Destroy(mesh);
            Object.Destroy(material);
            if (renderer != null) Object.Destroy(renderer.gameObject);
        }

        internal void Draw()
        {
            if (strokes.Count == 0) return;
            vertices.Clear();
            colors.Clear();
            uv.Clear();
            indices.Clear();
            toLocal = renderer.worldToLocalMatrix;
            screenX = camera.right;
            screenY = camera.up;
            screenZ = camera.forward;
            bounceEnabled = cameraData != null && cameraData.requiresDepthTexture;
            // Draw contact edges above the approach, even on a slow frame.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < strokes.Count; i++)
                {
                    var stroke = strokes[i];
                    if (stroke.Contact != (pass == 1)) continue;
                    float t = (Time.time - stroke.Started) / stroke.Life;
                    float release = stroke.Dissolve > 0 ? (Time.time-stroke.Released)/stroke.Dissolve : 0f;
                    if (t >= 1f || release >= 1f)
                    {
                        strokes.RemoveAt(i--);
                        continue;
                    }
                    fade = 1f - SmoothStep(0f, 1f, InverseLerp(.32f, 1f, t));
                    if (stroke.Dissolve > 0)
                        fade *= (stroke.Dissolve>.1f ? .62f : .26f) * (1 - release) * (1 - release);
                    if (stroke.Landed)
                        fade *= (stroke.Form == Form.Snap ? .65f : .78f) * (1f - .55f * t);
                    if (stroke.Cue != Cue.None)
                    {
                        DrawCue(stroke, t);
                        continue;
                    }
                    if (stroke.Dissolve <= 0) FollowExtension(ref stroke, t);
                    strokes[i] = stroke;
                    if (stroke.Contact) Contact(stroke, t);
                    else switch (stroke.Form)
                    {
                        case Form.Fist: Fist(stroke, t); break;
                        case Form.Snap: Snap(stroke, t); break;
                        case Form.Spin: Spin(stroke, t); break;
                        case Form.Sweep: Sweep(stroke, t); break;
                    }
                }
            }
            renderer.enabled = vertices.Count != 0;
            if (!renderer.enabled) return;
            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(indices, 0);
        }

        private static Color Alpha(Color color, float opacity)
        {
            color.a *= opacity;
            return color;
        }

        private void Vertex(Vector3 p, Color color, Vector4 data = default)
        {
            vertices.Add(toLocal.MultiplyPoint3x4(p));
            colors.Add(Alpha(color, fade));
            uv.Add(data);
        }

        private void Triangle(int a, int b, int c)
        {
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        // Surface modes shared with DuelStyleEffects.shader. Values from 0 to 1 vary brush grain.
        private const float Prism = -3f, Radiance = -2f, Bloom = -1f, Water = 2f, Satin = 3f, Vapor = 4f;

        // A small proxy quad on the near face of the light volume. World center and
        // radius are constant across it. Only use a depth texture the arena already has.
        private void Bounce(Vector3 center, float radius, Color tint)
        {
            if (!bounceEnabled || tint.a * fade < .01f) return;
            Vector3 p = center - screenZ * radius;
            Vector3 x = screenX * radius, y = screenY * radius;
            Vector4 light = new(center.x, center.y, -4f - radius, center.z);
            int n = vertices.Count;
            Vertex(p - x - y, tint, light);
            Vertex(p + x - y, tint, light);
            Vertex(p - x + y, tint, light);
            Vertex(p + x + y, tint, light);
            Triangle(n, n + 1, n + 2);
            Triangle(n + 2, n + 1, n + 3);
        }

        private void Band(int i, Vector3 a, Vector3 b, Color shadow, Color edge, float u, float grain = 0f, float travel = 0f)
        {
            int n = vertices.Count;
            Vertex(a, shadow, new Vector4(u, 0f, grain, travel));
            Vertex(b, edge, new Vector4(u, 1f, grain, travel));
            if (i == 0) return;
            Triangle(n - 2, n - 1, n);
            Triangle(n, n - 1, n + 1);
        }

        private void Halo(Vector3 p, float radius, Color tint)
            => Glow(p, screenX * radius, screenY * radius, tint);

        private void Glow(Vector3 p, Vector3 x, Vector3 y, Color tint)
        {
            Band(0, p - x - y, p - x + y, tint, tint, 0, Bloom);
            Band(1, p + x - y, p + x + y, tint, tint, 1, Bloom);
        }

        private void Mist(Vector3 p, Vector3 length, float radius, Color tint, float time)
        {
            Vector3 y = Vector3.Cross(screenZ, length).normalized * radius;
            Band(0, p - length - y, p - length + y, tint, tint, 0, Vapor, time);
            Band(1, p + length - y, p + length + y, tint, tint, 1, Vapor, time);
        }

        private void Flare(Vector3 p, float size, Color light)
        {
            Vector3 x = screenX * size, y = screenY * size;
            Glow(p, x, y * .09f, Alpha(light, .62f));
            Glow(p, x * .28f, y * .23f, light);
            Blade(p - x * .74f, p + x * .74f, y * .017f, Alpha(light, 0f), light, Pearl);
        }

        // A stable sequence for particles, independent of frame count and gameplay random state.
        private static float Scatter(int index)
        {
            uint k = (uint)(index + 1) * 2654435761u;
            k = (k ^ (k >> 16)) * 2246822519u;
            return (k & 65535u) / 65535f;
        }

        private void Fleck(Vector3 p, Vector3 path, float width, Color tint, Color hot)
        {
            if (width <= .0001f) return;
            Vector3 side = Vector3.Cross(screenZ, path).normalized;
            Blade(p - path, p, side * width, Alpha(tint, 0f), tint, hot);
            if (width > .009f) Halo(p - path * .26f, width * 4f, Alpha(tint, .30f));
        }

        private void Blade(Vector3 start, Vector3 end, Vector3 width, Color tail, Color edge, Color core)
        {
            int n = vertices.Count;
            Vector3 shoulder = Vector3.LerpUnclamped(start, end, .64f);
            Vertex(start, tail);
            Vertex(shoulder + width, edge);
            Vertex(end, core);
            Vertex(shoulder - width * .68f, edge);
            Vertex(shoulder, core);
            Triangle(n, n + 1, n + 4);
            Triangle(n + 1, n + 2, n + 4);
            Triangle(n + 2, n + 3, n + 4);
            Triangle(n + 3, n, n + 4);
        }

        private void Glint(Vector3 p, float r, Color tint)
        {
            Halo(p, r * 1.45f, Alpha(tint, .36f));
            Vector3 x = screenX * r, y = screenY * r;
            Blade(p - x, p + x, y * .12f, tint, tint, Pearl);
            Blade(p - y * 1.4f, p + y * 1.4f, x * .10f, tint, tint, Pearl);
        }
    }
}
