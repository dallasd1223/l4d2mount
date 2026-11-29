namespace Source1;

/// <summary>A navmesh link a creature is about to cross: a ledge to climb, a drop, a gap or a ladder, from one end to the other.</summary>
public readonly record struct LedgeLink( LedgeLink.Kinds Kind, Vector3 Start, Vector3 End )
{
	public enum Kinds { Jump, Drop, Climb, Ladder, Other }

	/// <summary>How far the far end is above the near one; negative for a drop.</summary>
	public float Height => End.z - Start.z;

	/// <summary>The kind of a navmesh link type, as the navmesh's link generation tags it.</summary>
	public static Kinds KindOf( Sandbox.Engine.Resources.NavMeshLinkType type ) =>
		type is null ? Kinds.Other
		: type == Sandbox.Engine.Resources.NavMeshLinkType.Drop ? Kinds.Drop
		: type == Sandbox.Engine.Resources.NavMeshLinkType.Climb ? Kinds.Climb
		: type == Sandbox.Engine.Resources.NavMeshLinkType.Ladder ? Kinds.Ladder
		: type == Sandbox.Engine.Resources.NavMeshLinkType.Jump ? Kinds.Jump : Kinds.Other;
}

/// <summary>
/// Something that crosses navmesh links itself, with its own animations: <see cref="CreatureBehaviour"/> climbs ledges,
/// jumps down drops and leaps gaps with its creature's sequences. Asked by the creature's navigation as it reaches a link.
/// </summary>
public interface ILedgeHandler
{
	/// <summary>Host: cross the link; true if this does, which takes the body off the navigation until it is across.</summary>
	bool TraverseLink( LedgeLink link ) => false;
}
