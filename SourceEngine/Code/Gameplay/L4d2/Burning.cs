namespace Source1.L4d2;

/// <summary>
/// An infected that caught fire (CBaseAnimating::Ignite): burning_character over its body, Inferno.Fire.Ignite and General.BurningFlesh, burning on
/// wherever it runs until it dies. Survivors only burn while they stand in the fire, so players never catch.
/// Approximation: the game's burn damage to the infected isn't recovered; <see cref="DamagePerSecond"/> fells a common
/// infected in about five seconds.
/// </summary>
[Title( "L4D2 Burning" )]
[Category( "Left 4 Dead 2" )]
public sealed class Burning : Component
{
	public const float DamagePerSecond = 10;
	const float DamageInterval = 0.25f;

	[Property] public string MountName { get; set; }
	[Property] public GameObject Igniter { get; set; }

	GameObject _effect;
	SoundHandle _sound;
	TimeUntil _nextDamage;

	/// <summary>Host: sets an NPC alight, once.</summary>
	public static void Ignite( GameObject target, string mount, GameObject igniter )
	{
		if ( !Networking.IsHost || !target.IsValid() || target.GetComponent<Sandbox.Npcs.BaseNpc>() is not { } npc || npc.Health <= 0 ) return;
		if ( target.GetComponentInChildren<Burning>() is not null ) return;
		var go = new GameObject( target, false, "Burning" );
		var burning = go.AddComponent<Burning>();
		burning.MountName = mount;
		burning.Igniter = igniter;
		go.Enabled = true;
		go.NetworkSpawn();
	}

	protected override void OnStart()
	{
		_nextDamage = DamageInterval;
		if ( Application.IsDedicatedServer ) return;
		_effect = MountedEffects.Attach( "burning_character", GameObject.Parent, MountName );
		// The inferno's ignite as it catches, then CEntityFlame's burning loop.
		if ( Sounds.Sound( "Inferno.Fire.Ignite", MountName ) is { } ignite ) GameObject.PlaySound( ignite );
		if ( Sounds.Sound( "General.BurningFlesh", MountName ) is { } sound ) _sound = GameObject.PlaySound( sound );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || _nextDamage > 0 ) return;
		_nextDamage = DamageInterval;
		var body = GameObject.Parent;
		if ( !body.IsValid() || body.GetComponent<Sandbox.Npcs.BaseNpc>() is not { Health: > 0 } )
		{
			GameObject.Destroy();
			return;
		}
		var info = new DamageInfo
		{
			Damage = DamagePerSecond * DamageInterval,
			Position = body.WorldPosition + Vector3.Up * 40,
			Origin = body.WorldPosition,
			Attacker = Igniter.IsValid() ? Igniter : GameObject,
			Weapon = GameObject
		};
		info.Tags.Add( "fire" );
		info.Tags.Add( "burn" );
		foreach ( var victim in body.GetComponents<Component.IDamageable>() ) victim.OnDamage( info );
	}

	protected override void OnDestroy()
	{
		if ( _sound.IsValid() ) _sound.Stop();
		if ( _effect.IsValid() ) _effect.Destroy();
	}
}
