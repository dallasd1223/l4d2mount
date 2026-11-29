using System;

namespace Source1.L4d2;

/// <summary>
/// A Left 4 Dead melee weapon, as its scripts/melee script describes it. Each swing sweeps across the view from the
/// attack's start direction to its end direction (slash1 on the katana cuts from right to left, slash2 back again). It
/// sweeps between the attack's start and end times, out to melee_range, and strikes everything it passes through once.
/// Swings follow the script's order while they keep coming, and start over after a pause of melee_combo_reset_time.
/// Each one costs stamina as a shove does, so a tired survivor swings slower. A melee blow fells a common infected
/// outright. Attack2 shoves with the weapon's own bash.
/// </summary>
[Title( "L4D2 Melee Weapon" )]
[Category( "Source 1" )]
public class TerrorMelee : Weapon
{
	/// <summary>melee_range: how far a swing reaches from the eyes.</summary>
	public const float MeleeRange = 70;
	/// <summary>melee_combo_reset_time: a pause this long starts the swings over from the first.</summary>
	public const float ComboResetTime = 1.2f;

	/// <summary>How far to either side of the aim a swing sweeps, in degrees: the script's E and W.</summary>
	const float SwingHalfArc = 45;
	/// <summary>A swing's sweep is traced as this many rays per tick, and each ray this thick.</summary>
	const int RaysPerTick = 3;
	const float RayRadius = 4;
	/// <summary>Each point of melee damage pushes a body as hard as Source's melee does.</summary>
	const float ImpulsePerDamage = 75 * 4;

	TerrorMeleeData Script => Setup.Data as TerrorMeleeData;

	int _combo;
	TimeSince _sinceSwing = 100;

	// The swing in progress, on the owner's client.
	TerrorMeleeData.Attack? _attack;
	TimeSince _swingTime;
	float _swept;
	readonly HashSet<GameObject> _struck = [];
	bool _hitWorld;

	public TerrorMelee()
	{
		UsesAmmo = false;
		AttackDamageTags = [DamageTags.Melee];
	}

	protected override void OnEquipped()
	{
		base.OnEquipped();
		_attack = null;
		_ = WeaponSetup.ConfigureWeapon( this );
	}

	internal override bool ShouldPlayIdle => _attack is null && !Shove.IsShoving( this );

	public override bool CanPrimaryAttack() => HasOwner && !IsDeploying && _attack is null && !Shove.IsShoving( this ) && NextPrimaryFire <= 0;

	public override bool CanReload() => false;

	/// <summary>Owner: starts the next swing of the combo.</summary>
	public override void PrimaryAttack()
	{
		if ( Script is not { Swings.Length: > 0 } script ) return;
		if ( _sinceSwing > ComboResetTime ) _combo = 0;
		var attack = script.Swings[_combo % script.Swings.Length];
		_combo++;
		_sinceSwing = 0;

		SetNextPrimaryFire( Shove.Exert( this, script.RefireDelay ) );
		_attack = attack;
		_swingTime = 0;
		_swept = 0;
		_struck.Clear();
		_hitWorld = false;
		ViewModel?.GetComponentInChildren<ViewModel>()?.PlayActivity( attack.Activity );
		SwingEffects();
	}

	/// <summary>The swish and the third-person swing, for everyone.</summary>
	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void SwingEffects()
	{
		Sounds.PlayWeaponSound( this, "melee_miss" );
		PostWeaponEvent( WeaponEvents.Attack );
	}

	/// <summary>Attack2 shoves with the weapon's own bash, when no swing is under way.</summary>
	public override bool CanSecondaryAttack() => HasOwner && !IsDeploying && _attack is null && NextSecondaryFire <= 0 && Shove.CanShove( this );

	public override bool HasSecondaryAmmo() => true;

	public override void SecondaryAttack()
	{
		if ( !Shove.TryShove( this ) ) return;
		var bash = Script?.Shoves.FirstOrDefault();
		SetNextPrimaryFire( MathF.Max( bash is { } shove ? shove.Duration : Shove.SwingInterval, (float)NextPrimaryFire ) );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( IsProxy || _attack is not { } attack ) return;
		if ( !HasOwner || !IsActive )
		{
			_attack = null;
			return;
		}

		// Sweep from where the last tick left off to where the swing is now.
		var window = MathF.Max( attack.End - attack.Start, 0.01f );
		var progress = Math.Clamp( (_swingTime - attack.Start) / window, 0, 1 );
		if ( _swingTime >= attack.Start && progress > _swept )
		{
			for ( var i = 1; i <= RaysPerTick; i++ )
				Strike( attack, _swept + (progress - _swept) * i / RaysPerTick );
			_swept = progress;
		}
		if ( _swingTime >= MathF.Max( attack.End, attack.Duration ) || (progress >= 1 && _swingTime >= attack.End) )
			_attack = null;
	}

	/// <summary>One ray of the sweep, at a point along it from its start (0) to its end (1).</summary>
	void Strike( TerrorMeleeData.Attack attack, float along )
	{
		var aim = AimRay;
		var rotation = Rotation.LookAt( aim.Forward );
		var across = Vector2.Lerp( attack.From, attack.To, along );
		var spread = MathF.Tan( SwingHalfArc.DegreeToRadian() );
		var direction = (aim.Forward + rotation.Right * across.x * spread + rotation.Up * across.y * spread).Normal;
		var hit = BulletTrace( new Ray( aim.Position, direction ), MeleeRange, RayRadius ).Run();
		if ( !hit.Hit || !hit.GameObject.IsValid() ) return;

		var target = hit.GameObject.Components.GetInAncestorsOrSelf<IDamageable>() is Component damageable ? damageable.GameObject : null;
		if ( target is null )
		{
			// The blade or club rings off the world once a swing.
			if ( _hitWorld ) return;
			_hitWorld = true;
			MeleeHit( hit, 0, 0, "melee_hit_world" );
			return;
		}
		if ( !_struck.Add( target ) ) return;

		var damage = Script?.MeleeDamage ?? 0;
		var tags = new List<string>();
		if ( Script is { } script )
		{
			if ( script.Kinds.HasFlag( TerrorMeleeData.DamageKinds.Slash ) ) tags.Add( "slash" );
			if ( script.Kinds.HasFlag( TerrorMeleeData.DamageKinds.Club ) ) tags.Add( "club" );
			if ( script.Kinds.HasFlag( TerrorMeleeData.DamageKinds.Burn ) ) tags.Add( "burn" );
		}
		// Flesh sounds on a body; a breakable prop sounds like the world.
		var flesh = target.Components.GetInAncestorsOrSelf<Sandbox.Npcs.BaseNpc>() is not null
			|| target.Components.GetInAncestorsOrSelf<PlayerController>() is not null || target.Tags.Has( "ragdoll" );
		MeleeHit( hit, damage, damage * ImpulsePerDamage, flesh ? "melee_hit" : "melee_hit_world", tags );
	}

	/// <summary>Draws the aiming dot with the current attack availability.</summary>
	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		using var scope = painter.Scope();
		painter.BlendMode = BlendMode.Lighten;
		painter.Fill = CanPrimaryAttack() ? Color.White : Color.Red;
		painter.Stroke = Stroke.None;
		painter.Circle( center, 3f );
	}
}
