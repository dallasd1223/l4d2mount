using System;

namespace Source1;

internal sealed partial class SourceMaterialBuilder
{
	/// <summary>
	/// Left 4 Dead 2's common infected. Their base texture holds masks and a brightness channel, which pick colours
	/// from a gradient palette; see infected_ps.hlsl. The variant (quadrant sheet, skin row, clothing row) comes from
	/// the material, as the body-part gibs set it, or per instance from the renderer's <c>SourceInfectedVariant</c>.
	/// Wound cutouts and burning are not implemented.
	/// </summary>
	private Material CreateInfected( VmtParameters parameters, TextureTransforms transforms, MaterialAlpha alpha, TextureAnimation? animation, string resourceName )
	{
		var name = resourceName ?? $"{FullPath}.vmat";
		var basePath = parameters.String( "$basetexture" );
		var gradientPath = parameters.String( "$gradienttexture" );
		if ( string.IsNullOrWhiteSpace( basePath ) || string.IsNullOrWhiteSpace( gradientPath ) )
			throw new InvalidDataException( $"{name}: Infected materials need both $basetexture and $gradienttexture." );

		var material = CreateSurface( "vertexlitgeneric", parameters, transforms, alpha, animation, resourceName );
		LoadSurfaceTexture( basePath, parameters.Integer( "$frame" ) ).Bind( material, "g_tSourceInfectedMask" );
		LoadSurfaceTexture( gradientPath ).Bind( material, "g_tSourceInfectedGradient", clamp: true );

		// The infected shader blends the detail texture itself, by the base texture's detail mask.
		material.Set( "g_flSourceInfectedHasDetail", !string.IsNullOrWhiteSpace( parameters.String( "$detail" ) ) );
		material.Set( "g_flSourceInfectedVariation", !parameters.Boolean( "$disablevariation" ) );
		material.Set( "g_flSourceHasDetail", false );
		material.Set( "g_flSourceUseBaseAlpha", false );
		var phong = parameters.Boolean( "$phong" );
		material.Set( "g_flSourcePhong", phong );
		material.Set( "g_flSourceSkin", phong );
		material.Set( "g_nSourcePhongMask", 2 );

		material.Set( "g_vSourceInfectedVariant", new Vector3( parameters.Integer( "$sheetindex" ),
			parameters.Integer( "$skintintgradient" ), parameters.Integer( "$colortintgradient", 8 ) ) );
		material.Set( "g_vSourceInfectedBloodColor", ToLinear( parameters.Vector( "$bloodcolor", new Vector3( 1, 0, 0 ) ) ) );
		material.Set( "g_vSourceInfectedBloodRange", parameters.Pair( "$bloodmaskrange", new Vector2( 0, 1 ) ) );
		material.Set( "g_flSourceInfectedBloodSpecBoost", parameters.Float( "$bloodspecboost", 1 ) );
		material.Set( "g_vSourceInfectedPhongExponents", new Vector4( parameters.Float( "$detailphongexponent", 100 ),
			parameters.Float( "$skinphongexponent", 16 ), parameters.Float( "$defaultphongexponent", 30 ),
			parameters.Float( "$bloodphongexponent", 200 ) ) );
		material.Set( "g_flSourceInfectedEyeGlow", parameters.Boolean( "$eyeglow" ) );
		material.Set( "g_vSourceInfectedEyeGlowColor", parameters.Vector( "$eyeglowcolor", new Vector3( 1, 1, 0.5f ) ) );

		if ( parameters.Boolean( "$wounded" ) || parameters.Boolean( "$burning" ) )
			Log.Trace( $"{name}: Infected wound cutouts and burning are not implemented; drawing the unharmed surface." );
		return material;
	}
}
