using System;

namespace Source1.L4d2;

/// <summary>What killed an infected and how, as its death needs to know.</summary>
/// <param name="Tags">The killing blow's damage tags: bullet, buckshot, sniper, melee (slash, club), explosion, burn, fire.</param>
/// <param name="Damage">The killing blow's damage.</param>
/// <param name="Volley">All the damage this attacker did in the same instant, as every pellet of one shotgun blast.</param>
/// <param name="From">Where the blow came from, in the body's frame: x ahead, y to its left.</param>
/// <param name="Away">The horizontal direction the blow pushes the body, away from where it came.</param>
/// <param name="Speed">How fast the body was moving.</param>
/// <param name="Standing">Up on its feet and not in the middle of anything (getting up, stumbling): only then can it play a death.</param>
/// <param name="Burning">Alight as it died.</param>
/// <param name="Room">Whether there is room to fall toward a world direction: no wall, and floor to land on.</param>
public readonly record struct InfectedDeathContext( TagSet Tags, float Damage, float Volley, Vector3 From, Vector3 Away, float Speed,
	bool Standing, bool Burning, Func<Vector3, bool> Room );

/// <summary>
/// How an infected dies: a death sequence to play (by activity, or one sequence by name) before it goes limp, or none, falling
/// as a ragdoll at once: the whole body thrown at <see cref="Fling"/>, and the part the blow hit knocked along its line,
/// <see cref="ImpactForce"/> per point of damage.
/// </summary>
public readonly record struct InfectedDeathChoice( string[] Activities, string Sequence, Vector3 Fling, float ImpactForce )
{
	public static InfectedDeathChoice Ragdoll( Vector3 fling = default, float impactForce = 0 ) => new( [], null, fling, impactForce );
	public static InfectedDeathChoice Play( params string[] activities ) => new( activities, null, default, 0 );
	public bool Animated => Sequence is not null || Activities.Length > 0;
}

/// <summary>
/// How a killed infected goes down. Most deaths are physical: the body goes limp and is thrown back from the blow, the part it
/// hit knocked hardest, harder the stronger the blow. A death sequence plays only some of the time, and only when it fits:
/// the infected on its feet, room to fall the way the sequence falls, and the blow not too strong for it.
/// <list type="bullet">
/// <item>A blast always throws the body, harder the more of it the body took. Burning, it collapses where it runs.</item>
/// <item>A melee weapon often fells it to the side it was struck from: a slash (ACT_SLASH_DEATH_*) or a bludgeon
/// (ACT_BLUDGEON_DEATH_*); otherwise the blow knocks it over.</item>
/// <item>Buckshot sometimes plays the shotgun deaths away from the shooter (ACT_TERROR_DIE_*_FROM_SHOTGUN: backward from the front,
/// forward from behind, sideways), seldom at point blank; mostly it hurls the body back.</item>
/// <item>A shot through the head sometimes drops it with the headshot death facing the shot (HeadshotFront, HeadshotBack).</item>
/// <item>A heavy round (hunting or sniper rifle, magnum) all but always throws it.</item>
/// <item>A runner sometimes dies running (ACT_TERROR_DIE_WHILE_RUNNING), its momentum carrying the body if not.</item>
/// <item>Any other shot sometimes crumples it where it stands (ACT_TERROR_DIE_FROM_STAND).</item>
/// </list>
/// Approximation: the game's own choice isn't recovered. The chances and forces are chosen to look like the game, the
/// forces in units per second and impulse per point of damage.
/// </summary>
public static class InfectedDeath
{
	/// <summary>Faster than this, a killed infected dies running.</summary>
	public const float RunningSpeed = 100;
	/// <summary>A single round this strong is heavy: the hunting and sniper rifles' 90, the magnum's 80.</summary>
	public const float HeavyRound = 75;
	/// <summary>A shotgun blast this strong (most pellets landing) is point blank.</summary>
	const float PointBlank = 150;
	/// <summary>grenadelauncher_damage: the blast that throws a body hardest.</summary>
	const float FullBlast = 400;
	/// <summary>How far a death sequence needs clear to fall into.</summary>
	public const float FallRoom = 64;

	/// <summary>The impulse per point of damage that knocks the part a bullet hits.</summary>
	const float BulletImpact = 200;

	public static readonly string[] HeadshotSequences = ["HeadshotFront", "HeadshotBack"];

	public static InfectedDeathChoice Choose( InfectedDeathContext death )
	{
		var tags = death.Tags;
		var away = death.Away;
		var chance = Game.Random.Float();

		if ( tags.Contains( DamageTags.Explosion ) || tags.Contains( DamageTags.Crush ) )
		{
			var strength = Math.Clamp( death.Damage / FullBlast, 0.35f, 1 );
			return InfectedDeathChoice.Ragdoll( (away + Vector3.Up * 0.6f) * (250 + 450 * strength), BulletImpact );
		}

		// The chainsaw cuts them down where they stand, thrown by chainsaw_attack_force.
		if ( tags.Contains( "chainsaw" ) )
			return InfectedDeathChoice.Ragdoll( (away + Vector3.Up * 0.2f) * TerrorChainsaw.AttackForce * 0.5f, 100 );

		if ( death.Burning || tags.Contains( "burn" ) || tags.Contains( "fire" ) )
			return InfectedDeathChoice.Ragdoll( away * MathF.Min( death.Speed, 150 ) * 0.5f );

		// Knocked back by a bullet: the body thrown along the shot, harder the harder it hit, and the part it hit knocked hardest.
		InfectedDeathChoice Shot( float force, float lift = 0.2f ) =>
			InfectedDeathChoice.Ragdoll( (away + Vector3.Up * lift) * force + MoveOn( death ), BulletImpact );

		if ( !death.Standing )
			return Shot( 80 + death.Volley );

		var side = Side( death.From );
		bool Fits( Vector3 fall ) => death.Room is null || death.Room( fall );
		var left = Vector3.Cross( Vector3.Up, away );

		if ( tags.Contains( DamageTags.Melee ) )
		{
			var kind = tags.Contains( "slash" ) || tags.Contains( "sharp" ) ? "SLASH" : "BLUDGEON";
			var fall = side == "FRONT" ? Game.Random.FromArray( new[] { "LEFT", "RIGHT" } ) : side;
			// It falls away from the blow.
			if ( chance < 0.6f && Fits( away ) )
				return InfectedDeathChoice.Play( $"ACT_{kind}_DEATH_{fall}" );
			return InfectedDeathChoice.Ragdoll( (away + Vector3.Up * 0.3f) * (160 + death.Damage), 100 );
		}

		if ( tags.Contains( "buckshot" ) )
		{
			var pointBlank = death.Volley >= PointBlank;
			var (fall, toward) = side switch
			{
				"LEFT" => ("RIGHTWARD", -left),
				"RIGHT" => ("LEFTWARD", left),
				"BACK" => ("FORWARD", away),
				_ => ("BACKWARD", away)
			};
			if ( chance < (pointBlank ? 0.2f : 0.4f) && Fits( toward ) )
				return InfectedDeathChoice.Play( $"ACT_TERROR_DIE_{fall}_FROM_SHOTGUN", "ACT_TERROR_DIE_BACKWARD_FROM_SHOTGUN" );
			// The pellets after the one that kills land on the corpse: a blast throws the body hard however few counted.
			return Shot( 380 + MathF.Min( death.Volley, 300 ), 0.35f );
		}

		if ( death.Damage >= HeavyRound || tags.Contains( "sniper" ) )
			return Shot( 220 + MathF.Min( death.Damage, 150 ) * 1.5f, 0.3f );

		if ( tags.Contains( DamageTags.Headshot ) )
		{
			if ( chance < 0.35f && Fits( side == "BACK" ? -away : away ) )
				return new( [], side == "BACK" ? "HeadshotBack" : "HeadshotFront", default, 0 );
			return Shot( 220 + death.Damage * 3 );
		}

		if ( death.Speed > RunningSpeed )
		{
			if ( chance < 0.45f && Fits( -away ) )
				return InfectedDeathChoice.Play( "ACT_TERROR_DIE_WHILE_RUNNING" );
			return Shot( 200 + death.Damage * 4 );
		}

		if ( chance < 0.3f && Fits( away ) )
			return InfectedDeathChoice.Play( "ACT_TERROR_DIE_FROM_STAND" );
		return Shot( 220 + death.Damage * 4 );
	}

	/// <summary>A runner's body carries on the way it was going.</summary>
	static Vector3 MoveOn( InfectedDeathContext death ) => death.Speed > RunningSpeed ? -death.Away * MathF.Min( death.Speed, 250 ) * 0.4f : default;

	/// <summary>Which way the blow came from, in the body's frame: FRONT, BACK, LEFT or RIGHT.</summary>
	static string Side( Vector3 from ) => MathF.Abs( from.y ) > MathF.Abs( from.x )
		? from.y > 0 ? "LEFT" : "RIGHT"
		: from.x >= 0 ? "FRONT" : "BACK";
}
