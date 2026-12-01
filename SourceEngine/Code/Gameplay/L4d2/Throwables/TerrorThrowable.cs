using System;

namespace Source1.L4d2;

/// <summary>
/// Left 4 Dead 2's thrown items (CTerrorGrenade, on Counter-Strike: Source's CBaseCSGrenade): attack1 pulls the pin, or
/// lights the rag, and the item leaves the hand once attack1 is let go after that has played; attack2 shoves, as with every
/// survivor weapon. One is carried; the slot empties once it is thrown. The projectile is the weapon's <see cref="ProjectileWeapon.Kind"/>.
/// </summary>
[Title( "L4D2 Thrown Item" )]
[Category( "Left 4 Dead 2" )]
public sealed class TerrorThrowable : ProjectileWeapon
{
	/// <summary>CBaseCSGrenade::ItemPostFrame lets the item go a tenth of a second into the throw.</summary>
	const float ReleaseDelay = 0.1f;

	/// <summary>
	/// The viewmodels name their activities after the item (ACT_VM_PULLPIN_PIPEBOMB, ACT_VM_THROW_MOLOTOV) and carry no throw
	/// event, so the throw is read from the activities: the pin pull is the windup, the item leaves <see cref="ReleaseDelay"/>
	/// into the throw.
	/// </summary>
	internal override WeaponClips ConfigureThrow( Model model, WeaponClips clips )
	{
		var sequences = ModelSequences.Of( model ).All;
		var animations = model.AnimationClips();
		string Clip( string activity ) => sequences.FirstOrDefault( s => !s.Delta && animations.ContainsKey( s.Name )
			&& (s.Activity == activity || s.Activity.StartsWith( activity + "_", StringComparison.OrdinalIgnoreCase ))
			&& !s.Activity.EndsWith( "_LAYER", StringComparison.OrdinalIgnoreCase ) )?.Name;
		var pullpin = Clip( "ACT_VM_PULLPIN" );
		var thrown = Clip( "ACT_VM_THROW" );
		if ( thrown is null ) return clips;
		return clips with
		{
			Throws = true,
			Fire = thrown,
			ThrowWindup = pullpin,
			WindupDuration = pullpin is null ? 0 : WeaponClips.Duration( model, pullpin ),
			PrimaryThrow = new( thrown, ReleaseDelay, WeaponClips.Duration( model, thrown ) )
		};
	}

	/// <summary>The burning rag or lit fuse on the viewmodel, such as weapon_molotov_fp.</summary>
	[Property] public string HeldEffect { get; set; }
	/// <summary>The same in the survivor's hand as others see it, such as weapon_molotov_held.</summary>
	[Property] public string WorldHeldEffect { get; set; }
	/// <summary>The model attachment the effect sits on: Wick, fuse.</summary>
	[Property] public string EffectAttachment { get; set; }
	/// <summary>Alight as soon as it is out (the molotov, with its script's idle sound), or only once the pin is pulled.</summary>
	[Property] public bool LitWhenDrawn { get; set; }

	bool _lit;
	GameObject _heldEffect;
	BaseWeaponModel _heldOn;
	SoundHandle _idle;

	public override void PrimaryAttack()
	{
		// The fuse lights as the pin is pulled. Not gated on CanPrimaryAttack: the input path has already set the next fire time
		// by the time it calls this, which made that false and left the fuse unlit.
		if ( !_lit && HasOwner && !Shove.IsShoving( this ) && HasPrimaryAmmo() ) LightUp();
		base.PrimaryAttack();
	}

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void LightUp() => _lit = true;

	/// <summary>The lit fuse leaves the hand with the item: it burns on the thrown one now.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Released()
	{
		_lit = false;
		Extinguish();
	}

	protected override void OnHolstered()
	{
		_lit = false;
		Extinguish();
		base.OnHolstered();
	}

	protected override void OnDisabled()
	{
		Extinguish();
		base.OnDisabled();
	}

	void Extinguish()
	{
		if ( _heldEffect.IsValid() ) _heldEffect.Destroy();
		_heldEffect = null;
		_heldOn = null;
		if ( _idle.IsValid() ) _idle.Stop();
		_idle = null;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( Application.IsDedicatedServer ) return;
		var model = IsActive && HasOwner ? WeaponModel : null;
		var lit = model.IsValid() && (LitWhenDrawn || _lit);
		if ( !lit || model != _heldOn ) Extinguish();
		if ( !lit || model.Renderer is not { } renderer || renderer.GetAttachment( EffectAttachment ?? "" ) is not { } at ) return;

		if ( !_heldEffect.IsValid() )
		{
			_heldOn = model;
			var name = model is Source1.ViewModel ? HeldEffect : WorldHeldEffect;
			var mount = MountContent.OfWeapon( this );
			// On the viewmodel the effect sits where its lens draws the attachment, outside the stretched model, as its muzzle flash
			// does: inside it the particles land off the drawn wick and stretched with the model.
			if ( model is Source1.ViewModel view && renderer.GetAttachmentObject( EffectAttachment ) is { } attachment )
				_heldEffect = MountedEffects.Attach( name, view.EffectAnchor( attachment ), mount );
			else
			{
				_heldEffect = MountedEffects.Spawn( name, at, mount );
				if ( _heldEffect.IsValid() ) _heldEffect.SetParent( renderer.GameObject, true );
			}
			if ( LitWhenDrawn && Sounds.WeaponSound( this, "idle" ) is { } idle ) _idle = GameObject.PlaySound( idle );
		}
		if ( _heldEffect.IsValid() && model is not Source1.ViewModel ) _heldEffect.WorldTransform = at;
		if ( _idle.IsValid() ) _idle.Position = at.Position;
	}

	public override bool CanPrimaryAttack() => !Shove.IsShoving( this ) && base.CanPrimaryAttack();
	public override bool CanReload() => !Shove.IsShoving( this ) && base.CanReload();
	public override bool CanSecondaryAttack() => HasOwner && !IsDeploying && NextSecondaryFire <= 0 && Shove.CanShove( this );

	public override void SecondaryAttack()
	{
		if ( !Shove.TryShove( this ) ) return;
		SetNextPrimaryFire( MathF.Max( Shove.SwingInterval, (float)NextPrimaryFire ) );
	}

	protected override void OnRedraw()
	{
		if ( !Inventory.IsValid() || !IsActive ) return;
		if ( HasPrimaryAmmo() ) base.OnRedraw();
		else Inventory.Remove( this );
	}

	/// <summary>CBaseCSGrenade::ThrowGrenade, which Left 4 Dead keeps: the aim pitched up and the throw's speed from it.</summary>
	protected override (Vector3 Origin, Vector3 Velocity) LaunchTransform( Vector3 eye, Vector3 forward, Vector3 inherited, ThrowStyle style )
	{
		Released();
		var (direction, speed) = Css.Grenade.ThrowDirection( forward );
		return (CheckThrowPosition( eye, eye + direction * 16, Css.Grenade.HullSize ), inherited + direction * speed);
	}
}
