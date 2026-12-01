using System;

namespace Source1.L4d2;

/// <summary>
/// Covered in boomer bile, "it" (CTerrorPlayer::OnVomitedUpon, CInfected's vomit): the infected within z_notice_it_range go
/// for whoever is biled, before anyone else, other infected included. The bile drips off them (boomer_vomit_survivor on a
/// player, boomer_vomit_infected on the infected), and a player splashed sees it run down the screen (<see cref="BileScreen"/>).
/// It wears off after its duration: vomitjar_duration_infected_bot for the infected a jar splashes, vomitjar_duration_survivor
/// for a survivor, survivor_it_duration for a survivor a boomer vomits on. Shared by the bile jar and, later, the boomer.
/// </summary>
[Title( "L4D2 Biled" )]
[Category( "Left 4 Dead 2" )]
public sealed class Biled : Component
{
	/// <summary>z_notice_it_range: how far away the infected notice someone biled.</summary>
	public const float NoticeRange = 1500;
	/// <summary>z_attack_infected_it_damage: what the infected's claws do to one of their own that is biled.</summary>
	public const float InfectedClawDamage = 10;

	[Property, Sync( SyncFlags.FromHost )] public float Duration { get; set; }
	[Property] public string MountName { get; set; }

	[Sync( SyncFlags.FromHost )] TimeSince Age { get; set; }
	GameObject _effect;
	/// <summary>How quickly the bile coats the body, and how long before it is gone it starts to fade.</summary>
	const float CoatTime = 0.3f, FadeTime = 2;

	/// <summary>Host: biles <paramref name="target"/> for <paramref name="duration"/> seconds, or renews it.</summary>
	public static void Apply( GameObject target, float duration, string mount )
	{
		if ( !Networking.IsHost || !target.IsValid() ) return;
		if ( target.GetComponentInChildren<Biled>() is { } existing )
		{
			existing.Duration = duration;
			existing.Age = 0;
			return;
		}
		var go = new GameObject( target, false, "Biled" );
		var biled = go.AddComponent<Biled>();
		biled.Duration = duration;
		biled.MountName = mount;
		biled.Age = 0;
		go.Enabled = true;
		go.NetworkSpawn();
	}

	/// <summary>Whoever is biled nearest <paramref name="position"/> within <paramref name="range"/>, other than <paramref name="self"/>.</summary>
	public static GameObject Nearest( Scene scene, Vector3 position, float range, GameObject self = null ) => scene.GetAllComponents<Biled>()
		.Select( x => x.GameObject.Parent )
		.Where( x => x.IsValid() && x != self && x.WorldPosition.Distance( position ) <= range && IsAlive( x ) )
		.OrderBy( x => x.WorldPosition.DistanceSquared( position ) ).FirstOrDefault();

	/// <summary>Whether <paramref name="target"/> is biled now.</summary>
	public static bool IsBiled( GameObject target ) => target.IsValid() && target.GetComponentInChildren<Biled>() is not null;

	static bool IsAlive( GameObject target ) => target.GetComponent<Sandbox.Npcs.BaseNpc>() is not { } npc || npc.Health > 0;

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer ) return;
		var body = GameObject.Parent;
		var player = body.GetComponent<PlayerController>();
		_effect = MountedEffects.Attach( player.IsValid() ? "boomer_vomit_survivor" : "boomer_vomit_infected", body, MountName );
		if ( player.IsValid() && !player.IsProxy ) BileScreen.Show( Scene, MountName );
	}

	protected override void OnFixedUpdate()
	{
		if ( Networking.IsHost && Age > Duration ) GameObject.Destroy();
	}

	/// <summary>The infected shader stains the body with it (SourceInfectedBile), coming on with the splash and fading as it wears off.</summary>
	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer ) return;
		float age = Age;
		Coat( MathF.Min( age / CoatTime, (Duration - age) / FadeTime ) );
	}

	void Coat( float amount )
	{
		if ( !GameObject.Parent.IsValid() ) return;
		foreach ( var renderer in GameObject.Parent.GetComponentsInChildren<SkinnedModelRenderer>() )
			renderer.Attributes.Set( "SourceInfectedBile", Math.Clamp( amount, 0, 1 ) );
	}

	protected override void OnDestroy()
	{
		Coat( 0 );
		if ( _effect.IsValid() ) _effect.Destroy();
	}
}
