namespace Source1.L4d2;

/// <summary>
/// CMolotovProjectile: the bottle flies with its rag alight (weapon_molotov_thrown, Molotov.Loop) and breaks on whatever it
/// hits (GlassBottle.ImpactHard, then the inferno's Inferno.Start), leaving an <see cref="Inferno"/> on the ground below the break. One that lands in water just goes out.
/// </summary>
[Title( "L4D2 Molotov" )]
[Category( "Left 4 Dead 2" )]
[WeaponProjectile( Projectile.Kinds.Molotov )]
public sealed class Molotov : ThrownItem
{
	protected override string FlightEffect => "weapon_molotov_thrown";
	protected override string FlightAttachment => "Wick";
	protected override string FlightLoop => "Molotov.Loop";
	/// <summary>The rag catching as it leaves the hand.</summary>
	protected override string ThrowSound => "Molotov.Throw";

	protected override void OnImpact( Collision collision )
	{
		var normal = collision.Contact.Normal;
		if ( normal.Dot( WorldPosition - collision.Contact.Point ) < 0 ) normal = -normal;
		Shatter( collision.Contact.Point, normal );
	}

	protected override void Expire() => Shatter( WorldPosition, Vector3.Up );

	protected override void OnShatter( Vector3 position, Vector3 normal )
	{
		var heading = GetComponent<Rigidbody>()?.Velocity ?? Velocity;
		Broke( position, MountName );
		if ( SourceWaterMap.IsUnderwater( Scene, position ) ) return;
		// The burnt patch where the bottle broke (MolotovScorch); the flames that spread leave none (inferno_scorch_decals 0).
		DecalAt( position, normal, "MolotovScorch" );
		// The fire starts on the ground beneath the break, as a bottle smashed on a wall spills down it.
		var ground = Scene.Trace.Ray( position + normal * 4, position + normal * 4 + Vector3.Down * 256 )
			.WithoutTags( "trigger", "player", "npc", "ragdoll", "projectile", "debris" ).Run();
		Inferno.Start( Scene, ground.Hit ? ground.HitPosition : position, heading, MountName, Thrower );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void Broke( Vector3 position, string mount )
	{
		if ( !Application.IsDedicatedServer && Sounds.Sound( "GlassBottle.ImpactHard", mount ) is { } sound ) Sound.Play( sound, position );
	}
}
