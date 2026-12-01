namespace Source1.L4d2;

/// <summary>
/// Host-side: something the infected in reach go to instead of the survivors, such as a beeping pipe bomb or a bile jar's
/// splash. Each lure lasts as long as its object or <see cref="Duration"/>. The infected decide in their own behaviour;
/// see <see cref="CommonInfected.ChooseTarget"/>.
/// </summary>
[Hide]
public sealed class InfectedLure : Component
{
	/// <summary>What draws them: a pipe bomb outranks bile, which ranks with whoever is biled.</summary>
	public enum Kinds { Bile, PipeBomb }

	[Property] public Kinds Kind { get; set; }

	/// <summary>How far away the infected are drawn from.</summary>
	[Property] public float Range { get; set; } = 1500;

	/// <summary>Seconds the lure lasts; 0 for as long as its object.</summary>
	[Property] public float Duration { get; set; }

	TimeSince _age;

	protected override void OnStart() => _age = 0;

	protected override void OnFixedUpdate()
	{
		if ( Networking.IsHost && Duration > 0 && _age > Duration )
			Destroy();
	}

	/// <summary>Host: adds a lure at the object, for <paramref name="duration"/> seconds or as long as the object.</summary>
	public static InfectedLure Add( GameObject on, Kinds kind, float range, float duration = 0 )
	{
		var lure = on.AddComponent<InfectedLure>();
		lure.Kind = kind;
		lure.Flags |= ComponentFlags.NotNetworked;
		lure.Range = range;
		lure.Duration = duration;
		return lure;
	}

	/// <summary>The nearest lure of <paramref name="kind"/> whose reach takes in <paramref name="position"/>, or null.</summary>
	public static InfectedLure Nearest( Scene scene, Vector3 position, Kinds kind ) => scene.GetAllComponents<InfectedLure>()
		.Where( x => x.IsValid() && x.Active && x.Kind == kind && x.WorldPosition.Distance( position ) <= x.Range )
		.OrderBy( x => x.WorldPosition.DistanceSquared( position ) ).FirstOrDefault();
}
