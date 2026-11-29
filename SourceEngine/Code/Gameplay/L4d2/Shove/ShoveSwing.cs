namespace Source1.L4d2;

/// <summary>
/// Host: one shove's swing. For z_gun_swing_duration it sweeps the arc in front of the shover's eyes, as they look, and
/// shoves each thing it reaches once. A swing that reaches nothing but a wall thuds against it.
/// </summary>
[Title( "L4D2 Shove Swing" )]
[Category( "Left 4 Dead 2" )]
public sealed class ShoveSwing : Component
{
	public GameObject Shover { get; set; }
	public Vector3 Origin { get; set; }
	public Vector3 Forward { get; set; }

	readonly HashSet<GameObject> _shoved = [];
	TimeSince _started;

	protected override void OnStart()
	{
		_started = 0;
		Sweep();
	}

	protected override void OnFixedUpdate()
	{
		if ( !Shover.IsValid() )
		{
			GameObject.Destroy();
			return;
		}
		Sweep();
		if ( _started < Shove.SwingDuration ) return;
		if ( _shoved.Count == 0 ) HitWall();
		GameObject.Destroy();
	}

	/// <summary>The shover's eyes as they are now, or where the swing began.</summary>
	(Vector3 Origin, Vector3 Forward) Eyes()
	{
		var player = Shover.Components.Get<PlayerController>();
		return player.IsValid() ? (player.EyeTransform.Position, player.EyeTransform.Forward) : (Origin, Forward);
	}

	void Sweep()
	{
		if ( !Shover.IsValid() ) return;
		var (origin, forward) = Eyes();
		var level = forward.WithZ( 0 ).Normal;
		foreach ( var found in Scene.FindInPhysics( new Sphere( origin, Shove.Range + 48 ) ) )
		{
			var target = Target( found );
			if ( target is null || target.Root == Shover.Root || _shoved.Contains( target ) ) continue;
			if ( !Shove.Reaches( Scene, Shover, origin, forward, target, out var point ) ) continue;

			_shoved.Add( target );
			var away = (target.WorldPosition - origin).WithZ( 0 );
			var direction = away.LengthSquared > 1 && away.Normal.Dot( level ) > 0 ? away.Normal : level;
			var sound = Shove.Apply( target, new ShoveInfo( Shover, origin, direction, point ) );
			if ( sound is not null ) Shove.Impact( sound, point );
		}
	}

	/// <summary>The thing a collider belongs to, as far as a shove is concerned: something shoveable, a person, or a loose body.</summary>
	static GameObject Target( GameObject found )
	{
		if ( found.Components.GetInAncestorsOrSelf<IShoveable>() is Component shoveable ) return shoveable.GameObject;
		if ( found.Components.GetInAncestorsOrSelf<PlayerController>() is { } player ) return player.GameObject;
		if ( found.Components.GetInAncestorsOrSelf<Rigidbody>() is { MotionEnabled: true } body ) return body.GameObject;
		return null;
	}

	void HitWall()
	{
		var (origin, forward) = Eyes();
		var hit = Scene.Trace.Ray( origin, origin + forward * Shove.Range ).IgnoreGameObjectHierarchy( Shover.Root )
			.WithoutTags( "trigger", "player", "npc" ).Run();
		if ( hit.Hit ) Shove.Impact( "Weapon.HitWorld", hit.HitPosition );
	}
}
