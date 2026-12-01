using System;

namespace Source1.L4d2;

/// <summary>
/// How Left 4 Dead's weapon scripts and viewmodels differ from the other Source games: handless viewmodels that take the
/// survivor's arms, clips whose sounds sit on <c>*_layer</c> twins, melee swings authored as deltas over the idle, particle
/// muzzle flashes and brass, and ammo reserves from the game's ammo_*_max settings.
/// </summary>
public sealed partial class Mount
{
	/// <summary>The survivor whose arms hold the weapons, by the name the scripts' CharacterViewmodelAddon block gives them.</summary>
	[ConVar( "l4d2_survivor", ConVarFlags.Saved, Help = "Survivor arms on mounted Left 4 Dead 2 viewmodels: Gambler (Nick), Producer (Rochelle), Coach, Mechanic (Ellis), NamVet (Bill), TeenGirl (Zoey), Biker (Francis) or Manager (Louis)." )]
	public static string Survivor { get; set; } = "Gambler";

	protected internal override bool UseDrawSequenceDuration => true;
	protected internal override bool LayersViewModelDeltas => true;

	/// <summary>The ammo types' pickup names and the game's ammo_*_max reserves; -2 (the pistols) is unlimited.</summary>
	internal static readonly Dictionary<string, (string Title, int Capacity)> AmmoTypes = new( StringComparer.OrdinalIgnoreCase )
	{
		["AMMO_TYPE_PISTOL"] = ("Pistol Ammo", -2),
		["AMMO_TYPE_PISTOL_MAGNUM"] = ("Magnum Ammo", -2),
		["AMMO_TYPE_ASSAULTRIFLE"] = ("Assault Rifle Ammo", 360),
		["AMMO_TYPE_SMG"] = ("SMG Ammo", 650),
		["AMMO_TYPE_M60"] = ("M60 Ammo", 0),
		["AMMO_TYPE_SHOTGUN"] = ("Shotgun Ammo", 72),
		["AMMO_TYPE_AUTOSHOTGUN"] = ("Auto Shotgun Ammo", 90),
		["AMMO_TYPE_HUNTINGRIFLE"] = ("Hunting Rifle Ammo", 150),
		["AMMO_TYPE_SNIPERRIFLE"] = ("Sniper Rifle Ammo", 180),
		["AMMO_TYPE_GRENADELAUNCHER"] = ("Grenades", 30),
		// The saw's fuel is its tank alone: it can't be refuelled (ammo_chainsaw_max holds no reserve a survivor can draw on).
		["AMMO_TYPE_CHAINSAW"] = ("Chainsaw Fuel", 0),
		// One of each thrown item is carried, in its own slot.
		["AMMO_TYPE_PIPEBOMB"] = ("Pipe Bomb", 1),
		["AMMO_TYPE_MOLOTOV"] = ("Molotov", 1),
		["AMMO_TYPE_VOMITJAR"] = ("Bile Jar", 1),
	};

	/// <summary>Unlimited reserves still need an ammo type to reload from; this is its nominal capacity.</summary>
	internal const int UnlimitedReserve = 999;

	private protected override (string Title, int? Capacity) AmmoDefaults( string ammo ) =>
		AmmoTypes.TryGetValue( ammo, out var type ) ? (type.Title, type.Capacity < 0 ? UnlimitedReserve : type.Capacity) : base.AmmoDefaults( ammo );

	internal override SourceModelWeaponData CreateWeaponData( VmtParameters script ) => new TerrorWeaponData( script );

	internal override void ReadWeaponScript( SourceModelWeaponData data, VmtNode root, VmtParameters script )
	{
		if ( data is TerrorWeaponData terror )
		{
			foreach ( var arms in root.Children.Where( x => x.IsBlock && x.Name.Equals( "CharacterViewmodelAddon", StringComparison.OrdinalIgnoreCase ) ).SelectMany( x => x.Children ) )
				if ( !arms.IsBlock && !string.IsNullOrWhiteSpace( arms.Value ) )
					terror.Arms[arms.Name] = ScriptManifest.ContentPath( arms.Value ).ToLowerInvariant();
		}

		// A gun picked up comes with a full magazine and a full reserve. Unlimited reserves are drawn on, not carried.
		if ( data.ClipSize > 0 && data.PrimaryAmmo is { } ammo && AmmoTypes.TryGetValue( ammo, out var type ) )
			data.DefaultClip = data.ClipSize + Math.Max( 0, type.Capacity );
	}

	/// <summary>
	/// The melee weapons, scripts/melee/*.txt in the order melee_manifest.txt lists them. Each is a MeleeWeaponData block on
	/// top of weapon_melee.txt, which gives them all the survivors' arms, the draw time and the inventory slot.
	/// </summary>
	private protected override IEnumerable<(string Path, VmtNode Root, SourceModelWeaponData Data)> ReadExtraWeaponScripts(
		IReadOnlyCollection<string> paths, Func<string, string> readText, IReadOnlyList<SourceModelWeaponData> weapons )
	{
		var shared = weapons.OfType<TerrorWeaponData>().FirstOrDefault( x => x.ClassName == "weapon_melee" );
		var manifest = readText( "scripts/melee/melee_manifest.txt" );
		var scripts = manifest is null
			? paths.Where( x => x.StartsWith( "scripts/melee/", StringComparison.OrdinalIgnoreCase ) && x.EndsWith( ".txt", StringComparison.OrdinalIgnoreCase )
				&& !x.EndsWith( "melee_manifest.txt", StringComparison.OrdinalIgnoreCase ) )
			: VmtFile.ParseKeyValues( manifest, "scripts/melee/melee_manifest.txt", _ => { }, escapeSequences: false )
				.SelectMany( x => x.Children ).Where( x => !x.IsBlock && x.Name.Equals( "file", StringComparison.OrdinalIgnoreCase ) )
				.Select( x => x.Value.Replace( '\\', '/' ).ToLowerInvariant() );

		foreach ( var path in scripts.Distinct().ToArray() )
		{
			var text = readText( path );
			if ( text is null ) continue;
			var root = VmtFile.ParseKeyValues( text, path, diagnostic => Log.Trace( $"{diagnostic.Path}:{diagnostic.Line}: {diagnostic.Message}" ), escapeSequences: false )
				.FirstOrDefault( x => x.IsBlock && x.Name.Equals( "MeleeWeaponData", StringComparison.OrdinalIgnoreCase ) );
			if ( root is null ) continue;

			var p = new VmtParameters( root.Values, path );
			var name = Path.GetFileNameWithoutExtension( path );
			var data = new TerrorMeleeData( p, root )
			{
				ClassName = name,
				ViewModel = p.String( "viewmodel" ) is { Length: > 0 } view ? ScriptManifest.ContentPath( view ).ToLowerInvariant() : null,
				WorldModel = p.String( "playermodel" ) is { Length: > 0 } world ? ScriptManifest.ContentPath( world ).ToLowerInvariant() : null,
				PrintName = name.Replace( '_', ' ' ).ToTitleCase(),
				WeaponType = "melee",
				Bucket = shared?.Bucket ?? 1,
				BucketPosition = shared?.BucketPosition,
				Weight = shared?.Weight,
				BuiltRightHanded = true,
				PlayerAnimationExtension = shared?.PlayerAnimationExtension,
			};
			data.ScriptDamage = data.PlayerDamage = data.NpcDamage = data.MeleeDamage;
			data.DeployDuration = shared?.DeployDuration;
			if ( shared is not null )
				foreach ( var (survivor, arms) in shared.Arms ) data.Arms[survivor] = arms;
			foreach ( var sound in root.Children.Where( x => x.IsBlock && x.Name.Equals( "SoundData", StringComparison.OrdinalIgnoreCase ) ).SelectMany( x => x.Children ) )
				if ( !sound.IsBlock && !string.IsNullOrWhiteSpace( sound.Value ) )
					data.Sounds.TryAdd( sound.Name.ToLowerInvariant(), sound.Value );
			yield return (path, root, data);
		}
	}

	internal override bool HasViewModelArms => true;

	internal override string ViewModelArms( SourceModelWeaponData script ) => script is TerrorWeaponData { Arms.Count: > 0 } terror
		? terror.Arms.GetValueOrDefault( Survivor ?? "" ) ?? terror.Arms.GetValueOrDefault( "Gambler" ) ?? terror.Arms.Values.First()
		: null;

	/// <summary>
	/// The shared clip lookup's activities as Left 4 Dead's viewmodels tag them: ACT_VM_DEPLOY draws, a shotgun loads with
	/// ACT_VM_RELOAD (start), ACT_VM_RELOAD_LOOP (each shell) and ACT_VM_RELOAD_END, and a thrown item suffixes every
	/// activity with its own name, such as ACT_VM_IDLE_MOLOTOV.
	/// </summary>
	internal override string ViewModelActivity( string activity, ModelSequences sequences )
	{
		bool Has( string name ) => sequences.FindLayeredActivity( name ) is not null;
		var shells = Has( "ACT_VM_RELOAD_LOOP" );
		var alias = activity switch
		{
			"ACT_VM_DRAW" when !Has( activity ) => "ACT_VM_DEPLOY",
			"ACT_SHOTGUN_RELOAD_START" when shells => "ACT_VM_RELOAD",
			"ACT_VM_RELOAD" when shells => "ACT_VM_RELOAD_LOOP",
			"ACT_SHOTGUN_RELOAD_FINISH" when shells => "ACT_VM_RELOAD_END",
			_ => activity
		};
		if ( Has( alias ) || Has( "ACT_VM_IDLE" ) ) return alias;
		var suffix = ItemSuffix( sequences );
		return suffix is null ? alias : alias + suffix;
	}

	/// <summary>The suffix a thrown item's viewmodel puts on its activities, such as _MOLOTOV from ACT_VM_IDLE_MOLOTOV.</summary>
	static string ItemSuffix( ModelSequences sequences )
	{
		const string idle = "ACT_VM_IDLE_";
		var tagged = sequences.All.Select( s => s.Activity ).FirstOrDefault( a => a.StartsWith( idle, StringComparison.OrdinalIgnoreCase )
			&& !a.EndsWith( "_LAYER", StringComparison.OrdinalIgnoreCase ) );
		return tagged is null ? null : "_" + tagged[idle.Length..];
	}

	/// <summary>AE_CL_CREATE_PARTICLE_BRASS names a shell particle (the first-person one) and the attachment it leaves from.</summary>
	internal override ShellEjection ReadBrassEvent( SourceModelSequenceData.Event e )
	{
		if ( e.Name != "AE_CL_CREATE_PARTICLE_BRASS" ) return null;
		var parts = e.Options?.Split( ' ', StringSplitOptions.RemoveEmptyEntries ) ?? [];
		return parts.Length == 0 ? null : new ParticleBrass( parts[0], parts.ElementAtOrDefault( 1 ) ?? "shell", Ident );
	}

	internal const string ParticleFlash = "particle:";

	/// <summary>The script's MuzzleFlashEffect_1stPerson or _3rdPerson particle at the muzzle.</summary>
	internal override bool DrawMuzzleFlash( string type, GameObject attachment, bool firstPerson, float scale )
	{
		if ( type?.StartsWith( ParticleFlash, StringComparison.Ordinal ) != true ) return false;
		var names = type[ParticleFlash.Length..].Split( '|' );
		var name = firstPerson ? names[0] : names.ElementAtOrDefault( 1 );
		if ( string.IsNullOrEmpty( name ) ) return true;
		if ( firstPerson ) MountedEffects.Attach( name, attachment, Ident );
		else if ( MountedEffects.Prefab( name, Ident ) is { } prefab )
		{
			var effect = prefab.Clone( new CloneConfig { Parent = attachment, Transform = Transform.Zero, StartEnabled = false } );
			effect.NetworkMode = NetworkMode.Never;
			effect.Enabled = true;
		}
		return true;
	}

	internal override void ApplyWeaponDefaults( BaseCombatWeapon weapon, WeaponSetup setup, string worldModel )
	{
		if ( setup.Data is not TerrorWeaponData data ) return;
		if ( data.MuzzleFlashFirstPerson is not null || data.MuzzleFlashThirdPerson is not null )
		{
			setup.FlashType = $"{ParticleFlash}{data.MuzzleFlashFirstPerson}|{data.MuzzleFlashThirdPerson}";
			setup.ScriptedFlash = true;
		}
		if ( data.MuzzleFlashScale is { } scale ) setup.FlashScale = scale;
	}

	/// <summary>Shotguns load each shell in the script's ReloadDuration; pistols draw in its DeployDuration.</summary>
	internal override void ApplyWeaponTiming( BaseCombatWeapon weapon, WeaponSetup setup )
	{
		if ( setup.Data is not TerrorWeaponData data ) return;
		if ( data.DeployDuration is { } deploy && weapon.DeployTime > 0 ) weapon.DeployTime = deploy;
		if ( data.ReloadDuration is { } shell && weapon.IncrementalReloading ) weapon.ReloadTime = shell;
	}
}

/// <summary>
/// A Left 4 Dead shell: a particle system that throws the casing, the script's first-person one from the viewmodel and its
/// third-person twin (the same name without _fp) from a held gun.
/// </summary>
internal sealed record ParticleBrass( string Effect, string Port, string MountName ) : ShellEjection( null, Port )
{
	string WorldEffect => Effect.EndsWith( "_fp", StringComparison.OrdinalIgnoreCase ) ? Effect[..^3] : Effect;

	public override void Eject( GameObject port, Rotation eye, Vector3 inherited, string mount, ViewModel view = null )
	{
		var position = view?.DrawnPosition( port ) ?? port.WorldPosition;
		var rotation = view is null ? port.WorldRotation : Rotation.LookAt( view.DrawnDirection( port.WorldRotation.Forward ), view.DrawnDirection( port.WorldRotation.Up ) );
		var name = view is null || !MountedEffects.Exists( Effect, MountName ) ? WorldEffect : Effect;
		MountedEffects.Spawn( name, new Transform( position, rotation ), MountName );
	}

	public override void EjectFromMuzzle( GameObject muzzle, Rotation eye, Vector3 inherited, string mount ) =>
		MountedEffects.Spawn( WorldEffect, new Transform( muzzle.WorldPosition, eye ), MountName );
}
