using System;

namespace Source1.Css;

/// <summary>
/// Counter-Strike: Source's thrown grenades (CBaseCSGrenadeProjectile): a small box that bounces under
/// reduced gravity and goes off on a timer. Throw, fuse and blast values are the game's code constants.
/// </summary>
[Alias( "Source1.CssGrenade", "CssGrenade" )]
public abstract class Grenade : Projectile, Component.ICollisionListener
{
	protected internal override BlastMode Blast => BlastMode.Direct;

	// GRENADE_TIMER for the HE grenade and the flashbang; the smoke grenade waits as long before it can pop.
	const float Fuse = 1.5f;
	internal const float HullSize = 4;
	// CBaseCSGrenadeProjectile::GetGrenadeGravity and its bounce elasticity.
	const float GravityScale = 0.4f;
	const float Elasticity = 0.45f;
	const float MaxThrowSpeed = 750;

	/// <summary>
	/// CBaseCSGrenade::ThrowGrenade: the aim pitched 10 degrees up (scaled so straight up and down still
	/// reach), thrown at six units/s per degree below vertical up to 750, plus the thrower's velocity.
	/// </summary>
	public static Vector3 ThrowVelocity( Vector3 forward, Vector3 inherited )
	{
		var (direction, speed) = ThrowDirection( forward );
		return inherited + direction * speed;
	}

	internal static (Vector3 Direction, float Speed) ThrowDirection( Vector3 forward )
	{
		var angles = Rotation.LookAt( forward ).Angles();
		var pitch = angles.pitch >= 0 ? -10 + angles.pitch * (100f / 90) : -10 + angles.pitch * (80f / 90);
		var speed = MathF.Min( (90 - pitch) * 6, MaxThrowSpeed );
		return (Rotation.From( pitch, angles.yaw, 0 ).Forward, speed);
	}

	protected override float Lifetime => Fuse;
	protected override float? Physical => HullSize / 2;
	/// <summary>
	/// Opt-in: the item flies as a free physics body that turns as its collision shape makes it (another game's thrown items, on
	/// their models' own hulls), where Counter-Strike's box never turns and only its model is spun for show.
	/// </summary>
	protected virtual bool TumblesFreely => false;
	[Sync( SyncFlags.FromHost )] float YawSpeed { get; set; }
	[Sync( SyncFlags.FromHost )] Angles? RestAngles { get; set; }
	/// <summary>The sound script played when the grenade bounces, such as HEGrenade.Bounce.</summary>
	protected abstract string BounceSound { get; }

	protected override void OnStart()
	{
		base.OnStart();
		var body = GetComponent<Rigidbody>();
		if ( !body.IsValid() ) return;
		body.GravityScale = GravityScale;
		if ( !TumblesFreely ) body.Locking = new PhysicsLock { Pitch = true, Yaw = true, Roll = true };
		body.CollisionUpdateEventsEnabled = Networking.IsHost;
	}

	protected override Collider CreateCollider( float halfSize )
	{
		WorldRotation = Rotation.Identity;
		YawSpeed = Game.Random.Int( -1200, 1200 );
		var box = base.CreateCollider( halfSize );
		box.Elasticity = Elasticity;
		return box;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( Visual.IsValid() && !TumblesFreely )
			Visual.LocalRotation = (RestAngles ?? new Angles( Age * 600, Age * YawSpeed, 0 )).ToRotation();
	}

	/// <summary>Host: the grenade struck something, such as a bottle that breaks on whatever it hits.</summary>
	protected virtual void OnImpact( Collision collision ) { }

	public void OnCollisionStart( Collision collision )
	{
		if ( Networking.IsHost ) OnImpact( collision );
		if ( !IsValid || Application.IsDedicatedServer || collision.Contact.Speed.Length < 50 ) return;
		if ( Sounds.Sound( BounceSound, MountName ) is { } sound ) Sound.Play( sound, WorldPosition );
	}

	public void OnCollisionUpdate( Collision collision )
	{
		var self = collision.Self.Body;
		if ( !self.IsValid() || self.Velocity.LengthSquared >= 30 * 30 ) return;
		var body = GetComponent<Rigidbody>();
		if ( !body.IsValid() || body.PhysicsBody != self ) return;
		var normal = collision.Contact.Normal;
		if ( normal.Dot( self.Position - collision.Contact.Point ) < 0 ) normal = -normal;
		if ( normal.z <= 0.7f ) return;
		RestAngles = new Angles( Rotation.LookAt( normal ).Pitch(), Game.Random.Float( 0, 360 ), 0 );
		body.CollisionUpdateEventsEnabled = false;
	}
}

/// <summary>CHEGrenadeProjectile: the ordinary frag explosion, 100 damage over 3.5 times that in radius.</summary>
[Title( "CS:S HE Grenade" )]
[Category( "Counter-Strike: Source" )]
[Alias( "Source1.CssHeGrenade", "CssHeGrenade" )]
[WeaponProjectile( Projectile.Kinds.HeGrenade )]
public sealed class HeGrenade : Grenade
{
	const float BlastDamage = 100;
	const float BlastRadius = BlastDamage * 3.5f;

	protected override string BounceSound => "HEGrenade.Bounce";
	protected override bool IsBlastUnderwater() => SourceWaterMap.IsUnderwater( Scene, WorldPosition );

	protected override float BlastDamageAt( GameObject target, Vector3 origin, Vector3 center, out Vector3 position )
	{
		position = center;
		var trace = Scene.Trace.Ray( origin, center ).IgnoreGameObjectHierarchy( target )
			.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger" );

		float Exposure( Vector3 point )
		{
			var ray = trace.FromTo( origin, point );
			var hit = ray.Run();
			if ( !hit.Hit ) return 1;
			if ( hit.HasTag( "world" ) || ray.WithTag( "world" ).Run().Hit ) return 0;
			return hit.GameObject.GetComponentInParent<Rigidbody>().IsValid()
				? 1 - ((hit.Surface?.Density ?? 3000) / 3000).Clamp( 0, 1 ) : 0.75f;
		}

		float exposed;
		if ( target.GetComponent<PlayerController>() is { } player )
		{
			var feet = player.WorldPosition;
			var eye = player.EyeTransform.Position;
			var side = player.EyeTransform.Rotation.Right.WithZ( 0 ).Normal * 16;
			exposed = 0.4f * Exposure( eye ) + 0.2f * (Exposure( feet ) + Exposure( feet + Vector3.Up * 71 ))
				+ 0.1f * (Exposure( eye - side ) + Exposure( eye + side ));
			position = Vector3.Lerp( feet, eye, Game.Random.Float( 0.7f, 1 ) );
		}
		else exposed = Exposure( center );

		var sigma = Radius / 3;
		return Damage * MathF.Exp( -origin.DistanceSquared( position ) / (2 * sigma * sigma) ) * exposed;
	}

	protected override void Expire()
	{
		// The weapon script's Damage goes unused; the projectile's damage is code.
		Damage = BlastDamage;
		Radius = BlastRadius;
		Explode();
	}
}

/// <summary>
/// CFlashbangProjectile: RadiusFlash's 4 points of flash fall off to nothing at 1500 units and blind for that times
/// 2.5 seconds when facing the burst, 1.75 side on and 1 facing away (at 200/255), divided by 1.4 in CCSPlayer::Blind.
/// PercentageOfFlashForPlayer: none behind cover, 0.8 for each smoke cloud the view ray crosses. A 400 unit white
/// light flashes for a tenth of a second (te->DynamicLight), and Deafen rings in the ears within 1000 units.
/// CCSViewRender::PerformFlashbangEffect draws it over the HUD: white climbing 45/255 a frame to the flash's maximum, held
/// until three seconds are left and then fading with the square of the time left; under it the frame seen at the moment
/// of the flash, burnt in and fading linearly over the whole duration.
/// Approximation: the bang's glow sprite and the ring tone (a 3 kHz sine standing in for DSP presets 134-136).
/// </summary>
[Title( "CS:S Flashbang" )]
[Category( "Counter-Strike: Source" )]
[Alias( "Source1.CssFlashbang", "CssFlashbang" )]
[WeaponProjectile( Projectile.Kinds.Flashbang )]
public sealed class Flashbang : Grenade
{
	const float Range = 1500;
	const float FlashDamage = 4;
	const float LightRadius = 400;
	const float LightTime = 0.1f;
	const float FlashRamp = 45 / 255f;
	const float CertainBlindness = 3;

	protected override string BounceSound => "Flashbang.Bounce";

	protected override void Expire()
	{
		Burst( WorldPosition, MountName );
		GameObject.Destroy();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void Burst( Vector3 position, string mount )
	{
		if ( Application.IsDedicatedServer ) return;
		// RadiusFlash lifts the source an inch in case the grenade lies on the ground.
		position += Vector3.Up;
		if ( Sounds.Sound( "Flashbang.Explode", mount ) is { } sound ) Sound.Play( sound, position );
		var go = new GameObject( true, "Flashbang burst" );
		go.NetworkMode = NetworkMode.Never;
		go.WorldPosition = position;
		var light = go.AddComponent<PointLight>();
		light.Radius = LightRadius;
		light.LightColor = Color.White * 4;
		light.Shadows = false;
		var glow = MountedEffects.AddSprite( go, "sprites/light_glow02", mount );
		MountedEffects.SetSprite( glow, 2, 255 );
		go.AddComponent<TemporaryEffect>().DestroyAfterSeconds = LightTime;
		var camera = Game.ActiveScene?.Camera;
		if ( camera.IsValid() ) FlashViewer( camera, position );
	}

	static void FlashViewer( CameraComponent camera, Vector3 position )
	{
		var scene = camera.Scene;
		var viewer = scene.GetAll<PlayerController>().FirstOrDefault( p => p.Active && !p.IsProxy && p.UseCameraControls );
		var view = viewer?.EyeTransform ?? camera.WorldTransform;
		var eye = view.Position;
		var distance = eye.Distance( position );
		if ( distance > Range ) return;
		var trace = scene.Trace.Ray( position, eye ).WithoutTags( "projectile", "trigger" );
		if ( viewer.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( viewer.GameObject );
		if ( trace.Run().Hit ) return;
		var underwater = SourceWaterMap.IsUnderwater( scene, position );
		var sample = underwater && viewer.IsValid() ? viewer.WorldPosition + Vector3.Up : eye;
		if ( underwater != SourceWaterMap.IsUnderwater( scene, sample ) ) return;
		var forward = view.Rotation.Forward;
		var percentage = SmokeCloud.FlashScale( scene, eye, forward );
		var facing = forward.Dot( (position - eye).Normal );
		var flash = FlashDamage * (1 - distance / Range);
		var seconds = flash * (facing >= 0.5f ? 2.5f : facing >= -0.5f ? 1.75f : 1) * percentage / 1.4f;
		var white = Color.White.WithAlpha( facing >= -0.5f ? 1 : 200 / 255f );
		ScreenFade.Show( camera, white, seconds - CertainBlindness, CertainBlindness, 2, FlashRamp, true );
		if ( distance < 1000 ) EarRing.Play( distance < 600 ? 1.6f : distance < 800 ? 0.2f : 0.1f );
	}
}

/// <summary>
/// CSmokeGrenadeProjectile: once the fuse has run and the canister has stopped rolling, pops a
/// <see cref="SmokeCloud"/> where it lies with BaseSmokeEffect.Sound. The canister stays until the smoke is gone.
/// </summary>
[Title( "CS:S Smoke Grenade" )]
[Category( "Counter-Strike: Source" )]
[Alias( "Source1.CssSmokeGrenade", "CssSmokeGrenade" )]
[WeaponProjectile( Projectile.Kinds.SmokeGrenade )]
public sealed class SmokeGrenade : Grenade
{
	const float FadeDelay = 5;
	const float FadeDuration = 255 * 0.015f;
	[Sync( SyncFlags.FromHost )] TimeUntil RemoveAt { get; set; }
	TimeUntil _checkRest;
	bool Smoking => RemoveAt.Absolute > 0;
	protected override string BounceSound => Smoking ? null : "SmokeGrenade.Bounce";

	protected override void Expire()
	{
		if ( Smoking )
		{
			if ( RemoveAt <= 0 ) GameObject.Destroy();
			return;
		}
		if ( _checkRest > 0 ) return;
		if ( GetComponent<Rigidbody>() is { } body && body.Velocity.LengthSquared > 0.01f )
		{
			_checkRest = 0.2f;
			return;
		}
		RemoveAt = FadeDelay + FadeDuration;
		var go = new GameObject( false, "Smoke grenade cloud" );
		go.WorldPosition = WorldPosition;
		var cloud = go.AddComponent<SmokeCloud>();
		cloud.MountName = MountName;
		cloud.Age = 0;
		go.Enabled = true;
		go.NetworkSpawn();
		PlaySmokeSound( MountName );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void PlaySmokeSound( string mount )
	{
		if ( !Application.IsDedicatedServer && Sounds.Sound( "BaseSmokeEffect.Sound", mount ) is { } sound )
			Sound.Play( sound, WorldPosition );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( Smoking && Renderer.IsValid() && RemoveAt < FadeDuration )
			Renderer.Tint = Color.White.WithAlpha( ((float)RemoveAt / FadeDuration).Clamp( 0, 1 ) );
	}
}

/// <summary>
/// A 4×4×4 grid of rotating smoke puffs. Each puff trades places with a neighbour as the cloud expands and fades.
/// </summary>
[Title( "CS:S Smoke Cloud" )]
[Category( "Counter-Strike: Source" )]
[Alias( "Source1.CssSmokeCloud", "CssSmokeCloud" )]
public sealed class SmokeCloud : Component, ISmokeCloud
{
	const int PerDimension = 4;
	const float ParticleRadius = 80;
	const float ParticleSize = 80;
	const float Overlap = 20;
	const float SpacingRadius = (ParticleRadius - Overlap) * PerDimension * 0.5f;
	const float ExpandTime = 1;
	const float RotationSpeed = 0.1f;
	const float TradeMin = 10;
	const float TradeMax = 20;
	public const float FadeStart = 15;
	public const float FadeEnd = 20;
	const float CoreCutoff = 0.3f;
	const float MinColor = 0.5f;
	const float MaxColor = 0.6f;
	const float NearFade = 10;
	static readonly int[] Offsets = [-1, 0, 1];

	[Sync] public string MountName { get; set; }

	sealed class Puff
	{
		public Particle Particle;
		public Vector3 Local;
		public float Roll;
		public float RollSpeed;
	}

	sealed class Slot
	{
		public Vector3 Home;
		public Puff Puff;
		public int Trade = -1;
		public float Clock;
		public float Duration;
	}

	readonly Slot[] _slots = new Slot[PerDimension * PerDimension * PerDimension];
	ParticleEffect _effect;
	[Sync] internal TimeSince Age { get; set; }
	float _expand;
	float _fade;

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer ) return;
		// particle_smokegrenade1, the material CS:S draws the cloud with.
		_effect = Particles.Emitter( GameObject, "particle/particle_smokegrenade_thick", MountName, false, true, _slots.Length )
			?? Particles.Emitter( GameObject, "particle/particle_smokegrenade", MountName, false, true, _slots.Length );
		if ( _effect is null ) return;
		var renderer = _effect.GetComponent<ParticleSpriteRenderer>();
		renderer.DepthFeather = 24;
		var center = WorldPosition;
		for ( var i = 0; i < _slots.Length; i++ )
		{
			var (x, y, z) = Coordinates( i );
			var home = new Vector3( x, y, z ) / (PerDimension - 1) * SpacingRadius * 2 - SpacingRadius;
			var p = _effect.Emit( center + home, 0 );
			p.Velocity = Vector3.Zero;
			p.Size = ParticleSize * 2;
			p.Alpha = 0;
			var grey = MinColor + (MaxColor - MinColor) * Game.Random.Float();
			// Desaturated halfway to 0.5 as RenderParticles does, as the albedo the scene's light falls on; halved, as a
			// sprite takes all of a light that only the lit side of a puff would get.
			p.Color = Color.White * ((grey + 0.5f) / 4);
			_slots[i] = new Slot { Home = home, Puff = new Puff { Particle = p, Roll = Game.Random.Float( -6, 6 ), RollSpeed = Game.Random.Float( -RotationSpeed, RotationSpeed ) } };
			_slots[i].Puff.Local = _slots[i].Home;
		}
	}

	static (int X, int Y, int Z) Coordinates( int index ) => (index % PerDimension, index / PerDimension % PerDimension, index / (PerDimension * PerDimension));
	static int Index( int x, int y, int z ) => (z * PerDimension + y) * PerDimension + x;

	void FindTrade( int index )
	{
		var (x, y, z) = Coordinates( index );
		var ox = Game.Random.Int( 0, 2 );
		var oy = Game.Random.Int( 0, 2 );
		var oz = Game.Random.Int( 0, 2 );
		for ( var i = 0; i < 3; i++ )
			for ( var j = 0; j < 3; j++ )
				for ( var k = 0; k < 3; k++ )
				{
					var tx = x + Offsets[(i + ox) % 3];
					var ty = y + Offsets[(j + oy) % 3];
					var tz = z + Offsets[(k + oz) % 3];
					if ( (tx == x && ty == y && tz == z) || tx < 0 || ty < 0 || tz < 0 || tx >= PerDimension || ty >= PerDimension || tz >= PerDimension ) continue;
					var other = Index( tx, ty, tz );
					if ( _slots[other].Trade != -1 ) continue;
					_slots[index].Trade = other;
					_slots[other].Trade = index;
					_slots[index].Clock = 0;
					_slots[other].Clock = 0;
					_slots[index].Duration = Game.Random.Float( TradeMin, TradeMax );
					_slots[other].Duration = _slots[index].Duration;
					return;
				}
	}

	void UpdateTrade( int index, float dt )
	{
		var slot = _slots[index];
		var other = _slots[slot.Trade];
		// Each pair moves once a frame, from its lower index.
		if ( slot.Trade < index ) return;
		slot.Clock += dt;
		other.Clock = slot.Clock;
		if ( slot.Clock >= slot.Duration )
		{
			slot.Puff.Local = other.Home;
			other.Puff.Local = slot.Home;
			(slot.Puff, other.Puff) = (other.Puff, slot.Puff);
			other.Trade = -1;
			slot.Trade = -1;
			return;
		}
		var percent = MathF.Cos( slot.Clock * MathF.PI / slot.Duration ) * 0.5f + 0.5f;
		slot.Puff.Local = slot.Home + (other.Home - slot.Home) * (1 - percent);
		other.Puff.Local = slot.Home + (other.Home - slot.Home) * percent;
	}

	/// <summary>ClientThink's share of the fog overlay: all of it in the core, nothing past the sphere's edge.</summary>
	public float FogAlpha( Vector3 eye )
	{
		var distance = eye.Distance( WorldPosition );
		if ( distance >= _expand ) return 0;
		var core = _expand * CoreCutoff;
		return distance < core ? _fade : (1 - (distance - core) / (_expand - core)) * _fade;
	}

	/// <summary>PercentageOfFlashForPlayer: each cloud not yet fading that the view ray crosses lets 80% of a flash through.</summary>
	public static float FlashScale( Scene scene, Vector3 eye, Vector3 forward )
	{
		var scale = 1f;
		foreach ( var cloud in scene.GetAllComponents<SmokeCloud>() )
		{
			if ( cloud.Age > FadeStart ) continue;
			var toCenter = cloud.WorldPosition - eye;
			var closest = toCenter - forward * toCenter.Dot( forward );
			if ( closest.Length < ParticleRadius ) scale *= 0.8f;
		}
		return scale;
	}

	protected override void OnUpdate()
	{
		if ( Age >= FadeEnd )
		{
			if ( Networking.IsHost ) GameObject.Destroy();
			return;
		}
		if ( _effect is null ) return;
		var age = (float)Age;
		var dt = Time.Delta;
		_expand = SpacingRadius * 2 * MathF.Sin( MathF.Min( age, ExpandTime ) * MathF.PI * 0.5f / ExpandTime );
		_fade = age < FadeStart ? 1 : age < FadeEnd ? MathF.Cos( (age - FadeStart) / (FadeEnd - FadeStart) * MathF.PI ) * 0.5f + 0.5f : 0;
		_fade *= _expand / (SpacingRadius * 2);
		for ( var i = 0; i < _slots.Length; i++ )
		{
			if ( _slots[i].Trade == -1 ) FindTrade( i );
			else UpdateTrade( i, dt );
		}
		var camera = Scene.Camera;
		foreach ( var slot in _slots )
		{
			var puff = slot.Puff;
			var p = puff.Particle;
			puff.Roll += puff.RollSpeed * dt;
			p.Angles = new Angles( 0, 0, puff.Roll.RadianToDegree() );
			var length = puff.Local.Length;
			if ( length > _expand || _expand <= 0 )
			{
				p.Alpha = 0;
				continue;
			}
			var local = length > _expand * 0.5f ? puff.Local * (_expand * 0.5f / length) : puff.Local;
			p.Position = WorldPosition + local;
			var edge = 1 - length / _expand;
			var alpha = (edge > CoreCutoff ? 1 : edge / CoreCutoff) * _fade;
			// GetAlphaDistanceFade( 0, 10 ): puffs right in front of the eye vanish.
			if ( camera.IsValid() ) alpha *= Math.Clamp( (p.Position - camera.WorldPosition).Dot( camera.WorldRotation.Forward ) / NearFade, 0, 1 );
			p.Alpha = alpha;
		}
		SmokeFog.Ensure( Scene );
	}
}

/// <summary>
/// CCSPlayer::Deafen: DSP presets 134 to 136 (FLASHBANG MUFFLE LONG, MEDIUM, SHORT) mix a 3 kHz sine into the game's
/// sound for 1.6, 0.2 or 0.1 seconds, then fade. Approximation: the tone alone, played as a stream.
/// </summary>
static class EarRing
{
	const int Rate = 44100;
	const float Frequency = 3000;
	const float Gain = 0.05f;
	const float Fade = 1.5f;

	public static void Play( float hold )
	{
		var count = (int)((hold + Fade) * Rate);
		var samples = new short[count];
		for ( var i = 0; i < count; i++ )
		{
			var t = i / (float)Rate;
			var envelope = t < hold ? 1 : MathF.Exp( -4 * (t - hold) / Fade );
			samples[i] = (short)(MathF.Sin( t * Frequency * MathF.PI * 2 ) * envelope * Gain * short.MaxValue);
		}
		var stream = new SoundStream( Rate, 1 );
		stream.WriteData( samples );
		var handle = stream.Play();
		if ( handle is not null ) handle.ListenLocal = true;
		_ = Release( stream, hold + Fade + 1 );
	}

	static async Task Release( SoundStream stream, float seconds )
	{
		await GameTask.DelaySeconds( seconds );
		stream.Dispose();
	}
}
