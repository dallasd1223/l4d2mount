using System;
using System.Runtime.CompilerServices;

namespace Source1.L4d2;

/// <summary>
/// The survivors' shove: attack2 with anything in hand. A weapon starts one with <see cref="TryShove"/>, on its owner's
/// client: the viewmodel swings its ACT_VM_MELEE, the view dips, and the host sweeps the arc in front of the shover for
/// the length of the swing. Whatever it reaches is shoved once. An <see cref="IShoveable"/> responds in its own way (a
/// common infected stumbles away). A player is pushed, another game's NPC is knocked back as a person is (it has no stumble to play),
/// and a loose physics object is knocked along.
/// Repeated shoves tire the shover: past z_gun_swing_coop_min_penalty consecutive shoves, each waits longer, up to
/// z_gun_swing_coop_max_penalty. Tuning is the game's z_gun_* console variable defaults.
/// </summary>
public static class Shove
{
	internal const string MountName = "l4d2";

	/// <summary>z_gun_range: how far a shove reaches from the shover's eyes.</summary>
	public const float Range = 75;
	/// <summary>z_gun_swing_duration: how long the swing sweeps for things to shove.</summary>
	public const float SwingDuration = 0.2f;
	/// <summary>z_gun_swing_interval: the time between shoves while rested.</summary>
	public const float SwingInterval = 0.7f;
	/// <summary>z_gun_swing_coop_min_penalty and _max_penalty: consecutive shoves before fatigue sets in, and at its worst.</summary>
	public const int MinPenalty = 5, MaxPenalty = 8;
	/// <summary>z_gun_force: the speed a shove gives a light physics object.</summary>
	public const float PhysicsForce = 300;
	/// <summary>z_gun_survivor_force: the speed a shove gives a person.</summary>
	public const float SurvivorForce = 200;
	/// <summary>z_gun_survivor_shove_dot: a person is only shoved squarely in front.</summary>
	public const float SurvivorShoveDot = 0.95f;
	/// <summary>z_gun_vertical_punch: degrees the shover's view dips.</summary>
	public const float VerticalPunch = 1;

	/// <summary>The swing's arc: anything within this cosine of straight ahead. The game sweeps a hull through a wide arc; this approximates it.</summary>
	const float ArcDot = 0.5f;
	/// <summary>The extra wait between shoves at the worst fatigue. Approximated: the game's formula isn't public.</summary>
	const float MaxFatigueDelay = 1;
	/// <summary>Seconds of rest that take one shove off the fatigue count, once the shover stops. Approximated.</summary>
	const float PenaltyRecovery = 1;
	/// <summary>Objects this heavy and lighter take the full shove; heavier ones move proportionally less.</summary>
	const float ReferenceMass = 25;

	sealed class Fatigue
	{
		public float Penalty;
		public TimeSince SinceShove = 100;
		public TimeUntil Ready;
		public TimeUntil Busy;
	}

	static readonly ConditionalWeakTable<PlayerController, Fatigue> Fatigues = new();

	/// <summary>How tired the player's shove is: 0 rested, 1 at its worst.</summary>
	public static float Tiredness( PlayerController player )
	{
		if ( !player.IsValid() || !Fatigues.TryGetValue( player, out var fatigue ) ) return 0;
		return Math.Clamp( (Rested( fatigue ) - MinPenalty) / (MaxPenalty - MinPenalty), 0, 1 );
	}

	/// <summary>
	/// Whether the weapon's holder is in the middle of a shove: the arms are busy for z_gun_swing_interval, so the weapon can't
	/// fire, reload or swing until it has played.
	/// </summary>
	public static bool IsShoving( BaseCombatWeapon weapon ) =>
		weapon.IsValid() && weapon.Owner is { } owner && owner.IsValid() && Fatigues.TryGetValue( owner, out var fatigue ) && fatigue.Busy > 0;

	/// <summary>Whether the weapon's holder could shove now.</summary>
	public static bool CanShove( BaseCombatWeapon weapon ) =>
		weapon.IsValid() && weapon.Owner is { } owner && owner.IsValid() && (!Fatigues.TryGetValue( owner, out var fatigue ) || fatigue.Ready <= 0);

	static float Rested( Fatigue fatigue ) =>
		MathF.Max( 0, fatigue.Penalty - MathF.Max( 0, fatigue.SinceShove - SwingInterval ) / PenaltyRecovery );

	static float Cooldown( float penalty, float interval = SwingInterval ) => penalty <= MinPenalty ? interval
		: interval + MaxFatigueDelay * Math.Clamp( (penalty - MinPenalty) / (MaxPenalty - MinPenalty), 0, 1 );

	/// <summary>
	/// The weapon's owner, on their own client: shoves with it if rested enough. Returns whether it shoved, so the weapon can
	/// hold its own attacks for the swing.
	/// </summary>
	public static bool TryShove( BaseCombatWeapon weapon )
	{
		if ( !CanShove( weapon ) ) return false;
		var owner = weapon.Owner;
		if ( owner.IsProxy ) return false;

		Exert( owner, SwingInterval );

		weapon.ViewModel?.GetComponentInChildren<ViewModel>()?.OnShove();
		if ( !owner.ThirdPerson ) ViewPunch.Apply( owner, new Angles( -VerticalPunch, 0, 0 ), false );
		var eye = owner.EyeTransform;
		Swish( owner.GameObject, eye.Position );
		BeginSwing( owner.GameObject, eye.Position, eye.Forward );
		return true;
	}

	/// <summary>
	/// The weapon's holder exerts themself, as a melee swing does: it tires them as a shove does, and they can't shove again
	/// until it is over. Returns the time until they can swing again: <paramref name="interval"/>, longer when tired.
	/// </summary>
	public static float Exert( BaseCombatWeapon weapon, float interval ) =>
		weapon.IsValid() && weapon.Owner is { } owner && owner.IsValid() ? Exert( owner, interval ) : interval;

	static float Exert( PlayerController owner, float interval )
	{
		var fatigue = Fatigues.GetOrCreateValue( owner );
		fatigue.Penalty = MathF.Min( Rested( fatigue ) + 1, MaxPenalty );
		fatigue.SinceShove = 0;
		var cooldown = Cooldown( fatigue.Penalty, interval );
		fatigue.Ready = cooldown;
		fatigue.Busy = interval;
		return cooldown;
	}

	/// <summary>Everyone hears the swing.</summary>
	[Rpc.Broadcast]
	static void Swish( GameObject shover, Vector3 position )
	{
		if ( Sounds.Sound( "Weapon.Swing", MountName ) is { } sound ) Sound.Play( sound, position );
	}

	/// <summary>Host: the swing sweeps for things to shove, from the shover's eyes, as the shover looks.</summary>
	[Rpc.Host]
	static void BeginSwing( GameObject shover, Vector3 origin, Vector3 forward )
	{
		if ( !shover.IsValid() || (Rpc.Caller is { } caller && shover.Network.Owner is { } owner && owner != caller) ) return;
		var go = new GameObject( true, "Shove swing" ) { NetworkMode = NetworkMode.Never };
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		var swing = go.AddComponent<ShoveSwing>();
		swing.Shover = shover;
		swing.Origin = origin;
		swing.Forward = forward;
	}

	/// <summary>Host: shoves one thing the swing reached; returns the impact sound it makes.</summary>
	internal static string Apply( GameObject target, in ShoveInfo shove )
	{
		if ( target.Components.GetInAncestorsOrSelf<IShoveable>() is { } shoveable )
		{
			shoveable.OnShoved( shove );
			return shoveable.ShoveImpactSound ?? "Weapon.HitInfected";
		}
		if ( target.Components.GetInAncestorsOrSelf<PlayerController>() is { } player )
		{
			if ( player.Body.IsValid() ) Push( player.Body, shove.Direction * SurvivorForce + Vector3.Up * (SurvivorForce * 0.25f) );
			return "Weapon.HitSurvivor";
		}
		// Any other living NPC (another game's, with no stumble of its own) is knocked back as a person is shoved.
		if ( target.Components.GetInAncestorsOrSelf<Sandbox.Npcs.BaseNpc>() is { Health: > 0 } npc )
		{
			Npcs.Knockback( npc.GameObject, shove.Direction.WithZ( 0 ).Normal * SurvivorForce + Vector3.Up * (SurvivorForce * 0.25f) );
			return "Weapon.HitSurvivor";
		}
		if ( target.Components.GetInAncestorsOrSelf<Rigidbody>() is { MotionEnabled: true } body )
		{
			var mass = body.Mass > 0 ? body.Mass : ReferenceMass;
			Push( body, shove.Direction * PhysicsForce * Math.Clamp( ReferenceMass / mass, 0.05f, 1 ) );
			return "Weapon.HitWorld";
		}
		return null;
	}

	/// <summary>Host: a push to a body, simulated wherever its owner simulates it.</summary>
	static void Push( Rigidbody body, Vector3 velocity )
	{
		if ( body.IsProxy && body.Network.Owner is { } owner )
		{
			using var recipient = Rpc.FilterInclude( owner );
			PushOwned( body, velocity );
		}
		else Launch( body, velocity );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void PushOwned( Rigidbody body, Vector3 velocity )
	{
		if ( body.IsValid() && !body.IsProxy ) Launch( body, velocity );
	}

	static void Launch( Rigidbody body, Vector3 velocity )
	{
		body.Velocity += velocity;
		if ( velocity.z > 0 ) body.GetComponent<PlayerController>()?.PreventGrounding( 0.1f );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void Impact( string name, Vector3 position )
	{
		if ( Sounds.Sound( name, MountName ) is { } sound ) Sound.Play( sound, position );
	}

	/// <summary>Whether something counts as within the swing: close enough, inside the arc, and not behind a wall.</summary>
	internal static bool Reaches( Scene scene, GameObject shover, Vector3 origin, Vector3 forward, GameObject target, out Vector3 point )
	{
		var bounds = target.GetBounds();
		point = bounds.ClosestPoint( origin );
		if ( point.Distance( origin ) > Range ) return false;
		var toward = (bounds.Center - origin).Normal;
		var dot = target.Components.GetInAncestorsOrSelf<PlayerController>() is not null ? SurvivorShoveDot : ArcDot;
		if ( forward.Dot( toward ) < dot && forward.Dot( (point - origin).Normal ) < dot ) return false;
		var blocked = scene.Trace.Ray( origin, point ).IgnoreGameObjectHierarchy( shover.Root ).IgnoreGameObjectHierarchy( target )
			.WithoutTags( "trigger", "player", "npc", "ragdoll", "debris" ).Run();
		return !blocked.Hit;
	}
}
