using System;
using Sandbox.Npcs.Layers;

namespace Source1;

/// <summary>
/// The ground motion a sequence authors. Its clips play in place, so whatever plays one moves the body along this itself:
/// a corpse through its death, a creature getting up.
/// </summary>
public static class SequenceMotion
{
	static readonly string[] Ignored = ["trigger", "ragdoll", "npc", "player", "debris"];

	/// <summary>The sequence's ground motion and turn from its start to <paramref name="cycle"/>, in its starting frame, along its path where it varies.</summary>
	public static (Vector3 Position, float Yaw) Travelled( SourceModelSequenceData sequence, float cycle )
	{
		cycle = Math.Clamp( cycle, 0, 1 );
		if ( sequence.MovementPath is not { Length: > 1 } path )
			return (sequence.Movement * cycle, 0);

		var position = cycle * (path.Length - 1);
		var index = Math.Min( (int)position, path.Length - 2 );
		var t = position - index;
		var yaw = sequence.MovementYaw is { Length: > 1 } turn ? MathX.Lerp( turn[index], turn[index + 1], t ) : 0;
		return (Vector3.Lerp( path[index], path[index + 1], t ), yaw);
	}

	/// <summary>How far a stepping body climbs or drops onto the floor, as Source's step height; a deeper drop is a fall.</summary>
	public const float StepHeight = 18;

	/// <summary>Where a body standing at <paramref name="from"/> ends up heading for <paramref name="target"/>: short of walls, on the floor.</summary>
	public static Vector3 Step( GameObject self, Vector3 from, Vector3 target ) => Step( self, from, target, out _ );

	/// <summary>
	/// Where a body standing at <paramref name="from"/> ends up heading for <paramref name="target"/>: short of walls, and on the
	/// floor within a step up or down. Past a ledge there is no floor: the body keeps its height and <paramref name="grounded"/>
	/// is false, for whatever moves it to let it fall.
	/// </summary>
	public static Vector3 Step( GameObject self, Vector3 from, Vector3 target, out bool grounded )
	{
		var raise = Vector3.Up * StepHeight;
		var wall = self.Scene.Trace.Ray( from + raise, target.WithZ( from.z ) + raise ).Radius( 8 )
			.IgnoreGameObjectHierarchy( self ).WithoutTags( Ignored ).Run();
		if ( wall.Hit )
			target = wall.EndPosition - raise;
		var floor = self.Scene.Trace.Ray( target + raise, target + Vector3.Down * StepHeight )
			.IgnoreGameObjectHierarchy( self ).WithoutTags( Ignored ).Run();
		grounded = floor.Hit;
		return floor.Hit ? floor.EndPosition : target;
	}

	/// <summary>
	/// Where the floor ends heading from <paramref name="from"/> along <paramref name="heading"/>, within <paramref name="reach"/>:
	/// the first point with no floor within a step below. Null when the floor runs on that far.
	/// </summary>
	public static Vector3? Edge( GameObject self, Vector3 from, Vector3 heading, float reach )
	{
		heading = heading.WithZ( 0 ).Normal;
		for ( var distance = 4f; distance <= reach; distance += 4 )
		{
			var point = from + heading * distance;
			if ( Floor( self, point, StepHeight ) is null )
				return point;
		}
		return null;
	}

	/// <summary>The floor under a point within <paramref name="depth"/>, ignoring bodies and triggers, or null.</summary>
	public static Vector3? Floor( GameObject self, Vector3 point, float depth )
	{
		var floor = self.Scene.Trace.Ray( point + Vector3.Up * StepHeight, point + Vector3.Down * depth )
			.IgnoreGameObjectHierarchy( self ).WithoutTags( Ignored ).Run();
		return floor.Hit ? floor.EndPosition : null;
	}
}

/// <summary>Holds a creature's body while a sequence moves it: off the navmesh and out of its walking, so only the sequence moves it.</summary>
[Title( "Source Sequence Mover" )]
[Category( "Source 1" )]
public sealed class SequenceMover : MovementLayer
{
	public override bool IsMoving => false;
	public override MovementStatus Status => MovementStatus.Idle;
	public override void MoveTo( Vector3 target, float stopDistance = 10f, float? speed = null, GameObject faceTarget = null ) { }
	public override void Stop() { }
}
