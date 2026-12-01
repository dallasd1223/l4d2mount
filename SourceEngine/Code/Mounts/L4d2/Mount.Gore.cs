using System;
using System.Collections.Concurrent;

namespace Source1.L4d2;

/// <summary>Left 4 Dead 2's gore data: the infected's damage cutout scripts and the rest pose their wounds are placed in.</summary>
public sealed partial class Mount
{
	readonly ConcurrentDictionary<string, IReadOnlyList<VmtNode>> _cutoutScripts = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, Transform>> _restPoses = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The DamageCutout blocks of a scripts/damagecutout*.txt file, or none when the game lacks it.</summary>
	internal IReadOnlyList<VmtNode> CutoutScript( string name ) => _cutoutScripts.GetOrAdd( name, file =>
	{
		var path = $"scripts/{file}.txt";
		try
		{
			var text = System.Text.Encoding.UTF8.GetString( GetFileBytes( path ) );
			var root = VmtFile.ParseKeyValues( text, path ).FirstOrDefault( x => x.IsBlock );
			return root?.Children.Where( x => x.IsBlock ).ToArray() ?? [];
		}
		catch ( Exception e ) when ( e is IOException or InvalidDataException or NotSupportedException )
		{
			Log.Trace( $"{path}: damage cutouts were not read: {e.Message}" );
			return [];
		}
	} );

	/// <summary>
	/// The model's bones in its Source rest pose, by name, in model space. The cutouts are placed against it; the mounted model
	/// itself is posed differently (its physics pose).
	/// </summary>
	internal IReadOnlyDictionary<string, Transform> RestPose( string model ) => _restPoses.GetOrAdd( model, path =>
	{
		var mdl = ReadSourceModel( path ).Source.Mdl;
		var world = new Transform[mdl.Bones.Length];
		var pose = new Dictionary<string, Transform>( StringComparer.OrdinalIgnoreCase );
		for ( var i = 0; i < world.Length; i++ )
		{
			var bone = mdl.Bones[i];
			var local = new Transform( bone.Position, bone.Quaternion );
			world[i] = bone.Parent >= 0 && bone.Parent < i ? world[bone.Parent].ToWorld( local ) : local;
			pose[mdl.GetBoneName( i )] = world[i];
		}
		return pose;
	} );
}
