using System;

namespace Source1.L4d2;

/// <summary>
/// A Left 4 Dead melee weapon's script, scripts/melee/*.txt (MeleeWeaponData). The base melee script, weapon_melee.txt,
/// supplies what every melee weapon shares: the survivors' arms, the draw time, the inventory slot.
/// </summary>
sealed class TerrorMeleeData : TerrorWeaponData
{
	/// <summary>One swing: it sweeps from one side of the view to another between two times after it starts.</summary>
	/// <param name="From">Where the swing starts, in the view: x to the right, y up, from the script's compass point (E is right, N is up).</param>
	/// <param name="To">Where the swing ends.</param>
	/// <param name="Duration">How long the swing's sequence plays, in seconds.</param>
	/// <param name="Start">When the swing starts to hit, in seconds after it starts.</param>
	/// <param name="End">When it stops hitting.</param>
	/// <param name="Activity">The viewmodel activity it plays, such as ACT_VM_HITCENTER.</param>
	/// <param name="Force">The script's force_dir, in the view: x ahead, y to the right, z up.</param>
	public readonly record struct Attack( string Name, Vector2 From, Vector2 To, float Duration, float Start, float End, string Activity, Vector3 Force );

	/// <summary>damage_flags: DMG_SLASH cuts, DMG_CLUB bludgeons, DMG_BURN sets alight.</summary>
	[Flags]
	public enum DamageKinds { None = 0, Slash = 1 << 2, Burn = 1 << 3, Club = 1 << 7 }

	public float MeleeDamage { get; }
	public DamageKinds Kinds { get; }
	/// <summary>refire_delay: the time before the next swing.</summary>
	public float RefireDelay { get; }
	/// <summary>weapon_idle_time: after a swing, how long until the viewmodel idles.</summary>
	public float IdleTime { get; }
	public bool Decapitates { get; }
	/// <summary>primaryattacks: the swings, played in turn while the attacks keep coming.</summary>
	public Attack[] Swings { get; }
	/// <summary>secondaryattacks: the bash this weapon shoves with.</summary>
	public Attack[] Shoves { get; }

	public TerrorMeleeData( VmtParameters script, VmtNode root ) : base( script )
	{
		MeleeDamage = script.Float( "damage" );
		Kinds = (script.String( "damage_flags" ) ?? "").Split( '|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries )
			.Aggregate( DamageKinds.None, ( kinds, flag ) => int.TryParse( flag, out var value ) ? kinds | (DamageKinds)value : kinds );
		RefireDelay = script.Float( "refire_delay", 0.8f );
		IdleTime = script.Float( "weapon_idle_time", 0.8f );
		Decapitates = script.Integer( "decapitates" ) != 0;
		Swings = Attacks( root, "primaryattacks" );
		Shoves = Attacks( root, "secondaryattacks" );
	}

	static Attack[] Attacks( VmtNode root, string block ) => root.Children
		.Where( x => x.IsBlock && x.Name.Equals( block, StringComparison.OrdinalIgnoreCase ) )
		.SelectMany( x => x.Children ).Where( x => x.IsBlock )
		.Select( x =>
		{
			var p = new VmtParameters( x.Values, x.Name );
			return new Attack( x.Name, Compass( p.String( "startdir" ) ), Compass( p.String( "enddir" ) ), p.Float( "duration", 1 ),
				p.Float( "starttime" ), p.Float( "endtime" ), p.String( "activity" ), p.Vector( "force_dir", Vector3.Zero ) );
		} ).ToArray();

	/// <summary>A compass point as a direction in the view: N is up, E is to the right.</summary>
	static Vector2 Compass( string point )
	{
		var direction = Vector2.Zero;
		foreach ( var c in (point ?? "").ToUpperInvariant() )
			direction += c switch { 'N' => new( 0, 1 ), 'S' => new( 0, -1 ), 'E' => new( 1, 0 ), 'W' => new( -1, 0 ), _ => Vector2.Zero };
		return direction.Length > 0 ? direction.Normal : direction;
	}
}
