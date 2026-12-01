using System;

namespace Source1.L4d2.Prefabs;

/// <summary>
/// Left 4 Dead 2's firearms. Each prefab is named for its weapon script (weapon_rifle is "rifle"). Damage, pellets, rate of
/// fire, range, magazine and spread come from the script. Reload and draw times come from the viewmodel's sequences, or
/// from the script's ReloadDuration and DeployDuration where it gives them.
/// </summary>
[Library]
public static class Weapons
{
	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Pistol() =>
		Sidearm( "pistol", "Pistol", "w_pistol_a", "v_pistola" );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Magnum() =>
		Sidearm( "pistol_magnum", "Magnum", "w_desert_eagle", "v_desert_eagle" );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Smg() =>
		Automatic( "smg", "Submachine Gun", "w_smg_uzi", "v_smg", WeaponHolds.Smg );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> SilencedSmg() =>
		Automatic( "smg_silenced", "Silenced Submachine Gun", "w_smg_a", "v_silenced_smg", WeaponHolds.Smg );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Mp5() =>
		Automatic( "smg_mp5", "MP5", "w_smg_mp5", "v_smg_mp5", WeaponHolds.Smg );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> PumpShotgun() =>
		Shotgun( "pumpshotgun", "Pump Shotgun", "w_shotgun", "v_pumpshotgun" );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> ChromeShotgun() =>
		Shotgun( "shotgun_chrome", "Chrome Shotgun", "w_pumpshotgun_a", "v_shotgun_chrome" );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> AutoShotgun() =>
		Shotgun( "autoshotgun", "Tactical Shotgun", "w_autoshot_m4super", "v_autoshotgun" );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> CombatShotgun() =>
		Shotgun( "shotgun_spas", "Combat Shotgun", "w_shotgun_spas", "v_shotgun_spas" );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Rifle() =>
		Automatic( "rifle", "M-16 Assault Rifle", "w_rifle_m16a2", "v_rifle", WeaponHolds.Rifle );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Ak47() =>
		Automatic( "rifle_ak47", "AK-47", "w_rifle_ak47", "v_rifle_ak47", WeaponHolds.Rifle );

	/// <summary>The combat rifle fires three-round bursts.</summary>
	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> DesertRifle() =>
		Automatic( "rifle_desert", "Combat Rifle", "w_desert_rifle", "v_desert_rifle", WeaponHolds.Rifle, w =>
		{
			w.Burst = new( 3, 0.07f, 0.33f );
			w.FiresBursts = true;
		} );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Sg552() =>
		Automatic( "rifle_sg552", "SG 552", "w_rifle_sg552", "v_rif_sg552", WeaponHolds.Rifle );

	/// <summary>The M60 carries no reserve: its magazine is all it has.</summary>
	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> M60() =>
		Automatic( "rifle_m60", "M60", "w_m60", "v_m60", WeaponHolds.Rifle );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> HuntingRifle() =>
		Sniper( "hunting_rifle", "Hunting Rifle", "w_sniper_mini14", "v_huntingrifle" );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> MilitarySniper() =>
		Sniper( "sniper_military", "Military Sniper Rifle", "w_sniper_military", "v_sniper_military" );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Scout() =>
		Sniper( "sniper_scout", "Scout", "w_sniper_scout", "v_snip_scout" );

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Awp() =>
		Sniper( "sniper_awp", "AWP", "w_sniper_awp", "v_snip_awp" );

	/// <summary>
	/// The melee weapons, named for their scripts/melee scripts. Damage, swings, timing and sounds come from the script, and
	/// the arms and draw time from weapon_melee.txt.
	/// </summary>
	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> MeleeWeapons() =>
	[
		.. Melee( "baseball_bat", "Baseball Bat", "bat" ),
		.. Melee( "cricket_bat", "Cricket Bat", "cricket_bat" ),
		.. Melee( "crowbar", "Crowbar", "crowbar" ),
		.. Melee( "electric_guitar", "Electric Guitar", "electric_guitar" ),
		.. Melee( "fireaxe", "Fire Axe", "fireaxe" ),
		.. Melee( "frying_pan", "Frying Pan", "frying_pan" ),
		.. Melee( "golfclub", "Golf Club", "golfclub" ),
		.. Melee( "katana", "Katana", "katana" ),
		.. Melee( "machete", "Machete", "machete" ),
		.. Melee( "pitchfork", "Pitchfork", "pitchfork" ),
		.. Melee( "shovel", "Shovel", "shovel" ),
		.. Melee( "tonfa", "Nightstick", "tonfa" ),
		.. Melee( "knife", "Knife", null, "models/w_models/weapons/w_knife_t.mdl", "models/v_models/v_knife_t.mdl", WeaponHolds.Knife ),
	];

	/// <summary>
	/// weapon_grenade_launcher: one grenade in the breech and a reserve of ammo_grenadelauncher_max. Its damage, radius and launch
	/// come from the game's grenadelauncher_* settings; see <see cref="TerrorLauncher"/> and <see cref="LauncherGrenade"/>.
	/// </summary>
	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> GrenadeLauncher() =>
		EntityPrefab.WeaponSet<TerrorLauncher>( "l4d2", "grenade_launcher", "Grenade Launcher", "models/w_models/weapons/w_grenade_launcher.mdl", "models/v_models/v_grenade_launcher.mdl", w =>
		{
			w.DisplayName = "L4D2 Grenade Launcher";
			w.HoldType = WeaponHolds.Rifle;
			w.PreferredSlot = 0;
			w.Kind = Projectile.Kinds.L4d2LauncherGrenade;
			w.ProjectileModel = "models/w_models/weapons/w_HE_grenade.mdl";
			w.ProjectileDamage = LauncherGrenade.BlastDamage;
			w.ExplosionRadius = LauncherGrenade.KillRadius;
			// An empty launcher reloads itself once the shot's CycleTime (0.5) has passed.
			w.AutoReloadDelay = 0.5f;
			w.PrimaryAutomatic = false;
			w.CanCancelReload = false;
			w.UsableByNpcs = false;
			// Attack2 shoves; held, it keeps shoving.
			w.SecondaryAutomatic = true;
			w.SecondaryDelay = 0;
			w.PunchResponse = Weapon.PunchResponses.AddImpulse;
			w.PunchPitch = w.PunchYaw = w.PunchRoll = new( 0, 0 );
			w.RecoilPitch = w.RecoilYaw = new( 0, 0 );
		}, v =>
		{
			// cl_viewmodelfovsurvivor.
			v.FieldOfView = 51;
		} );

	/// <summary>
	/// The thrown items, named for their scripts. One is carried; the script's damage is the pipe bomb's blast. See
	/// <see cref="TerrorThrowable"/> and the projectiles: <see cref="PipeBomb"/>, <see cref="Molotov"/> and <see cref="VomitJar"/>.
	/// </summary>
	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Throwables() =>
	[
		// The fuse lights as the pin is pulled.
		.. Throwable( "pipe_bomb", "Pipe Bomb", "w_eq_pipebomb", "v_pipebomb", Projectile.Kinds.PipeBomb, w =>
		{
			w.HeldEffect = "weapon_pipebomb_fuse_fp";
			w.WorldHeldEffect = "weapon_pipebomb_fuse";
			w.EffectAttachment = "fuse";
		} ),
		// The rag burns as long as the bottle is out.
		.. Throwable( "molotov", "Molotov", "w_eq_molotov", "v_molotov", Projectile.Kinds.Molotov, w =>
		{
			w.HeldEffect = "weapon_molotov_fp";
			w.WorldHeldEffect = "weapon_molotov_held";
			w.EffectAttachment = "Wick";
			w.LitWhenDrawn = true;
		} ),
		.. Throwable( "vomitjar", "Bile Jar", "w_eq_bile_flask", "v_bile_flask", Projectile.Kinds.VomitJar ),
	];

	static IEnumerable<EntityDefinition> Throwable( string name, string title, string world, string view, Projectile.Kinds kind, Action<TerrorThrowable> configure = null ) =>
		EntityPrefab.WeaponSet<TerrorThrowable>( "l4d2", name, title, $"models/w_models/weapons/{world}.mdl", $"models/v_models/{view}.mdl", w =>
		{
			w.DisplayName = $"L4D2 {title}";
			w.HoldType = "throwable";
			w.PreferredSlot = 3;
			w.Kind = kind;
			w.ProjectileModel = $"models/w_models/weapons/{world}.mdl";
			// Counter-Strike: Source's HE grenade radius, which the pipe bomb's blast is taken to keep; see PipeBomb.
			w.ExplosionRadius = 350;
			w.ClipMaxSize = 1;
			w.StartingAmmo = 1;
			w.CanCancelReload = false;
			w.PrimaryAutomatic = false;
			w.PrimaryDelay = 0.8f;
			w.SecondaryAutomatic = true;
			w.SecondaryDelay = 0;
			w.UsableByNpcs = false;
			w.RecoilPitch = w.RecoilYaw = new( 0, 0 );
			w.PunchPitch = w.PunchYaw = w.PunchRoll = new( 0, 0 );
			configure?.Invoke( w );
		}, v =>
		{
			// cl_viewmodelfovsurvivor.
			v.FieldOfView = 51;
		} );

	/// <summary>weapon_chainsaw: a fuel-fed saw in the secondary slot, held as the scripts' pistol extension; see TerrorChainsaw.</summary>
	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> Chainsaw() =>
		EntityPrefab.WeaponSet<TerrorChainsaw>( "l4d2", "chainsaw", "Chainsaw", "models/weapons/melee/w_chainsaw.mdl", "models/weapons/melee/v_chainsaw.mdl", w =>
		{
			w.DisplayName = "L4D2 Chainsaw";
			w.HoldType = WeaponHolds.Pistol;
			w.PreferredSlot = 1;
			w.PrimaryAutomatic = true;
			w.SecondaryAutomatic = true;
			w.SecondaryDelay = 0;
			w.DeployTime = 0.5f;
			w.UsableByNpcs = false;
			w.RecoilPitch = w.RecoilYaw = new( 0, 0 );
			w.PunchPitch = w.PunchYaw = w.PunchRoll = new( 0, 0 );
		}, v =>
		{
			// cl_viewmodelfovsurvivor.
			v.FieldOfView = 51;
		} );

	static IEnumerable<EntityDefinition> Melee( string name, string title, string model, string world = null, string view = null, string hold = null ) =>
		EntityPrefab.WeaponSet<TerrorMelee>( "l4d2", name, title, world ?? $"models/weapons/melee/w_{model}.mdl", view ?? $"models/weapons/melee/v_{model}.mdl", w =>
		{
			w.DisplayName = $"L4D2 {title}";
			w.HoldType = hold ?? WeaponHolds.Melee;
			w.PreferredSlot = 1;
			w.PrimaryAutomatic = true;
			w.SecondaryAutomatic = true;
			w.SecondaryDelay = 0;
			w.DeployTime = 0.5f;
			w.UsableByNpcs = false;
			w.RecoilPitch = w.RecoilYaw = new( 0, 0 );
			w.PunchPitch = w.PunchYaw = w.PunchRoll = new( 0, 0 );
		}, v =>
		{
			// cl_viewmodelfovsurvivor.
			v.FieldOfView = 51;
		} );

	static IEnumerable<EntityDefinition> Sidearm( string name, string title, string world, string view ) =>
		Gun( name, title, world, view, w =>
		{
			w.HoldType = WeaponHolds.Pistol;
			w.PreferredSlot = 1;
			w.PrimaryAutomatic = false;
			w.UnlimitedReserve = true;
			w.Npc = w.Npc with { MinRange = 24, MaxRange = 1500 };
		} );

	static IEnumerable<EntityDefinition> Automatic( string name, string title, string world, string view, string hold, Action<TerrorGun> configure = null ) =>
		Gun( name, title, world, view, w =>
		{
			w.HoldType = hold;
			w.PrimaryAutomatic = true;
			// Rifle rounds can take limbs off (z_gib_limb_distance); submachine guns can't.
			if ( hold == WeaponHolds.Rifle ) w.AttackDamageTags = new TagSet( [DamageTags.Bullet, "rifle"] );
			w.Npc = w.Npc with { MinRange = 65, MaxRange = 2048 };
			configure?.Invoke( w );
		} );

	static IEnumerable<EntityDefinition> Shotgun( string name, string title, string world, string view ) =>
		Gun( name, title, world, view, w =>
		{
			w.HoldType = WeaponHolds.Shotgun;
			w.PrimaryAutomatic = true;
			w.FiresUnderwater = false;
			// DMG_BUCKSHOT: the infected die to it with the shotgun deaths.
			w.AttackDamageTags = new TagSet( [DamageTags.Bullet, "buckshot"] );
			w.Npc = w.Npc with { MaxRange = 500 };
		} );

	static IEnumerable<EntityDefinition> Sniper( string name, string title, string world, string view ) =>
		Gun( name, title, world, view, w =>
		{
			w.HoldType = WeaponHolds.Rifle;
			w.PrimaryAutomatic = false;
			// A sniper round knocks the infected it kills back.
			w.AttackDamageTags = new TagSet( [DamageTags.Bullet, "sniper"] );
			w.Npc = w.Npc with { MaxRange = 8192 };
		} );

	static IEnumerable<EntityDefinition> Gun( string name, string title, string world, string view, Action<TerrorGun> configure ) =>
		EntityPrefab.WeaponSet<TerrorGun>( "l4d2", name, title, $"models/w_models/weapons/{world}.mdl", $"models/v_models/{view}.mdl", w =>
		{
			w.DisplayName = $"L4D2 {title}";
			w.TracerFrequency = 1;
			w.Ballistics = w.Ballistics with { Radius = 0, Force = 300, SpreadGrowth = new( 0, 0 ) };
			w.PunchResponse = Weapon.PunchResponses.AddImpulse;
			w.PunchPitch = w.PunchYaw = w.PunchRoll = new( 0, 0 );
			w.RecoilPitch = w.RecoilYaw = new( 0, 0 );
			w.CanCancelReload = false;
			// Attack2 shoves; held, it keeps shoving.
			w.SecondaryAutomatic = true;
			w.SecondaryDelay = 0;
			w.PreferredSlot = 0;
			configure( w );
		}, v =>
		{
			// cl_viewmodelfovsurvivor.
			v.FieldOfView = 51;
		} );
}
