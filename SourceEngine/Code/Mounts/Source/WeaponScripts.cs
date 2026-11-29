using System;

namespace Source1;

public abstract partial class SourceGameMount
{
	private void ReadWeaponScripts( MountContext context, FileIndex files )
	{
		files.Weapons.Clear();
		var skill = ReadSkillConfigs( context, files );
		var ammoResources = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var waveEvents = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var hudFonts = new Lazy<HudFonts>( () => ReadHudFonts( files ) );
		var read = new List<SourceModelWeaponData>();
		void Index( SourceModelWeaponData data )
		{
			read.Add( data );
			foreach ( var model in new[] { data.ViewModel, data.WorldModel }.Where( x => x is not null ).Distinct() )
			{
				if ( !files.Weapons.TryGetValue( model, out var definitions ) ) files.Weapons.Add( model, definitions = [] );
				definitions.Add( data );
			}
		}
		foreach ( var entry in WeaponScriptFiles( files ) )
		{
			try
			{
				using var stream = entry.Value.Open();
				var bytes = new byte[checked((int)stream.Length)];
				stream.ReadExactly( bytes );
				var root = WeaponScript.Parse( WeaponScript.Decode( bytes, entry.Key, WeaponScriptKey ), entry.Key );
				var data = WeaponScript.Read( root, entry.Key, skill, this );
				if ( data is null ) continue;
				data.Icon = MountWeaponIcon( context, files, entry.Key, SourceHudTexture.Read( root, "weapon" ) ?? SourceHudTexture.Read( root, "weapon_s" ), hudFonts );
				data.PrimaryAmmoResource = AmmoResource( context, data.PrimaryAmmo );
				data.SecondaryAmmoResource = AmmoResource( context, data.SecondaryAmmo );
				RegisterWeaponSounds( context, data, entry.Key, waveEvents );
				context.Add( ResourceType.Text, entry.Key + ".json", new WeaponScriptLoader( data ) );
				Index( data );
			}
			catch ( Exception e ) when ( e is IOException or InvalidDataException or NotSupportedException )
			{
				Log.Trace( $"{Title}: weapon script '{entry.Key}' was not imported: {e.Message}" );
			}
		}

		string ReadText( string path ) => files.Files.TryGetValue( path, out var file ) ? file.ReadText() : null;
		foreach ( var (path, root, data) in ReadExtraWeaponScripts( files.Files.Keys.ToArray(), ReadText, read.ToArray() ) )
		{
			try
			{
				data.Icon = MountWeaponIcon( context, files, path, SourceHudTexture.Read( root, "weapon" ) ?? SourceHudTexture.Read( root, "weapon_s" )
					?? SourceHudTexture.Read( root, "sprite_active" ), hudFonts );
				RegisterWeaponSounds( context, data, path, waveEvents );
				context.Add( ResourceType.Text, path + ".json", new WeaponScriptLoader( data ) );
				Index( data );
			}
			catch ( Exception e ) when ( e is IOException or InvalidDataException or NotSupportedException )
			{
				Log.Trace( $"{Title}: weapon script '{path}' was not imported: {e.Message}" );
			}
		}

		string AmmoResource( MountContext context, string name )
		{
			if ( string.IsNullOrEmpty( name ) ) return null;
			var (title, limit) = AmmoDefaults( name );
			if ( (skill.AmmoCapacity( name ) ?? limit ) is not { } capacity ) return null;
			var path = $"scripts/ammo/{Uri.EscapeDataString( name.ToLowerInvariant() )}.ammo";
			if ( ammoResources.Add( path ) ) context.Add( ResourceType.GameResource, path, new AmmoLoader( title, capacity ) );
			return $"mount://{Ident}/{path}";
		}
	}

	private static SkillConfig ReadSkillConfigs( MountContext context, FileIndex files )
	{
		var skill = new SkillConfig();
		// Expose supplemental game settings independently. Importing an Episode's
		// resources must not replace the base game's weapon balance globally.
		foreach ( var entry in files.Files.Where( x => x.Key.StartsWith( "cfg/skill", StringComparison.OrdinalIgnoreCase )
			&& x.Key.EndsWith( ".cfg", StringComparison.OrdinalIgnoreCase ) ) )
		{
			var values = SkillConfig.Parse( entry.Value.ReadText() );
			if ( entry.Key.Equals( "cfg/skill.cfg", StringComparison.OrdinalIgnoreCase ) ) skill = values;
			if ( values.Values.Count > 0 ) context.Add( ResourceType.Text, entry.Key + ".json", new SkillConfigLoader( values ) );
		}
		return skill;
	}

	private void RegisterWeaponSounds( MountContext context, SourceModelWeaponData data, string script, HashSet<string> registered )
	{
		foreach ( var (role, sound) in data.Sounds.ToArray() )
		{
			var path = $"sounds/events/{Uri.EscapeDataString( sound.ToLowerInvariant() )}.sound";
			if ( sound.EndsWith( ".wav", StringComparison.OrdinalIgnoreCase ) || sound.EndsWith( ".mp3", StringComparison.OrdinalIgnoreCase ) )
			{
				var definition = ResolveSurfaceSound( SourceSoundDefinition.FromWave( sound, script ) );
				if ( definition is null )
				{
					data.Sounds.Remove( role );
					continue;
				}
				if ( registered.Add( path ) ) context.Add( ResourceType.GameResource, path, new SurfaceSoundLoader( definition ) );
			}
			data.Sounds[role] = $"mount://{Ident}/{path}";
		}
	}

	protected internal virtual bool KeepAttackCooldown( BaseCombatWeapon weapon ) => false;
	protected internal virtual bool ResetFireOnHolsteredReload => false;
	protected internal virtual bool UseDrawSequenceDuration => false;

	protected internal virtual BaseAmmoResource CreateAmmoResource() => new();

	internal virtual ShellEjection ReadBrassEvent( SourceModelSequenceData.Event e ) => null;

	internal virtual bool DrawMuzzleFlash( string type, GameObject attachment, bool firstPerson, float scale ) => false;

	internal virtual SourceModelWeaponData CreateWeaponData( VmtParameters script ) => new();

	/// <summary>
	/// Weapon scripts a game keeps outside scripts/weapon_*, such as Left 4 Dead's scripts/melee/*.txt, read into weapon data
	/// after the usual scripts (<paramref name="weapons"/>). Each comes back with its path and parsed root; its icon, sounds and
	/// models are then registered as any weapon script's are.
	/// </summary>
	private protected virtual IEnumerable<(string Path, VmtNode Root, SourceModelWeaponData Data)> ReadExtraWeaponScripts(
		IReadOnlyCollection<string> paths, Func<string, string> readText, IReadOnlyList<SourceModelWeaponData> weapons ) => [];

	/// <summary>After the shared keys are read: for a game's own blocks and for keys it reads differently.</summary>
	internal virtual void ReadWeaponScript( SourceModelWeaponData data, VmtNode root, VmtParameters script ) { }

	internal virtual void ApplyWeaponDefaults( BaseCombatWeapon weapon, WeaponSetup setup, string worldModel ) { }

	/// <summary>After the viewmodel's clips have set the weapon's draw, fire and reload timing, for timing a game's scripts own.</summary>
	internal virtual void ApplyWeaponTiming( BaseCombatWeapon weapon, WeaponSetup setup ) { }

	/// <summary>
	/// The activity a viewmodel's sequences carry for one the shared clip lookup asks for (<see cref="WeaponClips"/>), when this
	/// game names it differently: Left 4 Dead draws with ACT_VM_DEPLOY and loads shells with ACT_VM_RELOAD_LOOP.
	/// </summary>
	internal virtual string ViewModelActivity( string activity, ModelSequences sequences ) => activity;

	/// <summary>Viewmodel delta sequences play layered over the idle (see <see cref="AnimationPlayer.DeltaBase"/>), as Left 4 Dead's melee swings do.</summary>
	protected internal virtual bool LayersViewModelDeltas => false;

	/// <summary>The arms model drawn bone-merged onto this game's handless viewmodels, or null when its viewmodels carry their own.</summary>
	internal virtual string ViewModelArms( SourceModelWeaponData script ) => null;

	/// <summary>
	/// This game's viewmodels are drawn with its own arms (<see cref="ViewModelArms"/>), never the replacement hands a game sets
	/// (<see cref="ViewModel.Hands"/>): they carry no gloves to fit the hands to.
	/// </summary>
	internal virtual bool HasViewModelArms => false;

	/// <summary>The ICE key of this game's encrypted <c>.ctx</c> weapon scripts, if it ships any.</summary>
	protected virtual string WeaponScriptKey => null;

	/// <summary>The pickup title and fallback reserve limit for a weapon script's ammo type.</summary>
	private protected virtual (string Title, int? Capacity) AmmoDefaults( string ammo ) => (ammo.ToTitleCase(), null);

	protected virtual string WeaponScriptPrefix => "scripts/weapon_";

	// Source reads a plain .txt script in preference to its encrypted .ctx counterpart.
	private IEnumerable<KeyValuePair<string, SourceFile>> WeaponScriptFiles( FileIndex files )
	{
		var prefix = WeaponScriptPrefix;
		return files.Files.Where( x => x.Key.StartsWith( prefix, StringComparison.OrdinalIgnoreCase )
			&& x.Key.IndexOf( '/', prefix.Length ) < 0
			&& (x.Key.EndsWith( ".txt", StringComparison.OrdinalIgnoreCase )
				|| (WeaponScriptKey is not null && x.Key.EndsWith( ".ctx", StringComparison.OrdinalIgnoreCase ) && !files.Files.ContainsKey( Path.ChangeExtension( x.Key, ".txt" ) ))) )
			.OrderBy( x => x.Key );
	}

	internal SourceModelWeaponData FindWeaponScript( string view, string world, string fallback, string weaponClass = null )
	{
		using var files = AcquireIndex();
		return Find( view ) ?? Find( world ) ?? Find( fallback );

		SourceModelWeaponData Find( string model )
		{
			if ( model is null || !files.Weapons.TryGetValue( model, out var scripts ) ) return null;
			// NPC weapons can share a viewmodel with a player weapon.
			return scripts.Find( x => x.ClassName == weaponClass )
				?? scripts.Find( x => x.WorldModel == world )
				?? scripts.Find( x => x.ClassName.StartsWith( "weapon_", StringComparison.OrdinalIgnoreCase )
					&& x.ViewModel?.EndsWith( "/v_" + x.ClassName["weapon_".Length..] + ".mdl", StringComparison.OrdinalIgnoreCase ) == true )
				?? scripts.FirstOrDefault();
		}
	}

	internal SourceModelWeaponData[] GetWeaponData( string model )
	{
		using var files = AcquireIndex();
		return files.Weapons.GetValueOrDefault( model )?.ToArray();
	}
}
