using System;

namespace Source1;

/// <summary>
/// C_OP_LockToBone ("Movement Lock to Bone"): each particle rides the bone of the model nearest where it was made, moving as
/// that bone moves, as bile drips cling to a running body. The hold eases off between <see cref="FadeStart"/> and
/// <see cref="FadeEnd"/> of the particle's life, when it falls away on its own. The model is the one a model emitter in this
/// effect spawns on (<see cref="ParticleModelEmitter.Target"/>), set when the effect is attached to a body.
/// </summary>
[Hide]
public sealed class SourceParticleBoneLock : Component
{
	[Property] public float FadeStart { get; set; } = 1;
	[Property] public float FadeEnd { get; set; } = 1;

	ParticleEffect _effect;
	SkinnedModelRenderer _model;
	readonly Dictionary<Particle, (int Bone, Transform Last)> _held = new();

	protected override void OnEnabled()
	{
		_effect = GetComponent<ParticleEffect>();
		if ( _effect is null ) return;
		_effect.OnParticleCreated += Hold;
		_effect.OnParticleDestroyed += Release;
		_effect.OnPreStep += Follow;
	}

	protected override void OnDisabled()
	{
		if ( _effect is null ) return;
		_effect.OnParticleCreated -= Hold;
		_effect.OnParticleDestroyed -= Release;
		_effect.OnPreStep -= Follow;
		_held.Clear();
	}

	SkinnedModelRenderer Model()
	{
		if ( _model.IsValid() ) return _model;
		var target = Components.GetAll<ParticleModelEmitter>( FindMode.EnabledInSelfAndDescendants ).Select( e => e.Target ).FirstOrDefault( t => t.IsValid() );
		_model = target?.GetComponentInChildren<SkinnedModelRenderer>();
		return _model;
	}

	void Hold( Particle particle )
	{
		if ( Model() is not { } model || model.GetClosestBone( particle.Position ) is not { } bone ) return;
		var bones = model.BoneWorldTransforms;
		if ( bone.Index < 0 || bone.Index >= bones.Length ) return;
		_held[particle] = (bone.Index, bones[bone.Index]);
	}

	void Release( Particle particle ) => _held.Remove( particle );

	void Follow( float delta )
	{
		if ( _held.Count == 0 || !_model.IsValid() ) return;
		var bones = _model.BoneWorldTransforms;
		foreach ( var (particle, (index, last)) in _held.ToArray() )
		{
			if ( index >= bones.Length ) continue;
			var now = bones[index];
			var life = particle.LifeTimeRemaining + particle.Age > 0 ? particle.Age / (particle.Age + particle.LifeTimeRemaining) : 0;
			var hold = FadeEnd > FadeStart ? 1 - Math.Clamp( (life - FadeStart) / (FadeEnd - FadeStart), 0, 1 ) : life < FadeStart ? 1 : 0;
			if ( hold > 0 )
			{
				var carried = now.PointToWorld( last.PointToLocal( particle.Position ) );
				particle.Position = Vector3.Lerp( particle.Position, carried, hold );
			}
			_held[particle] = (index, now);
		}
	}
}
