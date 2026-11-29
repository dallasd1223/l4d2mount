using System;

namespace Source1.L4d2;

/// <summary>
/// A Left 4 Dead firearm as its weapon script describes it. The spread is a cone, in degrees. It settles to the stance's
/// minimum, plus up to MaxMovementSpread while moving. Each shot adds SpreadPerShot, up to MaxSpread, and it recovers at
/// SpreadDecay degrees a second. Shotgun pellets scatter PelletScatterPitch and PelletScatterYaw degrees about the shot.
/// Damage falls by RangeModifier every 500 units, and past GainRange it falls to nothing at Range. Each shot kicks the
/// view up VerticalPunch degrees. Pistols draw on an unlimited reserve.
/// </summary>
[Title( "L4D2 Gun" )]
[Category( "Source 1" )]
public class TerrorGun : BulletWeapon
{
	/// <summary>Reloads never run the reserve down, as the pistols' ammo_pistol_max of -2.</summary>
	[Property] public bool UnlimitedReserve { get; set; }

	TerrorWeaponData Script => Setup.Data as TerrorWeaponData;

	float _spread;
	Vector2 _aim;

	protected override bool UseSpreadDisk => Script is not null;

	/// <summary>Every pull of the trigger fires a <see cref="BulletWeapon.Burst"/>, as the combat rifle's three rounds.</summary>
	[Property] public bool FiresBursts { get; set; }

	protected override void OnEquipped()
	{
		_spread = 0;
		if ( FiresBursts && !IsProxy ) BurstMode = true;
		base.OnEquipped();
	}

	protected override int GetReserveAmmo( BaseAmmoResource ammoType ) =>
		UnlimitedReserve && ammoType is not null && ammoType == PrimaryAmmoType ? Mount.UnlimitedReserve : base.GetReserveAmmo( ammoType );

	protected override int TakeReserveAmmo( BaseAmmoResource ammoType, int amount ) =>
		UnlimitedReserve && ammoType is not null && ammoType == PrimaryAmmoType ? amount : base.TakeReserveAmmo( ammoType, amount );

	/// <summary>Attack2 shoves, as with every survivor weapon; held, it shoves again as soon as the shover can.</summary>
	public override bool CanSecondaryAttack() => HasOwner && !IsDeploying && !IsReloading && NextSecondaryFire <= 0 && Shove.CanShove( this );

	public override bool HasSecondaryAmmo() => true;

	/// <summary>No shot or reload while the shove plays.</summary>
	public override bool CanPrimaryAttack() => !Shove.IsShoving( this ) && base.CanPrimaryAttack();

	public override bool CanReload() => !Shove.IsShoving( this ) && base.CanReload();

	public override void SecondaryAttack()
	{
		if ( !Shove.TryShove( this ) ) return;
		// The arms are busy with the shove until it has played: no shot or reload before then.
		SetNextPrimaryFire( MathF.Max( Shove.SwingInterval, (float)NextPrimaryFire ) );
	}

	/// <summary>The spread the gun settles to: crouched, standing or off the ground, plus the movement share.</summary>
	float RestingSpread( TerrorWeaponData script )
	{
		var owner = Owner;
		if ( !owner.IsValid() ) return script.MinStandingSpread;
		var stance = !owner.IsOnGround ? script.MinInAirSpread : owner.IsDucking ? script.MinDuckingSpread : script.MinStandingSpread;
		var speed = owner.Velocity.WithZ( 0 ).Length;
		return stance + script.MaxMovementSpread * Math.Clamp( speed / MathF.Max( script.MaxPlayerSpeed, 1 ), 0, 1 );
	}

	public override Vector2 CurrentSpread => Script is { } script && HasOwner
		? Vector2.One * MathF.Max( _spread, RestingSpread( script ) )
		: base.CurrentSpread;

	protected override void OnFixedUpdate()
	{
		base.OnFixedUpdate();
		if ( !IsActive || Script is not { } script ) return;
		var rest = RestingSpread( script );
		_spread = _spread > rest ? MathF.Max( rest, _spread - script.SpreadDecay * Time.Delta ) : rest;
	}

	public override void PrimaryAttack()
	{
		var clip = Clip1;
		base.PrimaryAttack();
		if ( Clip1 >= clip || Script is not { } script ) return;
		_spread = MathF.Min( MathF.Max( _spread, RestingSpread( script ) ) + script.SpreadPerShot, MathF.Max( script.MaxSpread, RestingSpread( script ) ) );
	}

	/// <summary>One aim for the volley, inside the spread cone; the shotgun's pellets then scatter about it.</summary>
	protected override Vector2 PrepareVolley()
	{
		var cone = CurrentSpread.x * 0.5f;
		var angle = Random.Shared.Float( 0, MathF.Tau );
		var radius = MathF.Tan( cone.DegreeToRadian() ) * MathF.Sqrt( Random.Shared.Float( 0, 1 ) );
		_aim = new Vector2( MathF.Cos( angle ), MathF.Sin( angle ) ) * radius;
		return Vector2.One;
	}

	protected override Vector2 SampleSpread()
	{
		if ( Script is not { } script || Ballistics.Pellets <= 1 ) return _aim;
		var pitch = MathF.Tan( script.PelletScatterPitch.DegreeToRadian() );
		var yaw = MathF.Tan( script.PelletScatterYaw.DegreeToRadian() );
		return _aim + new Vector2( Random.Shared.Float( -yaw, yaw ), Random.Shared.Float( -pitch, pitch ) );
	}

	protected override SceneTraceResult[] TraceVolley( int count, Vector2 spread )
	{
		var hits = new SceneTraceResult[count];
		var aim = AimRay;
		for ( var i = 0; i < count; i++ )
		{
			var hit = BulletTrace( aim, Ballistics.Range, Ballistics.Radius ).Run();
			hits[i] = hit;
			if ( hit.Hit ) ShootBullet( hit, Damage( hit.Distance ), Ballistics.Force );
		}
		return hits;
	}

	/// <summary>The script's damage at a distance: RangeModifier per 500 units, then to nothing between GainRange and Range.</summary>
	float Damage( float distance )
	{
		var damage = Ballistics.Damage * MathF.Pow( Setup.Data?.RangeModifier ?? 1, distance / 500 );
		if ( Script?.GainRange is { } gain && Ballistics.Range > gain && distance > gain )
			damage *= Math.Clamp( 1 - (distance - gain) / (Ballistics.Range - gain), 0, 1 );
		return damage;
	}

	protected override bool KickView( Angles? punchOverride = null ) =>
		base.KickView( punchOverride ?? (Script is { VerticalPunch: > 0 } script ? new Angles( -script.VerticalPunch, 0, 0 ) : null) );
}
