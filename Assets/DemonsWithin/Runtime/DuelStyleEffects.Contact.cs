using UnityEngine;
using static UnityEngine.Mathf;

namespace DemonsWithin
{
    internal sealed partial class DuelStyleEffects
    {
        // Only a confirmed strike creates this directional compression and release.
        // Both ends are sampled from the same rendered pose, never the hit box centre.
        private void ContactWake(Stroke s, Vector3 p, float t, Color low, Color mid, Color high)
        {
            float progress = Clamp01(t * 2.4f);
            if (progress >= 1f) return;
            float release = Out(progress);
            float force = (s.Finish || s.Rising ? 1.08f : .78f) * s.Size;
            float light = 1f - progress;
            Vector3 offset = s.Point - s.Origin;
            float length = offset.magnitude;
            if (length > 1.36f) return;
            Vector3 extension = length > .12f ? offset / length : s.Forward;
            Vector3 direction = (extension * .52f + s.Forward +
                Up * (s.Rising ? 1.35f : s.Beat == Beat.AirEnd ? -.83f : .04f)).normalized;
            Vector3 across = Vector3.Cross(screenZ, direction).normalized;
            if (across.sqrMagnitude < .01f) across = screenY;
            Vector3 depth = Vector3.Cross(direction, across).normalized;

            // A very short, tapered path from limb to surface. Its tail catches up
            // to the point as the shock front expands.
            if (length > .085f)
            {
                Vector3 launch = p - offset * (1f - release);
                Vector3 side = Vector3.Cross(screenZ, offset).normalized;
                Vector3 width = side * (force * Min(.089f, length * .26f) * light);
                Blade(launch, p + extension * .045f, width, Alpha(low, .2f), mid, high);
                Blade(launch, p, width * .31f, Alpha(high, 0), high, Pearl);
                Glow((launch + p) * .5f, (p - launch) * .70f, width * 2.7f, Alpha(mid,.68f * light));
            }

            switch (s.Form)
            {
                case Form.Fist:
                    // Segmented collar, edge on to the camera, pushing a hot pressure front.
                    Vector3 front = p + direction * ((.028f + .20f * release) * force);
                    for (int i = 0; i < 5; ++i)
                    {
                        float seed = s.Phase + i * 1.257f + .38f * progress;
                        for (int j = 0; j <= 9; ++j)
                        {
                            float u = j / 9f, a = seed + u * (i == 0 ? .63f : 1.08f);
                            Vector3 axis = across * Cos(a) + depth * Sin(a);
                            Vector3 point = front + axis * ((.045f + release * .32f) * force);
                            float width = Sin(PI * u) * light * .043f * force;
                            Band(j, point - direction * width * 1.7f, point + axis * width,
                                Alpha(Ember, .36f * light), Alpha(Brass, light), u);
                        }
                    }
                    break;
                case Form.Snap:
                    // Facets split like frost in the direction of the kick.
                    for (int i = -2; i <= 2; ++i)
                    {
                        float amp = i * (.35f + .19f * release);
                        Vector3 ray = (direction + across * amp + depth * (i % 2 == 0 ? -.34f : .24f)).normalized;
                        float reach = force * (.12f + (.38f - Abs(i) * .068f) * release);
                        Vector3 tip = p + ray * reach;
                        Crystal(p + ray * (.16f * progress), tip, across * ((.026f + .007f * i) * force * light), light, progress);
                        if (i == 0) Glint(tip, .065f * light, Ice);
                    }
                    break;
                case Form.Spin:
                    // Two oppositely banked afterimages spiral off the actual joint.
                    for (int pass = -1; pass <= 1; pass += 2)
                    for (int j = 0; j <= 21; ++j)
                    {
                        float u = j / 21f;
                        float a = pass * (u * 3.65f + release * 1.84f + s.Phase);
                        Vector3 spin = (across * Cos(a) + (depth * .57f + direction * .82f) * Sin(a)) * pass;
                        Vector3 point = p + spin * ((.05f + u * .40f * release) * force) + direction * (.12f * release);
                        float width = Sin(PI * u) * .038f * force * light;
                        Band(j, point - spin * width, point + spin * width, Alpha(Iris, .22f * light), Alpha(Silk, light), u);
                    }
                    break;
                case Form.Sweep:
                    // Ink ribbon tearing into fine parallel brush hairs.
                    for (int i = 0; i < 7; ++i)
                    {
                        float seed = Scatter(314 + i);
                        float twist = (s.Second ? 1f : -1f) * (.17f + seed * .56f);
                        for (int j = 0; j <= 12; ++j)
                        {
                            float u = j / 12f;
                            float flight = release * u;
                            Vector3 point = p + direction * (force * (.16f * progress + flight * (.24f + seed * .29f))) +
                                across * (force * ((i - 3f) * .034f * u + twist * flight * flight * .46f));
                            float width = force * (i == 4 ? .038f : .011f) * light * Sin(PI * u);
                            Band(j, point - across * width, point + across * width, Alpha(Ink, light),
                                Alpha(i == 4 ? Foam : Jade, .76f * light), u);
                        }
                    }
                    break;
            }
        }
    }
}
