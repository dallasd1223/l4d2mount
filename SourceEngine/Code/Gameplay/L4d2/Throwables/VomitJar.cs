namespace Source1.L4d2;

/// <summary>
/// CVomitJarProjectile: the jar breaks on whatever it hits (vomit_jar, CedaJar.Explode). Infected within vomitjar_radius are
/// <see cref="Biled"/> for vomitjar_duration_infected_bot, and the splash itself draws the infected within z_notice_it_range for
/// as long. Survivors within <see cref="SurvivorRadius"/> are biled for vomitjar_duration_survivor.
/// Not the game's default: vomitjar_radius_survivors is 0 in Left 4 Dead 2, so a jar never biles a survivor there; here a
/// player in the splash is biled, which shows the bile on the screen.
/// </summary>
[Title( "L4D2 Bile Jar" )]
[Category( "Left 4 Dead 2" )]
[WeaponProjectile( Projectile.Kinds.VomitJar )]
public sealed class VomitJar : ThrownItem
{
	/// <summary>vomitjar_radius.</summary>
	public const float SplashRadius = 110;
	/// <summary>The radius players are biled within; Left 4 Dead 2's vomitjar_radius_survivors is 0.</summary>
	public static float SurvivorRadius { get; set; } = SplashRadius;
	/// <summary>vomitjar_duration_infected_bot.</summary>
	public const float InfectedDuration = 20;
	/// <summary>vomitjar_duration_survivor.</summary>
	public const float SurvivorDuration = 5;

	protected override void OnImpact( Collision collision ) => Shatter( collision.Contact.Point, collision.Contact.Normal );

	protected override void Expire() => Shatter( WorldPosition, Vector3.Up );

	protected override void OnShatter( Vector3 position, Vector3 normal )
	{
		Splash( position, MountName );
		foreach ( var npc in Scene.GetAllComponents<Sandbox.Npcs.BaseNpc>().Where( x => x.Health > 0 && x.WorldPosition.Distance( position ) <= SplashRadius ).ToArray() )
			Biled.Apply( npc.GameObject, InfectedDuration, MountName );
		foreach ( var player in Scene.GetAllComponents<PlayerController>().Where( x => x.WorldPosition.Distance( position ) <= SurvivorRadius ).ToArray() )
			Biled.Apply( player.GameObject, SurvivorDuration, MountName );

		// The splash on the ground draws the horde as long as bile lasts on the infected.
		var spot = new GameObject( true, "Bile splash" );
		spot.WorldPosition = position;
		InfectedLure.Add( spot, InfectedLure.Kinds.Bile, Biled.NoticeRange, InfectedDuration );
		spot.AddComponent<TemporaryEffect>().DestroyAfterSeconds = InfectedDuration + 0.5f;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void Splash( Vector3 position, string mount )
	{
		if ( Application.IsDedicatedServer ) return;
		MountedEffects.Spawn( "vomit_jar", new Transform( position ), mount );
		if ( Sounds.Sound( "CedaJar.Explode", mount ) is { } sound ) Sound.Play( sound, position );
	}
}
