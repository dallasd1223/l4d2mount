namespace Source1.L4d2;

/// <summary>A shove landing on something.</summary>
/// <param name="Shover">Who shoved.</param>
/// <param name="Origin">Where the shove came from: the shover's eyes.</param>
/// <param name="Direction">The way the shove pushes, level, from the shover toward what it hit.</param>
/// <param name="Point">Where it landed.</param>
public readonly record struct ShoveInfo( GameObject Shover, Vector3 Origin, Vector3 Direction, Vector3 Point );

/// <summary>
/// Something with its own response to a survivor's shove, such as a common infected stumbling away. A component on the
/// target or one of its ancestors; called on the host. Anything without one is pushed by the shove's physics instead
/// (see <see cref="Shove"/>).
/// </summary>
public interface IShoveable
{
	/// <summary>The sound the shove's impact makes on this, such as Weapon.HitInfected, or null for the default.</summary>
	string ShoveImpactSound => null;

	void OnShoved( ShoveInfo shove );
}
