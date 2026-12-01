using System;

namespace Source1.L4d2;

/// <summary>
/// Left 4 Dead 2's chainsaw (weapon_chainsaw). Drawn, it is pull-started (Chainsaw.Start) and idles (Chainsaw.Idle, exhaust
/// smoke at attach_smoke). Held attack revs it (idle2rev, then rev at Chainsaw.FullThrottle) and it cuts: every
/// chainsaw_hit_interval it strikes everything within chainsaw_attack_distance and chainsaw_attack_cone of the aim for
/// chainsaw_damage, pushed by chainsaw_attack_force; flesh it is cutting sprays blood at attach_blood
/// (blood_chainsaw_constant) and sounds Chainsaw.Gore, and the saw jerks as it bites (gesture_attack_held). Releasing it drops
/// back to idle (rev2idle). Revving draws the infected from chainsaw_attract_distance, and infected strike a survivor running a
/// chainsaw for z_hit_chainsawer_factor of their damage. It burns fuel only while revved, its 30 lasting about 30 seconds; an
/// empty saw dies (Chainsaw.Die), is dropped from the hands (ACT_VM_DROP) and gone, and cannot be refuelled. Attack2 shoves.
/// Holstered, it stops (Chainsaw.Stop). Tuning is the game's chainsaw_* console variable defaults.
/// Approximation: the fuel rate isn't recovered from the game; the community's measure of a full tank (about 30 seconds of
/// sawing, nothing while idling) is used.
/// </summary>
[Title( "L4D2 Chainsaw" )]
[Category( "Source 1" )]
public sealed class TerrorChainsaw : Weapon, Component.IDamageable.IEvents
{
	/// <summary>chainsaw_damage: each strike's damage.</summary>
	public const float Damage = 100;
	/// <summary>chainsaw_hit_interval: seconds between strikes while revved.</summary>
	public const float HitInterval = 0.1f;
	/// <summary>chainsaw_attack_distance: how far from the eyes it cuts.</summary>
	public const float AttackDistance = 50;
	/// <summary>chainsaw_attack_cone: degrees either side of the aim it cuts.</summary>
	public const float AttackCone = 30;
	/// <summary>chainsaw_attack_force: the push of each strike, as Source scales a 75 kg body's impulse.</summary>
	public const float AttackForce = 400;
	/// <summary>chainsaw_attract_distance: how far a revved saw is heard by the infected.</summary>
	public const float AttractDistance = 500;
	/// <summary>chainsaw_startup_fadeout_time: the pull-start sound fades out this fast once the saw revs.</summary>
	public const float StartupFadeOut = 0.1f;
	/// <summary>z_hit_chainsawer_factor: the share of an infected's damage a survivor running a chainsaw takes.</summary>
	public const float HitChainsawerFactor = 0.5f;
	/// <summary>Seconds of revving per unit of fuel: a full tank of 30 lasts about 30 seconds (see the class remarks).</summary>
	public const float SecondsPerFuel = 1;

	const string Mount = "l4d2";

	public enum Engines { Off, Starting, Idling, Revving, Dying }

	/// <summary>The engine, as its owner runs it; every client sounds and shows it from this.</summary>
	[Sync] public Engines Engine { get; set; }
	/// <summary>Whether the revved blade is in flesh, for its blood and the bite of the saw.</summary>
	[Sync] public bool Cutting { get; set; }

	// Owner state.
	TimeSince _sinceStart;
	TimeSince _sinceStrike;
	TimeSince _sinceFlesh = 10;
	TimeSince _sinceWorldHit = 10;
	float _fuelBurn;
	TimeUntil _dropDone;
	bool _revvedUp;

	/// <summary>Attack held by automation (an editor script testing the saw), as attack1 is by the player.</summary>
	internal bool AutomationHold { get; set; }

	// Host state.
	TimeSince _sinceNoise = 10;

	// Every client: what the engine sounds and shows now.
	Engines _heard = Engines.Off;
	SoundHandle _start, _idle, _throttle;
	TimeSince _sinceGore = 10;
	GameObject _smoke, _blood;
	object _effectsOn;

	public TerrorChainsaw()
	{
		AttackDamageTags = [DamageTags.Melee, "chainsaw"];
	}

	protected override void OnEquipped()
	{
		base.OnEquipped();
		_ = WeaponSetup.ConfigureWeapon( this );
		if ( IsProxy ) return;
		_revvedUp = false;
		Cutting = false;
		Engine = HasPrimaryAmmo() ? Engines.Starting : Engines.Off;
		_sinceStart = 0;
	}

	protected override void OnHolstered()
	{
		if ( !IsProxy && Engine != Engines.Dying ) Engine = Engines.Off;
		Cutting = false;
		base.OnHolstered();
	}

	protected override void OnDisabled()
	{
		StopSounds( stopped: false );
		ClearEffects();
		base.OnDisabled();
	}

	// The saw idles through all of it: its idle blends by engine_on and attack, so revving is the idle with the chain running.
	internal override bool ShouldPlayIdle => Engine != Engines.Dying;
	internal override bool ViewModelBlendGrids => true;

	/// <summary>How fast the engine and chain come up to speed and run down, in pose units a second.</summary>
	const float SpinRate = 6;
	float _engineOn, _attack;

	// The saw cuts on its own, while attack is held (OnControl); the base never fires it.
	public override bool CanPrimaryAttack() => false;
	public override void PrimaryAttack() { }
	public override bool CanReload() => false;

	public override bool CanSecondaryAttack() => HasOwner && !IsDeploying && Engine != Engines.Revving && Engine != Engines.Dying
		&& NextSecondaryFire <= 0 && Shove.CanShove( this );

	public override bool HasSecondaryAmmo() => true;

	public override void SecondaryAttack()
	{
		if ( Shove.TryShove( this ) ) SetNextPrimaryFire( Shove.SwingInterval );
	}

	Source1.ViewModel View => ViewModel?.GetComponentInChildren<Source1.ViewModel>();

	protected override void OnControl()
	{
		base.OnControl();
		if ( IsProxy || !HasOwner ) return;

		if ( Engine == Engines.Dying )
		{
			if ( _dropDone ) Discard();
			return;
		}
		if ( Engine == Engines.Starting && _sinceStart > 0.9f ) Engine = Engines.Idling;
		if ( Engine is Engines.Off or Engines.Starting ) return;

		var sawing = (Input.Down( "attack1" ) || AutomationHold) && !IsDeploying && !Shove.IsShoving( this ) && NextPrimaryFire <= 0;
		if ( sawing && Engine == Engines.Idling ) StartRevving();
		else if ( !sawing && Engine == Engines.Revving ) StopRevving();
		if ( Engine != Engines.Revving ) return;

		// The saw is up to speed once idle2rev has played; it cuts from the moment it revs, as the game does. Revved, it idles
		// with the chain running (the idle's attack blend), and jerks with the bite while it cuts.
		var view = View;
		if ( view.IsValid() && view.PlayingFinished )
		{
			_revvedUp = true;
			if ( Cutting ) view.PlayActivity( "ACT_VM_SWINGHIT" );
		}

		if ( _sinceStrike >= HitInterval )
		{
			_sinceStrike = 0;
			var flesh = Strike();
			if ( flesh ) _sinceFlesh = 0;
			var cutting = _sinceFlesh < HitInterval * 2.5f;
			// The saw bites as it starts into flesh.
			if ( cutting && !Cutting && _revvedUp && view.IsValid() ) view.PlayActivity( "ACT_VM_SWINGHIT" );
			Cutting = cutting;
		}

		_fuelBurn += Time.Delta;
		if ( _fuelBurn >= SecondsPerFuel )
		{
			_fuelBurn -= SecondsPerFuel;
			TakePrimaryAmmo( 1 );
			if ( !HasPrimaryAmmo() ) RunDry();
		}
	}

	void StartRevving()
	{
		Engine = Engines.Revving;
		_revvedUp = false;
		_sinceStrike = HitInterval;
		View?.PlayActivity( "ACT_VM_IDLE2REV" );
	}

	void StopRevving()
	{
		Engine = Engines.Idling;
		Cutting = false;
		View?.PlayActivity( "ACT_VM_REV2IDLE" );
	}

	/// <summary>Out of fuel: the engine dies and the empty saw is dropped from the hands, then gone.</summary>
	void RunDry()
	{
		Engine = Engines.Dying;
		Cutting = false;
		var view = View;
		_dropDone = view.IsValid() && view.PlayActivity( "ACT_VM_DROP" ) ? 1.2f : 0.5f;
	}

	void Discard()
	{
		var inventory = Inventory;
		if ( !inventory.IsValid() ) return;
		inventory.Remove( this );
		inventory.SwitchToBest();
	}

	/// <summary>
	/// Owner: one strike of the blade on everything within reach and the cone of the aim, seen from the eyes. Returns whether
	/// it cut flesh. Against the world it throws its impact now and then.
	/// </summary>
	bool Strike()
	{
		var aim = AimRay;
		var owner = Owner?.GameObject;
		var flesh = false;
		var cone = MathF.Cos( AttackCone.DegreeToRadian() );
		var struck = new HashSet<GameObject>();
		// Taken whole before any is cut: a body cut down changes the physics world the search walks.
		foreach ( var found in Scene.FindInPhysics( new Sphere( aim.Position, AttackDistance + 48 ) ).ToArray() )
		{
			if ( !found.IsValid() || found.Components.GetInAncestorsOrSelf<IDamageable>() is not Component damageable || !damageable.IsValid() ) continue;
			var target = damageable.GameObject;
			if ( owner.IsValid() && target.Root == owner.Root || !struck.Add( target ) ) continue;
			// Reach and cone are taken to the nearest point of its collision hull, as Source measures them (CalcNearestPoint).
			if ( Hull( target ) is not { } bounds ) continue;
			var point = bounds.ClosestPoint( aim.Position + aim.Forward * MathF.Min( AttackDistance, (bounds.Center - aim.Position).Length ) );
			var toward = point - aim.Position;
			if ( toward.Length > AttackDistance + 0.5f || toward.Length > 1 && Vector3.Dot( toward.Normal, aim.Forward ) < cone ) continue;

			// The blade cuts where it touches: along the aim when the aim is on the body, so the wound opens on the part under
			// the blade. A body at the edge of the cone is met at its middle, at the height the reach found, not at its hull's edge.
			var hit = Touch( aim, target );
			if ( hit is null )
			{
				var body = bounds.Center.WithZ( Math.Clamp( point.z, bounds.Mins.z + 8, bounds.Maxs.z - 8 ) );
				hit = Touch( new Ray( aim.Position, (body - aim.Position).Normal ), target );
			}
			if ( hit is not { } contact ) continue;
			flesh |= target.Components.GetInAncestorsOrSelf<Sandbox.Npcs.BaseNpc>() is not null
				|| target.Components.GetInAncestorsOrSelf<PlayerController>() is not null || target.Tags.Has( "ragdoll" );
			MeleeHit( contact, Damage, AttackForce * 75, null, ["chainsaw"] );
		}

		if ( !flesh && _sinceWorldHit > 0.25f )
		{
			var wall = BulletTrace( aim, AttackDistance, 2 ).Run();
			if ( wall.Hit && wall.GameObject.IsValid() && wall.GameObject.Components.GetInAncestorsOrSelf<IDamageable>() is null )
			{
				_sinceWorldHit = 0;
				MeleeHit( wall, 0, 0, null );
			}
		}
		return flesh;
	}

	/// <summary>
	/// Where the blade, run along a ray, meets the target within reach, or null. Only the world shields a body from the blade:
	/// the trace steps past anyone else in the way to reach it.
	/// </summary>
	SceneTraceResult? Touch( Ray ray, GameObject target )
	{
		var trace = BulletTrace( ray, AttackDistance + 32, 2 );
		var hit = trace.Run();
		for ( var past = 0; past < 6 && hit.Hit && hit.GameObject?.Root is { } other && other != target.Root && !IsWorld( other ); past++ )
		{
			trace = trace.IgnoreGameObjectHierarchy( other );
			hit = trace.Run();
		}
		return hit.Hit && hit.GameObject?.Root == target.Root ? hit : null;
	}

	/// <summary>Whether something shields a body from the blade: the world does; characters, corpses, ragdolls and gibs don't.</summary>
	static bool IsWorld( GameObject root ) => root.Components.GetInDescendantsOrSelf<IDamageable>() is null
		&& !root.Tags.HasAny( "npc", "player", "ragdoll", "debris", "corpse" ) && root.Components.GetInDescendantsOrSelf<ModelPhysics>() is null;

	/// <summary>The bounds of a target's collision hull: its own colliders, not everything parented to it.</summary>
	static BBox? Hull( GameObject target )
	{
		BBox? hull = null;
		foreach ( var collider in target.Components.GetAll<Collider>( FindMode.EnabledInSelfAndDescendants ) )
		{
			if ( collider.IsTrigger || collider.GameObject.Tags.Has( "trigger" ) ) continue;
			var box = collider.GetWorldBounds();
			hull = hull is { } so ? so.AddBBox( box ) : box;
		}
		return hull;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		// Its fuel is its tank alone: there is no reserve to draw on (the game's ammo_chainsaw_max would otherwise give one).
		if ( Networking.IsHost && HasOwner && Inventory.IsValid() && PrimaryAmmoType is { } fuel && Inventory.GetAmmo( fuel ) > 0 )
			Inventory.SetAmmo( fuel, 0 );
		if ( Networking.IsHost && HasOwner && Engine == Engines.Revving && _sinceNoise > 0.5f )
		{
			_sinceNoise = 0;
			Scene.GetSystem<Sandbox.Npcs.NpcSystem>()?.EmitStimulus( Sandbox.Npcs.StimulusKinds.Gunshot, Owner.WorldPosition, Owner.GameObject,
				radius: AttractDistance, lifetime: 0.6f );
		}
		if ( Application.IsDedicatedServer ) return;
		Sound();
		Show();
		Pose();
	}

	/// <summary>
	/// Every client: the viewmodel's engine and chain, by its idle's pose parameters: engine_on shakes it as it runs, attack
	/// runs the chain round the bar (a_attack_held_layer). They come up and run down over a moment, as the engine does.
	/// </summary>
	void Pose()
	{
		var running = IsActive && HasOwner && Engine is Engines.Starting or Engines.Idling or Engines.Revving;
		var revved = running && Engine == Engines.Revving;
		_engineOn = MathX.Approach( _engineOn, running ? 1 : 0, SpinRate * Time.Delta );
		_attack = MathX.Approach( _attack, revved ? 1 : 0, SpinRate * Time.Delta );
		if ( View is { } view && view.IsValid() )
		{
			view.SetPoseParameter( "engine_on", _engineOn );
			view.SetPoseParameter( "attack", _attack );
		}
	}

	/// <summary>Every client: the engine as it sounds now, following the saw.</summary>
	void Sound()
	{
		var engine = IsActive && HasOwner ? Engine : Engines.Off;
		if ( engine != _heard )
		{
			var was = _heard;
			_heard = engine;
			switch ( engine )
			{
				case Engines.Starting:
					StopSounds( stopped: false );
					_start = Play( "Chainsaw.Start" );
					break;
				case Engines.Idling:
					if ( _throttle.IsValid() ) _throttle.Stop( StartupFadeOut );
					_throttle = null;
					if ( !_idle.IsValid() ) _idle = Play( "Chainsaw.Idle" );
					break;
				case Engines.Revving:
					if ( _start.IsValid() ) _start.Stop( StartupFadeOut );
					if ( _idle.IsValid() ) _idle.Stop( StartupFadeOut );
					_start = _idle = null;
					_throttle = Play( "Chainsaw.FullThrottle" );
					break;
				case Engines.Dying:
					StopSounds( stopped: false );
					Play( "Chainsaw.Die" );
					break;
				case Engines.Off:
					StopSounds( stopped: was is Engines.Idling or Engines.Revving or Engines.Starting );
					break;
			}
		}
		// The loops keep running while the engine does.
		if ( engine == Engines.Idling && (!_idle.IsValid() || !_idle.IsPlaying) && (!_start.IsValid() || !_start.IsPlaying) ) _idle = Play( "Chainsaw.Idle" );
		if ( engine == Engines.Revving && (!_throttle.IsValid() || !_throttle.IsPlaying) ) _throttle = Play( "Chainsaw.FullThrottle" );
		if ( Cutting && engine == Engines.Revving && _sinceGore > 0.35f )
		{
			_sinceGore = 0;
			Play( "Chainsaw.Gore" );
		}
	}

	SoundHandle Play( string name ) => Sounds.Sound( name, Mount ) is { } sound ? GameObject.PlaySound( sound ) : null;

	void StopSounds( bool stopped )
	{
		foreach ( var handle in new[] { _start, _idle, _throttle } )
			if ( handle.IsValid() ) handle.Stop( StartupFadeOut );
		_start = _idle = _throttle = null;
		if ( stopped && !Application.IsDedicatedServer ) Play( "Chainsaw.Stop" );
	}

	/// <summary>
	/// Every client: exhaust smoke while the engine runs and blood while the blade cuts flesh, at the model's attach_smoke and
	/// attach_blood: the viewmodel's own (weapon_chainsaw_smoke_fp, blood_chainsaw_constant_fp) where its lens draws them, or the
	/// world model's (_tp).
	/// </summary>
	void Show()
	{
		var model = IsActive && HasOwner ? WeaponModel : null;
		var running = Engine is Engines.Starting or Engines.Idling or Engines.Revving;
		if ( !model.IsValid() || model != _effectsOn ) ClearEffects();
		if ( !model.IsValid() || model.Renderer is not { } renderer ) return;
		_effectsOn = model;
		var firstPerson = model is Source1.ViewModel;

		if ( running && !_smoke.IsValid() ) _smoke = Effect( firstPerson ? "weapon_chainsaw_smoke_fp" : "weapon_chainsaw_smoke_tp", "attach_smoke", model, renderer );
		else if ( !running && _smoke.IsValid() ) { _smoke.Destroy(); _smoke = null; }

		var bleeding = Cutting && Engine == Engines.Revving;
		if ( bleeding && !_blood.IsValid() ) _blood = Effect( firstPerson ? "blood_chainsaw_constant_fp" : "blood_chainsaw_constant_tp", "attach_blood", model, renderer );
		else if ( !bleeding && _blood.IsValid() ) { _blood.Destroy(); _blood = null; }

		if ( !firstPerson )
		{
			if ( _smoke.IsValid() && renderer.GetAttachment( "attach_smoke" ) is { } smokeAt ) _smoke.WorldTransform = smokeAt;
			if ( _blood.IsValid() && renderer.GetAttachment( "attach_blood" ) is { } bloodAt ) _blood.WorldTransform = bloodAt;
		}
	}

	GameObject Effect( string name, string attachment, object model, SkinnedModelRenderer renderer )
	{
		if ( model is Source1.ViewModel view && renderer.GetAttachmentObject( attachment ) is { } at )
			return MountedEffects.Attach( name, view.EffectAnchor( at ), Mount );
		if ( renderer.GetAttachment( attachment ) is not { } transform ) return null;
		var effect = MountedEffects.Spawn( name, transform, Mount );
		if ( effect.IsValid() ) effect.SetParent( renderer.GameObject, true );
		return effect;
	}

	void ClearEffects()
	{
		if ( _smoke.IsValid() ) _smoke.Destroy();
		if ( _blood.IsValid() ) _blood.Destroy();
		_smoke = _blood = null;
		_effectsOn = null;
	}

	/// <summary>z_hit_chainsawer_factor: the infected strike a survivor running a chainsaw for half their damage.</summary>
	void Component.IDamageable.IEvents.OnDamaging( Component.IDamageable.DamageEvent e )
	{
		if ( !Networking.IsHost || !IsActive || !HasOwner || Engine is not (Engines.Idling or Engines.Revving) ) return;
		if ( e.Victim != Owner?.GameObject || e.Instigator?.GetComponent<CommonInfected>() is null ) return;
		e.AcceptedDamage *= HitChainsawerFactor;
	}

	/// <summary>Draws the aiming dot.</summary>
	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		using var scope = painter.Scope();
		painter.BlendMode = BlendMode.Lighten;
		painter.Fill = Engine == Engines.Revving ? Color.Red : Color.White;
		painter.Stroke = Stroke.None;
		painter.Circle( center, 3f );
	}
}
