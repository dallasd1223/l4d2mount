// Left 4 Dead 2's Infected shader, after Valve's compiled infected_ps30.
// The base texture is a set of masks rather than a colour image:
//   R and G are read from one of four quadrants (the variant sheet), and each splits at 0.5:
//     R: phong mask below, detail mask above. G: eye glow mask below, blood mask above.
//   B splits at 0.5 into a clothing mask (below) and a skin mask (above).
//   A is the brightness, which indexes a row of the gradient palette: rows 0-7 are skin tones, rows 8-15 clothing.

SamplerState g_sInfectedMask < Attribute( "g_tSourceInfectedMaskSampler" ); Filter( ANISO ); AddressU( WRAP ); AddressV( WRAP ); >;
SamplerState g_sInfectedGradient < Attribute( "g_tSourceInfectedGradientSampler" ); Filter( BILINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;
CreateInputTexture2D( SourceInfectedMask, Linear, 8, "None", "_mask", "Source 1", Default4( 0.5, 0.5, 0.5, 0.5 ) );
CreateInputTexture2D( SourceInfectedGradient, Srgb, 8, "None", "_color", "Source 1", Default4( 1, 1, 1, 1 ) );
Texture2D g_tSourceInfectedMask < Channel( RGBA, Box( SourceInfectedMask ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tSourceInfectedGradient < Channel( RGBA, Box( SourceInfectedGradient ), Srgb ); OutputFormat( RGBA8888 ); SrgbRead( true ); >;

// Sheet (0-3), skin palette row (0-7), clothing palette row (8-15). A renderer may override them per instance.
float3 g_vSourceInfectedVariant < Default3( 0, 0, 8 ); >;
float4 g_vSourceInfectedInstanceVariant < Attribute( "SourceInfectedVariant" ); Default4( 0, 0, 0, 0 ); >;
float g_flSourceInfectedHasDetail < Default( 0 ); >;
// $disablevariation: the base texture is an ordinary colour image (Left 4 Dead's infected, the DLC bodies), not masks.
float g_flSourceInfectedVariation < Default( 1 ); >;
float3 g_vSourceInfectedBloodColor < Default3( 1, 0, 0 ); >;
// How much boomer bile covers this body (L4d2.Biled), 0 to 1, and its colour: engine_post's $vomitColor1.
float g_flSourceInfectedBile < Attribute( "SourceInfectedBile" ); Default( 0 ); >;
#define InfectedBileColor float3( 0.675, 0.735, 0.0 )
float2 g_vSourceInfectedBloodRange < Default2( 0, 1 ); >;
float g_flSourceInfectedBloodSpecBoost < Default( 1 ); >;
// Phong exponents for detail, skin, everything else and blood.
float4 g_vSourceInfectedPhongExponents < Default4( 100, 5, 30, 200 ); >;
float g_flSourceInfectedEyeGlow < Default( 0 ); >;
float3 g_vSourceInfectedEyeGlowColor < Default3( 1, 1, 0.5 ); >;

struct InfectedSurface
{
	float3 Albedo;
	float PhongMask;
	float PhongExponent;
	float GlowMask;
};

float3 InfectedVariant()
{
	// w marks an instance override, set by the gameplay code that spawns an infected.
	return g_vSourceInfectedInstanceVariant.w > 0.5 ? g_vSourceInfectedInstanceVariant.xyz : g_vSourceInfectedVariant;
}

float3 InfectedGradient( float brightness, float row )
{
	return g_tSourceInfectedGradient.Sample( g_sInfectedGradient, float2( brightness, ( row + 0.5 ) / 16 ) ).rgb;
}

// Wounds (L4d2.InfectedWounds, from scripts/damagecutout*.txt): up to four ellipsoids in the body's rest pose (as
// the game cuts them, against each vertex before skinning, so a cut follows its part however the body moves), each a centre and its three
// axes divided by its radii, so a point inside is one whose offset lands within the unit sphere. The surface inside is cut away,
// the wound model showing through; near the cut it is stained with blood, as $WOUNDBLOODCOLOR over $WOUNDBLOODRANGE.
int g_nSourceInfectedWounds < Attribute( "SourceInfectedWounds" ); Default( 0 ); >;
float3 g_vSourceWound0Center < Attribute( "SourceInfectedWound0Center" ); >;
float3 g_vSourceWound0X < Attribute( "SourceInfectedWound0X" ); >;
float3 g_vSourceWound0Y < Attribute( "SourceInfectedWound0Y" ); >;
float3 g_vSourceWound0Z < Attribute( "SourceInfectedWound0Z" ); >;
float3 g_vSourceWound1Center < Attribute( "SourceInfectedWound1Center" ); >;
float3 g_vSourceWound1X < Attribute( "SourceInfectedWound1X" ); >;
float3 g_vSourceWound1Y < Attribute( "SourceInfectedWound1Y" ); >;
float3 g_vSourceWound1Z < Attribute( "SourceInfectedWound1Z" ); >;
float3 g_vSourceWound2Center < Attribute( "SourceInfectedWound2Center" ); >;
float3 g_vSourceWound2X < Attribute( "SourceInfectedWound2X" ); >;
float3 g_vSourceWound2Y < Attribute( "SourceInfectedWound2Y" ); >;
float3 g_vSourceWound2Z < Attribute( "SourceInfectedWound2Z" ); >;
float3 g_vSourceWound3Center < Attribute( "SourceInfectedWound3Center" ); >;
float3 g_vSourceWound3X < Attribute( "SourceInfectedWound3X" ); >;
float3 g_vSourceWound3Y < Attribute( "SourceInfectedWound3Y" ); >;
float3 g_vSourceWound3Z < Attribute( "SourceInfectedWound3Z" ); >;
#define InfectedWoundBlood float3( 0.12, 0.01, 0.005 )
#define InfectedWoundBloodRange 0.12

float InfectedWoundDistance( float3 p, float3 c, float3 x, float3 y, float3 z )
{
	float3 d = p - c;
	float3 q = float3( dot( d, x ), dot( d, y ), dot( d, z ) );
	return dot( q, q );
}

// The cut: discards a point inside any wound; otherwise how much blood stains it, nearest a cut.
float InfectedWound( float3 position )
{
	if ( g_nSourceInfectedWounds <= 0 )
		return 0;
	float nearest = 1000;
	nearest = min( nearest, InfectedWoundDistance( position, g_vSourceWound0Center, g_vSourceWound0X, g_vSourceWound0Y, g_vSourceWound0Z ) );
	if ( g_nSourceInfectedWounds > 1 )
		nearest = min( nearest, InfectedWoundDistance( position, g_vSourceWound1Center, g_vSourceWound1X, g_vSourceWound1Y, g_vSourceWound1Z ) );
	if ( g_nSourceInfectedWounds > 2 )
		nearest = min( nearest, InfectedWoundDistance( position, g_vSourceWound2Center, g_vSourceWound2X, g_vSourceWound2Y, g_vSourceWound2Z ) );
	if ( g_nSourceInfectedWounds > 3 )
		nearest = min( nearest, InfectedWoundDistance( position, g_vSourceWound3Center, g_vSourceWound3X, g_vSourceWound3Y, g_vSourceWound3Z ) );
	clip( nearest - 1 );
	return 1 - saturate( ( sqrt( nearest ) - 1 ) / InfectedWoundBloodRange );
}

// Blood splats (L4d2.InfectedWounds.Splat): the game's flesh impact decals (decals/flesh/blood*), stuck to the body where it is
// shot or cut, as Source's model decals are: in the rest pose, so they stay put however it moves. Each is a centre and size, an
// axis across it with the texture it uses, and the way the blow went in; only the surface near the centre along that way takes it.
// They modulate the colour beneath (DecalModulate), the newest 16 at most.
int g_nSourceInfectedSplats < Attribute( "SourceInfectedSplats" ); Default( 0 ); >;
SamplerState g_sInfectedBlood < Filter( ANISO ); AddressU( CLAMP ); AddressV( CLAMP ); >;
Texture2D g_tSourceInfectedBlood0 < Attribute( "SourceInfectedBlood0" ); SrgbRead( false ); >;
Texture2D g_tSourceInfectedBlood1 < Attribute( "SourceInfectedBlood1" ); SrgbRead( false ); >;
Texture2D g_tSourceInfectedBlood2 < Attribute( "SourceInfectedBlood2" ); SrgbRead( false ); >;
Texture2D g_tSourceInfectedBlood3 < Attribute( "SourceInfectedBlood3" ); SrgbRead( false ); >;
Texture2D g_tSourceInfectedBlood4 < Attribute( "SourceInfectedBlood4" ); SrgbRead( false ); >;
float4 g_vSourceSplat0 < Attribute( "SourceInfectedSplat0" ); >;
float4 g_vSourceSplat0Axis < Attribute( "SourceInfectedSplat0Axis" ); >;
float3 g_vSourceSplat0In < Attribute( "SourceInfectedSplat0In" ); >;
float4 g_vSourceSplat1 < Attribute( "SourceInfectedSplat1" ); >;
float4 g_vSourceSplat1Axis < Attribute( "SourceInfectedSplat1Axis" ); >;
float3 g_vSourceSplat1In < Attribute( "SourceInfectedSplat1In" ); >;
float4 g_vSourceSplat2 < Attribute( "SourceInfectedSplat2" ); >;
float4 g_vSourceSplat2Axis < Attribute( "SourceInfectedSplat2Axis" ); >;
float3 g_vSourceSplat2In < Attribute( "SourceInfectedSplat2In" ); >;
float4 g_vSourceSplat3 < Attribute( "SourceInfectedSplat3" ); >;
float4 g_vSourceSplat3Axis < Attribute( "SourceInfectedSplat3Axis" ); >;
float3 g_vSourceSplat3In < Attribute( "SourceInfectedSplat3In" ); >;
float4 g_vSourceSplat4 < Attribute( "SourceInfectedSplat4" ); >;
float4 g_vSourceSplat4Axis < Attribute( "SourceInfectedSplat4Axis" ); >;
float3 g_vSourceSplat4In < Attribute( "SourceInfectedSplat4In" ); >;
float4 g_vSourceSplat5 < Attribute( "SourceInfectedSplat5" ); >;
float4 g_vSourceSplat5Axis < Attribute( "SourceInfectedSplat5Axis" ); >;
float3 g_vSourceSplat5In < Attribute( "SourceInfectedSplat5In" ); >;
float4 g_vSourceSplat6 < Attribute( "SourceInfectedSplat6" ); >;
float4 g_vSourceSplat6Axis < Attribute( "SourceInfectedSplat6Axis" ); >;
float3 g_vSourceSplat6In < Attribute( "SourceInfectedSplat6In" ); >;
float4 g_vSourceSplat7 < Attribute( "SourceInfectedSplat7" ); >;
float4 g_vSourceSplat7Axis < Attribute( "SourceInfectedSplat7Axis" ); >;
float3 g_vSourceSplat7In < Attribute( "SourceInfectedSplat7In" ); >;
float4 g_vSourceSplat8 < Attribute( "SourceInfectedSplat8" ); >;
float4 g_vSourceSplat8Axis < Attribute( "SourceInfectedSplat8Axis" ); >;
float3 g_vSourceSplat8In < Attribute( "SourceInfectedSplat8In" ); >;
float4 g_vSourceSplat9 < Attribute( "SourceInfectedSplat9" ); >;
float4 g_vSourceSplat9Axis < Attribute( "SourceInfectedSplat9Axis" ); >;
float3 g_vSourceSplat9In < Attribute( "SourceInfectedSplat9In" ); >;
float4 g_vSourceSplat10 < Attribute( "SourceInfectedSplat10" ); >;
float4 g_vSourceSplat10Axis < Attribute( "SourceInfectedSplat10Axis" ); >;
float3 g_vSourceSplat10In < Attribute( "SourceInfectedSplat10In" ); >;
float4 g_vSourceSplat11 < Attribute( "SourceInfectedSplat11" ); >;
float4 g_vSourceSplat11Axis < Attribute( "SourceInfectedSplat11Axis" ); >;
float3 g_vSourceSplat11In < Attribute( "SourceInfectedSplat11In" ); >;
float4 g_vSourceSplat12 < Attribute( "SourceInfectedSplat12" ); >;
float4 g_vSourceSplat12Axis < Attribute( "SourceInfectedSplat12Axis" ); >;
float3 g_vSourceSplat12In < Attribute( "SourceInfectedSplat12In" ); >;
float4 g_vSourceSplat13 < Attribute( "SourceInfectedSplat13" ); >;
float4 g_vSourceSplat13Axis < Attribute( "SourceInfectedSplat13Axis" ); >;
float3 g_vSourceSplat13In < Attribute( "SourceInfectedSplat13In" ); >;
float4 g_vSourceSplat14 < Attribute( "SourceInfectedSplat14" ); >;
float4 g_vSourceSplat14Axis < Attribute( "SourceInfectedSplat14Axis" ); >;
float3 g_vSourceSplat14In < Attribute( "SourceInfectedSplat14In" ); >;
float4 g_vSourceSplat15 < Attribute( "SourceInfectedSplat15" ); >;
float4 g_vSourceSplat15Axis < Attribute( "SourceInfectedSplat15Axis" ); >;
float3 g_vSourceSplat15In < Attribute( "SourceInfectedSplat15In" ); >;
#define InfectedSplatFront 6
#define InfectedSplatBack 4

float4 InfectedSplatTexel( float index, float2 uv )
{
	if ( index < 0.5 ) return g_tSourceInfectedBlood0.Sample( g_sInfectedBlood, uv );
	else if ( index < 1.5 ) return g_tSourceInfectedBlood1.Sample( g_sInfectedBlood, uv );
	else if ( index < 2.5 ) return g_tSourceInfectedBlood2.Sample( g_sInfectedBlood, uv );
	else if ( index < 3.5 ) return g_tSourceInfectedBlood3.Sample( g_sInfectedBlood, uv );
	else return g_tSourceInfectedBlood4.Sample( g_sInfectedBlood, uv );
}

// How one splat tints a point: 1 where it doesn't reach.
float3 InfectedSplat( float3 p, float4 splat, float4 axis, float3 into )
{
	float3 d = p - splat.xyz;
	float depth = dot( d, into );
	float3 across = cross( into, axis.xyz );
	float2 uv = float2( dot( d, axis.xyz ), dot( d, across ) ) / ( 2 * splat.w ) + 0.5;
	float inside = step( -InfectedSplatFront, depth ) * step( depth, InfectedSplatBack ) * step( 0, uv.x ) * step( uv.x, 1 ) * step( 0, uv.y ) * step( uv.y, 1 );
	float4 texel = InfectedSplatTexel( axis.w, saturate( uv ) );
	return lerp( float3( 1, 1, 1 ), texel.rgb, texel.a * inside );
}

float3 InfectedSplats( float3 position )
{
	float3 tint = float3( 1, 1, 1 );
	if ( g_nSourceInfectedSplats > 0 ) tint *= InfectedSplat( position, g_vSourceSplat0, g_vSourceSplat0Axis, g_vSourceSplat0In );
	if ( g_nSourceInfectedSplats > 1 ) tint *= InfectedSplat( position, g_vSourceSplat1, g_vSourceSplat1Axis, g_vSourceSplat1In );
	if ( g_nSourceInfectedSplats > 2 ) tint *= InfectedSplat( position, g_vSourceSplat2, g_vSourceSplat2Axis, g_vSourceSplat2In );
	if ( g_nSourceInfectedSplats > 3 ) tint *= InfectedSplat( position, g_vSourceSplat3, g_vSourceSplat3Axis, g_vSourceSplat3In );
	if ( g_nSourceInfectedSplats > 4 ) tint *= InfectedSplat( position, g_vSourceSplat4, g_vSourceSplat4Axis, g_vSourceSplat4In );
	if ( g_nSourceInfectedSplats > 5 ) tint *= InfectedSplat( position, g_vSourceSplat5, g_vSourceSplat5Axis, g_vSourceSplat5In );
	if ( g_nSourceInfectedSplats > 6 ) tint *= InfectedSplat( position, g_vSourceSplat6, g_vSourceSplat6Axis, g_vSourceSplat6In );
	if ( g_nSourceInfectedSplats > 7 ) tint *= InfectedSplat( position, g_vSourceSplat7, g_vSourceSplat7Axis, g_vSourceSplat7In );
	if ( g_nSourceInfectedSplats > 8 ) tint *= InfectedSplat( position, g_vSourceSplat8, g_vSourceSplat8Axis, g_vSourceSplat8In );
	if ( g_nSourceInfectedSplats > 9 ) tint *= InfectedSplat( position, g_vSourceSplat9, g_vSourceSplat9Axis, g_vSourceSplat9In );
	if ( g_nSourceInfectedSplats > 10 ) tint *= InfectedSplat( position, g_vSourceSplat10, g_vSourceSplat10Axis, g_vSourceSplat10In );
	if ( g_nSourceInfectedSplats > 11 ) tint *= InfectedSplat( position, g_vSourceSplat11, g_vSourceSplat11Axis, g_vSourceSplat11In );
	if ( g_nSourceInfectedSplats > 12 ) tint *= InfectedSplat( position, g_vSourceSplat12, g_vSourceSplat12Axis, g_vSourceSplat12In );
	if ( g_nSourceInfectedSplats > 13 ) tint *= InfectedSplat( position, g_vSourceSplat13, g_vSourceSplat13Axis, g_vSourceSplat13In );
	if ( g_nSourceInfectedSplats > 14 ) tint *= InfectedSplat( position, g_vSourceSplat14, g_vSourceSplat14Axis, g_vSourceSplat14In );
	if ( g_nSourceInfectedSplats > 15 ) tint *= InfectedSplat( position, g_vSourceSplat15, g_vSourceSplat15Axis, g_vSourceSplat15In );
	return tint;
}

// Bile coats it: the surface stained toward the bile's yellow green, its blue taken out, and wet.
InfectedSurface Biled( InfectedSurface surface )
{
	float bile = saturate( g_flSourceInfectedBile ) * 0.85;
	surface.Albedo *= lerp( float3( 1, 1, 1 ), InfectedBileColor * 1.3, bile );
	surface.PhongMask = lerp( surface.PhongMask, 1, bile * 0.6 );
	return surface;
}

InfectedSurface InfectedShade( float2 uv, float2 detailUv )
{
	InfectedSurface surface;
	if ( g_flSourceInfectedVariation < 0.5 )
	{
		#if S_SOURCE_TEXTURE_ANIMATION
			surface.Albedo = g_tColor.Sample( g_sColor, float3( uv, 0 ) ).rgb;
		#else
			surface.Albedo = g_tColor.Sample( g_sColor, uv ).rgb;
		#endif
		surface.PhongMask = 1;
		surface.PhongExponent = g_vSourceInfectedPhongExponents.z;
		surface.GlowMask = 0;
		return Biled( surface );
	}

	float3 variant = InfectedVariant();
	float sheet = clamp( round( variant.x ), 0, 3 );
	float2 sheetOffset = float2( fmod( sheet, 2 ), floor( sheet / 2 ) ) * 0.5;
	float2 quadrant = g_tSourceInfectedMask.Sample( g_sInfectedMask, frac( uv ) * 0.5 + sheetOffset ).rg;
	float2 full = g_tSourceInfectedMask.Sample( g_sInfectedMask, uv ).ba;

	float phongMask = saturate( 1 - 2 * quadrant.r );
	float detailMask = saturate( 2 * quadrant.r - 1 );
	float glowMask = saturate( 1 - 2.2 * quadrant.g );
	float bloodMask = saturate( 2 * quadrant.g - 1 );
	float clothMask = saturate( 1 - 2 * full.x );
	float skinMask = saturate( 2 * full.x - 1 );
	float brightness = full.y;

	float3 albedo = brightness * brightness;
	albedo = lerp( albedo, InfectedGradient( brightness, clamp( round( variant.y ), 0, 15 ) ), skinMask );
	albedo = lerp( albedo, InfectedGradient( brightness, clamp( round( variant.z ), 0, 15 ) ), clothMask );

	// Valve samples the detail texture with its coordinates swapped.
	float4 detail = float4( 0.5, 0.5, 0.5, 1 );
	if ( g_flSourceInfectedHasDetail > 0.5 )
	{
		detail = g_tDetail.Sample( g_sDetail, detailUv.yx );
		detail.rgb = SrgbGammaToLinear( detail.rgb );
	}
	albedo = lerp( albedo, 2 * brightness * brightness * detail.rgb, detailMask );

	float blood = smoothstep( g_vSourceInfectedBloodRange.x, g_vSourceInfectedBloodRange.y, bloodMask );
	albedo *= lerp( float3( 1, 1, 1 ), g_vSourceInfectedBloodColor, blood );

	surface.Albedo = albedo;
	surface.PhongMask = lerp( lerp( phongMask, detail.a, detailMask ), g_flSourceInfectedBloodSpecBoost, blood * detail.a );
	float4 exponents = g_vSourceInfectedPhongExponents;
	surface.PhongExponent = lerp( lerp( exponents.z, lerp( exponents.y, exponents.x, detailMask ), skinMask ), exponents.w, blood );
	surface.GlowMask = glowMask * saturate( g_flSourceInfectedEyeGlow );
	return Biled( surface );
}
