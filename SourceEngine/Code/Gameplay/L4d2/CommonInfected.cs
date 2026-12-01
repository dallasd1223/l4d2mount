using System;

namespace Source1.L4d2;

/// <summary>
/// Left 4 Dead 2's common infected on top of <see cref="CreatureNpc"/>: each one spawns as a random body with a random
/// skin tone, clothing colour and grime sheet; idles, wanders, runs and swings with its model's ACT_TERROR_* sequences,
/// varied per infected as the game does; screams while it chases; flinches when shot; takes four times the damage to
/// its head; and dies with the death its killing blow calls for before it falls as a ragdoll.
/// Tuning is the game's own: the z_* console variable defaults in its server.dll.
/// </summary>
[Title( "L4D2 Common Infected" )]
[Category( "Left 4 Dead 2" )]
public sealed class CommonInfected : CreatureBehaviour, INpcPart, Component.INetworkSpawn, IShoveable
{
	/// <summary>z_health</summary>
	public const float Health = 50;
	/// <summary>z_speed: how fast a common infected runs.</summary>
	public const float RunSpeed = 250;
	/// <summary>z_attack_interval</summary>
	public const float AttackInterval = 1;
	/// <summary>z_attack_max_range is measured between the two hulls; this is that plus both hulls' half widths.</summary>
	public const float AttackRange = 20 + 13 + 16;
	/// <summary>z_attack_movement_penalty: the share of its speed an infected keeps while it swings on the run.</summary>
	public const float AttackMovementPenalty = 0.5f;
	/// <summary>A claw's damage on Normal difficulty.</summary>
	public const float ClawDamage = 2;
	/// <summary>z_acquire_near_range: a survivor this close is noticed at once.</summary>
	public const float AcquireNearRange = 200;
	/// <summary>z_acquire_far_range: where a survivor must stay in sight z_acquire_far_time to be noticed.</summary>
	public const float AcquireFarRange = 2500;
	/// <summary>z_acquire_far_time</summary>
	public const float AcquireFarTime = 5;
	/// <summary>
	/// How far an infected sees at all. The game's z_vision_range default isn't recovered; this keeps one across a big room
	/// from spotting a survivor (at this range noticing takes about 1.7 s of the survivor in sight).
	/// </summary>
	public const float SightRange = 1000;
	/// <summary>z_hear_runner_far_range: how far away a running survivor is heard.</summary>
	public const float HearRunnerRange = 750;
	/// <summary>
	/// How far away a shot draws it to where it was fired. The game's own gunfire rule isn't recovered (its z_hear_gunfire_range
	/// is 200, too short to be all of it); this is z_alert_range, how far an infected's alarm carries.
	/// </summary>
	public const float HearGunfireRange = 1000;
	/// <summary>z_alert_range: other infected this close join one that has found someone.</summary>
	public const float AlertRange = 1000;

	/// <summary>Headshots do four times the damage; the game already doubles every NPC headshot.</summary>
	const float HeadMultiplier = 4;
	const float GameHeadBonus = 2;

	/// <summary>Moving faster than this, it dies with a running death.</summary>
	const float CorpseLifetime = 30;

	public enum Postures { Random, Standing, Sitting, Lying }

	/// <summary>Body models to spawn as, one picked at random by the host.</summary>
	[Property] public List<string> ModelChoices { get; set; } = [];

	/// <summary>How it waits until something rouses it: on its feet, sat on the ground or lying down; Random picks per infected.</summary>
	[Property] public Postures SpawnPosture { get; set; } = Postures.Random;

	/// <summary>Whether it has a target: it stands alert rather than milling about.</summary>
	[Sync( SyncFlags.FromHost )] public bool Alerted { get; set; }

	/// <summary>How it is waiting now; Standing once it has got up.</summary>
	[Sync( SyncFlags.FromHost )] public Postures Posture { get; set; } = Postures.Standing;

	/// <summary>Spawned postures by weight: most wait on their feet.</summary>
	const float SittingChance = 0.25f;
	const float LyingChance = 0.2f;
	/// <summary>The longest a standing infected's start at a threat may take, in seconds.</summary>
	const float MaxReaction = 2.5f;

	string _idle, _alert, _walk, _run, _sit, _lie, _riseFromSit, _riseFromLie, _runOnFire, _standOnFire;
	// A standing infected's start when it notices someone, by where they are: ahead, left, right, behind; and a startle.
	string[] _reactAhead = [], _reactLeft = [], _reactRight = [], _reactBehind = [], _startles = [];
	bool _roused;
	string[] _melees = [];
	string[] _getUps = [];
	// Getting about: climbs by the height they reach, jumps down, leaps across, falls and landings.
	(int Height, string[] Clips)[] _climbs = [];
	string[] _jumpDowns = [], _gapJumps = [], _falls = [], _landings = [], _hardLandings = [];
	// Stumbles from a shove by which way it is pushed (ACT_TERROR_SHOVED_*): standing, into a wall behind, or from sitting.
	readonly Dictionary<string, string[]> _shoves = new( StringComparer.OrdinalIgnoreCase );
	string[] _flinches = [];
	// Stumbling on mid-run (ACT_TERROR_RUN_STUMBLE): how a running infected takes a part shot off.
	string[] _runStumbles = [];
	string[] _all = [];
	bool _chosen;
	// Its voice: each infected speaks for itself, as a horde does, rather than taking turns as a squad.
	TimeUntil _nextVocal;
	bool _enraged;
	bool _ignited;
	TimeSince _lastPain = 10;
	SoundHandle _voice;

	/// <summary>Seconds between lines in each state, and how close it must be to snarl at its victim rather than scream.</summary>
	static readonly (float Min, float Max) SleepingVocal = (4, 9), WanderVocal = (3, 8), AlertVocal = (2.5f, 5), ChaseVocal = (1.5f, 3.5f), VictimVocal = (1, 2.5f);
	const float VictimRange = 150;
	/// <summary>How long after losing its target it keeps growling rather than going back to moaning.</summary>
	const float StaysEnraged = 5;
	TimeSince _lastTarget = 100;
	/// <summary>A grunt for every hit, but not for every pellet of one blast.</summary>
	const float MinPainGap = 0.25f;
	TimeSince _lastFlinch = 10;
	string _deathClip;
	Vector3 _fallVelocity;
	// The killing blow, knocking the part it hit as the body falls, and how hard per point of damage.
	DamageInfo? _killingBlow;
	float _impactForce;
	// A shotgun blast arrives as many pellets at once: what one attacker did in the same instant counts as one blow.
	float _volleyAt = -1;
	GameObject _volleyBy;
	float _volleyDamage;

	InfectedVariant Variant => GetComponent<InfectedVariant>();

	void INetworkSpawn.OnNetworkSpawn( Connection owner )
	{
		if ( Networking.IsHost )
			Choose();
	}

	protected override void OnStart()
	{
		if ( Networking.IsHost && !_chosen )
			Choose();
	}

	/// <summary>Host, before the spawn goes out: the body and its colours.</summary>
	void Choose()
	{
		_chosen = true;
		Variant?.Randomize();
		var roll = Game.Random.Float();
		Posture = SpawnPosture switch
		{
			Postures.Random => roll < SittingChance ? Postures.Sitting : roll < SittingChance + LyingChance ? Postures.Lying : Postures.Standing,
			_ => SpawnPosture
		};
		_nextVocal = Game.Random.Float( 1, 6 );
		var mounted = Npc?.Renderer?.GetComponent<MountedModel>( true );
		if ( ModelChoices is { Count: > 0 } && mounted.IsValid() )
			mounted.ChangeModel( Game.Random.FromList( ModelChoices ) );
	}

	protected override void OnConfigure( Model model, ModelSequences sequences )
	{
		_flinches = Of( "ACT_TERROR_FLINCH", delta: true );
		_runStumbles = Of( "ACT_TERROR_RUN_STUMBLE" );

		// The same infected picks the same sequences on every client.
		var random = new Random( GameObject.Id.GetHashCode() );
		string Pick( params string[][] sets ) => sets.FirstOrDefault( x => x.Length > 0 ) is { } set ? set[random.Next( set.Length )] : null;

		_idle = Pick( Of( "ACT_TERROR_IDLE_NEUTRAL" ) );
		_alert = Pick( Of( "ACT_TERROR_IDLE_ALERT" ).Where( x => sequences.Get( x )?.Looping == true ).ToArray(), Of( "ACT_TERROR_IDLE_ALERT" ) ) ?? _idle;
		// Most wander with a walk; some shamble.
		_walk = random.Next( 4 ) == 0 ? Pick( Of( "ACT_TERROR_SHAMBLE" ), Of( "ACT_TERROR_WALK_NEUTRAL" ) ) : Pick( Of( "ACT_TERROR_WALK_NEUTRAL" ), Of( "ACT_TERROR_SHAMBLE" ) );
		_run = Pick( Of( "ACT_TERROR_RUN_INTENSE" ) );
		_runOnFire = Pick( Of( "ACT_TERROR_RUN_ON_FIRE" ) );
		_standOnFire = Pick( Of( "ACT_TERROR_STANDING_ON_FIRE" ) );
		// The swings on the run: upper-body sequences that the creature layers over its legs.
		_melees = Of( "ACT_TERROR_ATTACK" );
		// Waiting on the ground, and getting up when roused.
		_sit = Pick( Of( "ACT_TERROR_SIT_IDLE" ) );
		_lie = Pick( Of( "ACT_TERROR_LIE_IDLE" ) );
		_riseFromSit = Pick( Of( "ACT_TERROR_SIT_TO_STAND_ALERT" ) );
		_riseFromLie = Pick( Of( "ACT_TERROR_LIE_TO_STAND_ALERT" ) );
		// Back on its feet after a fall: any of the alert get-ups from lying, else the slow one.
		_climbs = sequences.All.Select( s => System.Text.RegularExpressions.Regex.Match( s.Activity, @"^ACT_TERROR_CLIMB_(\d+)_FROM_STAND$" ) )
			.Where( m => m.Success ).Select( m => int.Parse( m.Groups[1].Value ) ).Distinct().OrderBy( h => h )
			.Select( h => (h, Of( $"ACT_TERROR_CLIMB_{h}_FROM_STAND" )) ).Where( x => x.Item2.Length > 0 ).ToArray();
		// The jump downs that travel; the one that jumps in place is for the game's own scripted drops.
		_jumpDowns = Of( "ACT_TERROR_JUMP_DOWN_FROM_LEDGE" ).Where( x => sequences.Get( x )?.Movement.Length > 1 ).ToArray() is { Length: > 0 } moving ? moving : Of( "ACT_TERROR_JUMP_DOWN_FROM_LEDGE" );
		_gapJumps = Of( "ACT_TERROR_JUMP_OVER_GAP" );
		_falls = Of( "ACT_TERROR_FALL" );
		_landings = Of( "ACT_TERROR_JUMP_LANDING" );
		_hardLandings = Of( "ACT_TERROR_JUMP_LANDING_HARD" );
		_getUps = Of( "ACT_TERROR_LIE_TO_STAND_ALERT" ) is { Length: > 0 } alert ? alert : Of( "ACT_TERROR_LIE_TO_STAND" );
		// The alert activities also hold long one-off performances; the reactions are the short starts (the violent_alert set).
		string[] OneShots( string activity ) => Of( activity ).Where( x => sequences.Get( x )?.Looping == false && Duration( x, 0 ) is > 0 and <= MaxReaction ).ToArray();
		_reactAhead = OneShots( "ACT_TERROR_IDLE_ALERT" );
		_reactLeft = OneShots( "ACT_TERROR_IDLE_ALERT_LEFT" );
		_reactRight = OneShots( "ACT_TERROR_IDLE_ALERT_RIGHT" );
		_reactBehind = OneShots( "ACT_TERROR_IDLE_ALERT_BEHIND" );
		_startles = OneShots( "ACT_TERROR_STARTLE" );
		// Every clip it loops, the fire ones too: one the animator wasn't given leaves the body in its bind pose, on its side.
		_all = [_idle, _alert, _walk, _run, _sit, _lie, _runOnFire, _standOnFire];
		_shoves.Clear();
		foreach ( var way in ShoveWays )
			foreach ( var variant in new[] { "", "_INTO_WALL", "_FROM_SIT" } )
				if ( Of( $"ACT_TERROR_SHOVED_{way}{variant}" ) is { Length: > 0 } clips )
					_shoves[way + variant] = clips;
	}

	/// <summary>The idle a waiting posture holds, or null when this body has none.</summary>
	string PostureIdle => Posture switch { Postures.Sitting => _sit, Postures.Lying => _lie, _ => null };

	/// <summary>The sequences of an activity that have clips.</summary>
	string[] Of( string activity, bool delta = false )
	{
		var model = ConfiguredModel;
		if ( model is null ) return [];
		var clips = model.AnimationClips();
		return ModelSequences.Of( model ).All
			.Where( s => s.Delta == delta && string.Equals( s.Activity, activity, StringComparison.OrdinalIgnoreCase ) && clips.ContainsKey( s.Name ) )
			.Select( s => s.Name ).Distinct( StringComparer.OrdinalIgnoreCase ).ToArray();
	}

	public override IEnumerable<(string Name, bool Loop)> AnimationChoices =>
		[.. _all.Where( x => x is not null ).Distinct().Select( x => (x, true) ), .. _melees.Select( x => (x, false) ),
			.. new[] { _riseFromSit, _riseFromLie }.Concat( _reactAhead ).Concat( _reactLeft ).Concat( _reactRight ).Concat( _reactBehind ).Concat( _startles )
				.Concat( _shoves.Values.SelectMany( x => x ) ).Where( x => x is not null ).Distinct().Select( x => (x, false) )];

	public override IEnumerable<string> GestureChoices => _flinches;

	public override string TranslateActivity( string activity ) => activity switch
	{
		// Alight, it flails as it stands and runs.
		"ACT_IDLE" => PostureIdle ?? (IsBurning && _standOnFire is not null ? _standOnFire : Alerted ? _alert : _idle),
		"ACT_WALK" => IsBurning && _runOnFire is not null ? _runOnFire : _walk,
		"ACT_RUN" => IsBurning && _runOnFire is not null ? _runOnFire : _run,
		"ACT_MELEE_ATTACK1" => _melees.Length > 0 ? Game.Random.FromArray( _melees ) : null,
		_ => null
	};

	/// <summary>
	/// Host, the first time something rouses it: a sitting or lying infected gets up, alert; a standing one starts and turns
	/// toward whoever it noticed. It does nothing else until that has played.
	/// </summary>
	void Rouse( Vector3? toward, Action then = null )
	{
		if ( _roused )
			return;
		_roused = true;

		string clip;
		if ( Posture != Postures.Standing )
		{
			clip = Posture == Postures.Sitting ? _riseFromSit : _riseFromLie;
		}
		else
		{
			// Where the threat is, in the body's frame: x ahead, y to the left.
			var local = toward is { } point ? WorldRotation.Inverse * (point - WorldPosition).WithZ( 0 ).Normal : Vector3.Forward;
			var reactions = MathF.Abs( local.y ) > MathF.Abs( local.x )
				? local.y > 0 ? _reactLeft : _reactRight
				: local.x >= 0 ? _reactAhead : _reactBehind;
			if ( reactions.Length == 0 ) reactions = _startles;
			clip = reactions.Length > 0 ? Game.Random.FromArray( reactions ) : null;
		}

		Posture = Postures.Standing;
		if ( clip is null )
			then?.Invoke();
		else
			Perform( clip, then: then );
	}

	/// <summary>What a startled infected cries, one at random: a snarl of recognition or an alert growl.</summary>
	static readonly string[] StartleLines = ["Zombie.BecomeAlert", "Zombie.Alert"];

	void Startle() => Speak( Game.Random.FromArray( StartleLines ) );

	/// <summary>How long a roused infected looks about toward a noise before it goes to find what made it.</summary>
	public static readonly RangedFloat SearchDelay = new( 1, 2 );

	// Heard, not seen: what it does until it goes, the start and the look about, it drops the moment it sees someone.
	bool _searching, _spotted;

	/// <summary>Host: facing the noise, it looks about a moment on the spot; its creature then runs to the noise.</summary>
	void LookAbout( Vector3 noise )
	{
		if ( _spotted )
			return;
		_searching = true;
		// Its startle cry over, it growls as it looks.
		if ( !_voice.IsValid() || !_voice.IsPlaying )
			Speak( "Zombie.Alert" );
		Perform( _alert, duration: Game.Random.Float( SearchDelay.Min, SearchDelay.Max ), face: noise, then: () => _searching = false );
	}

	public override bool Think( GameObject target )
	{
		// Looking about for a noise, it goes straight for whoever it turns and sees.
		if ( _searching && target.IsValid() )
		{
			_searching = false;
			_spotted = true;
			EndPerformance();
		}

		// Getting up, or starting at a threat, holds it in place until it has played.
		if ( UpdatePerformance() )
			return true;

		if ( !_roused )
		{
			Alerted = false;
			if ( target.IsValid() )
			{
				// The cry of spotting someone; one roused by being hurt grunts instead.
				Startle();
				Rouse( target.WorldPosition );
				return Performance is not null;
			}

			// A waiting infected on the ground stays down, breathing; a standing one mills about, moaning.
			if ( _nextVocal )
			{
				var down = Posture != Postures.Standing;
				_nextVocal = down ? Game.Random.Float( SleepingVocal.Min, SleepingVocal.Max ) : Game.Random.Float( WanderVocal.Min, WanderVocal.Max );
				Speak( down ? "Zombie.Sleeping" : "Zombie.Wander" );
			}
			return Posture != Postures.Standing && PostureIdle is not null;
		}

		// Up and after someone: the scream that starts the chase, once.
		if ( !_enraged )
		{
			_enraged = true;
			Speak( "Zombie.BecomeEnraged" );
			_nextVocal = Game.Random.Float( ChaseVocal.Min, ChaseVocal.Max );
		}

		// Finding someone brings the rest within earshot running.
		if ( target.IsValid() && !_raisedAlarm )
		{
			_raisedAlarm = true;
			RaiseAlarm( target.WorldPosition );
		}

		Alerted = target.IsValid();
		if ( Alerted )
			_lastTarget = 0;
		if ( _nextVocal )
		{
			// At the victim it snarls; on the run it screams; held up, or just lost sight of it, it growls; long alone, it moans again.
			var distance = target.IsValid() ? target.WorldPosition.Distance( WorldPosition ) : float.MaxValue;
			// The host moves it through its navigation agent; the animation's synced velocity is for proxies.
			var moving = (GetComponent<NavMeshAgent>()?.Velocity.WithZ( 0 ).Length ?? 0) > 50;
			var (line, gap) = !target.IsValid() ? _lastTarget < StaysEnraged ? ("Zombie.Alert", AlertVocal) : ("Zombie.Wander", WanderVocal)
				: distance < VictimRange ? ("Zombie.RageAtVictim", VictimVocal)
				: moving ? ("Zombie.Rage", ChaseVocal)
				: ("Zombie.Alert", AlertVocal);
			_nextVocal = Game.Random.Float( gap.Min, gap.Max );
			Speak( line );
		}
		return false;
	}

	/// <summary>
	/// The climb for a ledge: the lowest of the model's ACT_TERROR_CLIMB_*_FROM_STAND (24 to 168 units, every 12) that reaches
	/// it. A ledge higher than the highest climb can't be climbed.
	/// </summary>
	public override string ClimbClip( float height )
	{
		foreach ( var (reach, clips) in _climbs )
			if ( reach >= height - 6 )
				return Game.Random.FromArray( clips );
		return null;
	}

	/// <summary>It runs up to a ledge at its run, z_speed, before it climbs.</summary>
	public override string ApproachClip => _run;
	public override float ApproachSpeed => RunSpeed;

	public override string JumpDownClip( float drop ) => _jumpDowns.Length > 0 ? Game.Random.FromArray( _jumpDowns ) : null;
	public override string JumpAcrossClip => _gapJumps.Length > 0 ? Game.Random.FromArray( _gapJumps ) : null;
	public override string FallClip => _falls.Length > 0 ? Game.Random.FromArray( _falls ) : null;
	public override string LandingClip( bool hard ) => (hard && _hardLandings.Length > 0 ? _hardLandings : _landings) is { Length: > 0 } clips ? Game.Random.FromArray( clips ) : null;

	public override IEnumerable<string> TraversalClips =>
		[.. _climbs.SelectMany( x => x.Clips ), .. _jumpDowns, .. _gapJumps, .. _falls, .. _landings, .. _hardLandings];

	/// <summary>After a fall it gets up from lying, alert, whichever way it landed: the model has no other get-ups.</summary>
	public override IEnumerable<string> GetUpClips( bool faceUp ) => _getUps;

	/// <summary>Host: fallen, it is roused and on no particular footing; whatever it was playing stops.</summary>
	public override void OnKnockedDown()
	{
		base.OnKnockedDown();
		_roused = true;
		Posture = Postures.Standing;
	}

	/// <summary>The ragdoll wears this infected's skin tone, clothes and grime.</summary>
	public override void OnRagdolled( GameObject ragdoll, SkinnedModelRenderer renderer )
	{
		var colours = ragdoll.AddComponent<InfectedVariant>();
		colours.Renderer = renderer;
		colours.Variant = Variant?.Variant ?? default;
		Wounds?.CarryTo( ragdoll, renderer );
	}

	/// <summary>The ways a shove can push it, in its own frame, as its ACT_TERROR_SHOVED_* activities name them.</summary>
	static readonly string[] ShoveWays = ["BACKWARD", "FORWARD", "LEFTWARD", "RIGHTWARD"];

	/// <summary>A shoved stumble that runs into a wall this close behind it ends against the wall instead.</summary>
	const float ShoveWallDistance = 48;

	string IShoveable.ShoveImpactSound => "Weapon.HitInfected";

	/// <summary>
	/// Host: a survivor's shove. It stumbles the way it was pushed: backward when shoved from the front, forward from behind,
	/// to the side from the side. The stumble ends against a wall it hits, and a sitting infected stumbles up off the ground.
	/// While it stumbles it can't attack, and another shove starts a new stumble. A lying infected is only woken.
	/// </summary>
	void IShoveable.OnShoved( ShoveInfo shove )
	{
		if ( Npc is not { } npc || npc.Health <= 0 )
			return;

		Speak( "Zombie.Shoved" );
		if ( Posture == Postures.Lying )
		{
			Rouse( shove.Origin );
			return;
		}

		Stagger( shove.Direction );
	}

	/// <summary>
	/// Host: it stumbles the way <paramref name="direction"/> pushes it, as from a shove (ACT_TERROR_SHOVED_*): ending against a
	/// wall it hits, or up off the ground from sitting. Returns whether it had a stumble to play.
	/// </summary>
	bool Stagger( Vector3 direction )
	{
		// The push in the body's frame: x ahead, y to the left.
		var local = WorldRotation.Inverse * direction;
		var way = MathF.Abs( local.y ) > MathF.Abs( local.x ) ? local.y > 0 ? "LEFTWARD" : "RIGHTWARD" : local.x > 0 ? "FORWARD" : "BACKWARD";
		var start = WorldPosition + Vector3.Up * 36;
		var wall = Scene.Trace.Ray( start, start + direction * ShoveWallDistance ).IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "trigger", "player", "npc", "ragdoll", "debris" ).Run().Hit;
		var variants = Posture == Postures.Sitting
			? new[] { way + "_FROM_SIT", "BACKWARD_FROM_SIT", way }
			: wall ? new[] { way + "_INTO_WALL", way } : new[] { way };
		var clips = variants.Select( x => _shoves.GetValueOrDefault( x ) ).FirstOrDefault( x => x is { Length: > 0 } )
			?? _shoves.GetValueOrDefault( "BACKWARD" );

		// A shove rouses it without the start it gives when it notices someone.
		_roused = true;
		Posture = Postures.Standing;
		if ( clips is not { Length: > 0 } )
			return false;
		Perform( Game.Random.FromArray( clips ) );
		return true;
	}

	/// <summary>Faster than this, a part shot off trips it mid-run rather than knocking it back.</summary>
	const float StumbleRunSpeed = 120;

	/// <summary>
	/// Host: a part of it was shot or cut off and it lives (an arm; a leg or head kills). It reels: a running infected stumbles
	/// on (ACT_TERROR_RUN_STUMBLE), anything else is knocked back along the blow as by a shove, and it cries out whatever its
	/// last cry. Approximation: Left 4 Dead 2 has no animation made for this; these are its own stumbles.
	/// </summary>
	void ReelFrom( in DamageInfo info )
	{
		_lastPain = 0;
		Speak( "Zombie.Shot" );
		if ( Posture != Postures.Standing ) return;
		var direction = (info.Position - info.Origin).WithZ( 0 ).Normal;
		var speed = Npc?.Animation?.MoveVelocity.WithZ( 0 ).Length ?? 0;
		if ( speed > StumbleRunSpeed && _runStumbles.Length > 0 )
			Perform( Game.Random.FromArray( _runStumbles ) );
		else if ( direction.Length > 0 )
			Stagger( direction );
	}

	/// <summary>The infected's own faction, at odds with every other (<see cref="CreatureNpc.OwnFaction"/>).</summary>
	public const string Faction = "infected";

	bool _raisedAlarm;

	/// <summary>
	/// Host: a noise drew it, such as a shot: one waiting wakes and starts toward it, getting up if it was down, and cries out.
	/// Its creature then runs to the noise until it sees someone.
	/// </summary>
	public override void OnHeard( Vector3 point, GameObject source )
	{
		if ( _roused )
			return;
		Startle();
		// Startled on its feet, it may turn and see someone; one getting up from the floor finishes rising first.
		var standing = Posture == Postures.Standing;
		Rouse( point, () => LookAbout( point ) );
		_searching = standing && Performance is not null;
	}

	/// <summary>
	/// Host: who it goes for, the greatest disturbance first. A beeping pipe bomb in reach draws it over everything, the survivors
	/// and the biled included. Then bile within z_notice_it_range: whichever is nearer of anyone biled (its own kind or a survivor),
	/// whom it attacks, and a bile splash, where it goes. Only then whoever it sees.
	/// </summary>
	public override GameObject ChooseTarget( GameObject seen )
	{
		if ( Npc is not { } npc )
			return seen;
		if ( InfectedLure.Nearest( Scene, WorldPosition, InfectedLure.Kinds.PipeBomb ) is { } bomb )
			return GoTo( npc, bomb.WorldPosition );

		var it = Biled.Nearest( Scene, WorldPosition, Biled.NoticeRange, GameObject );
		var splash = InfectedLure.Nearest( Scene, WorldPosition, InfectedLure.Kinds.Bile );
		// At the splash already, it turns on whoever is biled there.
		if ( splash.IsValid() && splash.WorldPosition.Distance( WorldPosition ) <= VomitJar.SplashRadius )
			splash = null;
		if ( splash.IsValid() && (!it.IsValid() || splash.WorldPosition.DistanceSquared( WorldPosition ) < it.WorldPosition.DistanceSquared( WorldPosition )) )
			return GoTo( npc, splash.WorldPosition );
		if ( it.IsValid() )
		{
			RouseFor( it.WorldPosition );
			return it;
		}
		// The infected never turn on their own kind otherwise, even one that clawed it by mistake.
		if ( seen.IsValid() && seen.GetComponent<CommonInfected>() is not null )
			return null;
		return seen;
	}

	/// <summary>Drawn to a point rather than at anyone: it heads there, ignoring the survivors.</summary>
	GameObject GoTo( CreatureNpc npc, Vector3 point )
	{
		RouseFor( point );
		npc.GoTo( point );
		return null;
	}

	/// <summary>Drawn by something it didn't see: one still unaware starts, cries out and gets up, then goes at once.</summary>
	void RouseFor( Vector3 point )
	{
		if ( _roused ) return;
		Speak( Game.Random.FromArray( StartleLines ) );
		Rouse( point );
	}

	/// <summary>Host, z_alert_range: the other infected within reach that are still unaware go to where it found someone.</summary>
	void RaiseAlarm( Vector3 point )
	{
		foreach ( var other in Scene.GetAllComponents<CommonInfected>() )
		{
			if ( other == this || other._roused || !other.Npc.IsValid() || other.WorldPosition.Distance( WorldPosition ) > AlertRange )
				continue;
			other.Npc.Investigate( point, GameObject );
		}
	}

	/// <summary>Claws: a punch on a person, a scrape on anything else, a swish through the air.</summary>
	public override void OnStrike( GameObject target, bool hit ) =>
		Play( !hit ? "Zombie.AttackMiss" : Npcs.IsPlayer( target ) || target?.GetComponentInParent<Sandbox.Npcs.BaseNpc>() is not null ? "Zombie.Punch" : "Zombie.ClawScrape",
			WorldPosition + Vector3.Up * 48 );

	/// <summary>
	/// Host: a voice line, in this body's gender. Like Source's CHAN_VOICE, a new line cuts off the one before, and the voice
	/// follows the head.
	/// </summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Speak( string name )
	{
		if ( _voice.IsValid() )
			_voice.Stop();
		_voice = Sounds.Sound( name, MountContent.Of( Npc?.Renderer?.Model ), IsFemale ) is { } sound ? Sound.Play( sound, Head ) : null;
	}

	/// <summary>Host: cuts off whatever it was saying.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Silence()
	{
		if ( _voice.IsValid() )
			_voice.Stop();
		_voice = null;
	}

	/// <summary>Host: a sound that does not take the voice, such as a claw or a bullet strike, where it happened.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Play( string name, Vector3 position )
	{
		if ( Sounds.Sound( name, MountContent.Of( Npc?.Renderer?.Model ), IsFemale ) is { } sound )
			Sound.Play( sound, position );
	}

	bool IsFemale
	{
		get
		{
			var model = Npc?.Renderer?.Model;
			return (Sandbox.Mounting.Directory.Get( MountContent.Of( model ) ) as SourceGameMount)?.IsFemaleActor( model?.ResourcePath ) == true;
		}
	}

	Vector3 Head => WorldPosition + Vector3.Up * 64;

	protected override void OnUpdate()
	{
		if ( _voice.IsValid() )
			_voice.Position = Head;
	}

	/// <summary>Whether it is alight (<see cref="L4d2.Burning"/>).</summary>
	bool IsBurning => GameObject.Components.GetInDescendants<Burning>( true ) is not null;

	void INpcPart.OnNpcDamaging( Component.IDamageable.DamageEvent damage )
	{
		var info = damage.DamageInfo;
		if ( _volleyAt != Time.Now || _volleyBy != info.Attacker )
		{
			_volleyAt = Time.Now;
			_volleyBy = info.Attacker;
			_volleyDamage = 0;
		}
		_volleyDamage += info.Damage;
		// Its own kind's claws only hurt it while it is biled, for z_attack_infected_it_damage; never otherwise.
		if ( info.Attacker?.GetComponent<CommonInfected>() is not null && info.Attacker != GameObject )
		{
			damage.AcceptedDamage = Biled.IsBiled( GameObject ) ? Biled.InfectedClawDamage : 0;
			return;
		}
		if ( info.Tags.Contains( DamageTags.Headshot ) )
			damage.AcceptedDamage *= HeadMultiplier / GameHeadBonus;
		// A blast, or a blow from a survivor's melee weapon, fells a common infected whatever its damage; another NPC's claws or
		// blows only do their damage.
		var survivorMelee = info.Tags.Contains( DamageTags.Melee ) && info.Attacker?.GetComponent<Sandbox.Npcs.BaseNpc>() is null;
		if ( (info.Tags.Contains( DamageTags.Explosion ) || survivorMelee) && info.Damage > 0 && Npc is { } npc )
			damage.AcceptedDamage = MathF.Max( damage.AcceptedDamage, npc.Health );
		// Fire catches on it.
		if ( info.Tags.Contains( "burn" ) && Networking.IsHost )
			Burning.Ignite( GameObject, MountContent.Of( Npc?.Renderer?.Model ), info.Attacker );
	}

	void INpcPart.OnNpcHurt( Component.IDamageable.DamageEvent damage )
	{
		var tags = damage.DamageInfo.Tags;
		// Every bullet that lands smacks into the body, the killing one too.
		if ( tags.Contains( DamageTags.Bullet ) )
			Play( "Zombie.BulletImpact", damage.DamageInfo.Position );
		// A shot or a blade bloodies it where it lands.
		if ( tags.Contains( DamageTags.Bullet ) || tags.Contains( DamageTags.Melee ) )
			Wounds?.Splatter( damage.DamageInfo );
		if ( Npc.Health <= 0 )
			return;
		// A blow it lives through can still open a wound, a non-fatal one; one that takes a part off makes it reel.
		var wound = Wounds?.Inflict( damage.DamageInfo, killing: false, Volley( damage.DamageInfo ) );
		var flinch = _flinches.Length > 0 && (_lastFlinch >= 0.5f || wound is not null);
		if ( flinch )
		{
			_lastFlinch = 0;
			PlayGesture( Game.Random.FromArray( _flinches ) );
		}
		if ( wound is { Gibs.Length: > 0 } )
		{
			// Reeling rouses it in place of the start it gives when it notices someone; one down gets up instead.
			if ( Posture == Postures.Standing ) _roused = true;
			ReelFrom( damage.DamageInfo );
			Rouse( damage.DamageInfo.Origin );
			return;
		}

		// Catching fire draws a scream, once; any other hit a grunt.
		if ( !_ignited && (tags.Contains( "burn" ) || tags.Contains( "fire" )) )
		{
			_ignited = true;
			Speak( "Zombie.IgniteScream" );
		}
		else if ( _lastPain > MinPainGap )
		{
			_lastPain = 0;
			Speak( "Zombie.Shot" );
		}

		// Being hurt rouses a waiting infected, toward whoever hurt it.
		Rouse( damage.DamageInfo.Origin );
	}

	/// <summary>The death the killing blow calls for, by what it was, how hard and from where: see <see cref="InfectedDeath"/>.</summary>
	void INpcPart.OnNpcDeath( Component.IDamageable.DeathEvent death )
	{
		var info = death.DamageInfo;
		var tags = info.Tags;
		var away = (WorldPosition - info.Origin).WithZ( 0 );
		away = away.LengthSquared > 0.01f ? away.Normal : -WorldRotation.Forward;
		var context = new InfectedDeathContext( tags, info.Damage, _volleyAt == Time.Now && _volleyBy == info.Attacker ? _volleyDamage : info.Damage,
			WorldRotation.Inverse * -away, away, Npc.Animation.MoveVelocity.WithZ( 0 ).Length,
			Posture == Postures.Standing && (Performance is null || OnItsFeet( Performance )), IsBurning, RoomToFall );
		var choice = InfectedDeath.Choose( context );
		// The killing blow's wound: one that takes a part off or opens the body (DeathThroes none) drops it limp, and one that takes
		// the head always does: no death sequence plays without one.
		var wound = Wounds?.Inflict( info, killing: true, Volley( info ) );
		if ( wound is { Fatal: true } fatal && (fatal.Gibs.Length > 0 || fatal.TakesHead || fatal.Is( "explosion" ) || fatal.Is( "chainsaw" )) && choice.Animated )
			choice = InfectedDeathChoice.Ragdoll( (away + Vector3.Up * 0.25f) * (200 + info.Damage * 3), 200 );
		// Without a head it makes no sound of its own, only the wound's; a shot through the head leaves it gurgling; anything else,
		// a death scream.
		if ( wound is { TakesHead: true } ) Silence();
		else Speak( tags.Contains( DamageTags.Headshot ) ? "Zombie.HeadlessCough" : "Zombie.Die" );
		_fallVelocity = choice.Fling;
		_impactForce = choice.ImpactForce;
		_killingBlow = info;
		_deathClip = choice.Sequence is { } named && Clip( named ) ? named : PickDeath( choice.Activities, tags.Contains( DamageTags.Headshot ) );
	}

	/// <summary>All this blow's shot has done to it so far: a shotgun's pellets together, else the blow alone.</summary>
	float Volley( in DamageInfo info ) => _volleyAt == Time.Now && _volleyBy == info.Attacker ? _volleyDamage : info.Damage;

	/// <summary>The body's wounds (<see cref="InfectedWounds"/>).</summary>
	InfectedWounds Wounds => GameObject.Components.Get<InfectedWounds>();

	/// <summary>A performance it does standing, a start or a look about, which a death can cut into; not a get-up, a stumble or a climb.</summary>
	bool OnItsFeet( string performance ) => performance == _alert || _reactAhead.Concat( _reactLeft ).Concat( _reactRight ).Concat( _reactBehind ).Concat( _startles ).Contains( performance );

	/// <summary>Room for a death sequence to fall toward <paramref name="direction"/>: no wall at waist height, and floor where it lands.</summary>
	bool RoomToFall( Vector3 direction )
	{
		var waist = WorldPosition + Vector3.Up * 36;
		var ahead = waist + direction.WithZ( 0 ).Normal * InfectedDeath.FallRoom;
		var trace = Scene.Trace.Ray( waist, ahead ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "player", "npc", "ragdoll", "projectile", "debris" );
		if ( trace.Run().Hit ) return false;
		var floor = trace.FromTo( ahead, ahead + Vector3.Down * 60 ).Run();
		return floor.Hit && floor.Normal.z > 0.7f;
	}

	bool Clip( string name ) => Npc?.Renderer?.Model?.AnimationClips().ContainsKey( name ) == true;

	/// <summary>A sequence of the first of the activities the model has; the headshot deaths only for a shot through the head.</summary>
	string PickDeath( string[] activities, bool headshot )
	{
		foreach ( var activity in activities.Length > 0 ? activities.Append( "ACT_TERROR_DIE_FROM_STAND" ) : [] )
		{
			var choices = Of( activity ).Where( x => headshot || !InfectedDeath.HeadshotSequences.Contains( x, StringComparer.OrdinalIgnoreCase ) ).ToArray();
			if ( choices.Length > 0 ) return Game.Random.FromArray( choices );
		}
		return null;
	}

	/// <summary>The corpse plays the chosen death, keeping this body's colours, then falls as a ragdoll.</summary>
	public override GameObject CreateCorpse()
	{
		var source = Npc?.Renderer;
		if ( !source.IsValid() || source.Model is null )
			return null;

		var corpse = new GameObject( false, "Infected corpse" );
		corpse.Tags.Add( "ragdoll", "removable" );
		corpse.WorldTransform = source.WorldTransform;
		var renderer = corpse.AddComponent<SkinnedModelRenderer>();
		renderer.CopyFrom( source );
		renderer.UseAnimGraph = false;

		var colours = corpse.AddComponent<InfectedVariant>();
		colours.Renderer = renderer;
		colours.Variant = Variant?.Variant ?? default;
		Wounds?.CarryTo( corpse, renderer );

		var dying = corpse.AddComponent<DeathAnimation>();
		dying.Renderer = renderer;
		dying.Clip = _deathClip;
		dying.FallVelocity = _fallVelocity;
		dying.MountName = MountContent.Of( source.Model );
		dying.BloodEffect = "blood_impact_infected_01";
		dying.Lifetime = CorpseLifetime;

		corpse.Enabled = true;
		corpse.NetworkSpawn( true, null );
		// Without a death to play (killed on the ground, getting up or stumbling), it falls straight from the pose it died in.
		if ( string.IsNullOrEmpty( _deathClip ) )
		{
			if ( _killingBlow is { } blow && _impactForce > 0 ) dying.FallFrom( source, blow, _impactForce );
			else dying.FallFrom( source );
		}
		return corpse;
	}
}
