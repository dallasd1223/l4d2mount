using System;

namespace Source1.L4d2;

/// <summary>
/// Left 4 Dead 2. Its content roots are searched in the order its gameinfo.txt lists them: the update folder, the DLC
/// folders newest first, then the base game. As in the game, each root's archive takes precedence over its loose files.
/// Workshop addons and content downloaded from servers are left out.
/// </summary>
public sealed partial class Mount : SourceGameMount
{
	protected override string ContentDirectory => "left4dead2";
	internal override IEnumerable<string> PlayerStartClasses => ["info_survivor_position"];
	public override string Ident => "l4d2";
	public override string Title => "Left 4 Dead 2";
	public override long AppId => 550;

	private static readonly string[] SearchPaths = ["update", "left4dead2_dlc3", "left4dead2_dlc2", "left4dead2_dlc1", "left4dead2"];

	private protected override IEnumerable<ContentSource> FindContent( InitializeContext context ) =>
		context.GetFileSystem( AppId ) is { } fs ? FindContent( fs ) : null;

	internal static IEnumerable<ContentSource> FindContent( BaseFileSystem fs )
	{
		var sources = new List<ContentSource>();
		foreach ( var root in SearchPaths )
		{
			if ( !fs.DirectoryExists( root ) )
				continue;
			var archive = $"{root}/pak01_dir.vpk";
			if ( fs.FileExists( archive ) )
				sources.Add( new( fs, archive, true ) );
			sources.Add( new( fs, root, false, Include: IsGameContent ) );
		}
		return sources.Count == 0 ? null : sources;
	}

	private static bool IsGameContent( string path ) =>
		!path.StartsWith( "addons/", StringComparison.OrdinalIgnoreCase )
		&& !path.StartsWith( "downloads/", StringComparison.OrdinalIgnoreCase )
		&& !path.StartsWith( "save/", StringComparison.OrdinalIgnoreCase );

	// The infected's sound scripts: {0} is the NPC's voice, Zombie for the common infected.
	protected internal override string[] VoicePatterns( VoiceLine line ) => line switch
	{
		VoiceLine.Alert or VoiceLine.AlertNpc => ["{0}.BecomeAlert"],
		VoiceLine.Idle => ["{0}.Wander"],
		VoiceLine.Pain => ["{0}.Shot"],
		VoiceLine.Death => ["{0}.Die"],
		_ => []
	};

	// The game picks $gender waves by the infected's body; global_actors.txt only lists the survivors.
	internal override bool IsFemaleActor( string model ) => base.IsFemaleActor( model )
		|| model?.Contains( "/common_female", StringComparison.OrdinalIgnoreCase ) == true;

	internal override void PlayNpcEvent( Sandbox.Npcs.BaseNpc npc, SourceModelSequenceData sequence, SourceModelSequenceData.Event evt )
	{
		// The claws' sounds follow whether each strike lands; see CommonInfected.OnStrike.
		if ( evt.Name is "AE_FOOTSTEP_LEFT" or "AE_FOOTSTEP_RIGHT" )
			Footstep( npc, evt.Name == "AE_FOOTSTEP_LEFT" );
	}

	/// <summary>The infected step with the surface's own footstep sounds, quieter at a walk than at a run.</summary>
	static void Footstep( Sandbox.Npcs.BaseNpc npc, bool left )
	{
		var foot = npc.Renderer?.GetAttachment( left ? "lfoot" : "rfoot" )?.Position;
		var start = (foot ?? npc.WorldPosition + npc.WorldRotation.Left * (left ? 6 : -6)) + Vector3.Up * 8;
		var hit = npc.Scene.Trace.Ray( start, start + Vector3.Down * 32 ).IgnoreGameObjectHierarchy( npc.GameObject ).WithoutTags( "trigger" ).Run();
		if ( !hit.Hit || hit.Surface is null )
			return;
		var sound = left ? hit.Surface.SoundCollection.FootLeft : hit.Surface.SoundCollection.FootRight;
		if ( sound is not null && Sound.Play( sound, hit.EndPosition ) is { } handle && npc.Animation.MoveVelocity.WithZ( 0 ).Length < 150 )
			handle.Volume *= 0.5f;
	}
}
