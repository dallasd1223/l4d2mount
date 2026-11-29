namespace Source1.L4d2;

/// <summary>The Left 4 Dead keys of a weapon script that the shared reader leaves out: spread, view kick, effects and the survivors' arms.</summary>
class TerrorWeaponData( VmtParameters script ) : SourceModelWeaponData
{
	/// <summary>Degrees the view kicks up per shot.</summary>
	public readonly float VerticalPunch = script.Float( "VerticalPunch" );

	/// <summary>Degrees of spread each shot adds, up to <see cref="MaxSpread"/>, recovering at <see cref="SpreadDecay"/> degrees a second.</summary>
	public readonly float SpreadPerShot = script.Float( "SpreadPerShot" );
	public readonly float MaxSpread = script.Float( "MaxSpread" );
	public readonly float SpreadDecay = script.Float( "SpreadDecay" );

	/// <summary>The spread it settles to crouched, standing and off the ground; moving adds up to <see cref="MaxMovementSpread"/>.</summary>
	public readonly float MinDuckingSpread = script.Float( "MinDuckingSpread" );
	public readonly float MinStandingSpread = script.Float( "MinStandingSpread" );
	public readonly float MinInAirSpread = script.Float( "MinInAirSpread" );
	public readonly float MaxMovementSpread = script.Float( "MaxMovementSpread" );
	public readonly float MaxPlayerSpeed = script.Float( "MaxPlayerSpeed", 250 );

	/// <summary>A shotgun's pellets scatter this many degrees about the shot, vertically and sideways.</summary>
	public readonly float PelletScatterPitch = script.Float( "PelletScatterPitch" );
	public readonly float PelletScatterYaw = script.Float( "PelletScatterYaw" );

	/// <summary>Beyond this range a bullet's damage falls off to nothing at <see cref="SourceModelWeaponData.Range"/>.</summary>
	public readonly float? GainRange = script.Contains( "GainRange" ) ? script.Float( "GainRange" ) : null;

	/// <summary>The time to load one shell, for shotguns; the reload sequence's own length otherwise.</summary>
	public readonly float? ReloadDuration = script.Contains( "ReloadDuration" ) && script.Float( "ReloadDuration" ) > 0 ? script.Float( "ReloadDuration" ) : null;
	public float? DeployDuration { get; set; } = script.Contains( "DeployDuration" ) ? script.Float( "DeployDuration" ) : null;

	public readonly int Tier = (int)script.Float( "Tier" );
	public readonly string MuzzleFlashFirstPerson = script.String( "MuzzleFlashEffect_1stPerson" );
	public readonly string MuzzleFlashThirdPerson = script.String( "MuzzleFlashEffect_3rdPerson" );
	public readonly string EjectBrassEffect = script.String( "EjectBrassEffect" );

	/// <summary>The arms bone-merged onto the viewmodel per survivor, by the survivor's script name: Gambler, Producer, Coach, Mechanic, NamVet, TeenGirl, Biker, Manager.</summary>
	public Dictionary<string, string> Arms { get; } = new( System.StringComparer.OrdinalIgnoreCase );
}
