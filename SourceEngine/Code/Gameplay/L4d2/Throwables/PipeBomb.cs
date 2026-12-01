using System;

namespace Source1.L4d2;

/// <summary>
/// CPipeBombProjectile: the fuse is lit as it leaves the hand (weapon_pipebomb_fuse). It beeps (PipeBomb.TimerBeep) every
/// pipe_bomb_initial_beep_interval, a pipe_bomb_beep_interval_delta quicker each time down to pipe_bomb_beep_min_interval,
/// its light blinking with each, and blows up after pipe_bomb_timer_duration (weapon_pipebomb, or weapon_pipebomb_water under
/// water), shaking views by pipe_bomb_shake_amplitude within pipe_bomb_shake_radius. Until then the beeping draws the
/// infected within reach to it, ignoring the survivors.
/// Approximation: the blast's radius isn't recovered from the game; it is the Counter-Strike: Source grenade's it derives from
/// (the weapon's ExplosionRadius), with the weapon script's damage falling off linearly. A common infected dies to any blast.
/// </summary>
[Title( "L4D2 Pipe Bomb" )]
[Category( "Left 4 Dead 2" )]
[WeaponProjectile( Projectile.Kinds.PipeBomb )]
public sealed class PipeBomb : ThrownItem
{
	/// <summary>pipe_bomb_timer_duration.</summary>
	public const float Timer = 6;
	/// <summary>pipe_bomb_initial_beep_interval.</summary>
	const float InitialBeepInterval = 0.5f;
	/// <summary>pipe_bomb_beep_interval_delta.</summary>
	const float BeepIntervalDelta = 0.025f;
	/// <summary>pipe_bomb_beep_min_interval.</summary>
	const float MinBeepInterval = 0.1f;
	/// <summary>pipe_bomb_shake_amplitude.</summary>
	const float ShakeAmplitude = 50;
	/// <summary>pipe_bomb_shake_radius.</summary>
	const float ShakeRadius = 750;
	/// <summary>How far the beeping carries to the infected: z_notice_it_range, as far as they are drawn to bile.</summary>
	public const float LureRange = 1500;

	protected override float Lifetime => Timer;
	protected override string FlightEffect => "weapon_pipebomb_fuse";
	protected override string FlightAttachment => "fuse";

	/// <summary>
	/// The lit fuse burns at the wick's tip (weapon_pipebomb_fuse), and as the bomb flies it leaves a red trail from it: the
	/// projectile's sprite trail on sprites/laserbeam, as Half-Life 2's frag grenade it comes from leaves one. Approximation:
	/// the trail's size and life are the frag's (8 units wide tapering to 1, half a second); the pipe bomb's own aren't recovered.
	/// </summary>
	protected override void AttachTrail( Vector3 tail )
	{
		base.AttachTrail( tail );
		if ( Application.IsDedicatedServer || MountedEffects.BeamTexture( "sprites/laserbeam", MountName ) is not { } texturing ) return;
		var holder = new GameObject( FlightAnchor, false, "Fuse trail" );
		holder.NetworkMode = NetworkMode.Never;
		var trail = holder.AddComponent<TrailRenderer>();
		trail.Texturing = texturing;
		trail.Face = SceneLineObject.FaceMode.Camera;
		trail.Opaque = false;
		trail.MaxPoints = 128;
		trail.PointDistance = 2;
		trail.Color = Gradient.FromColors( Color.Red, Color.Red.WithAlpha( 0 ) );
		trail.Width = new Curve( new Curve.Frame( 0, 8 ) { Mode = Curve.HandleMode.Linear }, new Curve.Frame( 1, 1 ) );
		trail.LifeTime = 0.5f;
		holder.Enabled = true;
	}
	protected override string BounceSound => "PipeBomb.Bounce";
	protected internal override BlastMode Blast => BlastMode.Traced;

	float _beepInterval = InitialBeepInterval;
	TimeUntil _nextBeep;

	protected override void OnStart()
	{
		base.OnStart();
		if ( !Networking.IsHost ) return;
		_nextBeep = 0;
		InfectedLure.Add( GameObject, InfectedLure.Kinds.PipeBomb, LureRange );
	}

	protected override void OnFixedUpdate()
	{
		base.OnFixedUpdate();
		if ( !Networking.IsHost || !IsValid || _nextBeep > 0 ) return;
		Beep();
		_nextBeep = _beepInterval;
		_beepInterval = MathF.Max( MinBeepInterval, _beepInterval - BeepIntervalDelta );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Beep()
	{
		if ( Application.IsDedicatedServer || !IsValid ) return;
		if ( Sounds.Sound( "PipeBomb.TimerBeep", MountName ) is { } sound ) GameObject.PlaySound( sound );
		if ( Visual.IsValid() ) MountedEffects.Attach( "weapon_pipebomb_blinking_light", Visual, MountName );
	}

	/// <summary>RadiusDamage traces to a character's body (BodyTarget), the middle of its hull, not to the bounds of all it carries.</summary>
	protected override float BlastDamageAt( GameObject target, Vector3 origin, Vector3 center, out Vector3 position )
	{
		if ( target.GetComponent<Sandbox.Npcs.BaseNpc>().IsValid() ) center = target.WorldPosition + Vector3.Up * 36;
		else if ( target.GetComponent<PlayerController>() is { } player ) center = player.WorldPosition + Vector3.Up * (player.CurrentHeight * 0.5f);
		return base.BlastDamageAt( target, origin, center, out position );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BlastSounds( Vector3 position, string mount, bool fleshy )
	{
		if ( Application.IsDedicatedServer ) return;
		if ( Sounds.Sound( "BaseGrenade.Explode", mount ) is { } bang ) Sound.Play( bang, position );
		if ( Sounds.Sound( fleshy ? "PipeBomb.WetDebris" : "PipeBomb.DryDebris", mount ) is { } debris ) Sound.Play( debris, position );
	}

	protected override void Expire()
	{
		var underwater = SourceWaterMap.IsUnderwater( Scene, WorldPosition );
		ExplosionEffect.Shake( WorldPosition, ShakeAmplitude, ShakeRadius );
		// CBaseGrenade::Detonate traces 32 units down from just above the bomb and scorches what it finds.
		if ( !underwater ) DecalAt( WorldPosition, Vector3.Up, "Scorch" );
		// CBaseGrenade's bang, then debris raining down: fleshy where it caught the infected, dirt otherwise.
		var fleshy = Scene.GetAllComponents<Sandbox.Npcs.BaseNpc>().Any( x => x.Health > 0 && x.WorldPosition.Distance( WorldPosition ) <= Radius );
		BlastSounds( WorldPosition, MountName, fleshy );
		Explode( playPrefabSound: false, particle: underwater ? "weapon_pipebomb_water" : "weapon_pipebomb" );
	}
}
