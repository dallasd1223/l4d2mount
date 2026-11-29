using System;

namespace Source1;

internal sealed class MaterialLoader( string fullPath ) : ResourceLoader<SourceGameMount>
{
	protected override object Load()
	{
		try
		{
			var source = Host.GetSourceMaterial( fullPath );
			var material = source.CreateMaterial( null );
			Host.TrackMaterialSource( material, source );
			return material;
		}
		catch ( Exception e ) when ( e is FileNotFoundException or InvalidDataException or NotSupportedException )
		{
			Log.Trace( $"{fullPath}: material was not imported: {e.Message} Using the error material." );
			var material = Material.Load( "materials/error.vmat" );
			if ( material == null || !material.IsValid || material.IsError )
				throw new InvalidOperationException( $"{fullPath}: the engine error material could not be loaded.", e );
			return material;
		}
	}
}

internal sealed partial class SourceMaterialBuilder
{
	private SourceGameMount Host { get; }
	private string FullPath { get; }
	private readonly string contentRoot;
	private readonly VmtParameters parameters;
	private readonly string shaderName;
	private readonly TextureTransforms transforms;
	private readonly MaterialAlpha alpha;
	private readonly TextureAnimation? animation;
	private readonly VmtNode proxies;

	internal SourceMaterialBuilder( SourceGameMount mount, string path, VmtFile vmt )
	{
		Host = mount;
		FullPath = path;
		contentRoot = SourceGameMount.GetContentRoot( path, "materials" );
		parameters = new VmtParameters( VmtFile.SelectParameters( vmt ), FullPath );
		shaderName = Host.ResolveShader( VmtFile.NormalizeShaderName( vmt.ShaderName ) );
		proxies = vmt.Root.GetBlock( "proxies" );
		(transforms, alpha, animation) = GetMaterialProxies( vmt, shaderName, parameters );
	}

	internal Material CreateMaterial( string resourceName, bool mapSurface = false, bool screenOverlay = false )
	{
		if ( screenOverlay && shaderName != "refract" )
			throw new NotSupportedException( $"{FullPath}: underwater overlay shader '{shaderName}' is not supported." );
		proxyProgram?.ResetInstructions();
		var material = shaderName switch
		{
			"eyes" or "eyerefract" => CreateEye( shaderName == "eyerefract", parameters, resourceName ),
			"unlittwotexture" => CreateTwoTexture( parameters, transforms, animation, resourceName ),
			"modulate" => CreateModulate( parameters, transforms, alpha, animation, resourceName ),
			"windowimposter" => CreateWindowImposter( resourceName ),
			"shatteredglass" => CreateShatteredGlass( resourceName ),
			"teeth" => CreateTeeth( parameters, resourceName ),
			"infected" => CreateInfected( parameters, transforms, alpha, animation, resourceName ),
			"refract" or "core" => CreateRefract( shaderName == "core", resourceName, screenOverlay: screenOverlay ),
			"aftershock" => CreateRefract( false, resourceName, aftershock: true ),
			"cloud" => CreateCloud( resourceName ),
			"volumeclouds" => CreateVolumeClouds( resourceName ),
			"monitorscreen" => CreateMonitor( resourceName, mapSurface ),
			"water" => CreateEffect( true, parameters, transforms, alpha, animation, resourceName ),
			"worldvertextransition" => CreateSurface( "lightmappedgeneric", parameters, transforms, alpha, animation, resourceName, mapSurface: true ),
			"lightmapped_4wayblend" => CreateSurface( "lightmapped_4wayblend", parameters, transforms, alpha, animation, resourceName, mapSurface: true ),
			"vertexlitgeneric" or "lightmappedgeneric" or "unlitgeneric" or "vortwarp" or "worldtwotextureblend"
				=> CreateSurface( shaderName, parameters, transforms, alpha, animation, resourceName, mapSurface ),
			_ => throw new NotSupportedException( $"{FullPath}: unsupported Source material shader '{shaderName}'." )
		};
		// Dedicated servers have no shader-generated attributes when building map geometry.
		if ( Application.IsDedicatedServer )
		{
			if ( material.GetFeature( "F_TRANSLUCENT" ) != 0 ) material.Attributes.Set( "translucent", 1 );
			if ( material.GetFeature( "F_ALPHA_TEST" ) != 0 ) material.Attributes.Set( "alphatest", 1 );
		}
		BindProxyProgram( material );
		material.Set( "g_bFogEnabled", !screenOverlay && !parameters.Boolean( "$nofog" ) );
		material.Attributes.Set( "PhysicsSurfaceProperties", Host.GetSurfaceBindingName( parameters.String( "$surfaceprop", "default" ), FullPath ) );
		UpdateProbeUsage( material );
		return material;
	}

	private Material CreateWindowImposter( string name )
	{
		var material = CreateShaderMaterial( "shaders/source1/windowimposter.shader", name );
		material.SetFeature( "F_TRANSLUCENT", 1 );
		var environment = parameters.String( "$envmap" );
		if ( !string.IsNullOrWhiteSpace( environment ) && !environment.Equals( "env_cubemap", StringComparison.OrdinalIgnoreCase ) )
			LoadEnvironmentTexture( environment, parameters.Integer( "$envmapframe" ) ).Bind( material, "g_tEnvCube" );
		return material;
	}

	private Material CreateShatteredGlass( string name )
	{
		var material = CreateShaderMaterial( "shaders/source1/shatteredglass.shader", name );
		material.SetFeature( "F_TRANSLUCENT", 1 );
		material.SetFeature( "F_RENDER_BACKFACES", 1 );
		LoadSurfaceTexture( parameters.String( "$basetexture" ), 0, null ).Bind( material, "g_tColor" );
		material.Set( "g_tEdge", Texture.White );
		return material;
	}

	private Material CreateShaderMaterial( string shader, string resourceName = null, bool translucent = false )
	{
		var name = resourceName ?? $"source1/{Host.Ident}/{System.IO.Path.ChangeExtension( FullPath, ".vmat" )}";
		var material = Material.Create( name, shader, anonymous: false )
			?? throw new InvalidOperationException( $"Could not create '{FullPath}' using {shader}." );
		if ( translucent && Application.IsDedicatedServer ) material.Attributes.Set( "translucent", 1 );
		return material;
	}

	internal static void UpdateProbeUsage( Material material )
	{
		if ( !IsSurfaceShader( material ) )
			return;

		material.Attributes.Set( "UsesBakedLightingFromProbe", IsLitSurfaceShader( material )
			&& material.GetFeature( "F_SOURCE_LIGHTMAP" ) == 0
			&& material.GetFeature( "F_SOURCE_PROP_LIGHTING" ) == 0 );
	}

	internal static bool IsSurfaceShader( Material material ) => material.ShaderName is
		"shaders/source1/vertexlitgeneric.shader" or "shaders/source1/lightmappedgeneric.shader"
		or "shaders/source1/unlitgeneric.shader" or "shaders/source1/worldvertextransition.shader"
		or "shaders/source1/lightmapped_4wayblend.shader"
		or "shaders/source1/vortwarp.shader" or "shaders/source1/monitorscreen.shader"
		or "shaders/source1/worldtwotextureblend.shader";

	internal static bool IsLitSurfaceShader( Material material ) => IsSurfaceShader( material )
		&& material.ShaderName is not ("shaders/source1/unlitgeneric.shader" or "shaders/source1/monitorscreen.shader")
		&& (material.ShaderName != "shaders/source1/vortwarp.shader" || material.GetFeature( "F_SOURCE_UNLIT" ) == 0);
}
