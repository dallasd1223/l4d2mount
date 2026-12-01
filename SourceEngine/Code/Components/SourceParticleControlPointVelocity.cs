namespace Source1;

/// <summary>
/// Source's C_INIT_VelocityFromCP ("Velocity Set from Control Point"): each new particle takes a control point's vector as its
/// velocity, scaled. The game sets the point, such as a blood spray's to the blow (<see cref="SourceParticleControlPoints"/>);
/// while it is unset the particle keeps the velocity it has.
/// </summary>
[Hide]
public sealed class SourceParticleControlPointVelocity : ParticleController
{
	[Property] public int ControlPoint { get; set; } = 1;
	[Property] public float Scale { get; set; } = 1;

	SourceParticleControlPoints _points;

	protected override void OnParticleCreated( Particle particle )
	{
		if ( !_points.IsValid() ) _points = Components.GetInAncestorsOrSelf<SourceParticleControlPoints>();
		if ( _points.IsValid() && _points.TryGet( ControlPoint, out var value ) )
			particle.Velocity += value * Scale;
	}
}

/// <summary>The control points the game sets on a spawned Source effect, by number (see <see cref="MountedEffects.SetControlPoint"/>).</summary>
[Hide]
public sealed class SourceParticleControlPoints : Component
{
	readonly Dictionary<int, Vector3> _points = new();

	public void Set( int index, Vector3 value ) => _points[index] = value;
	public bool TryGet( int index, out Vector3 value ) => _points.TryGetValue( index, out value );
}
