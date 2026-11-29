using Sandbox.Npcs.Layers;

namespace Source1;

[Hide]
public sealed class DoorNavigation : NavigationLayer
{
	[Property] public bool OpensDoors { get; set; }

	Vector3 _blockedStep, _target;

	public override void MoveTo( Vector3 target, float stopDistance = 10, float? speed = null, GameObject faceTarget = null )
	{
		if ( _blockedStep != Vector3.Zero && _target == target && CheckDoor( _blockedStep ) ) return;
		_blockedStep = Vector3.Zero;
		_target = target;
		base.MoveTo( target, stopDistance, speed, faceTarget );
	}

	/// <summary>
	/// A link the creature crosses with its own animations goes to its behaviours (see <see cref="ILedgeHandler"/>): a climb,
	/// a jump down, a leap across. The navigation only offers its custom-traversal hook for link types it doesn't know, so this
	/// listens to the agent's link entry itself. Claiming a link takes the body off this navigation, which completes the link
	/// before the navigation moves it; the creature paths on from the far end. Links nothing claims are crossed the
	/// navigation's own way.
	/// </summary>
	void OnLedgeLinkEnter()
	{
		if ( !Networking.IsHost || !Npc.IsValid() || !_listening.IsValid() || _listening.CurrentLinkTraversal is not { } traversal )
			return;
		var link = new LedgeLink( LedgeLink.KindOf( traversal.Type ), WorldPosition, traversal.LinkExitPosition );
		foreach ( var handler in Npc.GetComponents<ILedgeHandler>() )
			if ( handler.TraverseLink( link ) )
				return;
	}

	NavMeshAgent _listening;

	/// <summary>Listens on the creature's agent, once it has one; the navigation finds its agent only as it starts.</summary>
	void ListenForLinks()
	{
		var agent = Agent.IsValid() ? Agent : GetComponent<NavMeshAgent>();
		if ( _listening == agent )
			return;
		if ( _listening.IsValid() )
			_listening.LinkEnter -= OnLedgeLinkEnter;
		_listening = agent;
		if ( _listening.IsValid() )
			_listening.LinkEnter += OnLedgeLinkEnter;
	}

	protected override void OnStart()
	{
		base.OnStart();
		ListenForLinks();
	}

	protected override void OnEnabled()
	{
		base.OnEnabled();
		ListenForLinks();
	}

	protected override void OnDestroy()
	{
		if ( _listening.IsValid() )
			_listening.LinkEnter -= OnLedgeLinkEnter;
		_listening = null;
		base.OnDestroy();
	}

	/// <summary>Links of types the navigation doesn't know go to the behaviours as well.</summary>
	protected override bool OnCustomLinkTraversal( LinkTraversalState traversal )
	{
		if ( !Npc.IsValid() )
			return false;
		var link = new LedgeLink( LedgeLink.KindOf( traversal.Type ), traversal.Start, traversal.End );
		return Npc.GetComponents<ILedgeHandler>().Any( handler => handler.TraverseLink( link ) );
	}

	protected override void OnUpdate()
	{
		if ( Networking.IsHost )
			ListenForLinks();
		base.OnUpdate();
		if ( !Networking.IsHost || !Npc.IsValid() || !Agent.IsValid() || !Agent.IsNavigating || IsTraversingLink || Npc.IsAirborne ) return;
		var velocity = Agent.WishVelocity.WithZ( 0 );
		if ( velocity.IsNearlyZero() ) return;
		var step = velocity.Normal * Agent.Radius + velocity * Time.Delta;
		if ( CheckDoor( step ) )
		{
			_blockedStep = step;
			Agent.Stop();
		}
	}

	bool CheckDoor( Vector3 step )
	{
		var center = WorldPosition + Vector3.Up * (Agent.Height * 0.5f);
		var hit = Scene.Trace.Ray( center, center + step ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger" ).Run();
		if ( hit.GameObject?.GetComponentInParent<PropDoor>() is not { } door || door.State != PropDoor.DoorState.Closed ) return false;
		if ( OpensDoors && door.OpenForNpc( GameObject ) is { } delay )
		{
			HoldMovement( delay );
			return false;
		}
		return true;
	}
}
