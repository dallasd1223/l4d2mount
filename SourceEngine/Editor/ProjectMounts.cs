using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Sandbox;
using Sandbox.Mounting;

namespace Source1.Editor;

/// <summary>
/// With this project open, the editor never registers the mounts the project compiles. Registering them by hand
/// (Directory.LoadFromAddon) loads a second copy of the project's code, separate from the copy the game runs, so game
/// code can't use the registered mounts: <c>as SourceGameMount</c> fails, weapons lose their scripts (stats, sounds,
/// Left 4 Dead's arms) and mount hooks never run. This registers the mounts from the game's own copy instead, when the
/// editor starts and again after every hotload, keeping each mount that was mounted. Editor-only: it is not part of the
/// mount package.
/// </summary>
public static class ProjectMounts
{
	const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

	/// <summary>The game's copy of the project code the mounts were last registered from.</summary>
	static Assembly _registered;

	/// <summary>
	/// The editor only subscribes a project's editor assembly to its events after a hotload, not when it opens the
	/// project, so the assembly subscribes itself as it loads. Unsubscribing first keeps it to one subscription.
	/// </summary>
	[ModuleInitializer]
	internal static void Subscribe()
	{
		var events = typeof( global::Editor.EditorEvent );
		var self = typeof( ProjectMounts ).Assembly;
		try
		{
			events.GetMethod( "UnregisterAssembly", Static, [typeof( Assembly )] )?.Invoke( null, [self] );
			events.GetMethod( "RegisterAssembly", Static, [typeof( Assembly )] )?.Invoke( null, [self] );
		}
		catch ( Exception e )
		{
			Log.Warning( $"SourceEngine mounts: couldn't subscribe to editor events: {e.InnerException?.Message ?? e.Message}" );
		}
	}

	// Public, as the editor only runs event hooks it can see in a project's editor assembly.
	[global::Editor.EditorEvent.Frame]
	public static void Frame()
	{
		var game = GameAssembly();
		if ( game is null || game == _registered || Project.Current is not { } project )
			return;

		// Once per copy, even if it fails, so a failure isn't retried every frame.
		_registered = game;
		try
		{
			Register( game, project );
		}
		catch ( Exception e )
		{
			Log.Warning( $"SourceEngine mounts were not registered: {e.InnerException?.Message ?? e.Message}" );
		}
	}

	/// <summary>The newest copy of the project's code that the game runs.</summary>
	static Assembly GameAssembly()
	{
		var name = typeof( SourceGameMount ).Assembly.GetName().Name;
		return AppDomain.CurrentDomain.GetAssemblies()
			.Where( a => a.GetName().Name == name && AssemblyLoadContext.GetLoadContext( a )?.Name == "IsolatedAssemblyContext" )
			.OrderBy( a => a.GetName().Version )
			.LastOrDefault();
	}

	static void Register( Assembly game, Project project )
	{
		var name = game.GetName().Name;
		// Every registered mount compiled from this project, whichever copy of its code it came from.
		var registered = Sandbox.Mounting.Directory.GetAll()
			.Select( info => (info.Ident, info.Mounted, Code: Sandbox.Mounting.Directory.Get( info.Ident )?.GetType().Assembly) )
			.Where( mount => mount.Code?.GetName().Name == name )
			.ToArray();
		if ( registered.Length > 0 && registered.All( mount => mount.Code == game ) )
			return;

		var mounted = registered.Where( mount => mount.Mounted ).Select( mount => mount.Ident ).ToArray();
		var directory = typeof( Sandbox.Mounting.Directory );
		foreach ( var stale in registered.Select( mount => mount.Code ).Where( code => code != game ).Distinct().ToArray() )
			directory.GetMethod( "RemoveAssembly", Static, [typeof( Assembly )] ).Invoke( null, [stale] );

		var fileSystem = typeof( Project ).GetProperty( "FileSystem", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic ).GetValue( project );
		directory.GetMethod( "LoadAssembly", Static ).Invoke( null, [game, fileSystem] );

		foreach ( var ident in mounted )
			_ = Sandbox.Mounting.Directory.Mount( ident );

		var idents = Sandbox.Mounting.Directory.GetAll().Select( info => info.Ident )
			.Where( ident => Sandbox.Mounting.Directory.Get( ident )?.GetType().Assembly == game );
		Log.Info( $"Registered this project's mounts from the game's code ({game.GetName().Version}): {string.Join( ", ", idents )}" );
	}
}
