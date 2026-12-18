#ifndef DEMONS_WITHIN_BLOOD_MOON_LIGHTING
#define DEMONS_WITHIN_BLOOD_MOON_LIGHTING

#define BLOOD_MOON_INNER_RADIUS 3.14
#define BLOOD_MOON_OUTER_RADIUS 3.44
#define BLOOD_MOON_RIM_RADIUS 3.59

// Linear RGB, shared by the character and stage shaders. Intensity is zero
// outside combat. The pulse is positioned at the resolved point of contact.
float4 _DuelImpactLight;
float4 _DuelImpactPoint;
half3 DuelBounce(float3 positionWS, half3 normal)
{
    float3 toward = _DuelImpactPoint.xyz-positionWS;
    float d = dot(toward,toward);
    float facing = saturate(dot(toward,normal)*rsqrt(d+.012));
    return _DuelImpactLight.rgb * ((.16+.84*facing) *
        saturate(1-d*.12) / (1+d*3.1));
}

float BloodMoonEyeDistance(float2 coordinate)
{
    float x = abs(coordinate.x);
    float t = x / 1.97;
    float arch = .68 * max(0, 1 - t) * (1 + .76 * min(t, 1));
    return length(float2(max(x - 1.97, 0), abs(coordinate.y) - arch));
}

float BloodMoonSlitDistance(float2 coordinate)
{
    return length(float2(coordinate.x, max(abs(coordinate.y) - .57, 0)));
}

float BloodMoonSigilDistance(float2 coordinate)
{
    float radius = length(coordinate);
    float rings = min(abs(radius - BLOOD_MOON_INNER_RADIUS), abs(radius - BLOOD_MOON_OUTER_RADIUS));
    rings = min(rings, abs(radius - BLOOD_MOON_RIM_RADIUS));
    return min(rings, min(BloodMoonEyeDistance(coordinate), BloodMoonSlitDistance(coordinate)));
}

float BloodMoonPulse(float radius)
{
    return .94 + .06 * sin(_Time.y * 1.3 + radius * .8);
}

#endif
