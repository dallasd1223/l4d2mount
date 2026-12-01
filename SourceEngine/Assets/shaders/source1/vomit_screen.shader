HEADER
{
	Description = "Left 4 Dead 2 bile on the screen: engine_post's vomit refraction and tint";
}

MODES
{
	Default();
	Forward();
}

COMMON
{
	#include "common/shared.hlsl"
}

struct VertexInput
{
	float3 vPositionOs : POSITION < Semantic( PosXyz ); >;
};

struct PixelInput
{
	float4 vPositionPs : SV_Position;
	float2 vUv : TEXCOORD0;
};

VS
{
	PixelInput MainVs( VertexInput v )
	{
		PixelInput i;
		i.vPositionPs = float4( v.vPositionOs.xy, 0, 1 );
		i.vUv = v.vPositionOs.xy * float2( 0.5, -0.5 ) + 0.5;
		return i;
	}
}

PS
{
	RenderState( DepthEnable, false );
	RenderState( DepthWriteEnable, false );
	RenderState( BlendEnable, false );

	Texture2D g_tScene < Attribute( "ColorBuffer" ); SrgbRead( true ); >;
	Texture2D g_tSplash < Attribute( "SplashTexture" ); SrgbRead( false ); >;
	Texture2D<float4> g_tSplats < Attribute( "SplatData" ); >;
	int g_nSplatCount < Attribute( "SplatCount" ); Default( 0 ); >;
	float g_flRefractScale < Attribute( "RefractScale" ); Default( 0.22 ); >;
	float3 g_vVomitColor1 < Attribute( "VomitColor1" ); Default3( 0.675, 0.735, 0.0 ); >;
	float3 g_vVomitColor2 < Attribute( "VomitColor2" ); Default3( 0.599, 0.646, 0.0 ); >;

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		// RenderVomitScreenSpaceParticles: the splats drawn over a neutral buffer, alpha blended in order.
		float2 ndc = float2( i.vUv.x * 2 - 1, 1 - i.vUv.y * 2 );
		float4 vomit = float4( 0.5, 0.5, 0.5, 0 );
		[loop]
		for ( int n = 0; n < g_nSplatCount; n++ )
		{
			float4 place = g_tSplats.Load( int3( n, 0, 0 ) );
			float4 turn = g_tSplats.Load( int3( n, 1, 0 ) );
			float2 local = ( ndc - place.xy ) / place.zw;
			// Into the sprite's own frame, turned by its roll and mirrored by its yaw flip.
			float2 sprite = float2( local.x * turn.x + local.y * turn.y, -local.x * turn.y + local.y * turn.x );
			sprite.x *= turn.z;
			if ( any( abs( sprite ) > 1 ) ) continue;
			float4 texel = g_tSplash.SampleLevel( g_sTrilinearClamp, sprite * float2( 0.5, -0.5 ) + 0.5, 0 );
			float a = texel.a * turn.w;
			vomit.rgb = lerp( vomit.rgb, texel.rgb, a );
			vomit.a = a + vomit.a * ( 1 - a );
		}

		// engine_post: the frame bent by the buffer's red and green, tinted between the two vomit colours by its blue.
		float2 offset = ( vomit.rg - 0.5 ) * 2 * g_flRefractScale * vomit.a;
		float3 scene = g_tScene.SampleLevel( g_sTrilinearClamp, saturate( i.vUv + offset * float2( 1, -1 ) ), 0 ).rgb;
		float3 tint = lerp( g_vVomitColor1, g_vVomitColor2, saturate( vomit.b ) );
		float3 color = lerp( scene, scene * tint * 1.4 + tint * 0.08, saturate( vomit.a ) );
		return float4( color, 1 );
	}
}
