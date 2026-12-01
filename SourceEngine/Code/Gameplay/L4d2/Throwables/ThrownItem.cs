namespace Source1.L4d2;

/// <summary>
/// A Left 4 Dead 2 thrown item in flight: Counter-Strike: Source's grenade box and bounce, which the game keeps, with the
/// item's own effect on it while it flies (a lit fuse, a burning rag) and an optional sound looping on it. Items that break
/// on whatever they hit do so through <see cref="Shatter"/>.
/// </summary>
public abstract class ThrownItem : Css.Grenade
{
	/// <summary>Seconds before <see cref="Css.Grenade"/>'s fuse runs out; items that break on impact never wait it out.</summary>
	protected override float Lifetime => 30;

	/// <summary>The particle system on the item while it flies, such as weapon_pipebomb_fuse.</summary>
	protected virtual string FlightEffect => null;

	/// <summary>The model attachment the flight effect burns at: the pipe bomb's fuse, the molotov's Wick. Its origin when unset.</summary>
	protected virtual string FlightAttachment => null;

	GameObject _flightAnchor;

	/// <summary>
	/// Where the flight effect burns: a point on the model at <see cref="FlightAttachment"/> (the wick's tip), else the model's origin,
	/// which for these items is inside them. Placed from the model's own attachment (model space, as the bones are given here): the
	/// renderer makes no attachment objects, and its posed attachment isn't ready as the item spawns.
	/// </summary>
	protected GameObject FlightAnchor
	{
		get
		{
			if ( _flightAnchor.IsValid() ) return _flightAnchor;
			if ( FlightAttachment is not { } name || !Visual.IsValid() || Renderer?.Model?.Attachments.All.FirstOrDefault( x => x.Name == name ) is not { } at ) return Visual;
			_flightAnchor = new GameObject( Visual, true, name );
			_flightAnchor.NetworkMode = NetworkMode.Never;
			_flightAnchor.LocalTransform = at.WorldTransform;
			return _flightAnchor;
		}
	}

	/// <summary>A sound script looped on the item while it flies, such as Molotov.Loop.</summary>
	protected virtual string FlightLoop => null;

	protected override string BounceSound => null;

	/// <summary>A sound script played once as the item leaves the hand, such as Molotov.Throw.</summary>
	protected virtual string ThrowSound => null;

	/// <summary>
	/// The item flies and lands on its model's own collision hull (the pipe bomb's cylinder, the bottles' shapes), tumbling and
	/// rolling as that shape does, as the game throws them as physics objects. It grips what it lands on and comes to rest, where a
	/// Counter-Strike grenade skids on. A model without a hull keeps the grenade's box.
	/// </summary>
	protected override bool TumblesFreely => Hull is not null;

	Model Hull => Model.Load( $"mount://{MountName}/{ModelPath}.vmdl" ) is { IsError: false, Physics.Parts.Count: > 0 } model ? model : null;

	protected override Collider CreateCollider( float halfSize )
	{
		if ( Hull is { } hull )
		{
			var shape = GameObject.AddComponent<ModelCollider>();
			shape.Model = hull;
			shape.Friction = 1;
			// Counter-Strike's grenade bounce (Css.Grenade), which the items keep.
			shape.Elasticity = 0.45f;
			return shape;
		}
		var box = base.CreateCollider( halfSize );
		box.Friction = 1;
		return box;
	}

	/// <summary>
	/// Thrown end over end with some twist, at the rates Counter-Strike spins its grenade's model (600 and up to 1200 degrees a
	/// second): here the body itself turns, so it lands and rolls as its shape lets it.
	/// </summary>
	protected override Vector3 Spin => TumblesFreely
		? WorldRotation.Right * 600f.DegreeToRadian() + WorldRotation.Up * Game.Random.Float( -1200, 1200 ).DegreeToRadian() * 0.5f
		: base.Spin;

	SoundHandle _loop;
	bool _shattered;

	/// <summary>
	/// How quickly a thrown item's spin dies away on its own. Its model's physics data brings a resting prop's rotational damping
	/// (the pipe bomb's: 8, stopping a tumble within a fraction of a second); in flight the item turns freely, and friction settles
	/// it where it lands.
	/// </summary>
	const float FlightAngularDamping = 0.5f;

	protected override void OnStart()
	{
		base.OnStart();
		if ( TumblesFreely && GetComponent<Rigidbody>() is { } body )
		{
			body.AngularDamping = FlightAngularDamping;
			if ( body.PhysicsBody is { } physics ) physics.AngularDamping = FlightAngularDamping;
		}
		if ( !Application.IsDedicatedServer && ThrowSound is { } name && Sounds.Sound( name, MountName ) is { } sound )
			GameObject.PlaySound( sound );
	}

	protected override void AttachTrail( Vector3 tail )
	{
		base.AttachTrail( tail );
		if ( FlightEffect is { } effect )
			MountedEffects.Attach( effect, FlightAnchor, MountName );
		if ( FlightLoop is { } loop && Sounds.Sound( loop, MountName ) is { } sound )
			_loop = GameObject.PlaySound( sound );
	}

	protected override void OnDestroy()
	{
		if ( _loop.IsValid() ) _loop.Stop();
		base.OnDestroy();
	}

	/// <summary>Host, once: the item breaks where it struck, against the surface's normal.</summary>
	protected virtual void OnShatter( Vector3 position, Vector3 normal ) { }

	/// <summary>Host: breaks the item, once, and removes it.</summary>
	protected void Shatter( Vector3 position, Vector3 normal )
	{
		if ( _shattered ) return;
		_shattered = true;
		OnShatter( position, normal );
		GameObject.Destroy();
	}

	/// <summary>The thrower, for damage credit: whoever threw the item, or the item itself.</summary>
	protected GameObject Thrower => Attacker.IsValid() ? Attacker : GameObject;
}
