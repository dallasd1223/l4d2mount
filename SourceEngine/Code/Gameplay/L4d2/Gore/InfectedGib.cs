using System;

namespace Source1.L4d2;

/// <summary>
/// A severed part of an infected (models/infected/limbs: an arm, a leg, pieces of a head), thrown free as the client's gibs are
/// (C_Infected::EmitGibs). It starts posed exactly where the part was on the body, its bones copied from it, and flies off along
/// the blow at z_infected_gib_min_speed to z_infected_gib_max_speed, spun by z_gib_spread_torque. The first hard landing splats
/// blood (Flesh_Bloody.ImpactHard, a Blood decal). It lasts z_gib_despawn_time; past cl_ragdoll_maxcount_gib the oldest go first.
/// </summary>
[Hide]
public sealed class InfectedGib : Component, Component.ICollisionListener
{
	/// <summary>z_infected_gib_min_speed and z_infected_gib_max_speed.</summary>
	public const float MinSpeed = 300, MaxSpeed = 500;
	/// <summary>z_gib_spread_torque, as degrees a second.</summary>
	const float SpreadTorque = 150;
	/// <summary>z_gib_despawn_time.</summary>
	const float DespawnTime = 10;
	/// <summary>cl_ragdoll_maxcount_gib.</summary>
	const int MaxGibs = 30;

	static readonly LinkedList<GameObject> Live = new();

	string _mount;
	/// <summary>How many blood decals a gib leaves as it bounces. Approximation: Source's gib count isn't recovered for these.</summary>
	const int BloodSplats = 3;
	int _splats;
	TimeSince _sinceSplat = 1;
	TimeSince _age;

	/// <summary>Throws a gib of <paramref name="model"/> (a name in models/infected/limbs) off <paramref name="body"/>, on this client.</summary>
	public static GameObject Throw( SkinnedModelRenderer body, string mount, string model, Vector3 direction )
	{
		if ( Application.IsDedicatedServer || !body.IsValid() ) return null;
		var resource = Model.Load( $"mount://{mount}/models/infected/limbs/{model}.mdl.vmdl" );
		if ( resource is null || resource.IsError ) return null;

		while ( Live.Count >= MaxGibs )
		{
			var oldest = Live.First.Value;
			Live.RemoveFirst();
			if ( oldest.IsValid() ) oldest.Destroy();
		}

		var go = new GameObject( false, $"Gib {model}" );
		go.NetworkMode = NetworkMode.Never;
		go.Tags.Add( "debris", "removable" );
		go.WorldTransform = body.WorldTransform;
		var renderer = go.AddComponent<SkinnedModelRenderer>();
		renderer.Model = resource;
		renderer.UseAnimGraph = false;
		var gib = go.AddComponent<InfectedGib>();
		gib._mount = mount;
		go.Enabled = true;

		var speed = Game.Random.Float( MinSpeed, MaxSpeed );
		var throwVelocity = (direction.Normal + Vector3.Up * 0.35f + Vector3.Random * 0.25f).Normal * speed;
		var spin = Vector3.Random * SpreadTorque.DegreeToRadian() * 4;
		// A piece whose physics is one hull on no bone (the pieces of a head) has no bones to pose and no ragdoll to build: it is
		// set whole where its part is on the body and flies as one rigid body. Its deepest bone the body has goes onto that bone as
		// the body has it now; its hull, given in that bone's frame, is set there on the piece.
		var rigid = resource.Physics is { Parts.Count: > 0 } parts && parts.Parts.All( x => string.IsNullOrEmpty( x.BoneName ) );
		if ( rigid )
		{
			var anchor = resource.Bones.AllBones.Reverse().FirstOrDefault( b => body.TryGetBoneTransform( b.Name, out _ ) );
			if ( anchor is not null && body.TryGetBoneTransform( anchor.Name, out var now ) )
			{
				// The gib's bones are given in its model space.
				var rest = anchor.LocalTransform;
				var rotation = now.Rotation * rest.Rotation.Inverse;
				go.WorldTransform = new Transform( now.Position - rotation * rest.Position, rotation );
			}
			var holder = new GameObject( go, true, "Hull" );
			holder.LocalTransform = anchor?.LocalTransform ?? global::Transform.Zero;
			var hull = holder.AddComponent<ModelCollider>();
			hull.Model = resource;
			var rigidbody = go.AddComponent<Rigidbody>();
			rigidbody.Velocity = throwVelocity;
			rigidbody.AngularVelocity = spin;
		}
		else if ( resource.Physics is { Parts.Count: > 0 } )
		{
			var physics = go.AddComponent<ModelPhysics>( false );
			physics.Model = resource;
			physics.Renderer = renderer;
			physics.Enabled = true;
			physics.CopyBonesFrom( body, true );
			foreach ( var part in physics.Bodies.Where( x => x.Component.IsValid() ) )
			{
				part.Component.Velocity = throwVelocity;
				part.Component.AngularVelocity = spin;
			}
		}
		else
		{
			// No physics of its own: a box the size of the part.
			var bounds = resource.Bounds;
			var box = go.AddComponent<BoxCollider>();
			box.Center = bounds.Center;
			box.Scale = bounds.Size;
			var rigidbody = go.AddComponent<Rigidbody>();
			rigidbody.Velocity = throwVelocity;
			rigidbody.AngularVelocity = spin;
		}

		Live.AddLast( go );
		return go;
	}

	protected override void OnStart() => _age = 0;

	protected override void OnUpdate()
	{
		if ( _age > DespawnTime ) GameObject.Destroy();
	}

	protected override void OnDestroy() => Live.Remove( GameObject );

	/// <summary>
	/// A hard landing on the world splats blood where it hits, as Source's bouncing gibs leave a blood decal at each bounce
	/// while they have any left (CGib::m_cBloodDecals): <see cref="BloodSplats"/> of them, the first with the wet slap. Bodies,
	/// players, ragdolls and other gibs don't count.
	/// </summary>
	public void OnCollisionStart( Collision collision )
	{
		var other = collision.Other.GameObject;
		if ( _splats >= BloodSplats || _sinceSplat < 0.15f || collision.Contact.Speed.Length < 120 || !other.IsValid() ) return;
		if ( other.Tags.HasAny( "npc", "player", "ragdoll", "debris" ) || other.GetComponentInParent<Sandbox.Npcs.BaseNpc>() is not null ) return;
		_sinceSplat = 0;
		if ( _splats++ == 0 && Sounds.Sound( "Flesh_Bloody.ImpactHard", _mount ) is { } sound ) Sound.Play( sound, collision.Contact.Point );
		// The surface faces the gib, whichever way the contact's normal was given.
		var normal = collision.Contact.Normal;
		var center = collision.Self.Body?.MassCenter ?? collision.Self.GameObject.WorldPosition;
		if ( Vector3.Dot( normal, center - collision.Contact.Point ) < 0 ) normal = -normal;
		InfectedWounds.BloodDecal( other, collision.Contact.Point, normal, _mount );
	}
}
