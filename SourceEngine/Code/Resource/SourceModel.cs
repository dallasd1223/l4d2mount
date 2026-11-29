using System;

namespace Source1;

internal sealed class SourceModel( SourceGameMount mount, string path, (MdlFile Mdl, VtxFile Vtx, PhyFile Physics) source,
	Transform[] referencePose = null, MdlFile.ImportedAnimations animations = null )
{
	internal (MdlFile Mdl, VtxFile Vtx, PhyFile Physics) Source { get; } = source;
	internal Transform[] ReferencePose { get; } = referencePose;

	internal Model Build( string name )
	{
		// Procedural helpers deform the authored mesh after animation. Pre-skinning it
		// into the first sequence pose distorts vertices shared by multiple bones.
		var bindPose = Source.Mdl.QuaternionBones.Length > 0 && animations?.Clips.Count > 0 ? null : ReferencePose;
		return new SourceModelBuilder( mount, path ).BuildModel( Source.Mdl, Source.Vtx, Source.Physics, name, bindPose, animations: animations );
	}

	internal Model BuildStaticProp( string contentRoot, int index, uint flags, bool hdr, bool diskLighting,
		Transform transform, Vector3? lightingOrigin, Func<Vector3, PropLightingState> fallback, SourceMaterialOverrides shadows,
		Dictionary<Material, Material> vertexLitMaterials )
		=> new SourceModelBuilder( mount, path ).CreateStaticPropModel( Source, contentRoot, index, flags, hdr,
			diskLighting, transform, lightingOrigin, fallback, shadows, ReferencePose, vertexLitMaterials );

	internal static SourceModel Read( SourceGameMount mount, string filename, bool readLighting,
		Func<string, Stream> open, Func<string, Stream> tryOpen, Dictionary<string, WeakReference<MdlFile.AnimationFile>> animationFiles )
	{
		filename = filename.Replace( '\\', '/' );
		using var mdlStream = open( filename );
		var mdl = new MdlFile( mdlStream );
		var bones = Enumerable.Range( 0, mdl.BoneCount ).Select( mdl.GetBoneName ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		PhyFile physics = null;
		try
		{
			physics = ReadPhysics( System.IO.Path.ChangeExtension( filename, ".phy" ), mdl.Checksum, bones, filename, tryOpen );
		}
		catch ( Exception e ) when ( e is InvalidDataException or NotSupportedException )
		{
			Log.Trace( $"{filename}: physics was not imported: {e.Message}" );
		}
		// A skeletal model without physics of its own may share its included animation model's, as Left 4 Dead's common
		// infected share anim_common's ragdoll: the bodies are built on that model's skeleton.
		if ( physics is null && !mdl.IsStaticProp )
			physics = IncludedPhysics( mdl, mdlStream, bones, filename, tryOpen );
		Transform[] referencePose = null;
		if ( !mdl.IsStaticProp && (physics is null || physics is { Solids.Count: 1, Constraints.Count: 0 }) )
		{
			try
			{
				Stream OpenAnimation( string path ) =>
					open( path.StartsWith( "models/", StringComparison.OrdinalIgnoreCase )
						? path : filename[..(filename.LastIndexOf( '/' ) + 1)] + path );
				referencePose = physics is null
					? mdl.ReadSequenceReferencePose( mdlStream, OpenAnimation )
					: mdl.ReadPhysicsReferencePose( mdlStream, OpenAnimation );
			}
			catch ( Exception e ) when ( e is InvalidDataException or NotSupportedException or FileNotFoundException )
			{
				Log.Trace( $"{filename}: initial model pose is unavailable; authored bind pose retained: {e.Message}" );
			}
		}
		MdlFile.ImportedAnimations animations = null;
		if ( animationFiles is not null )
		{
			try
			{
				animations = mdl.ReadAnimations( mdlStream, filename, open, animationFiles );
			}
			catch ( Exception e ) when ( MdlFile.IsDataError( e ) )
			{
				Log.Trace( $"{filename}: animations were not imported: {e.Message}" );
				animations = new( [], [], [], [], [] );
			}
		}
		if ( mdl.TotalVertices == 0 )
			return new SourceModel( mount, filename, (mdl, null, physics), referencePose, animations );
		using var vvdStream = open( System.IO.Path.ChangeExtension( filename, ".vvd" ) );
		using var vtxStream = open( System.IO.Path.ChangeExtension( filename, ".dx90.vtx" ) );
		var vvd = new VvdFile( vvdStream );
		return new SourceModel( mount, filename, (mdl, new VtxFile( vtxStream, mdl, vvd, readLighting: readLighting ), physics), referencePose, animations );
	}

	/// <summary>
	/// The physics of the first included model that has some, checked against that model's own checksum, when every one
	/// of its solids names a bone this model has.
	/// </summary>
	static PhyFile IncludedPhysics( MdlFile mdl, Stream mdlStream, HashSet<string> bones, string filename, Func<string, Stream> tryOpen )
	{
		string[] includes;
		try
		{
			includes = mdl.ReadIncludeModels( mdlStream );
		}
		catch ( Exception e ) when ( MdlFile.IsDataError( e ) )
		{
			return null;
		}

		foreach ( var include in includes )
		{
			try
			{
				using var includeStream = tryOpen( include );
				if ( includeStream is null )
					continue;
				if ( ReadPhysics( System.IO.Path.ChangeExtension( include, ".phy" ), new MdlFile( includeStream ).Checksum, bones, filename, tryOpen ) is { } physics )
				{
					if ( physics.Solids.All( solid => bones.Contains( solid.Name ) ) )
						return physics;
					Log.Trace( $"{filename}: {physics.SourceName} names bones this model lacks; its physics was not shared." );
				}
			}
			catch ( Exception e ) when ( e is InvalidDataException or NotSupportedException )
			{
				Log.Trace( $"{filename}: {include}'s physics was not imported: {e.Message}" );
			}
		}
		return null;
	}

	/// <summary>
	/// The physics at <paramref name="phyPath"/>, compiled with the model of <paramref name="checksum"/>; or, as Left 4 Dead 2
	/// ships some, compiled with an earlier build of it, when every solid still names a bone in <paramref name="bones"/>.
	/// </summary>
	static PhyFile ReadPhysics( string phyPath, int checksum, HashSet<string> bones, string filename, Func<string, Stream> tryOpen )
	{
		using ( var stream = tryOpen( phyPath ) )
		{
			if ( stream is null )
				return null;
			try
			{
				return new PhyFile( stream, phyPath, checksum );
			}
			catch ( InvalidDataException e ) when ( e.Message.Contains( "checksum", StringComparison.OrdinalIgnoreCase ) )
			{
				Log.Trace( $"{filename}: {e.Message} Checking its solids against the model's bones." );
			}
		}

		using var again = tryOpen( phyPath );
		var physics = again is null ? null : new PhyFile( again, phyPath, null );
		return physics is not null && physics.Solids.All( solid => bones.Contains( solid.Name ) ) ? physics : null;
	}
}
