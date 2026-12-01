using System;
using System.Globalization;

namespace Source1.L4d2;

/// <summary>
/// One ellipsoid of a wound in the body's rest pose (model space, before skinning): its centre and axes, the axes already divided
/// by the radii so a point is inside when its offset, taken along them, lands within the unit sphere.
/// </summary>
public sealed record WoundShape( Vector3 Center, Vector3 X, Vector3 Y, Vector3 Z );

/// <summary>
/// One DamageCutout of Left 4 Dead 2's scripts/damagecutout*.txt: a wound an infected can take.
/// <list type="bullet">
/// <item>It is cut into the body by its Primary and Secondary ellipsoids, and its Model (the flesh and bone inside) shown in the
/// gap.</item>
/// <item>It is caused by its Type (gunshot, dismember, headshot, slash, explosion, chainsaw, decapitate) on its HitBoxes (-1: anywhere).</item>
/// <item>It is either Fatal or not, and rules out the wounds on its ExclusionList.</item>
/// <item>It throws its Gibs from models/infected/limbs, and plays one of its ParticleEffect, picked by weight, at its ParticleAttach.</item>
/// </list>
/// </summary>
public sealed record DamageCutout( string Name, string Model, IReadOnlySet<string> Types, int[] Hitboxes, bool Fatal, string[] Gibs,
	string[] Excludes, string ParticleAttach, (string Name, float Weight)[] Particles, WoundShape[] Shapes )
{
	public bool Is( string type ) => Types.Contains( type );
	public bool Anywhere => Hitboxes.Contains( -1 );
	/// <summary>Whether it takes the head off, or the top of it: the neck wounds (blown off, cut off) and the brain wounds.</summary>
	public bool TakesHead => Model.Contains( "_w_neck", StringComparison.OrdinalIgnoreCase ) || Model.Contains( "_w_head_brain", StringComparison.OrdinalIgnoreCase );
}

/// <summary>
/// The wounds each infected body can take, read from the cutout script that fits it: damagecutout_female for the women,
/// damagecutout_l4d1 and damagecutout_female_l4d1 for the first game's infected, damagecutout_ceda for the CEDA hazmat suits,
/// damagecutout_laughriot for the riot police; the rest take damagecutout with damagecutout_melee's slash wounds. Each wound's
/// ellipsoids are given in the pelvis frame of the body's rest pose; the shader cuts them against the body's vertices before
/// skinning, so the cut follows the body as it moves.
/// </summary>
public static class DamageCutouts
{
	static readonly Dictionary<string, DamageCutout[]> Sets = new( StringComparer.OrdinalIgnoreCase );
	const string Pelvis = "ValveBiped.Bip01_Pelvis";

	/// <summary>The scripts for a body model, such as models/infected/common_female_tankTop_jeans.mdl.</summary>
	public static string[] ScriptsFor( string model )
	{
		var name = System.IO.Path.GetFileNameWithoutExtension( model ?? "" ).ToLowerInvariant();
		var female = name.Contains( "female" ) || name.Contains( "fem_" );
		var firstGame = name.EndsWith( "_l4d1" ) || System.Text.RegularExpressions.Regex.IsMatch( name, @"^common_(fe)?male0\d" );
		if ( name.Contains( "ceda" ) ) return ["damagecutout_ceda"];
		if ( name.Contains( "riot" ) ) return ["damagecutout_laughriot"];
		if ( firstGame ) return [female ? "damagecutout_female_l4d1" : "damagecutout_l4d1"];
		return female ? ["damagecutout_female"] : ["damagecutout", "damagecutout_melee"];
	}

	/// <summary>The wounds a body model can take, or none outside Left 4 Dead 2.</summary>
	public static DamageCutout[] For( Model body )
	{
		if ( body is null || !body.IsValid() ) return [];
		var relative = RelativePath( body );
		if ( relative is null ) return [];
		lock ( Sets )
		{
			if ( Sets.TryGetValue( relative, out var known ) ) return known;
			var set = Read( body, relative );
			Sets[relative] = set;
			return set;
		}
	}

	static readonly Dictionary<Model, Dictionary<string, Transform>> BindPoses = new();

	/// <summary>The body's bones in its bind pose (model space, the pose its vertices are given in), by name.</summary>
	public static IReadOnlyDictionary<string, Transform> BindPose( Model body )
	{
		if ( body is null || !body.IsValid() ) return null;
		lock ( BindPoses )
		{
			if ( BindPoses.TryGetValue( body, out var known ) ) return known;
			var pose = new Dictionary<string, Transform>( StringComparer.OrdinalIgnoreCase );
			Transform Of( BoneCollection.Bone bone ) => pose.TryGetValue( bone.Name, out var t ) ? t
				: pose[bone.Name] = bone.Parent is { } parent ? Of( parent ).ToWorld( bone.LocalTransform ) : bone.LocalTransform;
			foreach ( var bone in body.Bones.AllBones ) Of( bone );
			return BindPoses[body] = pose;
		}
	}

	/// <summary>A mounted model's path within its game, as models/infected/common_male_tshirt_cargos.mdl.</summary>
	static string RelativePath( Model model )
	{
		var name = model.ResourcePath ?? model.Name ?? "";
		var start = name.IndexOf( "://", StringComparison.Ordinal );
		if ( start < 0 ) return null;
		var rest = name[(start + 3)..];
		var slash = rest.IndexOf( '/' );
		if ( slash < 0 ) return null;
		rest = rest[(slash + 1)..];
		return rest.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) ? rest[..^5] : rest;
	}

	static DamageCutout[] Read( Model body, string relative )
	{
		if ( Sandbox.Mounting.Directory.Get( MountContent.Of( body ) ) is not Mount mount ) return [];
		IReadOnlyDictionary<string, Transform> rest;
		try { rest = mount.RestPose( relative ); }
		catch ( Exception e ) when ( e is IOException or InvalidDataException or NotSupportedException )
		{
			Log.Trace( $"{relative}: no rest pose for wounds: {e.Message}" );
			return [];
		}
		if ( !rest.TryGetValue( Pelvis, out var pelvis ) ) return [];
		var cutouts = new List<DamageCutout>();
		foreach ( var script in ScriptsFor( relative ) )
			foreach ( var block in mount.CutoutScript( script ) )
				if ( Parse( block, pelvis ) is { } cutout )
					cutouts.Add( cutout );
		return cutouts.ToArray();
	}

	static DamageCutout Parse( VmtNode block, Transform pelvis )
	{
		string Value( string key ) => block.Children.LastOrDefault( c => !c.IsBlock && c.Name.Equals( key, StringComparison.OrdinalIgnoreCase ) )?.Value;
		string[] List( string key ) => (Value( key ) ?? "").Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		var model = Value( "Model" );
		if ( string.IsNullOrWhiteSpace( model ) ) return null;

		var hitboxes = List( "HitBoxes" ).Select( x => int.TryParse( x, out var i ) ? i : -2 ).Where( x => x >= -1 ).ToArray();

		var shapes = new List<WoundShape>();
		foreach ( var key in new[] { "Primary", "Secondary" } )
		{
			if ( block.Children.FirstOrDefault( c => c.IsBlock && c.Name.Equals( key, StringComparison.OrdinalIgnoreCase ) ) is not { } shape ) continue;
			Vector3 V( string k ) => Vec( shape.Children.FirstOrDefault( c => !c.IsBlock && c.Name.Equals( k, StringComparison.OrdinalIgnoreCase ) )?.Value );
			var scale = V( "Scale" );
			if ( scale.x <= 0 || scale.y <= 0 || scale.z <= 0 ) continue;
			var lookAt = V( "LookAt" ).Normal;
			var up = V( "Up" ).Normal;
			var side = Vector3.Cross( up, lookAt ).Normal;
			// The pelvis frame of the rest pose, into the model's.
			var center = pelvis.PointToWorld( V( "Center" ) );
			Vector3 Axis( Vector3 axis ) => pelvis.Rotation * axis;
			shapes.Add( new WoundShape( center, Axis( side ) / scale.x, Axis( up ) / scale.y, Axis( lookAt ) / scale.z ) );
		}
		if ( shapes.Count == 0 ) return null;

		var particles = new List<(string, float)>();
		var effects = List( "ParticleEffect" );
		for ( var i = 0; i + 1 < effects.Length; i += 2 )
			if ( float.TryParse( effects[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var weight ) )
				particles.Add( (effects[i], weight) );

		return new DamageCutout( block.Name, model, List( "Type" ).Select( x => x.ToLowerInvariant() ).ToHashSet(), hitboxes, Value( "Fatal" ) == "1",
			List( "Gibs" ), List( "ExclusionList" ), Value( "ParticleAttach" ), particles.ToArray(), shapes.ToArray() );
	}

	static Vector3 Vec( string text )
	{
		var parts = (text ?? "").Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		float F( int i ) => i < parts.Length && float.TryParse( parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 0;
		return new Vector3( F( 0 ), F( 1 ), F( 2 ) );
	}
}
