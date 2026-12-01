using System;

namespace Source1.L4d2;

/// <summary>
/// Left 4 Dead 2's grenade launcher (CGrenadeLauncher): one round in the breech, each shot a <see cref="LauncherGrenade"/>
/// leaving grenadelauncher_startpos_forward ahead of the eye and grenadelauncher_startpos_right to the right at
/// grenadelauncher_velocity along the aim, plus grenadelauncher_vel_up upward and up to grenadelauncher_vel_variance either way
/// on each axis. The script's VerticalPunch kicks the view; attack2 shoves, as with every survivor weapon.
/// </summary>
[Title( "L4D2 Grenade Launcher" )]
[Category( "Left 4 Dead 2" )]
public sealed class TerrorLauncher : ProjectileWeapon
{
	/// <summary>grenadelauncher_startpos_forward, _right and _up.</summary>
	const float StartForward = 16, StartRight = 4, StartUp = 0;
	/// <summary>grenadelauncher_velocity, grenadelauncher_vel_up and grenadelauncher_vel_variance.</summary>
	public const float Speed = 1200, SpeedUp = 100, SpeedVariance = 10;

	TerrorWeaponData Script => Setup.Data as TerrorWeaponData;

	public override bool CanPrimaryAttack() => !Shove.IsShoving( this ) && base.CanPrimaryAttack();
	public override bool CanReload() => !Shove.IsShoving( this ) && base.CanReload();
	public override bool CanSecondaryAttack() => HasOwner && !IsDeploying && !IsReloading && NextSecondaryFire <= 0 && Shove.CanShove( this );

	public override void SecondaryAttack()
	{
		if ( !Shove.TryShove( this ) ) return;
		SetNextPrimaryFire( MathF.Max( Shove.SwingInterval, (float)NextPrimaryFire ) );
	}

	protected override bool KickView( Angles? punchOverride = null ) =>
		base.KickView( punchOverride ?? (Script is { VerticalPunch: > 0 } script ? new Angles( -script.VerticalPunch, 0, 0 ) : null) );

	protected override (Vector3 Origin, Vector3 Velocity) LaunchTransform( Vector3 eye, Vector3 forward, Vector3 inherited, ThrowStyle style )
	{
		var aim = Rotation.LookAt( forward );
		var origin = CheckThrowPosition( eye, eye + forward * StartForward + aim.Right * StartRight + aim.Up * StartUp, 4 );
		var variance = new Vector3( Game.Random.Float( -1, 1 ), Game.Random.Float( -1, 1 ), Game.Random.Float( -1, 1 ) ) * SpeedVariance;
		return (origin, forward * Speed + Vector3.Up * SpeedUp + variance);
	}
}

/// <summary>
/// CGrenadeLauncher_Projectile: flies under full gravity with weapon_grenadelauncher_trail behind it and blows up on whatever
/// it touches (GrenadeLauncher.Explode; weapon_grenadelauncher, weapon_grenadelauncher_dirt on soft ground,
/// weapon_grenadelauncher_water under water, weapon_grenadelauncher_water_splash on its surface), scorching what it hit.
/// Within grenadelauncher_radius_kill it does grenadelauncher_damage, falling off with distance, flinging bodies with
/// grenadelauncher_force_kill; a common infected caught in it dies. Out to grenadelauncher_radius_stumble everyone left
/// standing stumbles away from the blast. Survivors, the shooter included, take grenadelauncher_ff_scale of the damage.
/// Approximation: the view shake reuses the pipe bomb's pipe_bomb_shake_amplitude and pipe_bomb_shake_radius.
/// </summary>
[Title( "L4D2 Launcher Grenade" )]
[Category( "Left 4 Dead 2" )]
[WeaponProjectile( Projectile.Kinds.L4d2LauncherGrenade, Model = "models/w_models/weapons/w_HE_grenade.mdl" )]
public sealed class LauncherGrenade : Projectile
{
	/// <summary>grenadelauncher_damage.</summary>
	public const float BlastDamage = 400;
	/// <summary>grenadelauncher_radius_kill.</summary>
	public const float KillRadius = 180;
	/// <summary>grenadelauncher_radius_stumble.</summary>
	public const float StumbleRadius = 250;
	/// <summary>grenadelauncher_ff_scale and grenadelauncher_ff_scale_self.</summary>
	const float SurvivorScale = 0.12f;
	/// <summary>sv_gravity.</summary>
	const float WorldGravity = 800;

	protected internal override BlastMode Blast => BlastMode.Traced;
	protected override float Gravity => WorldGravity;
	protected override float Lifetime => 20;
	protected override float TraceRadius => 2;
	bool _detonated;

	protected override void OnStart()
	{
		TrailParticle = "weapon_grenadelauncher_trail";
		base.OnStart();
	}

	protected override bool Simulate()
	{
		if ( WorldPosition.z >= -16384 || Velocity.z >= 0 ) return true;
		GameObject.Destroy();
		return false;
	}

	protected override void Hit( SceneTraceResult tr ) => Detonate( tr );

	protected override void Expire() => Detonate( default );

	void Detonate( SceneTraceResult tr )
	{
		if ( _detonated ) return;
		_detonated = true;
		Damage = BlastDamage;
		Radius = KillRadius;

		var underwater = SourceWaterMap.IsUnderwater( Scene, WorldPosition );
		var surface = tr.Surface?.ResourceName ?? "";
		var soft = surface.Contains( "dirt" ) || surface.Contains( "grass" ) || surface.Contains( "sand" ) || surface.Contains( "mud" ) || surface.Contains( "gravel" );
		var particle = underwater ? "weapon_grenadelauncher_water"
			: tr.Hit && tr.HasTag( "water" ) ? "weapon_grenadelauncher_water_splash"
			: soft ? "weapon_grenadelauncher_dirt" : "weapon_grenadelauncher";
		if ( tr.Hit && !underwater && tr.GameObject.IsValid() && tr.GameObject.GetComponentInParent<Sandbox.Npcs.BaseNpc>() is null && !tr.HasTag( "player" ) )
			Decal( tr.GameObject, WeaponEffects.DecalTransform( tr.GameObject, tr.HitPosition, tr.Normal ), MountName, "Scorch" );
		else if ( !underwater )
			DecalAt( WorldPosition, Vector3.Up, "Scorch" );

		Stumble();
		ExplodeSound( WorldPosition, MountName );
		ExplosionEffect.Shake( WorldPosition, 50, 750 );
		Explode( playPrefabSound: false, particle: particle );
	}

	/// <summary>Those left standing out to grenadelauncher_radius_stumble stagger away from the blast.</summary>
	void Stumble()
	{
		var origin = WorldPosition;
		var reached = new HashSet<GameObject>();
		foreach ( var hit in Scene.FindInPhysics( new Sphere( origin, StumbleRadius ) ) )
		{
			GameObject target = hit.Components.GetInAncestorsOrSelf<IShoveable>() is Component shoveable ? shoveable.GameObject
				: hit.Components.GetInAncestorsOrSelf<PlayerController>() is { } player ? player.GameObject : null;
			if ( target is null || !reached.Add( target ) ) continue;
			// Infected inside the kill radius die to the blast itself.
			if ( target.GetComponent<PlayerController>() is null && target.WorldPosition.Distance( origin ) <= KillRadius ) continue;
			var away = (target.WorldPosition - origin).WithZ( 0 );
			var direction = away.LengthSquared > 1 ? away.Normal : Vector3.Forward;
			Shove.Apply( target, new ShoveInfo( Attacker.IsValid() ? Attacker : GameObject, origin, direction, target.WorldPosition ) );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void ExplodeSound( Vector3 position, string mount )
	{
		if ( !Application.IsDedicatedServer && Sounds.Sound( "GrenadeLauncher.Explode", mount ) is { } sound ) Sound.Play( sound, position );
	}

	/// <summary>RadiusDamage to a character's body, the middle of its hull; survivors take grenadelauncher_ff_scale of it.</summary>
	protected override float BlastDamageAt( GameObject target, Vector3 origin, Vector3 center, out Vector3 position )
	{
		var player = target.GetComponent<PlayerController>();
		if ( target.GetComponent<Sandbox.Npcs.BaseNpc>().IsValid() ) center = target.WorldPosition + Vector3.Up * 36;
		else if ( player.IsValid() ) center = player.WorldPosition + Vector3.Up * (player.CurrentHeight * 0.5f);
		var damage = base.BlastDamageAt( target, origin, center, out position );
		return player.IsValid() ? damage * SurvivorScale : damage;
	}
}
