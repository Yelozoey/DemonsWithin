#ifndef DEMONS_WITHIN_COURTYARD_LIGHTING_INCLUDED
#define DEMONS_WITHIN_COURTYARD_LIGHTING_INCLUDED

// Reference key and cool fill from PhaseOneArena, in linear color space.
static const half3 CourtyardKeyDirection = half3(0.398h, 0.720h, -0.568h);
static const half3 CourtyardKeyColor = half3(1.60h, 1.30h, 0.94h);

half3 CourtyardAmbient(half3 normalWS)
{
    half rim = saturate(dot(normalWS, half3(-0.497h, 0.500h, 0.709h)));
    return half3(0.18h, 0.22h, 0.33h) + rim * half3(0.05h, 0.11h, 0.22h);
}

#endif
