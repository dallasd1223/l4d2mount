using System;

namespace Source1.L4d2;

/// <summary>
/// CInferno, the fire a molotov leaves: flames spread over the ground from where it broke (molotov_explosion), each burning
/// for about inferno_flame_lifetime (molotov_groundfire) and doing inferno_damage a second to whatever stands in it. For
/// inferno_per_flame_spawn_duration each flame tries to start another inferno_flame_spacing away, carried along the throw and
/// turned up to inferno_spawn_angle from its parent's heading, first every inferno_initial_spawn_interval and slower each
/// generation (inferno_child_spawn_interval_multiplier, up to inferno_max_child_spawn_interval), to inferno_child_spawn_max_depth
/// generations, inferno_max_flames in all and within inferno_max_range of the start. Survivors take the damage scaled by
/// survivor_burn_factor_normal; the infected it touches catch fire (<see cref="Burning"/>).
/// Approximation: each flame's reach is a box around it, and the spread's trace and velocity rules are simplified.
/// </summary>
[Title( "L4D2 Inferno" )]
[Category( "Left 4 Dead 2" )]
public sealed class Inferno : Component
{
	/// <summary>inferno_flame_lifetime.</summary>
	const float FlameLifetime = 15;
	/// <summary>inferno_per_flame_spawn_duration.</summary>
	const float SpawnDuration = 5;
	/// <summary>inferno_initial_spawn_interval.</summary>
	const float InitialSpawnInterval = 0.05f;
	/// <summary>inferno_child_spawn_interval_multiplier.</summary>
	const float ChildIntervalMultiplier = 1;
	/// <summary>inferno_max_child_spawn_interval.</summary>
	const float MaxChildInterval = 1;
	/// <summary>inferno_spawn_angle.</summary>
	const float SpawnAngle = 45;
	/// <summary>inferno_max_flames.</summary>
	const int MaxFlames = 32;
	/// <summary>inferno_flame_spacing.</summary>
	const float Spacing = 50;
	/// <summary>inferno_max_range.</summary>
	const float MaxRange = 500;
	/// <summary>inferno_child_spawn_max_depth.</summary>
	const int MaxDepth = 4;
	/// <summary>inferno_surface_offset: how far above a surface each flame looks for the next.</summary>
	const float SurfaceOffset = 20;
	/// <summary>inferno_damage, per second.</summary>
	public const float DamagePerSecond = 40;
	/// <summary>survivor_burn_factor_normal.</summary>
	const float SurvivorBurnFactor = 0.2f;
	/// <summary>How often the fire hurts what is in it.</summary>
	const float DamageInterval = 0.2f;
	/// <summary>The reach of one flame: half its width, and its height.</summary>
	static readonly Vector3 FlameReach = new( Spacing * 0.6f, Spacing * 0.6f, 64 );

	[Property] public string MountName { get; set; }
	[Property] public GameObject Thrower { get; set; }

	sealed class Flame
	{
		public GameObject Object;
		public Vector3 Heading;
		public int Depth;
		public float Interval;
		public TimeSince Age;
		public float Lifetime;
		public TimeUntil NextSpawn;
	}

	readonly List<Flame> _flames = new();
	Vector3 _origin;
	TimeUntil _nextDamage;
	SoundHandle _loop;
	int _spawned;

	/// <summary>Host: starts a fire where a molotov broke, spreading along its heading.</summary>
	public static Inferno Start( Scene scene, Vector3 position, Vector3 heading, string mount, GameObject thrower )
	{
		var go = new GameObject( false, "Inferno" );
		go.Tags.Add( "removable" );
		go.WorldPosition = position;
		var inferno = go.AddComponent<Inferno>();
		inferno.MountName = mount;
		inferno.Thrower = thrower;
		go.Enabled = true;
		go.NetworkSpawn();
		inferno.Ignite( position, heading.WithZ( 0 ) is { LengthSquared: > 0.01f } flat ? flat.Normal : Vector3.Forward );
		return inferno;
	}

	void Ignite( Vector3 position, Vector3 heading )
	{
		_origin = position;
		_nextDamage = DamageInterval;
		Begin( MountName, position );
		AddFlame( position, heading, 0, InitialSpawnInterval );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Begin( string mount, Vector3 position )
	{
		if ( Application.IsDedicatedServer ) return;
		MountedEffects.Spawn( "molotov_explosion", new Transform( position ), mount );
		foreach ( var name in new[] { "Inferno.Start", "Inferno.StartSweeten" } )
			if ( Sounds.Sound( name, mount ) is { } sound ) Sound.Play( sound, position );
		if ( Sounds.Sound( "Inferno.Loop", mount ) is { } loop ) _loop = GameObject.PlaySound( loop );
	}

	void AddFlame( Vector3 position, Vector3 heading, int depth, float interval )
	{
		var go = new GameObject( GameObject, false, "Flame" );
		go.WorldPosition = position;
		go.AddComponent<InfernoFlame>().MountName = MountName;
		go.Enabled = true;
		go.NetworkSpawn();
		_spawned++;
		_flames.Add( new Flame
		{
			Object = go,
			Heading = heading,
			Depth = depth,
			Interval = interval,
			Age = 0,
			Lifetime = FlameLifetime * Game.Random.Float( 0.8f, 1.2f ),
			NextSpawn = interval
		} );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		Spread();
		Burn();
		foreach ( var flame in _flames.Where( f => f.Age > f.Lifetime ).ToArray() )
		{
			flame.Object.Destroy();
			_flames.Remove( flame );
		}
		if ( _flames.Count == 0 && _spawned > 0 )
		{
			End( MountName, WorldPosition );
			GameObject.Destroy();
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void End( string mount, Vector3 position )
	{
		if ( Application.IsDedicatedServer ) return;
		if ( _loop.IsValid() ) _loop.Stop();
		if ( Sounds.Sound( "Inferno.FadeOut", mount ) is { } sound ) Sound.Play( sound, position );
	}

	protected override void OnDestroy()
	{
		if ( _loop.IsValid() ) _loop.Stop();
	}

	void Spread()
	{
		foreach ( var flame in _flames.ToArray() )
		{
			if ( _spawned >= MaxFlames ) return;
			if ( flame.Depth >= MaxDepth || flame.Age > SpawnDuration || flame.NextSpawn > 0 ) continue;
			flame.NextSpawn = flame.Interval;
			var heading = Rotation.FromYaw( Game.Random.Float( -SpawnAngle, SpawnAngle ) ) * flame.Heading;
			if ( FindGround( flame.Object.WorldPosition, heading ) is not { } spot ) continue;
			AddFlame( spot, heading, flame.Depth + 1, MathF.Min( MaxChildInterval, flame.Interval * ChildIntervalMultiplier ) );
		}
	}

	/// <summary>A spot on the ground a flame's spacing on from <paramref name="from"/>, clear of walls and other flames.</summary>
	Vector3? FindGround( Vector3 from, Vector3 heading )
	{
		var start = from + Vector3.Up * SurfaceOffset;
		var target = start + heading * Spacing;
		var across = Scene.Trace.Ray( start, target ).WithoutTags( "trigger", "player", "npc", "ragdoll", "projectile", "debris" ).Run();
		if ( across.Hit ) return null;
		var down = Scene.Trace.Ray( target, target + Vector3.Down * (SurfaceOffset + 48) ).WithoutTags( "trigger", "player", "npc", "ragdoll", "projectile", "debris" ).Run();
		if ( !down.Hit || down.Normal.z < 0.5f || SourceWaterMap.IsUnderwater( Scene, down.HitPosition ) ) return null;
		var spot = down.HitPosition;
		if ( spot.Distance( _origin ) > MaxRange ) return null;
		if ( _flames.Any( f => f.Object.WorldPosition.Distance( spot ) < Spacing * 0.9f ) ) return null;
		return spot;
	}

	void Burn()
	{
		if ( _nextDamage > 0 ) return;
		_nextDamage = DamageInterval;
		var hurt = new HashSet<GameObject>();
		foreach ( var flame in _flames )
		{
			var center = flame.Object.WorldPosition + Vector3.Up * (FlameReach.z * 0.5f);
			foreach ( var hit in Scene.FindInPhysics( BBox.FromPositionAndSize( center, FlameReach * new Vector3( 2, 2, 1 ) ) ) )
			{
				if ( hit.GetComponentInParent<Component.IDamageable>() is not Component victim || !hurt.Add( victim.GameObject ) ) continue;
				var damage = DamagePerSecond * DamageInterval;
				if ( victim.GameObject.GetComponent<PlayerController>().IsValid() ) damage *= SurvivorBurnFactor;
				var info = new DamageInfo
				{
					Damage = damage,
					Position = victim.WorldPosition,
					Origin = flame.Object.WorldPosition,
					Attacker = Thrower.IsValid() ? Thrower : GameObject,
					Weapon = GameObject
				};
				info.Tags.Add( "fire" );
				info.Tags.Add( "burn" );
				foreach ( var target in victim.GameObject.GetComponents<Component.IDamageable>() ) target.OnDamage( info );
				Burning.Ignite( victim.GameObject, MountName, info.Attacker );
			}
		}
	}
}

/// <summary>One flame of an <see cref="Inferno"/>: molotov_groundfire where it burns, on every client.</summary>
[Hide]
public sealed class InfernoFlame : Component
{
	[Property] public string MountName { get; set; }
	GameObject _effect;

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer ) return;
		_effect = MountedEffects.Attach( "molotov_groundfire", GameObject, MountName );
	}

	protected override void OnDestroy()
	{
		// The fire burns down rather than vanishing: its particles finish on their own.
		if ( _effect.IsValid() && _effect.GetComponent<TemporaryEffect>() is { } linger )
		{
			_effect.SetParent( null, true );
			foreach ( var emitter in _effect.GetComponentsInChildren<ParticleEmitter>() ) emitter.Enabled = false;
			linger.DestroyAfterSeconds = 2;
		}
	}
}
