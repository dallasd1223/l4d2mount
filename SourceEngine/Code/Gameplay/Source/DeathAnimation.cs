using System;

namespace Source1;

/// <summary>
/// A corpse that plays its death sequence and then falls as a ragdoll from the pose it ended in, as Source's
/// ACT_DIERAGDOLL hand-off does. Every client plays the sequence; the host makes the ragdoll. Without a sequence
/// it falls at once. Its AE_HIT_* events (Left 4 Dead's body impacts) throw blood from the body part they name.
/// While it plays it can be shot: any hit cuts the sequence short and knocks the body down along the shot.
/// </summary>
[Title( "Source Death Animation" )]
[Category( "Source 1" )]
public sealed class DeathAnimation : Component, Component.IDamageable
{
	const string KeepCorpses = "sandbox.keepcorpses.npcs";

	/// <summary>A hit pushes the body part it lands on with this impulse per point of damage, as a zombie's gibs are.</summary>
	const float ForcePerDamage = 100;
	const float MaxPushSpeed = 1500;

	[Property] public SkinnedModelRenderer Renderer { get; set; }

	/// <summary>The death sequence; empty falls straight away.</summary>
	[Property, Sync( SyncFlags.FromHost )] public string Clip { get; set; }

	/// <summary>The particle system thrown at body impacts, from <see cref="MountName"/>.</summary>
	[Property] public string BloodEffect { get; set; }
	[Property] public string MountName { get; set; }

	/// <summary>How long the corpse lasts, unless the server keeps corpses.</summary>
	[Property] public float Lifetime { get; set; } = 30;

	/// <summary>A push given to the ragdoll when it falls, such as from the blast that killed it.</summary>
	[Property] public Vector3 FallVelocity { get; set; }

	AnimationPlayer _animation;
	bool _fallen;

	// The sequence's own ground motion, which the host walks the corpse along: where it started, how long it has played,
	// and the speed it was last moving at, which the ragdoll keeps.
	Transform? _start;
	float _time;
	Vector3 _rootVelocity;

	ModelHitboxes _hitboxes;
	DamageInfo? _knockdown;

	protected override void OnStart()
	{
		if ( Networking.IsHost && ConsoleSystem.GetValue( KeepCorpses )?.ToBool() != true )
			Invoke( Lifetime, DestroyGameObject );

		// Shots find the body by its hitboxes while it plays; the ragdoll's own bodies take over once it falls.
		if ( !_fallen && Renderer.IsValid() && !string.IsNullOrEmpty( Clip ) )
		{
			_hitboxes = AddComponent<ModelHitboxes>();
			_hitboxes.Renderer = Renderer;
			_hitboxes.Target = GameObject;
		}
	}

	/// <summary>Host: a hit while the death plays cuts it short; the body falls from where it is, pushed along the shot.</summary>
	public void OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || _fallen || damage.Damage <= 0 )
			return;
		_knockdown = damage;
		Fall();
	}

	protected override void OnUpdate()
	{
		if ( _fallen || !Renderer.IsValid() || Renderer.Model is null )
			return;

		if ( string.IsNullOrEmpty( Clip ) || !Renderer.Model.AnimationClips().ContainsKey( Clip ) )
		{
			if ( Networking.IsHost ) Fall();
			return;
		}

		if ( _animation is null )
		{
			_animation = new AnimationPlayer();
			_animation.EventFired += OnEvent;
		}

		if ( !_animation.Ensure( Renderer, [(Clip, false)], Clip ) )
			return;

		_animation.Play( Clip );
		_animation.Tick();
		if ( !Networking.IsHost )
			return;

		FollowRootMotion();
		if ( !_fallen && _animation is not null && _animation.Finished )
			Fall();
	}

	/// <summary>
	/// Host: the corpse travels as the death sequence does, from where it died, along its authored path; the clips play
	/// in place, so without this a running death stumbles on the spot. It keeps to the floor and stops at walls.
	/// </summary>
	void FollowRootMotion()
	{
		_start ??= WorldTransform;
		_time += Time.Delta;
		var sequence = ModelSequences.Of( Renderer.Model ).Get( Clip );
		var duration = Renderer.Model.AnimationClips().TryGetValue( Clip, out var clip ) ? clip.Duration : 0;
		if ( sequence is null || duration <= 0 || Time.Delta <= 0 )
			return;

		var (travelled, yaw) = SequenceMotion.Travelled( sequence, _time / duration );
		var start = _start.Value;
		var from = WorldPosition;
		var target = SequenceMotion.Step( GameObject, from, start.Position + start.Rotation * travelled, out var grounded );
		WorldPosition = target;
		WorldRotation = start.Rotation * Rotation.FromYaw( yaw );
		_rootVelocity = (target - from) / Time.Delta;
		// Staggered off a ledge, it goes over limp.
		if ( !grounded )
			Fall();
	}

	/// <summary>
	/// Host: falls at once from <paramref name="pose"/>, the renderer of the body that just died, for a death without a
	/// sequence. The corpse's own renderer has never been posed: a ragdoll seeded from it would start in the reference pose.
	/// </summary>
	public void FallFrom( SkinnedModelRenderer pose )
	{
		if ( !_fallen ) Fall( pose );
	}

	/// <summary>
	/// Host: as <see cref="FallFrom(SkinnedModelRenderer)"/>, the killing <paramref name="impact"/> also knocking the body part it
	/// hit along its line, <paramref name="forcePerDamage"/> per point of damage (the default when null).
	/// </summary>
	public void FallFrom( SkinnedModelRenderer pose, DamageInfo impact, float? forcePerDamage = null )
	{
		if ( _fallen ) return;
		_knockdown = impact;
		_impactForce = forcePerDamage;
		Fall( pose );
	}

	float? _impactForce;

	/// <summary>Host: the body leaves the animation and falls under physics from where it is.</summary>
	void Fall( SkinnedModelRenderer pose = null )
	{
		_fallen = true;
		_animation?.Dispose();
		_animation = null;

		// The ragdoll gets a renderer of its own, seeded with the pose and motion the death sequence ended in, or the
		// body it died as; built on the animated renderer, it would start from the model's reference pose.
		var animated = Renderer;
		if ( !pose.IsValid() || !pose.SceneModel.IsValid() ) pose = animated;
		var ragdoll = AddComponent<SkinnedModelRenderer>();
		ragdoll.CopyFrom( animated );
		ragdoll.UseAnimGraph = false;
		var physics = AddComponent<ModelPhysics>( false );
		physics.Model = animated.Model;
		physics.Renderer = ragdoll;
		physics.Enabled = true;
		physics.CopyBonesFrom( pose, true );
		Renderer = ragdoll;
		animated.Destroy();
		// The bones' own motion is copied above; the body as a whole keeps the speed the sequence was carrying it at.
		var bodies = physics.Bodies.Where( x => x.Component.IsValid() ).Select( x => x.Component ).ToArray();
		var push = FallVelocity + _rootVelocity.WithZ( 0 );
		if ( push != Vector3.Zero )
		{
			foreach ( var body in bodies )
				body.Velocity += push;
		}

		// A shot that cut the death short knocks the part it hit along its line.
		if ( _knockdown is { } hit && bodies.Length > 0 )
		{
			var direction = (hit.Position - hit.Origin).Normal;
			var struck = bodies.MinBy( body => body.WorldPosition.DistanceSquared( hit.Position ) );
			var impulse = direction * hit.Damage * (_impactForce ?? ForcePerDamage);
			if ( struck.Mass > 0 )
				impulse = impulse.ClampLength( MaxPushSpeed * struck.Mass );
			struck.ApplyImpulseAt( hit.Position, impulse );
		}

		_hitboxes?.Destroy();
		_hitboxes = null;
		Network.Refresh();
	}

	void OnEvent( SourceModelSequenceData.Event e )
	{
		if ( e.Name?.StartsWith( "AE_HIT_", StringComparison.Ordinal ) != true || string.IsNullOrEmpty( BloodEffect ) )
			return;

		var bone = BodyPart( e.Name );
		var at = bone is not null && Renderer.SceneModel.IsValid() ? Renderer.SceneModel.GetBoneWorldTransform( bone ).Position : Renderer.WorldPosition + Vector3.Up * 36;
		MountedEffects.Spawn( BloodEffect, new Transform( at, Rotation.LookAt( Vector3.Up ) ), MountName );
	}

	/// <summary>The ValveBiped bone an AE_HIT_* event names, such as AE_HIT_HEAD_FRONT or AE_HIT_ARM_LEFT_SEVERED.</summary>
	static string BodyPart( string name )
	{
		var left = name.Contains( "_LEFT" );
		var side = left ? "L" : "R";
		if ( name.Contains( "_HEAD" ) ) return "ValveBiped.Bip01_Head1";
		if ( name.Contains( "_ARM" ) ) return $"ValveBiped.Bip01_{side}_Forearm";
		if ( name.Contains( "_SHOULDER" ) ) return $"ValveBiped.Bip01_{side}_UpperArm";
		if ( name.Contains( "_LEG" ) ) return $"ValveBiped.Bip01_{side}_Calf";
		if ( name.Contains( "_CHEST" ) || name.Contains( "_BACK_UPPER" ) ) return "ValveBiped.Bip01_Spine2";
		if ( name.Contains( "_STOMACH" ) || name.Contains( "_BACK_LOWER" ) ) return "ValveBiped.Bip01_Spine";
		return "ValveBiped.Bip01_Spine1";
	}

	protected override void OnDestroy() => _animation?.Dispose();
}
