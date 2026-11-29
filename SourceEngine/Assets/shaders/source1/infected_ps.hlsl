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
		return surface;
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
	return surface;
}
