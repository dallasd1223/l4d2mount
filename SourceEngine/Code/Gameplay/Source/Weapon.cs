using System;
using Sandbox.Npcs;

namespace Source1;

/// <summary>
/// The base of the mounted Source weapons: view kick, the view model placed against the camera, the drop out in
/// front of the holder, the standalone model shown only while nobody holds it, and the shared bullet rules.
/// </summary>
[Alias( "Source1.SourceWeapon", "SourceWeapon" )]
public abstract class Weapon : BaseCombatWeapon
{
	/// <summary>The authored wrist position in the held model when the model has no wrist bone of its own.</summary>
	internal virtual ValueTask<Vector3?> GetGripPosition( Model worldModel ) => default;

	WeaponSetup _setup;
	protected SourceGameMount ContentMount => Sandbox.Mounting.Directory.Get( MountContent.OfWeapon( this ) ) as SourceGameMount;
	internal WeaponSetup Setup => _setup ??= new();

	/// <summary>What a mounted weapon's attack2 does. One data-driven choice instead of a flag per behaviour.</summary>
	public enum SecondaryFires
	{
		/// <summary>Launch the projectile the weapon script's secondary ammo names, if any.</summary>
		Default,
		/// <summary>weapon_shotgun: both barrels at once.</summary>
		DoubleShot,
		/// <summary>weapon_crossbow: toggle a narrow field of view. Counter-Strike's scopes step through <see cref="BulletWeapon.ZoomLevels"/>.</summary>
		Zoom,
		/// <summary>weapon_rpg: toggle laser guidance.</summary>
		Guide,
		/// <summary>Counter-Strike's Glock and FAMAS: toggle three-round bursts.</summary>
		Burst,
		/// <summary>Counter-Strike's M4A1 and USP: attach or detach the silencer.</summary>
		Silencer,
		/// <summary>Hold primary fire until the tap refire delay has elapsed after release.</summary>
		DelayPrimary
	}

	/// <summary>Minimum interval between empty primary clicks for weapons that can fire as soon as ammo arrives.</summary>
	[Property, Feature( "Shooting" )] public float EmptyClickInterval { get; set; }
	TimeUntil _nextEmptyClick;
	TimeUntil _deployUntil;
	protected internal bool IsDeploying => _deployUntil > 0;

	protected override void OnEquipped()
	{
		ViewModelPrefab = RefreshPrefab( ViewModelPrefab );
		WorldModelPrefab = RefreshPrefab( WorldModelPrefab );
		// A late-joining client can receive the weapon before its mounted model prefabs.
		if ( (ViewModelPrefab is null || WorldModelPrefab is null) && GameObject.PrefabInstanceSource is { } path
			&& path.StartsWith( "mount://", StringComparison.OrdinalIgnoreCase )
			&& GameObject.GetPrefab( path )?.GetComponent<Weapon>( true ) is { } template )
		{
			ViewModelPrefab ??= template.ViewModelPrefab;
			WorldModelPrefab ??= template.WorldModelPrefab;
		}
		_deployUntil = DeployTime;
		var primary = NextPrimaryFire;
		var secondary = NextSecondaryFire;
		base.OnEquipped();
		if ( !IsValid || !IsActive || ContentMount?.KeepAttackCooldown( this ) != true ) return;

		// Drawing sets the earliest attack time, including any shot or swing still on cooldown.
		if ( primary > (float)NextPrimaryFire ) NextPrimaryFire = primary;
		if ( secondary > (float)NextSecondaryFire ) NextSecondaryFire = secondary;
	}

	protected override void OnDestroy()
	{
		DestroyWorldModel();
		DestroyViewModel();
		base.OnDestroy();
	}

	// A remount replaces prefab scenes while weapons already in an inventory keep the old references.
	static GameObject RefreshPrefab( GameObject prefab )
	{
		if ( prefab is PrefabScene scene && !scene.IsValid() && scene.Source?.ResourcePath is { } path )
			return GameObject.GetPrefab( path );

		return prefab;
	}

	public override bool CanReload() => (!HasOwner || !IsDeploying) && base.CanReload();

	internal virtual string BrassForEvent( SourceModelSequenceData.Event e ) => null;
	internal virtual string SelectAttackClip( WeaponClips clips ) => null;
	internal virtual string WorldMuzzleAttachment => null;
	internal virtual bool UsesDeployedClips => false;
	internal virtual float ViewModelFovOffset => 0;
	internal virtual float ViewModelSway => 1;
	internal virtual Vector3 ViewOffset( Vector3 offset ) => offset;

	internal virtual bool UseEmptyAttack => false;
	internal virtual bool UseEmptyIdle => false;
	internal virtual bool ShouldPlayIdle => true;
	/// <summary>Opt-in: the viewmodel plays its sequences' pose-parameter blends (off for every weapon that doesn't ask).</summary>
	internal virtual bool ViewModelBlendGrids => false;

	internal static bool AttackOrReloadHeld => Input.Down( "attack1" ) || Input.Down( "attack2" ) || Input.Down( "reload" );

	protected bool WantsEmptyClick => HasOwner && EmptyClickInterval > 0 && Input.Down( "attack1" ) && !HasPrimaryAmmo();

	public override void DryFire()
	{
		if ( WantsEmptyClick ) TryPlayEmptyClick( EmptyClickInterval );
		else
		{
			DryFireSound = Sounds.Refresh( DryFireSound );
			base.DryFire();
		}
	}

	protected bool TryPlayEmptyClick( float interval )
	{
		if ( _nextEmptyClick > 0 ) return false;
		PlayEmptySound();
		_nextEmptyClick = interval;
		return true;
	}

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	protected void PlayEmptySound()
	{
		var sound = DryFireSound = Sounds.Refresh( DryFireSound ) ?? Sounds.WeaponSound( this, "empty" );
		if ( sound is null ) return;
		if ( !Application.IsDedicatedServer ) Sounds.PlayWeaponSound( this, sound );
		if ( Networking.IsHost && HasOwner )
			Scene.GetSystem<NpcSystem>()?.EmitStimulus( StimulusKinds.Gunshot, Owner.WorldPosition, Owner.GameObject, radius: 500f, lifetime: 0.2f );
	}

	/// <summary>Random pitch added to the aim per attack (min, max degrees).</summary>
	[Property, Group( "Recoil" )] public Vector2 RecoilPitch { get; set; } = new( -0.3f, -0.1f );

	/// <summary>Random yaw added to the aim per attack (min, max degrees).</summary>
	[Property, Group( "Recoil" )] public Vector2 RecoilYaw { get; set; } = new( -0.1f, 0.1f );

	/// <summary>Random pitch of the first-person view punch per attack (min, max degrees).</summary>
	[Property, Group( "Camera" )] public Vector2 PunchPitch { get; set; } = new( 0f, 0f );

	/// <summary>Random yaw of the first-person view punch per attack (min, max degrees).</summary>
	[Property, Group( "Camera" )] public Vector2 PunchYaw { get; set; } = new( 0f, 0f );

	/// <summary>Random roll of the first-person view punch per attack (min, max degrees).</summary>
	[Property, Group( "Camera" )] public Vector2 PunchRoll { get; set; } = new( 0.5f, 0.5f );

	public enum PunchResponses { Oscillate, AddImpulse, ResetImpulse }

	[Property, Group( "Camera" )] public PunchResponses PunchResponse { get; set; }

	/// <summary>How many times the view punch oscillates before it lapses.</summary>
	[Property, Group( "Camera" )] public float PunchFrequency { get; set; } = 2f;

	/// <summary>How long the view punch lasts, in seconds.</summary>
	[Property, Group( "Camera" )] public float PunchDuration { get; set; } = 0.3f;

	/// <summary>First-person camera shake strength per attack, in world units. Zero for none.</summary>
	[Property, Group( "Camera" )] public float ShakeAmplitude { get; set; } = 0f;

	/// <summary>New shake offsets per second.</summary>
	[Property, Group( "Camera" )] public float ShakeFrequency { get; set; } = 40f;

	/// <summary>How long the shake takes to settle, in seconds.</summary>
	[Property, Group( "Camera" )] public float ShakeDuration { get; set; } = 0.3f;

	/// <summary>The weapon's own model while it lies in the world, hidden while something holds it.</summary>
	[Property, Feature( "WorldModel" )] public GameObject DroppedGameObject { get; set; }

	/// <summary>True while a player holds this.</summary>
	public bool HasOwner => Owner.IsValid();

	/// <summary>The root GameObject to ignore when tracing from the aim ray.</summary>
	public GameObject AimIgnoreRoot => Holder?.GameObject ?? GameObject;

	internal GameObject AttackInstigator => Attacker;

	// Only a host-local launch can supply captured attribution. A remote owner is credited through the weapon.
	internal GameObject ResolveLaunchAttacker( GameObject attacker ) =>
		Rpc.Caller == Connection.Local && attacker.IsValid() ? attacker : Attacker;

	[Sync( SyncFlags.FromHost )] public bool WasDropped { get; private set; }
	TimeUntil _touchPickupAllowed;

	protected virtual float UnderwaterRefireDelay => 0.2f;

	protected bool BlockSubmergedShot( bool blockBothTriggers, bool playEmptySound = true )
	{
		if ( !HasOwner || !SourceWaterMap.IsUnderwater( Scene, Owner.EyeTransform.Position ) ) return false;
		if ( playEmptySound ) PlayEmptySound();
		SetNextPrimaryFire( UnderwaterRefireDelay );
		if ( blockBothTriggers ) SetNextSecondaryFire( UnderwaterRefireDelay );
		return true;
	}

	protected override bool OnCanPickup( BaseInventoryComponent inventory ) =>
		(inventory.PickupMode != BaseInventoryComponent.PickupBehaviour.Touch || _touchPickupAllowed <= 0)
		&& base.OnCanPickup( inventory );

	/// <summary>Loose alternate-fire rounds carried by the pickup, separate from the player's reserve.</summary>
	[Property, Group( "Ammo" )] public int SecondaryPickupAmmo { get; set; } = -1;

	protected override bool OnAdding( BaseInventoryComponent inventory )
	{
		Setup.ConfigureAmmo( this );
		var duplicate = ContentMount?.GameRules.DuplicateWeapons ?? GameRules.DuplicatePickup.Inventory;
		var secondary = UsesSecondaryClip ? Clip2 : SecondaryPickupAmmo;
		if ( duplicate == GameRules.DuplicatePickup.Inventory && secondary <= 0 ) return base.OnAdding( inventory );

		foreach ( var held in inventory.GetComponentsInChildren<Weapon>( true ) )
		{
			if ( held == this || held.Inventory != inventory || held.GameObject.IsDestroyed || held.GetType() != GetType()
				|| held.GameObject.PrefabInstanceSource != GameObject.PrefabInstanceSource ) continue;

			var primary = UsesClips ? (Clip1 < 0 ? ClipMaxSize : Clip1) : StartingAmmo;
			var given = held.UsesAmmo ? inventory.GiveAmmo( held.PrimaryAmmoType, primary ) : 0;
			var alternateGiven = inventory.GiveAmmo( held.SecondaryAmmoType, secondary );
			if ( given > 0 || alternateGiven > 0 || duplicate == GameRules.DuplicatePickup.AlwaysConsume )
				GameObject.Destroy();
			return false;
		}

		return true;
	}

	protected override void OnAdded( BaseInventoryComponent inventory )
	{
		if ( UsesPrimaryClip && Clip1 > PrimaryClipSize )
		{
			inventory.GiveAmmo( PrimaryAmmoType, Clip1 - PrimaryClipSize );
			Clip1 = PrimaryClipSize;
		}
		if ( UsesAmmo && !UsesClips && PrimaryAmmoType is not null && Setup.Data is { ClipSize: -1, DefaultClip: >= 0 } )
		{
			// A dropped weapon can donate ammo as a duplicate, but equipping it gives no reserve.
			if ( !WasDropped ) inventory.GiveAmmo( PrimaryAmmoType, StartingAmmo );
			StartingAmmo = 0;
		}
		if ( !WasDropped && !UsesSecondaryClip && SecondaryAmmoType is not null && SecondaryPickupAmmo > 0 )
			inventory.GiveAmmo( SecondaryAmmoType, SecondaryPickupAmmo );
		base.OnAdded( inventory );
	}

	protected override void OnEnabled()
	{
		base.OnEnabled();
		ShowStandalone();
	}

	TimeSince _sinceIconAttempt = 10;

	protected override void OnUpdate()
	{
		base.OnUpdate();
		ShowStandalone();
		// The initial inventory snapshot can equip the proxy before its holder has a renderer.
		if ( IsProxy && !WorldModel.IsValid() && IsActive && WorldModelPrefab.IsValid() && HolderRenderer.IsValid() )
			CreateWorldModel();

		// The HUD icon comes from the mounted weapon script, which may not be readable until its game has mounted
		if ( DisplayIcon is null && _sinceIconAttempt > 1 )
		{
			_sinceIconAttempt = 0;
			Setup.Icon( this );
		}
	}

	protected override void OnShootEffects( ShotEffect shot )
	{
		// A mounted sound event can be replaced while this weapon is equipped.
		if ( !shot.NoEvents && AttackSound is { IsValid: false, ResourcePath: { Length: > 0 } path } )
			AttackSound = GameResource.Load<SoundEvent>( path );
		base.OnShootEffects( shot );
	}

	void ShowStandalone()
	{
		var show = !IsHeld;
		if ( DroppedGameObject.IsValid() && DroppedGameObject.Enabled != show ) DroppedGameObject.Enabled = show;
	}

	/// <summary>
	/// Kicks the owner's aim, then punches and shakes their view if they're the local player in first person.
	/// Returns whether the view was kicked.
	/// </summary>
	protected virtual bool KickView( Angles? punchOverride = null )
	{
		if ( !HasOwner ) return false;

		Owner.EyeAngles += new Angles( Random.Shared.Float( RecoilPitch.x, RecoilPitch.y ), Random.Shared.Float( RecoilYaw.x, RecoilYaw.y ), 0 );

		if ( Owner.ThirdPerson || Owner.IsProxy ) return false;

		var punch = punchOverride ?? new Angles( Random.Shared.Float( PunchPitch.x, PunchPitch.y ), Random.Shared.Float( PunchYaw.x, PunchYaw.y ), Random.Shared.Float( PunchRoll.x, PunchRoll.y ) );
		if ( PunchResponse == PunchResponses.Oscillate )
		{
			if ( punch != Angles.Zero ) Scene.Camera?.AddPunch( punch, PunchFrequency, PunchDuration );
		}
		else ViewPunch.Apply( Owner, punch, PunchResponse == PunchResponses.ResetImpulse );

		if ( ShakeAmplitude > 0f )
			Scene.Camera?.AddShake( ShakeAmplitude, ShakeFrequency, ShakeDuration );

		return true;
	}

	// The view the gun is placed at, captured before the camera bone offsets the view, so authored camera
	// animation moves the camera around the gun, not the gun with it.
	CameraView _viewModelView;

	protected override void ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		base.ModifyCamera( camera, ref view );

		_viewModelView = view;

		ViewModel?.GetComponentInChildren<ViewModel>()?.UpdateCameraBone( ref view );
	}

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		var model = ViewModel?.GetComponentInChildren<ViewModel>();
		if ( !model.IsValid() ) return;

		var placement = _viewModelView;
		var owner = Owner;
		if ( owner.IsValid() ) owner.GetOrAddComponent<ViewModelMotion>().Apply( ref placement, owner, model.Mirrored, ViewModelSway, Setup.Motion );
		model.Place( placement );
		model.FollowCameraEffects( camera, view );
		model.ApplyLens( camera, view, ViewModelFovOffset + (owner?.GetComponent<Zoom>()?.ViewModelFovOffset ?? 0) );
		OnViewModelPlaced( model );
	}

	/// <summary>
	/// The viewmodel has its final place for the frame. That happens after updates, so effects following its
	/// attachments move here or they trail the view.
	/// </summary>
	protected virtual void OnViewModelPlaced( ViewModel model ) { }

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	internal void MeleeSwingEffects( Vector3 start, Vector3 end, bool alternate, bool playSound )
	{
		WaterImpact.TrySplash( Scene, start, end );
		if ( alternate && WeaponModel is ViewModel view ) view.OnAlternateAttack( muzzleFlash: false );
		else WeaponModel?.OnAttack();
		if ( playSound ) Sounds.PlayWeaponSound( this, "melee_miss" );
		PostWeaponEvent( WeaponEvents.Attack );
	}

	internal void MeleeHit( SceneTraceResult trace, float damage, float force, string sound, IEnumerable<string> tags = null )
	{
		trace.Direction = AimRay.Forward;
		MeleeImpactEffects( new ShotEffect( trace.HitPosition, true, trace.Normal, trace.GameObject, ImpactSurface( trace ), AimRay.Position ), sound );
		var damageTags = new TagSet();
		damageTags.Add( DamageTags.Melee );
		foreach ( var tag in tags ?? [] ) damageTags.Add( tag );
		ShootBullet( trace, damage, force, damageTags, hitboxTags: false );
	}

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void MeleeImpactEffects( ShotEffect shot, string sound )
	{
		Sounds.PlayWeaponSound( this, sound );
		ImpactPrefab( shot.HitObject, shot.Surface, shot.HitPosition, shot.Normal, GetShotDirection( shot ) );
	}

	protected static Surface ImpactSurface( in SceneTraceResult hit )
	{
		var surface = hit.Collider is PhysicsCollider && hit.Shape is { IsHullShape: true } hull
			? hull.Surface ?? hit.Surface : hit.Surface;
		// Live colliders can retain a mounted surface across a content reload.
		if ( !surface.IsValid() && surface?.ResourcePath is { } path )
			return GameResource.Load<Surface>( path );
		return surface;
	}

	protected void SurfaceImpact( in ShotEffect shot, string mount )
	{
		var direction = GetShotDirection( shot );
		if ( !WeaponEffects.Impact( shot, direction, mount ) ) ImpactEffect( shot, direction );
	}

	GameObject _bulletAttacker;
	string[] _bulletIgnoreTags;

	internal static string OwnedProjectileTag( GameObject owner ) => owner.Id.ToString( "N" );

	/// <summary>Bullets go through hitboxes and skip the player controller's own collider.</summary>
	protected override SceneTrace BulletTrace( Ray ray, float distance, float radius )
	{
		var attacker = Attacker;
		if ( _bulletAttacker != attacker || _bulletIgnoreTags is null )
		{
			_bulletAttacker = attacker;
			_bulletIgnoreTags = ["playercontroller", OwnedProjectileTag( attacker )];
		}
		return Scene.Trace.Ray( ray, distance )
			.IgnoreGameObjectHierarchy( AimIgnoreRoot )
			.WithCollisionRules( "bullet" )
			.WithoutTags( _bulletIgnoreTags )
			.Radius( radius )
			.UseHitboxes();
	}

	TimeSince _timeSinceNoise;

	/// <summary>Gunfire is loud: NPCs hear a player shooting. NPC shooters announce their own bursts.</summary>
	protected void EmitGunfireNoise( ShotEffect shot )
	{
		if ( !Networking.IsHost || shot.NoEvents || _timeSinceNoise < 0.25f ) return;

		var owner = Owner;
		if ( !owner.IsValid() ) return;

		_timeSinceNoise = 0;
		Scene.GetSystem<NpcSystem>()?.EmitStimulus( StimulusKinds.Gunshot, owner.WorldPosition, owner.GameObject, radius: 3000f, lifetime: 1.5f );
	}

	/// <summary>
	/// The host bullet trace already applied its impulse. Client-side ragdolls receive the visual impact locally.
	/// </summary>
	protected void PushRagdoll( GameObject hitObject, Vector3 hitPosition, Vector3 origin, float impactScale, float bodyShare )
	{
		if ( Networking.IsHost || !hitObject.IsValid() || impactScale <= 0 ) return;

		var struck = hitObject.Components.GetInAncestorsOrSelf<Rigidbody>();
		if ( !struck.IsValid() || struck.IsProxy ) return;

		var physics = hitObject.Components.GetInAncestorsOrSelf<ModelPhysics>();
		if ( !physics.IsValid() || physics.Bodies.Count < 2 ) return;

		var impulse = (hitPosition - origin).Normal * (4000f * impactScale);
		struck.ApplyImpulseAt( hitPosition, impulse );
		if ( bodyShare <= 0 ) return;

		foreach ( var body in physics.Bodies )
		{
			var rb = body.Component;
			if ( rb.IsValid() && rb != struck ) rb.ApplyImpulse( impulse * bodyShare );
		}
	}

	/// <summary>Drops the weapon below eye position, facing the same yaw as the player.</summary>
	protected override bool OnDrop()
	{
		var holder = Owner;
		var position = WorldPosition;
		var rotation = WorldRotation;
		var velocity = Vector3.Up * 50f;

		if ( holder.IsValid() )
		{
			var eye = holder.EyeTransform;
			position = eye.Position + Vector3.Down * 12f;
			rotation = Rotation.FromYaw( eye.Rotation.Yaw() );
			velocity = eye.Forward * 400f;
		}

		WasDropped = true;
		var wasNetworked = Network.Active;
		if ( wasNetworked ) Network.DropOwnership();
		GameObject.SetParent( null, true );
		WorldScale = PrefabWorldScale();
		GameObject.Enabled = true;
		WorldPosition = position;
		WorldRotation = rotation;
		StartDrop( velocity );
		if ( wasNetworked && !Network.Active )
			GameObject.NetworkSpawn( true, null );
		return true;
	}

	protected virtual void StartDrop( Vector3 velocity )
	{
		if ( ContentMount?.GameRules.DroppedWeaponPickupDelay is > 0 and var delay ) _touchPickupAllowed = delay;
		if ( GetComponent<Rigidbody>( true ) is { } body )
		{
			body.Velocity = velocity;
			body.AngularVelocity = WorldRotation * new Vector3( 200f.DegreeToRadian() );
		}
	}

	Vector3 PrefabWorldScale()
	{
		if ( !string.IsNullOrEmpty( GameObject.PrefabInstanceSource ) && GameObject.GetPrefab( GameObject.PrefabInstanceSource ) is { } prefab && prefab.IsValid() )
			return prefab.LocalScale;

		return WorldScale;
	}
}
