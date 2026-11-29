using System;
using System.Runtime.CompilerServices;
using Sandbox.Npcs;

namespace Source1;

/// <summary>
/// What a creature does about falling, from its behaviours: <see cref="CreatureBehaviour"/> implements it, so every
/// mounted creature (the common, uncommon and special infected alike) answers for itself.
/// </summary>
public interface IKnockdownHandler
{
	/// <summary>False while the body leaves the ground on purpose, such as a climb or a leap: no fall then.</summary>
	bool AllowsFall => true;

	/// <summary>The sequences to get up with, lying face up or face down. None, and the creature stands where it lands.</summary>
	IEnumerable<string> GetUpClips( bool faceUp ) => [];

	/// <summary>Host: the body has gone limp; stop whatever it was doing.</summary>
	void OnKnockedDown() { }

	/// <summary>Host: dress the ragdoll as the creature, such as with its colours.</summary>
	void OnRagdolled( GameObject ragdoll, SkinnedModelRenderer renderer ) { }

	/// <summary>Host: the creature is back where its ragdoll lies, lined up with the get-up; play it.</summary>
	void OnGettingUp( string clip ) { }

	/// <summary>Host: falling on its feet, a drop short of a ragdoll; play the fall.</summary>
	void OnDropping() { }

	/// <summary>Host: landed on its feet; play the landing, hard from higher up.</summary>
	void OnLanded( bool hard ) { }
}

/// <summary>
/// Lets a creature fall. When the floor goes from under it (a shove off a ledge, the ground blown away, a leap off a roof),
/// it drops. A drop within <see cref="RagdollDepth"/> is fallen on its feet, under gravity, and landed, hard from higher up.
/// A deeper one, or a blast, makes the body a live ragdoll that keeps the speed it had. The creature stays alive: a hit on the ragdoll still hurts it, and if it dies
/// down there the ragdoll is its corpse. Once the ragdoll has come to rest on the ground, the creature stands back up where
/// it lies. It turns and places itself so its get-up sequence starts over the fallen body, then plays the get-up its
/// behaviours choose for lying face up or face down. While it is down, nothing else of the creature runs.
/// </summary>
[Title( "Source Knockdown" )]
[Category( "Source 1" )]
public sealed class Knockdown : Component
{
	const string KeepCorpses = "sandbox.keepcorpses.npcs";
	static readonly string[] Ignored = ["trigger", "ragdoll", "npc", "player", "debris"];

	/// <summary>The creature's renderer: the body the ragdoll is made from, hidden while it is down.</summary>
	[Property] public SkinnedModelRenderer Renderer { get; set; }

	/// <summary>Nothing under the feet this deep, on the floor or the navmesh, and the body drops: past a step down.</summary>
	[Property] public float FallDepth { get; set; } = 24;

	/// <summary>A drop deeper than this is fallen limp, as a ragdoll; shallower, on its feet.</summary>
	[Property] public float RagdollDepth { get; set; } = 128;

	/// <summary>A drop deeper than this lands hard.</summary>
	[Property] public float HardLandingDepth { get; set; } = 72;

	/// <summary>Whether the body is falling on its feet now.</summary>
	public bool IsDropping => _dropping;

	/// <summary>How long a body must lie still before it gets up, and the longest it stays down, in seconds.</summary>
	[Property] public float SettleTime { get; set; } = 0.5f;
	[Property] public float MaxDownTime { get; set; } = 10;

	/// <summary>A body moving slower than this counts as still.</summary>
	[Property] public float RestSpeed { get; set; } = 30;

	/// <summary>How long a corpse left by a death while down lasts, unless the server keeps corpses.</summary>
	[Property] public float CorpseLifetime { get; set; } = 30;

	/// <summary>Whether the body is a ragdoll now.</summary>
	[Sync( SyncFlags.FromHost )] public bool IsDown { get; private set; }

	/// <summary>The ragdoll while down.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject Ragdoll { get; private set; }

	BaseNpc Npc => GetComponent<BaseNpc>();
	IEnumerable<IKnockdownHandler> Handlers => GetComponents<IKnockdownHandler>();

	Vector3 _lastPosition;
	Vector3 _velocity;
	float _airborne;
	TimeSince _down;
	float _still;
	// The pelvis's own axes that point forward and up out of the body, from the pose before it fell.
	Vector3 _pelvisFront = Vector3.Forward, _pelvisUp = Vector3.Up;
	readonly List<Component> _suspended = [];

	protected override void OnStart() => _lastPosition = WorldPosition;

	protected override void OnUpdate()
	{
		// Every peer hides the body while its ragdoll stands in for it.
		if ( Renderer.IsValid() && Renderer.SceneModel.IsValid() && Renderer.SceneModel.RenderingEnabled == IsDown )
			Renderer.SceneModel.RenderingEnabled = !IsDown;

		if ( !Networking.IsHost || Time.Delta <= 0 )
			return;

		var position = WorldPosition;
		_velocity = Vector3.Lerp( _velocity, (position - _lastPosition) / Time.Delta, 0.5f );
		_lastPosition = position;

		if ( IsDown )
			UpdateDown();
		else if ( _dropping )
			UpdateDrop();
		else if ( CanFall && !Grounded() )
		{
			_airborne += Time.Delta;
			if ( _airborne > 0.05f )
				Drop( _velocity.WithZ( MathF.Min( _velocity.z, 0 ) ) );
		}
		else _airborne = 0;
	}

	bool _dropping;
	Vector3 _dropVelocity;
	float _dropTop;

	/// <summary>
	/// Host: the body leaves the ground at <paramref name="velocity"/>: a step off a ledge, a leap down. Deeper than
	/// <see cref="RagdollDepth"/> below, it falls limp; otherwise it falls on its feet and lands.
	/// </summary>
	public void Drop( Vector3 velocity )
	{
		if ( !Networking.IsHost || IsDown || _dropping )
			return;
		var below = SequenceMotion.Floor( GameObject, WorldPosition, 8192 );
		if ( below is null || WorldPosition.z - below.Value.z > RagdollDepth )
		{
			Fall( velocity );
			return;
		}
		_dropping = true;
		_dropVelocity = velocity;
		_dropTop = WorldPosition.z;
		foreach ( var handler in Handlers )
			handler.OnDropping();
	}

	/// <summary>Host: falling on its feet, under gravity, stopped by walls, until it lands.</summary>
	void UpdateDrop()
	{
		_dropVelocity += Vector3.Down * Gravity * Time.Delta;
		var from = WorldPosition;
		var to = from + _dropVelocity * Time.Delta;
		var raise = Vector3.Up * SequenceMotion.StepHeight;
		var wall = Scene.Trace.Ray( from + raise, to.WithZ( from.z ) + raise ).Radius( 8 ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( Ignored ).Run();
		if ( wall.Hit )
		{
			to = to.WithX( from.x ).WithY( from.y );
			_dropVelocity = _dropVelocity.WithX( 0 ).WithY( 0 );
		}
		var floor = Scene.Trace.Ray( from.WithX( to.x ).WithY( to.y ) + Vector3.Up, to ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( Ignored ).Run();
		if ( floor.Hit && _dropVelocity.z <= 0 )
		{
			WorldPosition = floor.EndPosition;
			_dropping = false;
			_airborne = 0;
			GetComponent<NavMeshAgent>()?.SetAgentPosition( floor.EndPosition );
			var hard = _dropTop - floor.EndPosition.z > HardLandingDepth;
			foreach ( var handler in Handlers )
				handler.OnLanded( hard );
			return;
		}
		WorldPosition = to;
		// Further than it could fall on its feet, such as off the far side of what it meant to land on: it goes limp.
		if ( _dropTop - to.z > RagdollDepth )
		{
			_dropping = false;
			Fall( _dropVelocity );
		}
	}

	/// <summary>sv_gravity, as the scene has it.</summary>
	float Gravity => MathF.Max( Scene.PhysicsWorld.Gravity.Length, 1 );

	/// <summary>
	/// Whether the body is on its own feet to fall from: alive, not held, not crossing a navmesh link (the navigation, or a
	/// climb or a jump down, carries it then) and not leaving the ground on purpose.
	/// </summary>
	bool CanFall => Npc is { } npc && npc.Health > 0 && !npc.PhysicsCarrier.IsValid() && Renderer.IsValid()
		&& Renderer.Model?.Physics?.Parts.Count > 0 && npc.Movement is not Sandbox.Npcs.Layers.NavigationLayer { IsTraversingLink: true }
		&& Handlers.All( x => x.AllowsFall );

	/// <summary>
	/// Floor within <see cref="FallDepth"/> under the feet, or the navmesh there: navigation keeps a walking body on the navmesh,
	/// which bridges steps and stair edges the floor trace would find a gap at.
	/// </summary>
	bool Grounded()
	{
		if ( SequenceMotion.Floor( GameObject, WorldPosition, FallDepth ) is not null )
			return true;
		return Scene.NavMesh?.GetClosestPoint( WorldPosition, 16 ) is { } mesh && MathF.Abs( mesh.z - WorldPosition.z ) <= FallDepth;
	}

	/// <summary>Host: knocks the creature down at once, such as by a blast, with the body thrown at <paramref name="velocity"/>.</summary>
	public void Fall( Vector3 velocity )
	{
		if ( !Networking.IsHost || IsDown || !Renderer.IsValid() || Renderer.Model is null )
			return;

		var ragdoll = new GameObject( false, "Knocked down" );
		ragdoll.Tags.Add( "ragdoll" );
		ragdoll.WorldTransform = Renderer.WorldTransform;
		var renderer = ragdoll.AddComponent<SkinnedModelRenderer>();
		renderer.CopyFrom( Renderer );
		renderer.UseAnimGraph = false;
		var physics = ragdoll.AddComponent<ModelPhysics>( false );
		physics.Model = Renderer.Model;
		physics.Renderer = renderer;
		physics.Enabled = true;
		physics.CopyBonesFrom( Renderer, true );
		foreach ( var body in physics.Bodies.Where( x => x.Component.IsValid() ) )
			body.Component.Velocity += velocity;
		ragdoll.AddComponent<KnockdownBody>().Owner = this;
		foreach ( var handler in Handlers )
			handler.OnRagdolled( ragdoll, renderer );
		ragdoll.Enabled = true;
		ragdoll.NetworkSpawn( true, null );

		// Which way the pelvis faces and points up, from the standing pose, to read how the body lies when it lands.
		if ( Pelvis( Renderer ) is { } pelvis )
		{
			_pelvisFront = pelvis.Rotation.Inverse * WorldRotation.Forward;
			_pelvisUp = pelvis.Rotation.Inverse * Vector3.Up;
		}

		// The creature's own colliders and hitboxes would stand in the air where it fell from.
		_suspended.Clear();
		foreach ( var part in GetComponentsInChildren<Component>().Where( x => x is Collider or ModelHitboxes or NavMeshAgent && x.Enabled ) )
		{
			part.Enabled = false;
			_suspended.Add( part );
		}

		Ragdoll = ragdoll;
		IsDown = true;
		_down = 0;
		_still = 0;
		foreach ( var handler in Handlers )
			handler.OnKnockedDown();
	}

	void UpdateDown()
	{
		if ( !Ragdoll.IsValid() || Ragdoll.GetComponent<ModelPhysics>() is not { } physics )
		{
			Recover( null );
			return;
		}

		var bodies = physics.Bodies.Where( x => x.Component.IsValid() ).Select( x => x.Component ).ToArray();
		var pelvis = PelvisBody( physics ) ?? bodies.FirstOrDefault();
		if ( pelvis is null )
		{
			Recover( null );
			return;
		}

		// The creature keeps to its body, for its senses, its voice and anything that tracks it.
		WorldPosition = SequenceMotion.Floor( Ragdoll, pelvis.WorldPosition, 64 ) ?? pelvis.WorldPosition;

		var resting = bodies.All( x => x.Velocity.Length < RestSpeed ) && SequenceMotion.Floor( Ragdoll, pelvis.WorldPosition, 24 ) is not null;
		_still = resting ? _still + Time.Delta : 0;
		if ( _still >= SettleTime || _down > MaxDownTime )
			Recover( pelvis.WorldTransform );
	}

	/// <summary>Host: up again, lined up over the ragdoll, which goes.</summary>
	void Recover( Transform? pelvis )
	{
		var clip = (string)null;
		if ( pelvis is { } lying )
		{
			// Face up when the belly looks at the sky; the body's length runs from the pelvis toward the head.
			var faceUp = (lying.Rotation * _pelvisFront).z > 0;
			var axis = (lying.Rotation * _pelvisUp).WithZ( 0 );
			var choices = Handlers.SelectMany( x => x.GetUpClips( faceUp ) ).Where( x => x is not null ).ToArray();
			if ( choices.Length == 0 ) choices = Handlers.SelectMany( x => x.GetUpClips( !faceUp ) ).Where( x => x is not null ).ToArray();
			clip = choices.Length > 0 ? Game.Random.FromArray( choices ) : null;

			var ground = SequenceMotion.Floor( Ragdoll, lying.Position, 64 ) ?? lying.Position;
			var yaw = axis.LengthSquared > 0.01f ? Rotation.LookAt( axis ).Yaw() : WorldRotation.Yaw();
			var offset = Vector3.Zero;
			if ( clip is not null && PoseSampler.At( Renderer.Model, clip, 0 ) is { } start )
			{
				// Turn so the get-up's body lies along the fallen one, and step so its pelvis is over the fallen pelvis.
				var along = (start.Head - start.Pelvis).WithZ( 0 );
				yaw -= along.LengthSquared > 0.01f ? Rotation.LookAt( along ).Yaw() : 0;
				offset = Rotation.FromYaw( yaw ) * start.Pelvis.WithZ( 0 );
			}
			WorldPosition = ground - offset;
			WorldRotation = Rotation.FromYaw( yaw );
		}

		_dropping = false;
		foreach ( var part in _suspended.Where( x => x.IsValid() ) )
			part.Enabled = true;
		_suspended.Clear();
		_lastPosition = WorldPosition;
		_velocity = Vector3.Zero;
		_airborne = 0;
		Ragdoll?.Destroy();
		Ragdoll = null;
		IsDown = false;
		if ( clip is not null )
			foreach ( var handler in Handlers )
				handler.OnGettingUp( clip );
	}

	/// <summary>
	/// Host, as the creature dies while down: its ragdoll, released to lie as the corpse. Null when it is not down.
	/// </summary>
	public GameObject ReleaseCorpse()
	{
		if ( !IsDown || !Ragdoll.IsValid() )
			return null;
		var corpse = Ragdoll;
		corpse.GetComponent<KnockdownBody>()?.Destroy();
		corpse.Name = "Corpse";
		corpse.Tags.Add( "removable" );
		if ( ConsoleSystem.GetValue( KeepCorpses )?.ToBool() != true )
			corpse.AddComponent<TemporaryEffect>().DestroyAfterSeconds = CorpseLifetime;
		Ragdoll = null;
		return corpse;
	}

	protected override void OnDestroy()
	{
		// A creature removed while down takes its ragdoll with it, unless that became its corpse.
		if ( Networking.IsHost && Ragdoll.IsValid() && Ragdoll.GetComponent<KnockdownBody>().IsValid() )
			Ragdoll.Destroy();
	}

	static Transform? Pelvis( SkinnedModelRenderer renderer )
	{
		var bone = renderer.Model?.Bones.AllBones.FirstOrDefault( x => x.Name.Contains( "Pelvis", StringComparison.OrdinalIgnoreCase ) );
		return bone is not null && renderer.SceneModel.IsValid() ? renderer.SceneModel.GetBoneWorldTransform( bone.Index ) : null;
	}

	static Rigidbody PelvisBody( ModelPhysics physics ) => physics.Bodies.Where( x => x.Component.IsValid() )
		.FirstOrDefault( x => x.Component.GameObject.Name.Contains( "Pelvis", StringComparison.OrdinalIgnoreCase ) ).Component;
}

/// <summary>A knocked-down creature's ragdoll: hits on it hurt the creature.</summary>
[Title( "Source Knockdown Body" )]
[Category( "Source 1" )]
public sealed class KnockdownBody : Component, Component.IDamageable
{
	public Knockdown Owner { get; set; }

	public void OnDamage( in DamageInfo damage )
	{
		if ( Networking.IsHost && Owner.IsValid() && Owner.GetComponent<BaseNpc>() is IDamageable npc )
			npc.OnDamage( damage );
	}
}
