using System;
using Sandbox.Npcs.Layers;
using Sandbox.Npcs.Schedules;
using Sandbox.Npcs;

namespace Source1;

/// <summary>A distinct creature behaviour, such as a leap or a charge, that <see cref="CreatureNpc"/> consults every frame.</summary>
[Alias( "Source1.SourceCreatureBehaviour", "SourceCreatureBehaviour" )]
public abstract class CreatureBehaviour : Component, IKnockdownHandler, ILedgeHandler
{
	CreatureNpc _npc;
	protected CreatureNpc Npc => _npc.IsValid() ? _npc : _npc = GetComponent<CreatureNpc>();

	/// <summary>The model the clips were resolved for.</summary>
	protected Model ConfiguredModel { get; private set; }

	/// <summary>Resolves the behaviour's clips, once per model.</summary>
	public void Configure( Model model )
	{
		if ( ConfiguredModel == model )
			return;

		ConfiguredModel = model;
		OnConfigure( model, ModelSequences.Of( model ) );
	}

	protected abstract void OnConfigure( Model model, ModelSequences sequences );

	/// <summary>Clips the behaviour may play; the creature's graph is built with them.</summary>
	public abstract IEnumerable<(string Name, bool Loop)> AnimationChoices { get; }

	/// <summary>The clip the behaviour shows now, or null to leave the creature's own animation; by default its <see cref="Performance"/>.</summary>
	public virtual string Animation => Performance;

	/// <summary>Host think; true while the behaviour owns the creature.</summary>
	public virtual bool Think( GameObject target ) => false;

	/// <summary>The clip to play for one of the creature's activities instead of its own; null keeps the creature's.</summary>
	public virtual string TranslateActivity( string activity ) => null;

	/// <summary>False holds the creature to its walk while it chases.</summary>
	public virtual bool AllowsRun => true;

	/// <summary>Clips the behaviour may layer over the creature: additive or bone-masked.</summary>
	public virtual IEnumerable<string> GestureChoices => [];

	/// <summary>The last gesture played; replayed on clients when <see cref="GestureSerial"/> changes.</summary>
	[Sync( SyncFlags.FromHost )] public string Gesture { get; private set; }
	[Sync( SyncFlags.FromHost )] public int GestureSerial { get; private set; }

	/// <summary>Host: layer one of <see cref="GestureChoices"/> over the creature.</summary>
	protected void PlayGesture( string clip )
	{
		if ( clip is null )
			return;

		Gesture = clip;
		GestureSerial++;
	}

	/// <summary>The clip for a gesture activity: additive, else bone-masked.</summary>
	protected static string FindGesture( Model model, ModelSequences sequences, string activity ) =>
		sequences.FindGesture( activity ) ?? sequences.All.FirstOrDefault( s => !s.Delta && s.BoneMask is not null
			&& string.Equals( s.Activity, activity, StringComparison.OrdinalIgnoreCase ) && model.AnimationClips().ContainsKey( s.Name ) )?.Name;

	/// <summary>Host: one of the creature's strikes landed on its target, or missed it.</summary>
	public virtual void OnStrike( GameObject target, bool hit ) { }

	/// <summary>Host: the creature heard something at <paramref name="point"/> and is going to look, such as a gunshot.</summary>
	public virtual void OnHeard( Vector3 point, GameObject source ) { }

	/// <summary>
	/// Host, each think: the creature's target, given whoever its senses chose (or null). A behaviour may put another in its
	/// place, such as someone splashed with bile, or none at all and send the creature somewhere instead (<see cref="CreatureNpc.GoTo"/>).
	/// </summary>
	public virtual GameObject ChooseTarget( GameObject seen ) => seen;

	/// <summary>Host, as the creature dies: what to leave behind instead of its plain ragdoll, or null for the ragdoll.</summary>
	public virtual GameObject CreateCorpse() => null;

	protected float Duration( string clip, float fallback ) => ConfiguredModel?.AnimationClips().TryGetValue( clip ?? "", out var animation ) == true ? animation.Duration : fallback;

	/// <summary>
	/// The one-shot sequence that has taken over the body, or null: getting up, starting at a threat, stumbling from a shove,
	/// a climb, a jump down, a landing. It holds off everything else until it has played, and it shows over the creature's
	/// own animation.
	/// </summary>
	[Sync( SyncFlags.FromHost )] public string Performance { get; private set; }

	/// <summary>How a performance moves the body.</summary>
	protected enum PerformMotion
	{
		/// <summary>Along the sequence's own ground motion, on the floor.</summary>
		Root,
		/// <summary>Along the sequence's motion bent to end at a given point, through the air if need be: a climb onto a ledge.</summary>
		Warp,
		/// <summary>Not at all: something else moves the body, such as a fall.</summary>
		None
	}

	/// <summary>Degrees a second a performance that faces a point turns the body.</summary>
	const float TurnRate = 180;

	TimeUntil _performed;
	Transform _performStart;
	float _performTime;
	float _performLength;
	PerformMotion _motion;
	Vector3 _warpEnd;
	(float Cycle, Vector3 Root)? _via;
	Vector3? _faceToward;
	Action _onPerformed;
	// Navigation is set aside while a sequence moves the body.
	Sandbox.Npcs.Layers.MovementLayer _walker;
	SequenceMover _mover;

	/// <summary>
	/// Host: a one-shot sequence takes over the body, from where it stands, for its length or <paramref name="duration"/>.
	/// A <see cref="PerformMotion.Warp"/> faces the body toward <paramref name="to"/> and ends it there. <paramref name="then"/>
	/// runs when the performance ends, whether it played out or was cut short. A warp may also pass <paramref name="via"/>: where
	/// the body must be at one moment of the sequence, in its starting frame (x ahead), such as a climb whose hands must be on
	/// the lip as they plant; the path bends through it and on to <paramref name="to"/>. A sequence played on the spot may
	/// <paramref name="face"/> a point, the body turning toward it as it plays: an infected looking toward a noise.
	/// </summary>
	protected void Perform( string clip, PerformMotion motion = PerformMotion.Root, Vector3 to = default, float? duration = null, Action then = null,
		(float Cycle, Vector3 Root)? via = null, Vector3? face = null )
	{
		if ( clip is null || Npc is not { } npc )
			return;
		// A performance cut short by another still finishes what it started.
		var previous = _onPerformed;
		_onPerformed = null;
		previous?.Invoke();

		Performance = clip;
		_performLength = duration ?? Duration( clip, 1 );
		_performed = _performLength;
		_motion = motion;
		_warpEnd = to;
		_via = via;
		_faceToward = motion == PerformMotion.Warp ? null : face;
		_onPerformed = then;
		var facing = motion == PerformMotion.Warp && (to - WorldPosition).WithZ( 0 ) is { LengthSquared: > 1 } across
			? Rotation.LookAt( across ) : WorldRotation;
		_performStart = new Transform( WorldPosition, facing );
		WorldRotation = facing;
		_performTime = 0;
		if ( npc.Movement != _mover )
		{
			npc.Movement?.Stop();
			_walker = npc.Movement;
		}
		_mover ??= AddComponent<SequenceMover>( false );
		_mover.Flags |= ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
		npc.SetMovement( _mover );
	}

	/// <summary>Host, from <see cref="Think"/>: carries a performance on. True while it holds the creature.</summary>
	protected bool UpdatePerformance()
	{
		if ( Performance is null )
			return false;
		if ( !_performed )
		{
			FollowPerformance();
			return true;
		}
		EndPerformance();
		// What came after (a fall after a leap) may have started another.
		return Performance is not null;
	}

	/// <summary>Host: the body travels and turns as the performed sequence does, from where it started.</summary>
	void FollowPerformance()
	{
		_performTime += Time.Delta;
		if ( _motion == PerformMotion.None )
			return;
		var length = Duration( Performance, 0 );
		if ( ConfiguredModel is null || length <= 0 || ModelSequences.Of( ConfiguredModel ).Get( Performance ) is not { } sequence )
			return;

		var (travelled, yaw) = SequenceMotion.Travelled( sequence, _performTime / length );
		if ( _motion == PerformMotion.Warp )
		{
			// The sequence's own path, corrected along the way so it finishes on the target: a 60-unit climb onto a 54-unit
			// ledge rises 54. The correction is spread over what plays of it, all of it or the part before a cut.
			var cycle = _performTime / length;
			var last = Math.Clamp( _performLength / length, 0.001f, 1 );
			var authored = SequenceMotion.Travelled( sequence, last ).Position;
			var wanted = _performStart.Rotation.Inverse * (_warpEnd - _performStart.Position);
			Vector3 correction;
			if ( _via is { } via && via.Cycle > 0 && via.Cycle < last )
			{
				// Onto the contact by its moment, then from there on to the end.
				var atVia = via.Root - SequenceMotion.Travelled( sequence, via.Cycle ).Position;
				correction = cycle <= via.Cycle ? atVia * (cycle / via.Cycle)
					: Vector3.Lerp( atVia, wanted - authored, Math.Clamp( (cycle - via.Cycle) / (last - via.Cycle), 0, 1 ) );
			}
			else correction = (wanted - authored) * Math.Clamp( cycle / last, 0, 1 );
			WorldPosition = _performStart.Position + _performStart.Rotation * (travelled + correction);
			WorldRotation = _performStart.Rotation * Rotation.FromYaw( yaw );
			return;
		}
		// Turning toward what it faces, about where it stands, at a steady pace.
		if ( _faceToward is { } face && (face - WorldPosition).WithZ( 0 ) is { LengthSquared: > 1 } toward )
		{
			var wanted = Rotation.LookAt( toward ) * Rotation.FromYaw( -yaw );
			var turned = Rotation.Lerp( _performStart.Rotation, wanted, Math.Clamp( TurnRate * Time.Delta / Math.Max( _performStart.Rotation.Distance( wanted ), 0.01f ), 0, 1 ) );
			var pivot = _performStart.Position + _performStart.Rotation * travelled;
			_performStart = new Transform( pivot - turned * travelled, turned );
		}
		// Carried off a ledge, the body stays where the floor ran out: see Knockdown, which takes it from there.
		WorldPosition = SequenceMotion.Step( GameObject, WorldPosition, _performStart.Position + _performStart.Rotation * travelled, out _ );
		WorldRotation = _performStart.Rotation * Rotation.FromYaw( yaw );
	}

	/// <summary>Host: the performance is over, or cut short; the creature is back on its own legs.</summary>
	protected void EndPerformance()
	{
		if ( Performance is null )
			return;
		if ( _motion == PerformMotion.Warp )
		{
			WorldPosition = _warpEnd;
			GetComponent<NavMeshAgent>()?.SetAgentPosition( _warpEnd );
		}
		Performance = null;
		_motion = PerformMotion.Root;
		if ( _walker.IsValid() && Npc is { } npc )
			npc.SetMovement( _walker );
		_walker = null;
		var then = _onPerformed;
		_onPerformed = null;
		then?.Invoke();
	}

	/// <summary>
	/// Whether the body may fall when the floor goes from under it. A climb or a jump through the air says no while it plays;
	/// a behaviour that leaves the ground on purpose otherwise (a leap) says no while it does.
	/// </summary>
	public virtual bool AllowsFall => Performance is null || _motion != PerformMotion.Warp;

	/// <summary>The sequences to get up with after a fall, lying face up or face down; none leaves the creature where it lands.</summary>
	public virtual IEnumerable<string> GetUpClips( bool faceUp ) => [];

	/// <summary>Host: the body has fallen and gone limp. Whatever it was doing stops.</summary>
	public virtual void OnKnockedDown() => EndPerformance();

	/// <summary>Host: the ragdoll a fall made, to dress as the creature (its skin, its colours).</summary>
	public virtual void OnRagdolled( GameObject ragdoll, SkinnedModelRenderer renderer ) { }

	/// <summary>Host: up again, from where the ragdoll lies; plays the get-up.</summary>
	public virtual void OnGettingUp( string clip ) => Perform( clip );

	/// <summary>Host: falling, on its feet; plays the fall while the drop carries the body.</summary>
	public virtual void OnDropping()
	{
		EndPerformance();
		Perform( FallClip, PerformMotion.None, duration: 30 );
	}

	/// <summary>Host: down on its feet again after a drop; a hard landing from higher up.</summary>
	public virtual void OnLanded( bool hard )
	{
		EndPerformance();
		Perform( LandingClip( hard ) );
	}

	bool IKnockdownHandler.AllowsFall => AllowsFall;
	IEnumerable<string> IKnockdownHandler.GetUpClips( bool faceUp ) => GetUpClips( faceUp );
	void IKnockdownHandler.OnKnockedDown() => OnKnockedDown();
	void IKnockdownHandler.OnRagdolled( GameObject ragdoll, SkinnedModelRenderer renderer ) => OnRagdolled( ragdoll, renderer );
	void IKnockdownHandler.OnGettingUp( string clip ) => OnGettingUp( clip );
	void IKnockdownHandler.OnDropping() => OnDropping();
	void IKnockdownHandler.OnLanded( bool hard ) => OnLanded( hard );

	/// <summary>The sequence to climb a ledge this high with, or null when it can't.</summary>
	public virtual string ClimbClip( float height ) => null;

	/// <summary>The sequence to jump down a drop this deep with, or null when it doesn't jump down.</summary>
	public virtual string JumpDownClip( float drop ) => null;

	/// <summary>The sequence to jump across a gap with, or null.</summary>
	public virtual string JumpAcrossClip => null;

	/// <summary>The sequence played falling through the air on its feet, and the one played landing.</summary>
	public virtual string FallClip => null;
	public virtual string LandingClip( bool hard ) => null;

	/// <summary>Sequences the climbs, jumps, falls and landings use, for the creature's graph.</summary>
	public virtual IEnumerable<string> TraversalClips => [];

	/// <summary>A drop this deep or less is jumped down in one sequence; deeper, the creature leaps off and falls.</summary>
	public virtual float JumpDownDepth => 72;

	/// <summary>
	/// Host: cross a navmesh link the way the creature's clips allow, as Left 4 Dead's infected do. A ledge is climbed with
	/// the climb for its height. A drop within <see cref="JumpDownDepth"/> is jumped down in one sequence. A deeper one is
	/// leapt off, then fallen and landed on its feet, or fallen limp past the knockdown's ragdoll depth. A gap is jumped.
	/// Each sequence is bent to finish on the link's far end. False leaves the link to the navigation.
	/// </summary>
	public virtual bool TraverseLink( LedgeLink link )
	{
		var height = link.End.z - link.Start.z;
		var across = (link.End - link.Start).WithZ( 0 );
		var heading = across.LengthSquared > 1 ? across.Normal : WorldRotation.Forward;
		if ( link.Kind == LedgeLink.Kinds.Drop || height < -SequenceMotion.StepHeight )
		{
			var drop = -height;
			if ( JumpDownClip( drop ) is not { } leap )
				return false;
			if ( drop <= JumpDownDepth )
			{
				Perform( leap, PerformMotion.Warp, link.End );
				return true;
			}
			// Off the edge: the start of the jump down carries it out past the lip, a body's width beyond where the floor ends,
			// then it falls.
			var reach = MathF.Max( across.Length, 32 );
			var lip = (SequenceMotion.Edge( GameObject, WorldPosition, heading, reach ) ?? WorldPosition + heading * reach) + heading * 16;
			var knockdown = GetComponent<Knockdown>();
			Perform( leap, PerformMotion.Warp, lip, duration: 0.35f, then: () => knockdown?.Drop( heading * 120 + Vector3.Up * 60 ) );
			return true;
		}
		if ( link.Kind is LedgeLink.Kinds.Climb or LedgeLink.Kinds.Ladder || height > SequenceMotion.StepHeight )
		{
			if ( ClimbClip( height ) is not { } climb )
				return false;
			Climb( climb, link, heading );
			return true;
		}
		if ( JumpAcrossClip is not { } jump )
			return false;
		Perform( jump, PerformMotion.Warp, link.End );
		return true;
	}

	bool ILedgeHandler.TraverseLink( LedgeLink link ) => TraverseLink( link );

	/// <summary>How far past the wall's face a climbing hand plants on the ledge.</summary>
	const float LipOverlap = 4;

	/// <summary>A climb starting further than this from where it was made to start runs up to there first.</summary>
	const float MaxClimbSlide = 12;

	/// <summary>The sequence a creature runs up to a ledge with before it climbs, or null to climb from where it is.</summary>
	public virtual string ApproachClip => null;

	/// <summary>How fast it runs up to a ledge.</summary>
	public virtual float ApproachSpeed => 200;

	/// <summary>
	/// Host: climbs a ledge so the hands plant on its lip. The wall is found straight ahead and its top from above. The climb's
	/// read track (see <see cref="PoseSampler"/>) says when its hands reach the height the sequence was made for, and where
	/// they are then. The body is brought to where those hands rest on this ledge's lip at that moment, then carried up and
	/// over as the sequence goes, onto the floor on top. Without a wall or a read track it climbs straight onto the link's end.
	/// </summary>
	protected void Climb( string clip, LedgeLink link, Vector3 heading, bool approached = false )
	{
		var start = WorldPosition;
		var height = link.End.z - start.z;
		var sequence = ConfiguredModel is null ? null : ModelSequences.Of( ConfiguredModel ).Get( clip );
		var reach = MathF.Max( (link.End - start).WithZ( 0 ).Length + 32, 64 );
		var probe = Math.Clamp( height * 0.5f, SequenceMotion.StepHeight + 2, MathF.Max( height - 4, SequenceMotion.StepHeight + 2 ) );
		var wall = Scene.Trace.Ray( start + Vector3.Up * probe, start + Vector3.Up * probe + heading * reach )
			.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "player", "npc", "ragdoll", "debris" ).Run();
		if ( sequence is null || !wall.Hit || Grab( clip, sequence ) is not { } grab )
		{
			Perform( clip, PerformMotion.Warp, link.End );
			return;
		}

		// The lip: the top of the wall just past its face.
		var over = wall.HitPosition.WithZ( start.z ) + heading * LipOverlap;
		var top = Scene.Trace.Ray( over + Vector3.Up * (height + 32), over + Vector3.Up * SequenceMotion.StepHeight )
			.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "player", "npc", "ragdoll", "debris" ).Run();
		var ledge = (top.Hit ? top.EndPosition.z : link.End.z) - start.z;
		var face = (wall.HitPosition - start).WithZ( 0 ).Length;

		// At the grab, the hand rests just over the lip.
		var root = new Vector3( face + LipOverlap - grab.Hand.x, 0, ledge - grab.Hand.z );
		var facing = Rotation.LookAt( heading );

		// A link can begin well short of the wall. The climb was made to start a set distance out: run up to there first,
		// rather than drag the body through the air to the lip.
		var runUp = root.x - SequenceMotion.Travelled( sequence, grab.Cycle ).Position.x;
		if ( !approached && runUp > MaxClimbSlide && ApproachClip is { } approach )
		{
			var spot = SequenceMotion.Floor( GameObject, start + heading * runUp, SequenceMotion.StepHeight ) ?? start + heading * runUp;
			Perform( approach, PerformMotion.Warp, spot, duration: runUp / ApproachSpeed, then: () => Climb( clip, link, heading, approached: true ) );
			return;
		}

		// From there the sequence carries the body up and over as it was made to, onto the floor on top.
		var after = SequenceMotion.Travelled( sequence, 1 ).Position - SequenceMotion.Travelled( sequence, grab.Cycle ).Position;
		var end = start + facing * (root + after);
		// On a narrow top the authored finish can run past the far side: then it finishes on the link's own end.
		end = SequenceMotion.Floor( GameObject, end.WithZ( start.z + ledge ), 32 ) is { } floor && MathF.Abs( floor.z - (start.z + ledge) ) < SequenceMotion.StepHeight
			? floor : link.End;
		Perform( clip, PerformMotion.Warp, end, via: (grab.Cycle, root) );
	}

	/// <summary>
	/// When in a climb a hand rests on the ledge it was made for, and where that hand is then, in the body's frame. A planted
	/// hand stays put, near the climb's height, while the body rises past it: the stretch of moments around the hand's
	/// stillest one, while it stays near the lip and nearly still. The moment taken is two thirds of the way through that
	/// stretch, clear of the blend into the climb at its start. Null when the model has no such clip or no hand comes near.
	/// </summary>
	(float Cycle, Vector3 Hand)? Grab( string clip, SourceModelSequenceData sequence )
	{
		if ( PoseSampler.Track( ConfiguredModel, clip ) is not { Length: > 2 } track )
			return null;
		var made = SequenceMotion.Travelled( sequence, 1 ).Position.z;
		Vector3 World( int frame, bool left ) => SequenceMotion.Travelled( sequence, track[frame].Cycle ).Position
			+ (left ? track[frame].LeftHand : track[frame].RightHand);
		float Speed( int frame, bool left ) => World( frame + 1, left ).Distance( World( frame - 1, left ) )
			/ MathF.Max( track[frame + 1].Cycle - track[frame - 1].Cycle, 0.001f );
		bool Near( int frame, bool left ) => MathF.Abs( World( frame, left ).z - made ) <= 8;

		// The stillest moment either hand spends near the lip.
		var (still, hand, slowest) = (-1, true, float.MaxValue);
		for ( var i = 1; i < track.Length - 1; i++ )
		{
			if ( track[i].Cycle is < 0.03f or > 0.85f )
				continue;
			foreach ( var left in new[] { true, false } )
				if ( Near( i, left ) && Speed( i, left ) < slowest )
					(still, hand, slowest) = (i, left, Speed( i, left ));
		}
		if ( still < 0 )
			return null;

		// The stretch it stays there for, nearly as still.
		bool Planted( int frame ) => frame > 0 && frame < track.Length - 1 && Near( frame, hand ) && Speed( frame, hand ) <= slowest * 2 + 20;
		var first = still;
		var last = still;
		while ( Planted( first - 1 ) ) first--;
		while ( Planted( last + 1 ) ) last++;
		var chosen = first + (int)MathF.Round( (last - first) * 2 / 3f );
		return (track[chosen].Cycle, hand ? track[chosen].LeftHand : track[chosen].RightHand);
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	protected void PlaySound( string name )
	{
		if ( Sounds.Sound( name, MountContent.Of( GameObject ) ) is { } sound )
			Sound.Play( sound, WorldPosition );
	}
}

/// <summary>
/// Shared mounted creature: idles, pursues and attacks with the model's own activities, timing hits from its
/// animation events. Distinct behaviours (leaps, zombie headcrabs, grenades, projectiles) are separate components.
/// </summary>
[Title( "Source Creature NPC" )]
[Category( "Source 1" )]
[Alias( "Source1.SourceCreatureNpc", "SourceCreatureNpc" )]
public class CreatureNpc : BaseNpc, Component.IPressable
{
	/// <summary>How a creature gets around.</summary>
	public enum Locomotions { Ground, Flying, Stationary }

	/// <summary>Discard a pending movement goal if the creature never reaches it.</summary>
	const float CommandTimeout = 30;

	const string FlinchLayer = "flinch";
	const string GestureLayer = "gesture";
	const string AttackLayer = "attack";

	[Property] public string Idle { get; set; } = "idle";
	[Property] public string Move { get; set; } = "walk";
	[Property] public string Attack { get; set; } = "attack";
	[Property] public Locomotions Locomotion { get; set; }
	[Property] public bool Friendly { get; set; }
	[Property] public bool Passive { get; set; }
	[Property] public bool HatesCombine { get; set; } = true;
	/// <summary>
	/// Opt-in: a faction of its own, in place of the one Passive, Friendly and HatesCombine give it. It sides with no one: every
	/// player and NPC of another faction is its enemy, and those of this faction (players included, as "player") its friends.
	/// The mount's other NPCs answer it in kind (<see cref="Npcs.Answer"/>). Empty keeps the usual factions.
	/// </summary>
	[Property, Sync] public string OwnFaction { get; set; }
	public bool IsUnaligned => !string.IsNullOrWhiteSpace( OwnFaction ) && !Passive;
	bool Unaligned => IsUnaligned;
	[Property] public bool RespondsToBugbait { get; set; }
	[Property] public bool Aquatic { get; set; }
	[Property] public float MoveSpeed { get; set; } = 120;
	[Property] public float FlightHeight { get; set; } = 80;
	[Property] public float AttackRange { get; set; } = 65;
	/// <summary>How far a melee hit reaches, short of <see cref="AttackRange"/>; a victim's body adds 40.</summary>
	[Property] public float MeleeRange { get; set; } = 90;
	[Property] public float AttackDamage { get; set; } = 15;
	internal Dictionary<string, float> DamageByEvent { get; set; }
	internal float? EventDamage( string name ) => name is not null && DamageByEvent?.TryGetValue( name, out var damage ) == true ? damage : null;
	internal float? PlayerAttackDamage { get; set; }
	[Property] public float AttackInterval { get; set; } = 1.2f;
	[Property] public float AttackDelay { get; set; } = 0.3f;
	[Property] public float AttackHeight { get; set; } = 32;

	/// <summary>
	/// The share of its pace a creature keeps while it swings an upper-body attack (one whose sequence has a bone mask) on the move.
	/// Full-body attacks always stop it.
	/// </summary>
	[Property] public float AttackMovementScale { get; set; } = 1;

	/// <summary>A shooter with a melee attack that holds its distance while it can shoot, as npc_hunter does, instead of closing in between shots.</summary>
	[Property] public bool StandOff { get; set; }

	/// <summary>The NPC class's sound script prefix, such as NPC_Strider, for its <see cref="NpcVoice"/> lines.</summary>
	[Property] public string Voice { get; set; }

	[Sync( SyncFlags.FromHost )] public GameObject Leader { get; set; }
	[Sync( SyncFlags.FromHost )] TimeSince LastAttack { get; set; } = 10;
	[Sync( SyncFlags.FromHost )] int AttackSerial { get; set; }
	[Sync( SyncFlags.FromHost )] string AttackClip { get; set; }
	[Sync( SyncFlags.FromHost )] string Flinch { get; set; }
	[Sync( SyncFlags.FromHost )] int FlinchSerial { get; set; }
	int _observedAttack;
	int _observedFlinch;
	string[] _flinches = [];
	readonly Dictionary<CreatureBehaviour, int> _observedGestures = [];
	TimeSince _lastFlinch = 10;
	Model _configuredModel;
	string _idle, _walk, _run, _melee, _ranged;
	string[] _meleeChoices = [];
	(string, bool)[] _choices = [];
	ModelSequences _sequences;
	HashSet<string> _attackActivities = [];
	HashSet<string> _maskedAttacks = new( StringComparer.OrdinalIgnoreCase );
	AnimationPlayer _animation = new() { UseBlendGrids = true };
	LinkAnimation _link;
	CreatureBehaviour[] _behaviours = [];
	Knockdown _knockdown;
	Hl2.Manhack _manhack;
	Hl2.NpcProjectileAttack _projectile;
	protected NpcRangedEffects RangedEffects { get; private set; }
	Hl2.ScannerPhoto _photo;
	Rigidbody _body;
	Vector3 _home;
	Vector3? _command;
	double _lastBugbaitExpiration;
	Vector3? _squadGoal;
	GameObject _squadTarget;

	TimeSince _sinceCommand;
	TimeSince _lastPath;
	bool _wasHeld;
	GameObject _strikeTarget;
	(float Time, string Event)[] _strikes = [];
	int _strikeIndex;
	float _attackRecovery;
	bool _rangedStrike;
	bool _attackHolds;
	Vector3 _lastPosition;
	float _measuredSpeed;
	Vector3 _moveVelocity;
	GameObject _target;
	TimeUntil _nextIdleLine = 10;
	GameObject _scaredOf;
	TimeSince _sinceScared;
	bool _greeted;
	TimeUntil _nextChatter;
	float _headYaw, _headPitch;

	/// <summary>Passive walkers (citizens, scientists) potter about on the shared schedules instead of the creature think.</summary>
	bool Ambient => Passive && Locomotion == Locomotions.Ground;

	public override string Faction => Unaligned ? OwnFaction : Passive ? Factions.Citizen : Friendly ? Factions.Ally : HatesCombine ? Factions.Monster : Factions.Enemy;

	protected override void SetupRelationships()
	{
		// Unaligned: no faction is named; everyone falls to GetFallbackRelationship.
		if ( Unaligned )
			return;

		if ( Passive )
		{
			SetRelationship( Factions.Enemy, Disposition.Fearful );
			SetRelationship( Factions.Monster, Disposition.Fearful );
			return;
		}

		if ( Friendly )
		{
			SetRelationship( Factions.Enemy, Disposition.Hostile );
			SetRelationship( Factions.Monster, Disposition.Hostile );
			return;
		}

		SetRelationship( Factions.Player, Disposition.Hostile );
		SetRelationship( Factions.Ally, Disposition.Hostile );
		SetRelationship( Factions.Citizen, Disposition.Hostile );
		if ( HatesCombine )
			SetRelationship( Factions.Enemy, Disposition.Hostile );
	}

	/// <summary>
	/// Anyone of a faction it hasn't named: unaligned, all but its own faction are hostile; otherwise it answers an unaligned NPC
	/// that is hostile to it (<see cref="Npcs.Answer"/>).
	/// </summary>
	protected override Relationship GetFallbackRelationship( GameObject other )
	{
		if ( Unaligned && other.IsValid() && other != GameObject && (Npcs.IsPlayer( other ) || other.GetComponent<BaseNpc>().IsValid()) )
			return new Relationship( string.Equals( Npcs.IsPlayer( other ) ? Factions.Player : other.GetComponent<BaseNpc>()?.Faction, OwnFaction, StringComparison.OrdinalIgnoreCase ) ? Disposition.Friendly : Disposition.Hostile );
		return Npcs.Answer( this, other ) ?? base.GetFallbackRelationship( other );
	}

	protected override void OnAwake()
	{
		if ( Locomotion == Locomotions.Flying && !GetComponent<MovementLayer>( true ).IsValid() )
		{
			if ( Aquatic ) AddComponent<SwimLayer>();
			else AddComponent<FlyingLayer>();
		}

		base.OnAwake();
	}

	protected override void OnStart()
	{
		base.OnStart();
		_body = GetComponent<Rigidbody>( true );
		_behaviours = GetComponents<CreatureBehaviour>().ToArray();
		_knockdown = GetComponent<Knockdown>();
		_manhack = GetComponent<Hl2.Manhack>();
		_projectile = GetComponent<Hl2.NpcProjectileAttack>();
		RangedEffects = GetComponent<NpcRangedEffects>();
		_photo = GetComponent<Hl2.ScannerPhoto>();
		_home = WorldPosition;
		if ( IsProxy )
		{
			_observedAttack = AttackSerial;
			_observedFlinch = FlinchSerial;
		}
		else if ( Locomotion == Locomotions.Flying && !Aquatic )
		{
			LiftOff();
		}

		if ( Locomotion == Locomotions.Stationary && _body.IsValid() )
		{
			_body.Gravity = false;
			_body.MotionEnabled = false;
		}
	}

	/// <summary>Rises to flight height above the floor it was put on; one already that high, such as a dupe, stays where it is.</summary>
	void LiftOff()
	{
		var floor = Scene.Trace.Ray( WorldPosition + Vector3.Up * 8, WorldPosition - Vector3.Up * FlightHeight ).IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "trigger", "player", "npc" ).Run();
		if ( !floor.Hit )
			return;

		_home = floor.EndPosition;
		WorldPosition = WorldPosition.WithZ( _home.z + FlightHeight );
	}

	/// <summary>
	/// A bugbait pheropod burst: responsive creatures investigate where it landed.
	/// Call on the host with where it burst and who threw it.
	/// </summary>
	public static void HearBugbait( Scene scene, Vector3 position, GameObject thrower )
	{
		Hl2.BugbaitCall.Emit( scene, position, thrower );
	}

	internal void SetSquadGoal( GameObject leader, Vector3? fightGoal, GameObject fightTarget )
	{
		Leader = leader;
		_squadGoal = fightGoal;
		_squadTarget = fightTarget;
		_command = null;
	}

	public void CommandTo( Vector3 point, GameObject thrower )
	{
		var radius = (float)Hl2.BugbaitCall.HearingRadius;
		ListenForBugbait( point, radius * radius, Time.NowDouble + Hl2.BugbaitCall.Duration );
	}

	/// <summary>
	/// A hostile's gunfire this close is heard (0 hears none): with nothing in sight, the creature runs to where it came from.
	/// </summary>
	[Property, Group( "Hearing" )] public float HearGunfireRange { get; set; }

	/// <summary>
	/// A hostile player running this close (faster than <see cref="QuietSpeed"/>) is heard and gone after as if seen, as Left 4
	/// Dead's infected hear a survivor running near; 0 hears none.
	/// </summary>
	[Property, Group( "Hearing" )] public float HearRunnerRange { get; set; }

	/// <summary>
	/// Losing sight or sound of its target, the creature runs on to where it was last seen or heard, rather than give up on
	/// the spot, as Left 4 Dead's infected do.
	/// </summary>
	[Property, Group( "Hearing" )] public bool PursuesLastKnown { get; set; }

	/// <summary>A player moving slower than this makes no noise a creature hears: a walk.</summary>
	[Property, Group( "Hearing" )] public float QuietSpeed { get; set; } = 150;

	/// <summary>
	/// Host: something drew the creature to <paramref name="point"/>, such as a shot or a cry from its own kind. With nothing
	/// in sight it runs there; its behaviours hear of it first (<see cref="CreatureBehaviour.OnHeard"/>).
	/// </summary>
	public void Investigate( Vector3 point, GameObject source = null )
	{
		if ( !Networking.IsHost || Health < 1 || Passive )
			return;
		_command = point;
		_sinceCommand = 0;
		foreach ( var behaviour in _behaviours )
			behaviour.OnHeard( point, source );
	}

	/// <summary>Host: the creature heads for <paramref name="point"/> while it has no target, as if commanded there.</summary>
	public void GoTo( Vector3 point )
	{
		if ( !Networking.IsHost || Health < 1 )
			return;
		_command = point;
		_sinceCommand = 0;
	}

	/// <summary>Host: a hostile's gunshot the creature can hear, from its senses' latest disturbance, or null.</summary>
	Vector3? HeardGunfire()
	{
		if ( HearGunfireRange <= 0 || Senses?.Disturbance is not { } noise || noise.Kind != Sandbox.Npcs.StimulusKinds.Gunshot )
			return null;
		if ( noise.Source.IsValid() && (noise.Source == GameObject || GetDisposition( noise.Source ) != Disposition.Hostile) )
			return null;
		return noise.Position.Distance( WorldPosition ) <= HearGunfireRange ? noise.Position : null;
	}

	Vector3? _lastHeard;

	/// <summary>The nearest hostile player running within earshot, or null.</summary>
	GameObject HeardRunner() => Scene.GetAllComponents<PlayerController>()
		.Where( x => x.IsValid() && x.Velocity.WithZ( 0 ).Length > QuietSpeed && x.WorldPosition.Distance( WorldPosition ) <= HearRunnerRange
			&& IsLiveTarget( x.GameObject ) && GetDisposition( x.GameObject ) == Disposition.Hostile )
		.OrderBy( x => x.WorldPosition.DistanceSquared( WorldPosition ) ).FirstOrDefault()?.GameObject;

	internal void ListenForBugbait( Vector3 point, float radiusSquared, double expiration )
	{
		if ( !Networking.IsHost || !RespondsToBugbait || Health < 1 || expiration <= _lastBugbaitExpiration
			|| EyePosition.DistanceSquared( point ) > radiusSquared )
			return;

		_lastBugbaitExpiration = expiration;
		_command = point;
		_sinceCommand = 0;
	}

	string PickMelee() => _meleeChoices.Length > 0 ? Game.Random.FromArray( _meleeChoices ) : _melee;

	void Configure( Model model )
	{
		_configuredModel = model;
		_sequences = ModelSequences.Of( model );
		_idle = _sequences.FindActivity( "ACT_IDLE", Idle );
		_walk = _sequences.FindActivity( Locomotion == Locomotions.Flying && !Aquatic ? "ACT_FLY" : "ACT_WALK", Move );
		_run = _sequences.FindActivity( "ACT_RUN", _walk );
		_melee = _sequences.FindActivity( "ACT_MELEE_ATTACK1" );
		// Leaps and crab throws are ACT_RANGE_ATTACK1 too; those belong to their components.
		_ranged = HasRangedAttack ? _sequences.FindActivity( "ACT_RANGE_ATTACK1" ) : null;
		_meleeChoices = _sequences.All.Where( s => !s.Delta && s.Activity == "ACT_MELEE_ATTACK1" && model.AnimationClips().ContainsKey( s.Name ) ).Select( s => s.Name ).ToArray();
		// Masked ACT_GESTURE_FLINCH_* sequences (zombies) play over whatever the creature is doing, as Source's gesture layer does.
		_flinches = _sequences.All.Where( s => !s.Delta && s.BoneMask is not null && s.Activity?.StartsWith( "ACT_GESTURE_FLINCH", StringComparison.Ordinal ) == true && model.AnimationClips().ContainsKey( s.Name ) )
			.Select( s => s.Name ).ToArray();
		if ( _melee is null && !HasRangedAttack && !_behaviours.Any( x => x is Hl2.Leap ) )
			_melee = Attack;
		_attackActivities = _sequences.All.Where( s => !s.Looping && !string.IsNullOrEmpty( s.Activity ) && s.Activity != "ACT_IDLE" ).Select( s => s.Name )
			.ToHashSet( StringComparer.OrdinalIgnoreCase );

		foreach ( var behaviour in _behaviours )
			behaviour.Configure( model );

		// A model without ACT_RUN, such as Left 4 Dead's infected, may still have a run that a behaviour knows.
		if ( _run == _walk && Translate( "ACT_RUN", null ) is { } run && model.AnimationClips().ContainsKey( run ) )
			_run = run;

		// Attacks authored with a bone mask, such as Left 4 Dead's upper-body swings, play over whatever the legs are doing
		// rather than as the whole pose: played alone, the rest of the body would hold the reference pose.
		_maskedAttacks.Clear();
		foreach ( var name in new[] { _melee, _ranged }.Concat( _meleeChoices )
			.Concat( _behaviours.SelectMany( x => x.AnimationChoices ).Select( x => x.Name ) ) )
		{
			if ( name is not null && _sequences.Get( name ) is { Delta: false, BoneMask: not null } sequence
				&& sequence.Activity?.Contains( "ATTACK", StringComparison.OrdinalIgnoreCase ) == true )
				_maskedAttacks.Add( name );
		}

		// Behaviour gestures: additive ones on the gesture slot, bone-masked ones on their own layer
		var gestures = _behaviours.SelectMany( x => x.GestureChoices ).Where( x => x is not null ).Distinct().ToArray();
		_animation.Gestures = gestures.Where( x => _sequences.Get( x ) is { Delta: true } ).ToArray();
		_animation.OverlayLayers = new Dictionary<string, IReadOnlyList<string>>
		{
			[FlinchLayer] = _flinches,
			[GestureLayer] = gestures.Where( x => _sequences.Get( x ) is { Delta: false } ).ToArray(),
			[AttackLayer] = _maskedAttacks.ToArray()
		};

		_link = new LinkAnimation( _sequences );
		(string, bool)[] choices = [(_idle, true), (_walk, true), (_run, true), (_ranged, false), .. _meleeChoices.Select( x => (x, false) ), (_melee, false),
			.. _behaviours.SelectMany( x => x.AnimationChoices ),
			.. _behaviours.SelectMany( x => x.GetUpClips( true ).Concat( x.GetUpClips( false ) ).Concat( x.TraversalClips ) ).Where( x => x is not null ).Distinct().Select( x => (x, false) ), .. _link.Choices];
		_choices = choices.Where( x => !_maskedAttacks.Contains( x.Item1 ?? "" ) ).ToArray();
	}

	/// <summary>A clip's ground speed at its normal rate; for a grid that starts from standing (Source's 9-way blend), its fastest cell's.</summary>
	float GroundSpeed( string clip ) => _sequences?.Get( clip ) is { } sequence
		? sequence.GroundSpeed > 0 || !ScalesStride( clip ) ? sequence.GroundSpeed : sequence.BlendGridSpeeds.Max()
		: 0;

	/// <summary>A 9-way grid holds a standing cell, so its pose carries the speed: move_x and move_y run from 0 at rest to 1 at full stride.</summary>
	bool ScalesStride( string clip ) => _sequences?.Get( clip ) is { GroundSpeed: <= 0 } sequence
		&& sequence.BlendGridSpeeds.Any( x => x < 1 ) && sequence.BlendGridSpeeds.Any( x => x > 1 );

	string Translate( string activity, string clip )
	{
		foreach ( var behaviour in _behaviours )
		{
			if ( behaviour.TranslateActivity( activity ) is { } translated )
				return translated;
		}

		return clip;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		if ( !Renderer.IsValid() || !Renderer.Model.IsValid() )
			return;

		if ( _configuredModel != Renderer.Model )
			Configure( Renderer.Model );

		if ( !_animation.Ensure( Renderer, _choices, _idle ) )
			return;

		if ( FlinchSerial != _observedFlinch )
		{
			_observedFlinch = FlinchSerial;
			_animation.PlayOverlay( FlinchLayer, Flinch, restart: true );
		}

		foreach ( var behaviour in _behaviours )
		{
			// First sight only records the serial, so late joiners don't replay old gestures
			if ( _observedGestures.TryGetValue( behaviour, out var seen ) && seen != behaviour.GestureSerial
				&& !_animation.PlayGesture( behaviour.Gesture ) )
				_animation.PlayOverlay( GestureLayer, behaviour.Gesture, restart: true );
			_observedGestures[behaviour] = behaviour.GestureSerial;
		}

		UpdateHeld();
		if ( Networking.IsHost && !PhysicsCarrier.IsValid() )
			HostThink();

		// After the think, which may have started one: an upper-body attack layers over the legs instead of replacing them.
		if ( AttackSerial != _observedAttack && _maskedAttacks.Contains( AttackClip ?? "" ) )
		{
			_observedAttack = AttackSerial;
			_animation.PlayOverlay( AttackLayer, AttackClip, restart: true );
		}

		var speed = Aquatic ? Animation.MoveVelocity.Length : Locomotion == Locomotions.Ground ? MeasureSpeed() : MoveSpeed;
		var moving = Aquatic ? speed > 2 : Locomotion == Locomotions.Flying || (!IsProxy && Movement?.IsMoving == true) || speed > 10;
		string forced = null;
		foreach ( var behaviour in _behaviours )
		{
			forced = behaviour.Animation;
			if ( forced is not null )
				break;
		}

		if ( forced is not null )
		{
			_animation.Play( forced );
		}
		else if ( _link.Clip( Animation, _animation, out var restart ) is { } linkClip )
		{
			_animation.Play( linkClip, restart: restart );
		}
		else if ( AttackSerial != _observedAttack && (_attackActivities.Contains( AttackClip ?? "" ) || !moving) )
		{
			_observedAttack = AttackSerial;
			_animation.Play( AttackClip, restart: _animation.Current != AttackClip || _animation.Finished );
		}
		else if ( _animation.Current != AttackClip || _animation.Finished || LastAttack >= Math.Max( AttackInterval, _animation.Duration )
			|| moving && !_attackActivities.Contains( AttackClip ?? "" ) )
		{
			var idle = Translate( "ACT_IDLE", _idle );
			var walk = Translate( "ACT_WALK", _walk );
			var run = _run != _walk ? Translate( "ACT_RUN", _run ) : walk;
			var walkSpeed = GroundSpeed( walk );
			var runSpeed = GroundSpeed( run );
			// Switch where both clips are equally far off in playback rate.
			var running = run != walk && (walkSpeed > 1 && runSpeed > walkSpeed ? speed > MathF.Sqrt( walkSpeed * runSpeed ) : speed > MoveSpeed * 1.25f);
			// A 9-way run fits its stride to any pace, such as a swing on the run at reduced speed; it runs once clearly past a walk.
			if ( run != walk && ScalesStride( run ) )
				running = speed > MathF.Max( walkSpeed, 10 ) * 1.5f;
			if ( Aquatic ) running = speed > Movement.WalkSpeed;
			var clip = !moving ? idle : running ? run : walk;
			// Feet match the ground: rate is our speed over the clip's ground speed, or over the configured pace without one.
			var stride = ScalesStride( clip );
			var ground = stride ? GroundSpeed( clip ) : _animation.GroundSpeed( _sequences.Get( clip ) );
			// Below full stride a 9-way grid slows by its pose, so only faster movement speeds the clip up.
			var rate = clip == idle || Locomotion != Locomotions.Ground ? 1
				: ground > 1 ? Math.Clamp( speed / ground, stride ? 1 : 0.3f, 2.5f )
				: Math.Clamp( speed / (running ? MoveSpeed * 1.6f : MoveSpeed), 0.5f, 1.6f );
			_animation.Play( clip, rate );

			// Source's 9-way blend: move_x and move_y are the travel direction in the body's frame, scaled by speed over the grid's full stride.
			var local = WorldRotation.Inverse * _moveVelocity;
			var scale = moving && stride && speed > 10 && ground > 1 ? MathF.Min( 1, speed / ground ) / speed : 0;
			_animation.SetPoseParameter( "move_x", local.x * scale );
			_animation.SetPoseParameter( "move_y", local.y * scale );
		}
		LookWithHead();
		_animation.Tick();
	}

	/// <summary>The head follows the synced look target through the model's head_yaw and head_pitch, as CAI_BaseActor's head control does.</summary>
	void LookWithHead()
	{
		var looking = Animation.IsValid() && Animation.IsLooking;
		var aim = looking ? Rotation.LookAt( Animation.CalculateLookPosition() - EyePosition ).Angles() : default;
		var blend = Math.Clamp( Time.Delta * 6, 0, 1 );
		_headYaw = MathX.Lerp( _headYaw, looking ? Angles.NormalizeAngle( aim.yaw - WorldRotation.Yaw() ) : 0, blend );
		_headPitch = MathX.Lerp( _headPitch, looking ? aim.pitch : 0, blend );
		_animation.SetPoseParameter( "head_yaw", _headYaw );
		_animation.SetPoseParameter( "head_pitch", _headPitch );
	}

	/// <summary>Being carried stops the creature; a flyer's body simulates only while it is carried.</summary>
	void UpdateHeld()
	{
		var held = PhysicsCarrier.IsValid();
		if ( held == _wasHeld )
			return;

		_wasHeld = held;
		Movement?.Stop();

		// A flyer's body is handed to physics by its carrier, see Npc.PhysicsCarrier.
		if ( Locomotion == Locomotions.Stationary && _body.IsValid() )
			_body.MotionEnabled = _wasHeld;
	}

	/// <summary>Horizontal speed the body actually covers. The agent's reported velocity runs ahead of it, which slid the feet.</summary>
	float MeasureSpeed()
	{
		if ( IsProxy )
		{
			var velocity = Animation.MoveVelocity.WithZ( 0 );
			_animation.SetMoveYaw( velocity, WorldRotation );
			_moveVelocity = velocity;
			return velocity.Length;
		}

		var travel = (WorldPosition - _lastPosition).WithZ( 0 );
		var moved = travel.Length;
		_lastPosition = WorldPosition;
		if ( Time.Delta > 0 && moved < 100 )
		{
			_animation.SetMoveYaw( travel / Time.Delta, WorldRotation );
			_moveVelocity = Vector3.Lerp( _moveVelocity, travel / Time.Delta, Math.Clamp( Time.Delta * 10, 0, 1 ) );
			_measuredSpeed = MathX.Lerp( _measuredSpeed, moved / Time.Delta, Math.Clamp( Time.Delta * 10, 0, 1 ) );
		}
		return _measuredSpeed;
	}

	/// <summary>Source NPCs stop for the length of an attack activity; a stand-in clip (strider minigun, stalker beam) fires on the move.</summary>
	bool Attacking => _attackHolds && LastAttack < _attackRecovery;

	void HostThink()
	{
		if ( !NpcConVars.Enabled )
		{
			Movement?.Stop();
			_strikeTarget = null;
			return;
		}

		if ( Ambient )
		{
			Chatter();
			return;
		}

		// A creature knocked down lies limp until it gets up; see Knockdown.
		if ( _knockdown.IsValid() && _knockdown.IsDown )
		{
			_strikeTarget = null;
			return;
		}

		if ( _command.HasValue && _sinceCommand >= CommandTimeout ) _command = null;
		if ( Aquatic && !IsUnderwater( WorldPosition ) )
		{
			Movement?.Stop();
			_strikeTarget = null;
			return;
		}

		var canEngage = _melee is not null || HasRangedAttack || _behaviours.Length > 0 || _manhack.IsValid();
		var target = !Passive && canEngage ? SelectCombatTarget() : null;
		// Out of sight but within earshot: a hostile heard moving is gone after; a shot draws the creature to where it rang out.
		var lost = _target.IsValid() && !target.IsValid() ? _target.WorldPosition : (Vector3?)null;
		if ( !target.IsValid() && !Passive && canEngage && HearRunnerRange > 0 && HeardRunner() is { } heard )
			target = heard;
		if ( !target.IsValid() && !Passive && canEngage && HeardGunfire() is { } shot )
		{
			if ( _lastHeard is not { } last || last.Distance( shot ) > 64 || !_command.HasValue )
				Investigate( shot );
			_lastHeard = shot;
		}
		else if ( target.IsValid() )
			_lastHeard = null;
		else if ( PursuesLastKnown && !Passive && canEngage && lost is { } lastSeen )
		{
			_command = lastSeen;
			_sinceCommand = 0;
		}
		if ( !Passive && canEngage )
			foreach ( var behaviour in _behaviours )
				target = behaviour.ChooseTarget( target );
		if ( target.IsValid() && !_target.IsValid() )
			NpcVoice.Say( this, Voice, VoiceLine.Alert, target );
		_target = target;
		if ( !target.IsValid() && _nextIdleLine )
		{
			_nextIdleLine = Game.Random.Float( 10, 30 );
			NpcVoice.Say( this, Voice, VoiceLine.Idle );
		}

		foreach ( var behaviour in _behaviours )
		{
			if ( !behaviour.Think( target ) )
				continue;

			_strikeTarget = null;
			return;
		}

		if ( Aquatic && target.IsValid() && !IsUnderwater( target.GetBounds().Center ) )
			target = null;

		while ( _strikeTarget.IsValid() && _strikeIndex < _strikes.Length && LastAttack >= _strikes[_strikeIndex].Time )
		{
			Strike( _strikeTarget, _strikes[_strikeIndex].Event );
			if ( ++_strikeIndex == _strikes.Length )
				_strikeTarget = null;
		}

		var squadGoal = _squadTarget.IsValid() ? _squadTarget.WorldPosition : _squadGoal;
		var goal = target.IsValid() ? target.WorldPosition : _command ?? squadGoal ?? (Leader.IsValid() ? Leader.WorldPosition : _home);
		var distance = target.IsValid() ? WorldPosition.Distance( target.WorldPosition ) : WorldPosition.Distance( goal );
		var ranged = HasRangedAttack;
		var meleeRange = !ranged ? AttackRange : _melee is null ? 0 : Math.Min( AttackRange, MeleeRange );
		// Approximation of Source's chase between attacks: hostile shooters with a melee attack (antlion workers)
		// close in, other shooters keep half their range.
		var engage = ranged && (Friendly || StandOff || _melee is null) ? AttackRange * 0.5f : meleeRange * 0.7f;
		var stop = target.IsValid() ? engage : Leader.IsValid() && !_command.HasValue && !squadGoal.HasValue ? 110 : 20;
		if ( _command.HasValue && !target.IsValid() && WorldPosition.Distance( _command.Value ) < 80 )
			_command = null;

		if ( Locomotion == Locomotions.Ground && !IsAirborne )
		{
			// An upper-body swing is thrown on the move, at the creature's attack pace; a full-body attack holds it still.
			var swingingOnTheRun = _strikeTarget.IsValid() && _maskedAttacks.Contains( AttackClip ?? "" );
			if ( (Attacking || _strikeTarget.IsValid()) && !swingingOnTheRun )
			{
				if ( Movement?.MoveTarget is not null )
					Movement.Stop();
			}
			else if ( _lastPath > 0.4f )
			{
				var pace = PaceFor( target.IsValid() || _command.HasValue || squadGoal.HasValue ) * (swingingOnTheRun ? AttackMovementScale : 1);
				if ( distance > stop )
					Movement?.MoveTo( goal, stop, pace, target );
				else
					Movement?.Stop();
				_lastPath = 0;
			}
		}
		else if ( Movement is SwimLayer swimmer )
		{
			swimmer.MoveTo( target.IsValid() ? Npcs.CapturePoint( target ) : goal, stop, MoveSpeed );
		}
		else if ( Locomotion == Locomotions.Flying && Movement is FlyingLayer flying )
		{
			flying.HoverHeight = target.IsValid() && AttackRange < 150 ? AttackHeight : FlightHeight;
			// A manhack goes for contact: it flies into its target and bounces off
			if ( _manhack.IsValid() )
				flying.MoveTo( goal + _manhack.Offset, target.IsValid() ? _manhack.AttackStopDistance : stop, MoveSpeed, target );
			else
				flying.MoveTo( goal, stop, MoveSpeed, target );
		}

		if ( _manhack.IsValid() )
		{
			_manhack.Contact( target );
			return;
		}

		UpdateAttack( target, distance, meleeRange );
	}

	/// <summary>Host: with several hostiles in sight, the creature goes for the nearest, as Left 4 Dead's infected do, not its senses' pick.</summary>
	[Property, Group( "Hearing" )] public bool TargetsNearest { get; set; }

	/// <summary>
	/// Unaware, a hostile this close is noticed the moment it is seen (z_acquire_near_range). Further off it must stay in sight
	/// longer, up to <see cref="AcquireFarTime"/> at <see cref="AcquireFarRange"/>, before the creature notices it. A creature
	/// already after someone, or going to a noise, notices at once. No delay when <see cref="AcquireFarTime"/> is 0.
	/// </summary>
	[Property, Group( "Sight" )] public float AcquireNearRange { get; set; }
	/// <summary>Where noticing takes <see cref="AcquireFarTime"/>: z_acquire_far_range.</summary>
	[Property, Group( "Sight" )] public float AcquireFarRange { get; set; }
	/// <summary>Seconds a hostile must stay in sight at <see cref="AcquireFarRange"/> to be noticed: z_acquire_far_time.</summary>
	[Property, Group( "Sight" )] public float AcquireFarTime { get; set; }

	// How long each hostile in sight has stayed so, while the creature is unaware.
	readonly Dictionary<GameObject, TimeSince> _inSight = new();

	protected virtual GameObject SelectCombatTarget()
	{
		var seen = !TargetsNearest ? Senses?.FindBestTarget() is { } best ? [best] : Array.Empty<GameObject>()
			: Senses?.VisibleHostiles.Where( x => x.IsValid() && IsLiveTarget( x ) ).OrderBy( x => x.WorldPosition.DistanceSquared( WorldPosition ) ).ToArray() ?? [];
		if ( AcquireFarTime <= 0 || _target.IsValid() || _command.HasValue )
		{
			_inSight.Clear();
			return seen.FirstOrDefault();
		}

		foreach ( var gone in _inSight.Keys.Where( x => !seen.Contains( x ) ).ToArray() )
			_inSight.Remove( gone );
		foreach ( var x in seen )
		{
			if ( !_inSight.TryGetValue( x, out var since ) )
				_inSight[x] = since = 0;
			var far = Math.Clamp( (x.WorldPosition.Distance( WorldPosition ) - AcquireNearRange) / Math.Max( AcquireFarRange - AcquireNearRange, 1 ), 0, 1 );
			if ( since >= far * AcquireFarTime )
			{
				_inSight.Clear();
				return x;
			}
		}
		return null;
	}

	protected virtual void UpdateAttack( GameObject target, float distance, float meleeRange )
	{
		var ranged = HasRangedAttack;
		if ( !target.IsValid() || Passive || !ranged && _melee is null || _strikeTarget.IsValid() || LastAttack < Math.Max( AttackInterval, _attackRecovery ) || distance > AttackRange )
			return;

		if ( Locomotion == Locomotions.Ground )
			WorldRotation = Rotation.LookAt( (target.WorldPosition - WorldPosition).WithZ( 0 ) );

		_rangedStrike = ranged && distance > meleeRange;
		var clip = _rangedStrike ? _ranged ?? Attack : Translate( "ACT_MELEE_ATTACK1", null ) ?? PickMelee() ?? Attack;
		_strikes = Npcs.AttackCues( Renderer.Model, clip, AttackDelay );
		_strikeIndex = 0;
		// A real attack activity holds the creature for its length; a stand-in clip (stalker, strider) only for the interval.
		var attackActivity = _attackActivities.Contains( clip ?? "" );
		var duration = Renderer.Model.AnimationClips().TryGetValue( clip ?? "", out var animation ) ? animation.Duration : 0;
		_attackHolds = attackActivity && duration > 0 && !_maskedAttacks.Contains( clip ?? "" );
		_attackRecovery = _attackHolds ? duration : AttackInterval;
		LastAttack = 0;
		AttackClip = clip;
		AttackSerial++;
		_strikeTarget = target;
		if ( _rangedStrike && _strikes.Length > 0 )
			RangedEffects?.PresentCharge( _strikes[0].Time );
	}

	/// <summary>A passive walker greets the player once (TLK_HELLO) and otherwise chats now and then.</summary>
	void Chatter()
	{
		if ( !_nextChatter )
			return;

		_nextChatter = 1;
		var player = Senses?.FindNearestVisible( "player" );
		if ( !_greeted && player.IsValid() && player.WorldPosition.Distance( WorldPosition ) < 500 )
		{
			_greeted = NpcVoice.Say( this, Voice, VoiceLine.Greet, player );
			return;
		}

		if ( !_nextIdleLine )
			return;

		_nextIdleLine = Game.Random.Float( 10, 30 );
		NpcVoice.Say( this, Voice, VoiceLine.Idle );
	}

	/// <summary>Move at the walk or run clip's own ground speed, so the feet do not slide; the configured pace without one.</summary>
	internal float PaceFor( bool hurry )
	{
		hurry = hurry && _run != _walk && _behaviours.All( x => x.AllowsRun );
		var clip = hurry ? Translate( "ACT_RUN", _run ) : Translate( "ACT_WALK", _walk );
		var ground = GroundSpeed( clip );
		// A 9-way grid fits any pace up to its full stride; the creature keeps its own.
		if ( ScalesStride( clip ) )
			return Math.Min( ground, hurry ? MoveSpeed * 1.6f : MoveSpeed );
		return ground > 1 ? ground : hurry ? MoveSpeed * 1.6f : MoveSpeed;
	}

	bool HasRangedAttack => _projectile.IsValid() || RangedEffects.IsValid() || _photo.IsValid();


	void Strike( GameObject target, string hitEvent )
	{
		if ( _rangedStrike && _projectile.IsValid() )
		{
			_projectile.Fire( target );
			return;
		}

		if ( _photo.IsValid() )
		{
			_photo.Flash( target );
			return;
		}

		var presentation = _rangedStrike ? RangedEffects : null;
		var start = presentation?.Muzzle?.Position ?? WorldPosition + Vector3.Up * AttackHeight;
		var end = Npcs.CapturePoint( target );
		var range = _rangedStrike ? AttackRange : Math.Min( AttackRange, MeleeRange );
		if ( start.Distance( end ) > range + 40 )
		{
			StruckAt( target, false );
			return;
		}

		var tr = Scene.Trace.Ray( start, end ).IgnoreGameObjectHierarchy( GameObject ).UseHitboxes().Run();
		presentation?.PresentShot( new( tr.EndPosition, tr.Hit, tr.Normal, tr.GameObject, tr.Surface, start ) );
		if ( tr.Hit && tr.GameObject?.Root != target.Root )
		{
			StruckAt( target, false );
			return;
		}

		Damage( target, start, tr.EndPosition, presentation?.DamageTag ?? (_rangedStrike ? "bullet" : "melee"), EventDamage( hitEvent ) );
		StruckAt( target, true );
	}

	void StruckAt( GameObject target, bool hit )
	{
		foreach ( var behaviour in _behaviours )
			behaviour.OnStrike( target, hit );
	}

	internal void Damage( GameObject target, Vector3 origin, Vector3 position, string tag, float? amount = null )
	{
		amount ??= Npcs.IsPlayer( target ) ? PlayerAttackDamage ?? AttackDamage : AttackDamage;
		var damage = new DamageInfo { Damage = amount.Value, Attacker = GameObject, Weapon = GameObject, Origin = origin, Position = position };
		damage.Tags.Add( tag );
		target.GetComponentInParent<Component.IDamageable>()?.OnDamage( damage );
	}

	/// <summary>Throws a player, like Source's ApplyAbsVelocityImpulse. Player movement is owner simulated, so the owner applies the push.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void KnockbackPlayer( GameObject victim, Vector3 velocity )
	{
		var player = victim?.GetComponent<PlayerController>();
		if ( !player.IsValid() || player.IsProxy )
			return;

		player.PreventGrounding( 0.2f );
		player.Body.Velocity += velocity;
	}

	bool IsUnderwater( Vector3 point ) => SourceWaterMap.IsUnderwater( Scene, point );

	protected override void OnDamaged( Component.IDamageable.DamageEvent damage )
	{
		INpcPart.Hurt( this, damage );

		var attacker = damage.Instigator;
		if ( _flinches.Length > 0 && _lastFlinch > 1 && Health > 0 )
		{
			_lastFlinch = 0;
			Flinch = Game.Random.FromArray( _flinches );
			FlinchSerial++;
		}
		if ( attacker.IsValid() && !Passive && GetDisposition( attacker ) != Disposition.Friendly )
			SetRelationship( attacker, Disposition.Hostile, priority: 10 );
		if ( Health >= 1 )
			NpcVoice.Say( this, Voice, VoiceLine.Pain );
		if ( !Ambient || !attacker.IsValid() || attacker == GameObject )
			return;

		_scaredOf = attacker;
		_sinceScared = 0;
		EndCurrentSchedule();
	}

	/// <summary>Passive walkers step away from whoever hurt them or anything they fear, make way, follow, wander a little and otherwise watch who is around.</summary>
	protected override BaseSchedule SelectSchedule()
	{
		if ( !Ambient )
			return null;

		var threat = _scaredOf.IsValid() && _sinceScared < 5 ? _scaredOf : Senses.FindNearestVisible( Disposition.Fearful );
		if ( threat.IsValid() )
		{
			NpcVoice.Say( this, Voice, VoiceLine.Fear, threat );
			var flee = GetSchedule<FleeSchedule>();
			flee.Source = threat;
			flee.PanicLevel = 0;
			return flee;
		}

		var pusher = Senses.GetPushingPlayer();
		if ( pusher.IsValid() )
		{
			var aside = GetSchedule<MoveAsideSchedule>();
			aside.Blocker = pusher;
			aside.Speed = PaceFor( false );
			return aside;
		}

		if ( Leader.IsValid() )
		{
			var follow = GetSchedule<FollowSchedule>();
			follow.Target = Leader;
			return follow;
		}

		if ( Game.Random.Float() < 0.15f )
		{
			var wander = GetSchedule<WanderSchedule>();
			wander.Radius = 160;
			return wander;
		}

		return GetSchedule<IdleSchedule>();
	}

	protected override void OnDamaging( Component.IDamageable.DamageEvent damage )
	{
		INpcPart.PreDamage( this, damage );
	}

	/// <summary>A model without a collision model (the gunship) leaves no ragdoll that can fall, so it drops as a box of its bounds.</summary>
	protected override GameObject CreateRagdoll()
	{
		// Dead while down: the ragdoll it lies as is the corpse.
		if ( _knockdown.IsValid() && _knockdown.ReleaseCorpse() is { } fallen )
			return fallen;

		foreach ( var behaviour in _behaviours )
		{
			if ( behaviour.CreateCorpse() is { } corpse )
				return corpse;
		}

		if ( !Renderer.IsValid() || Renderer.Model is null || Renderer.Model.Physics?.Parts.Count > 0 )
			return base.CreateRagdoll();

		var wreck = new GameObject( false, "Wreck" );
		wreck.Tags.Add( "ragdoll" );
		wreck.Tags.Add( "removable" );
		wreck.WorldTransform = Renderer.WorldTransform;
		var renderer = wreck.AddComponent<SkinnedModelRenderer>();
		renderer.CopyFrom( Renderer );
		renderer.UseAnimGraph = false;
		var bounds = Renderer.Model.Bounds;
		var box = wreck.AddComponent<BoxCollider>();
		box.Center = bounds.Center;
		box.Scale = bounds.Size;
		var body = wreck.AddComponent<Rigidbody>();
		body.Velocity = _body.IsValid() ? _body.Velocity : Vector3.Zero;
		wreck.Enabled = true;
		wreck.NetworkSpawn( true, null );
		return wreck;
	}

	protected override void OnDeath( Component.IDamageable.DeathEvent death )
	{
		// Before the ragdoll: a part may change the body it is made from
		INpcPart.Death( this, death );

		NpcVoice.SayDeath( this, Voice );
		base.OnDeath( death );
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => Npcs.FollowTooltip( Friendly || Passive, Leader );

	bool IPressable.CanPress( IPressable.Event e ) => Friendly || Passive;

	bool IPressable.Press( IPressable.Event e )
	{
		Follow( e.Source.GameObject );
		return true;
	}

	[Rpc.Host]
	void Follow( GameObject source )
	{
		if ( !(Friendly || Passive) || Npcs.FollowPlayer( source, WorldPosition ) is not { } player )
			return;

		Leader = Leader == player ? null : player;
		NpcVoice.Say( this, Voice, Leader.IsValid() ? VoiceLine.Follow : VoiceLine.Unfollow, player );
		EndCurrentSchedule();
	}

	protected override void OnDestroy()
	{
		_animation?.Dispose();
		base.OnDestroy();
	}
}

[Title( "Source Idle Animation" )]
[Category( "Source 1" )]
[Alias( "Source1.SourceIdleAnimation", "SourceIdleAnimation" )]
public sealed class IdleAnimation : Component
{
	[Property] public string Clip { get; set; } = "idle";
	AnimationPlayer _animation = new();

	protected override void OnUpdate()
	{
		if ( _animation.Ensure( GetComponentInChildren<SkinnedModelRenderer>(), [(Clip, true)] ) )
			_animation.Tick();
	}

	protected override void OnDestroy() => _animation?.Dispose();
}
