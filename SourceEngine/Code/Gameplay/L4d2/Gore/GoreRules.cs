using System;

namespace Source1.L4d2;

/// <summary>
/// Which wound a blow opens on an infected, from its body's <see cref="DamageCutouts"/>. Each cutout has a type that must match
/// the blow:
/// <list type="bullet">
/// <item><b>gunshot:</b> any bullet.</item>
/// <item><b>dismember:</b> only a rifle, sniper rifle or shotgun within z_gib_limb_distance (z_gib_limb_distance_zoomed for a
/// sniper rifle), and only a blow of <see cref="DismemberDamage"/> or more. A shotgun's pellets count together, as Source
/// applies all of a shot's pellets on one body as a single blow (its multi-damage).</item>
/// <item><b>headshot:</b> a shot through the head.</item>
/// <item><b>slash:</b> a bladed melee weapon; <b>decapitate</b> is the killing slash to the head.</item>
/// <item><b>explosion:</b> a blast, anywhere on the body.</item>
/// <item><b>chainsaw:</b> the saw cuts where its blade touches: a limb or head cutout on the hitbox it hit (as a dismembering
/// round would), the decapitating neck cut on the killing blow, and the chainsaw halves only through the trunk.
/// Approximation: the game's own choice for the saw isn't recovered; its scripts type only the halves as chainsaw.</item>
/// </list>
/// It must also be on the hitbox the blow landed on. A Fatal cutout only opens on the killing blow. An infected carries two
/// wounds at most (m_iRequestedWound1 and 2), none ruled out by another's ExclusionList. A blow that may take a limb off does,
/// over a plain wound.
/// Approximation: the game's own choice among the wounds that fit isn't recovered; one is picked at random.
/// </summary>
public static class GoreRules
{
	public const int MaxWounds = 2;
	/// <summary>z_gib_limb_distance: rifles and sniper rifles dismember within this range.</summary>
	public const float LimbDistance = 400;
	/// <summary>z_gib_limb_distance_zoomed: sniper rifles dismember within this range when zoomed.</summary>
	public const float LimbDistanceZoomed = 800;
	/// <summary>
	/// The least a blow must do to take a part off: a round of the weakest rifle that can (weapon_rifle, weapon_rifle_sg552: 33).
	/// Approximation: the game's own test isn't recovered; this keeps a lone pellet (23 to 31) from taking a limb, and two from the
	/// same shot may.
	/// </summary>
	public const float DismemberDamage = 33;
	/// <summary>The common infected's trunk hitboxes, pelvis (0 to 2, 7, 8) and chest (9 to 12): where the saw halves a body.</summary>
	static readonly int[] Trunk = [0, 1, 2, 7, 8, 9, 10, 11, 12];

	public static DamageCutout Pick( IReadOnlyList<DamageCutout> cutouts, IReadOnlyList<DamageCutout> wounds, int hitbox, TagSet tags,
		float distance, bool killing, float blow )
	{
		if ( cutouts.Count == 0 || wounds.Count >= MaxWounds ) return null;

		var bullet = tags.Contains( DamageTags.Bullet );
		var sniper = tags.Contains( "sniper" );
		var canDismember = bullet && (tags.Contains( "rifle" ) || tags.Contains( "buckshot" ) || sniper)
			&& distance <= (sniper ? LimbDistanceZoomed : LimbDistance) && blow >= DismemberDamage;
		var headshot = tags.Contains( DamageTags.Headshot );
		var slash = tags.Contains( DamageTags.Melee ) && (tags.Contains( "slash" ) || tags.Contains( "sharp" ));
		var blast = tags.Contains( DamageTags.Explosion );
		var chainsaw = tags.Contains( "chainsaw" );

		bool Allowed( DamageCutout c )
		{
			if ( c.Fatal && !killing ) return false;
			if ( wounds.Any( w => w.Model == c.Model || w.Excludes.Contains( c.Model ) || c.Excludes.Contains( w.Model ) ) ) return false;
			if ( !c.Anywhere && !c.Hitboxes.Contains( hitbox ) ) return false;
			if ( chainsaw ) return Sawn( c );
			if ( c.Is( "explosion" ) ) return blast || (chainsaw && c.Is( "chainsaw" ));
			if ( c.Is( "chainsaw" ) ) return chainsaw;
			if ( c.Is( "decapitate" ) ) return slash && killing;
			if ( c.Is( "slash" ) ) return slash;
			if ( !c.Is( "gunshot" ) || !bullet ) return false;
			if ( c.Is( "headshot" ) && !headshot ) return false;
			if ( c.Is( "dismember" ) && !canDismember ) return false;
			return true;
		}

		// The saw cuts the part the blade touches: a limb or the head comes off at its hitbox as a dismembering round's would,
		// the neck is the blade's killing cut, and only a cut through the trunk halves the body (the chainsaw halves).
		bool Sawn( DamageCutout c )
		{
			if ( c.Is( "chainsaw" ) ) return Trunk.Contains( hitbox );
			if ( c.Anywhere || c.Is( "explosion" ) ) return false;
			if ( c.Is( "decapitate" ) ) return killing;
			return c.Is( "slash" ) || c.Is( "gunshot" );
		}

		var fits = cutouts.Where( Allowed ).ToArray();
		if ( fits.Length == 0 ) return null;
		var severing = fits.Where( c => c.Gibs.Length > 0 ).ToArray();
		return Game.Random.FromArray( severing.Length > 0 ? severing : fits );
	}

	/// <summary>
	/// The index of the body's hitbox a blow landed on, numbered as the cutouts number them: the hit hitbox's bone, and of the
	/// hitboxes on it, the one whose shape is nearest the point.
	/// </summary>
	public static int HitboxIndex( SkinnedModelRenderer body, in DamageInfo info )
	{
		if ( !body.IsValid() || body.Model is not { } model ) return -1;
		var hitboxes = model.HitboxSet.All.ToArray();
		var bone = info.Hitbox?.Bone?.Name;
		var best = -1;
		var nearest = float.MaxValue;
		for ( var i = 0; i < hitboxes.Length; i++ )
		{
			var h = hitboxes[i];
			if ( bone is not null && h.Bone?.Name != bone ) continue;
			if ( h.Bone is null || !body.TryGetBoneTransform( h.Bone.Name, out var world ) ) continue;
			var center = h.Shape is BBox box ? box.Center : h.Shape is Capsule capsule ? (capsule.CenterA + capsule.CenterB) * 0.5f : Vector3.Zero;
			var distance = world.PointToWorld( center ).DistanceSquared( info.Position );
			if ( distance < nearest ) { nearest = distance; best = i; }
		}
		return best;
	}
}
