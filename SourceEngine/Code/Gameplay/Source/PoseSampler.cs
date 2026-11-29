using System;
using System.Runtime.CompilerServices;
using Sandbox.Animation;

namespace Source1;

/// <summary>
/// Where a sequence puts a body's key bones as it plays, in the body's own frame (x ahead, z up, ignoring the sequence's
/// ground motion): the pelvis, the head and both hands, through the whole sequence. Read from the sequence's clip itself, a
/// frame at a time, by chaining each bone's pose up through its parents. Gameplay uses it to fit a sequence to the world,
/// such as a climb whose hands must land on the ledge or a get-up that must start over a fallen body.
/// </summary>
public static class PoseSampler
{
	/// <summary>The tracked bones at one moment of a sequence.</summary>
	public readonly record struct Frame( float Cycle, Vector3 Pelvis, Vector3 Head, Vector3 LeftHand, Vector3 RightHand );

	[SkipHotload]
	static readonly ConditionalWeakTable<Model, Dictionary<string, Frame[]>> Tracks = new();

	/// <summary>The sequence's track, a frame per frame of its clip, or null when the model has no such clip.</summary>
	public static Frame[] Track( Model model, string clip )
	{
		if ( model is null || clip is null )
			return null;
		var tracks = Tracks.GetValue( model, _ => new() );
		if ( tracks.TryGetValue( clip, out var track ) )
			return track;
		track = Read( model, clip );
		tracks[clip] = track;
		return track;
	}

	/// <summary>The tracked bones at a cycle of the sequence.</summary>
	public static Frame? At( Model model, string clip, float cycle )
	{
		if ( Track( model, clip ) is not { Length: > 0 } track )
			return null;
		cycle = Math.Clamp( cycle, 0, 1 );
		for ( var i = 1; i < track.Length; i++ )
		{
			if ( track[i].Cycle < cycle ) continue;
			var a = track[i - 1];
			var b = track[i];
			var t = b.Cycle > a.Cycle ? (cycle - a.Cycle) / (b.Cycle - a.Cycle) : 0;
			return new Frame( cycle, Vector3.Lerp( a.Pelvis, b.Pelvis, t ), Vector3.Lerp( a.Head, b.Head, t ),
				Vector3.Lerp( a.LeftHand, b.LeftHand, t ), Vector3.Lerp( a.RightHand, b.RightHand, t ) );
		}
		return track[^1];
	}

	static Frame[] Read( Model model, string name )
	{
		if ( !model.AnimationClips().TryGetValue( name, out var clip ) || clip is null || !clip.IsValid || clip.Skeleton is not { IsValid: true } skeleton )
			return null;
		var bones = skeleton.Bones;
		int Find( params string[] names ) => bones.FirstOrDefault( b => names.Any( n => b.Name.Contains( n, StringComparison.OrdinalIgnoreCase ) ) )?.Index ?? -1;
		var pelvis = Find( "Pelvis" );
		var head = Find( "Head" );
		var left = Find( "L_Hand", "Hand_L", "LeftHand" );
		var right = Find( "R_Hand", "Hand_R", "RightHand" );

		var count = Math.Max( clip.FrameCount, 2 );
		var frames = new Frame[count];
		var pose = new Transform[bones.Count];
		for ( var f = 0; f < count; f++ )
		{
			var cycle = f / (float)(count - 1);
			// Bones come parents first: each is its parent's pose times its own.
			for ( var b = 0; b < bones.Count; b++ )
			{
				var local = clip.GetLocalTransform( cycle, b );
				var parent = bones[b].ParentIndex;
				pose[b] = parent >= 0 && parent < b ? pose[parent].ToWorld( local ) : local;
			}
			Vector3 At( int bone ) => bone >= 0 ? pose[bone].Position : Vector3.Zero;
			frames[f] = new Frame( cycle, At( pelvis ), At( head ), At( left ), At( right ) );
		}
		return frames;
	}
}
