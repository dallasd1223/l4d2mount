using System;
using Sandbox.Animation;

namespace Source1;

/// <summary>Builds one AG2 state machine from a model's imported clips and an entity's clip choices.</summary>
public sealed class AnimationPlayer : IDisposable
{
	Graph _graph;
	bool _sharedGraph;
	Model _model;
	Model _unplayable;
	SkinnedModelRenderer _renderer;
	TimeSince _elapsed;
	float _rateStarted, _clipOffset;
	float ClipTime => _clipOffset + ((float)_elapsed - _rateStarted) * _rate;
	Sandbox.Npcs.BaseNpc _npc;
	SourceGameMount _npcMount;
	int _slot;
	bool _splitSlots;
	readonly string[] _slotClips = new string[2];
	float _fade;
	string _selection;
	readonly float[] _rates = [1, 1];
	ModelSequences _sequences;
	float _eventTime;
	float _rate = 1;
	readonly Dictionary<string, Parameter> _poses = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, Parameter> _layerWeights = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, SourceModelSequenceData.BlendAxis> _axes = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, SoundEvent> _eventSounds = new();
	Dictionary<string, SoundHandle> _stoppableSounds;
	string _gesture;
	int _gestureSlot;
	TimeUntil _gestureEnd;
	string[] _gestures = [];
	readonly Dictionary<string, Overlay> _overlays = new( StringComparer.OrdinalIgnoreCase );

	const string None = "none";

	/// <summary>A graph parameter's name, built once, and the value to set on the next tick.</summary>
	sealed class Parameter
	{
		public string Name;
		public string Key;
		public float Value;
	}

	sealed class Overlay
	{
		public string[] Clips = [];
		public string Clip;
		public int Slot;
		public string Selection = None;
		public bool Active;
		public bool Looping;
		public float Rate = 1;
		public float Duration;
		public float FadeIn = 0.2f;
		public float FadeOut = 0.2f;
		public float Weight;
		public TimeSince Started;
		public string IdKey;
		public string WeightKey;
		public string[] RateKeys;
	}

	/// <summary>
	/// Play sequences that carry a blend grid (movement direction, aim) as a blend over their grid cells,
	/// driven by the pose parameters their axes name. Off, a sequence plays its neutral cell.
	/// </summary>
	public bool UseBlendGrids { get; set; }

	/// <summary>Additive one-shot delta sequences, such as flinch gestures; see <see cref="PlayGesture"/>.</summary>
	public IReadOnlyList<string> Gestures { get; set; } = [];

	/// <summary>
	/// Named overlay layers and the full (non-delta) clips each may play, such as an upper-body reload over locomotion.
	/// A clip blends in through its sequence's bone mask (Source weightlist), or over the whole body without one; see <see cref="PlayOverlay"/>.
	/// </summary>
	public IReadOnlyDictionary<string, IReadOnlyList<string>> OverlayLayers { get; set; } = new Dictionary<string, IReadOnlyList<string>>();

	/// <summary>
	/// Bones pulled onto other bones of the final pose by two-bone IK, such as hands onto a weapon's grip bones,
	/// weighted by <see cref="SetLayerWeight"/> with <see cref="BoneLockLayer"/>. Pairs with a bone the skeleton lacks are skipped.
	/// </summary>
	public IReadOnlyList<(string Effector, string Target)> BoneLocks { get; set; } = [];

	public const string BoneLockLayer = "bone_locks";

	/// <summary>
	/// A looping clip that a played delta sequence is layered over, as Source plays an additive sequence on top of the pose
	/// beneath it. Left 4 Dead's melee viewmodels author every swing as a delta over the idle. Without it a delta clip plays by itself.
	/// </summary>
	public string DeltaBase { get; set; }

	/// <summary>
	/// Sequences that play with a clip, keyed by that clip. Left 4 Dead splits each viewmodel action in two: the clip holds the
	/// hands' grip, and its <c>*_layer</c> twin, a delta, carries the motion (the draw coming up, the recoil, the reload's
	/// swing) and the sounds and brass. A delta twin is layered over the clip as it plays, and its events fire with the
	/// clip's; an event the clip itself already carries at the same cycle fires once.
	/// </summary>
	public IReadOnlyDictionary<string, string> LayerTwins { get; set; } = new Dictionary<string, string>();

	public void SetPoseParameter( string name, float value ) => Set( _poses, "pose:", name, value );
	public void SetMoveYaw( Vector3 velocity, Rotation facing )
	{
		var travel = velocity.WithZ( 0 );
		SetPoseParameter( "move_yaw", travel.LengthSquared > 100 ? Angles.NormalizeAngle( Rotation.LookAt( travel ).Yaw() - facing.Yaw() ) : 0 );
	}

	/// <summary>Ground distance per second at the same directional blend the graph is playing.</summary>
	public float GroundSpeed( SourceModelSequenceData sequence )
	{
		if ( sequence is null ) return 0;
		if ( sequence.BlendAxes is not [{ Parameter: "move_yaw" } axis] || !_poses.TryGetValue( "move_yaw", out var pose ) )
			return sequence.GroundSpeed;

		var stops = axis.Positions;
		var motion = sequence.BlendGridMovement;
		var speeds = sequence.BlendGridSpeeds;
		if ( motion.Length != stops.Length || speeds.Length != stops.Length ) return sequence.GroundSpeed;

		var yaw = Wrap( axis, pose.Value );
		for ( var i = 1; i < stops.Length; i++ )
		{
			if ( yaw > stops[i] || stops[i] <= stops[i - 1] ) continue;
			var t = Math.Clamp( (yaw - stops[i - 1]) / (stops[i] - stops[i - 1]), 0, 1 );
			var a = motion[i - 1];
			var b = motion[i];
			if ( a.IsNearlyZero() || b.IsNearlyZero() ) return MathX.Lerp( speeds[i - 1], speeds[i], t );
			// The model blends travel per cycle and cycles per second independently.
			return Vector3.Lerp( a, b, t ).Length * MathX.Lerp( speeds[i - 1] / a.Length, speeds[i] / b.Length, t );
		}
		return sequence.GroundSpeed;
	}

	public void SetLayerWeight( string layer, float weight ) => Set( _layerWeights, "layer:", layer, weight );

	static void Set( Dictionary<string, Parameter> parameters, string prefix, string name, float value )
	{
		if ( !parameters.TryGetValue( name, out var parameter ) )
			parameters[name] = parameter = new Parameter { Name = name, Key = prefix + name };
		parameter.Value = value;
	}

	public event Action<SourceModelSequenceData.Event> EventFired;
	public string Current { get; private set; }
	public bool IsReady => _graph.IsValid() && _renderer.IsValid() && _renderer.Animation.IsValid;
	public float Duration => ClipDuration( Current );
	public float ClipDuration( string name ) => _model?.AnimationClips().TryGetValue( name ?? "", out var clip ) == true ? clip.Duration : 0;
	public float Elapsed => _elapsed;
	/// <summary>Source can advance a transition once its authored fade-out begins.</summary>
	public bool InFadeOut => ClipTime >= Duration - (_sequences.Get( Current )?.FadeOut ?? 0);
	public bool Finished => ClipTime >= Duration;

	/// <summary>
	/// Builds the graph once per model, starting directly in <paramref name="initial"/> so the first clip does not blend in from another.
	/// A model with none of the choices playable is not tried again.
	/// </summary>
	public bool Ensure( SkinnedModelRenderer renderer, IEnumerable<(string Name, bool Loop)> choices, string initial = null,
		Model animationModel = null, Skeleton targetSkeleton = null, Func<Clip, Clip> retarget = null )
	{
		if ( !renderer.IsValid() || !renderer.Model.IsValid() ) return false;
		animationModel ??= renderer.Model;
		if ( !animationModel.AnimationSkeleton().IsValid() ) return false;
		if ( _model == animationModel && _graph.IsValid() ) return true;
		if ( _unplayable == animationModel ) return false;
		Dispose();
		_model = animationModel;
		_renderer = renderer;
		_npc = Application.IsDedicatedServer ? null : renderer.GetComponentInParent<Sandbox.Npcs.BaseNpc>();
		_npcMount = _npc?.Renderer == renderer ? Sandbox.Mounting.Directory.Get( MountContent.Of( _model ) ) as SourceGameMount : null;
		_sequences = ModelSequences.Of( _model );
		_eventSounds.Clear();
		_axes.Clear();
		_gestures = [];
		_gesture = null;
		_overlays.Clear();
		var available = choices.Where( x => !string.IsNullOrWhiteSpace( x.Name ) && HasClip( x.Name ) )
			.DistinctBy( x => x.Name, StringComparer.OrdinalIgnoreCase )
			.OrderBy( x => string.Equals( x.Name, initial, StringComparison.OrdinalIgnoreCase ) ? 0 : 1 ).ToArray();
		if ( available.Length == 0 )
		{
			_unplayable = _model;
			_model = null;
			return false;
		}

		if ( retarget is null && !Application.IsDedicatedServer )
		{
			var mount = MountContent.Of( _model );
			var female = _npcMount?.IsFemaleActor( _model.ResourcePath ) == true;
			foreach ( var evt in _sequences.Events )
			{
				if ( string.IsNullOrWhiteSpace( evt.Options ) ) continue;
				if ( evt.Name == "AE_CL_STOPSOUND" )
					(_stoppableSounds ??= new( StringComparer.OrdinalIgnoreCase )).TryAdd( evt.Options, null );
				else if ( Sounds.IsSoundEvent( evt ) && !_eventSounds.ContainsKey( evt.Options ) )
					_eventSounds[evt.Options] = Sounds.Sound( evt.Options, mount, female );
			}
		}

		// Plain sequence players only differ by their ordered clips and looping flags.
		_sharedGraph = targetSkeleton is null && retarget is null && !UseBlendGrids
			&& Gestures.Count == 0 && OverlayLayers.Count == 0 && BoneLocks.Count == 0 && string.IsNullOrEmpty( DeltaBase );
		_splitSlots = available.Length * 2 > GraphBuilder.StateMachineBuilder.MaxStates;
		Graph Build() => BuildGraph( available, targetSkeleton, retarget );
		_graph = _sharedGraph ? _model.AnimationClips().GetPlaybackGraph( available, Build ) : Build();
		renderer.Animation.Graph = _graph;
		renderer.UseAnimGraph = true;
		// The first state is the graph's default, so the first Play lands on slot 0 without a transition.
		_slot = 1;
		Play( available[0].Name, restart: true );
		return true;
	}

	Graph BuildGraph( (string Name, bool Loop)[] available, Skeleton targetSkeleton, Func<Clip, Clip> retarget )
	{
		var builder = Graph.Builder;
		builder.WithSkeleton( targetSkeleton ?? _model.AnimationSkeleton() );
		Clip ResolveClip( string name )
		{
			var clip = _model.AnimationClips()[name];
			return retarget is null ? clip : retarget( clip );
		}
		// Two playback slots let a repeated shot crossfade from the current pose.
		// ResetTime on a shared parameter also rewinds the outgoing clip, causing
		// a visible snap on shots, shell inserts and interrupted reloads.
		var clips = available.SelectMany( x => Enumerable.Range( 0, 2 ).Select( slot => (x.Name, x.Loop, Slot: slot, Key: $"{x.Name}:{slot}") ) ).ToArray();
		var selected = builder.IdParameter( "sequence", _splitSlots ? ["first", "second"] : clips.Select( x => x.Key ).ToArray() );
		var names = available.Select( x => x.Name ).ToArray();
		var slotIds = _splitSlots ? new[] { builder.IdParameter( "clip0", names ), builder.IdParameter( "clip1", names ) } : null;
		var fade = _splitSlots ? builder.AddControlParameter( "sequenceFade", GraphBuilder.NodeKind.Float, new() { Max = 4 } ) : null;
		var speeds = Enumerable.Range( 0, 2 ).Select( slot => builder.AddControlParameter( $"rate{slot}", GraphBuilder.NodeKind.Float,
			new() { DefaultFloat = 1, Min = 0, Max = 4 } ) ).ToArray();
		var poseLayers = (_model.GetData<SourceModelPoseLayerData[]>() ?? []).Where( p => p.Clips.Length >= 2 && p.Clips.Length == p.Positions.Length
			&& p.Clips.All( HasClip ) ).ToArray();
		var poseParameters = poseLayers.GroupBy( p => p.Parameter ).ToDictionary( g => g.Key,
			g => builder.AddControlParameter( $"pose:{g.Key}", GraphBuilder.NodeKind.Float,
				new() { DefaultFloat = 0, Min = g.SelectMany( p => p.Positions ).Min(), Max = g.SelectMany( p => p.Positions ).Max() } ),
			StringComparer.OrdinalIgnoreCase );
		// Only the chosen sequences: checking a blend's clips decodes them.
		var staticBlends = available.Select( x => _sequences.Get( x.Name ) ).Where( s => s is not null && !string.IsNullOrWhiteSpace( s.BlendParameter ) && s.BlendClips.Length >= 2
			&& s.BlendClips.Length == s.BlendPositions.Length && s.BlendClips.All( HasClip ) ).ToDictionary( s => s.Name, StringComparer.OrdinalIgnoreCase );
		foreach ( var blend in staticBlends.Values )
			if ( !poseParameters.ContainsKey( blend.BlendParameter ) )
				poseParameters.Add( blend.BlendParameter, builder.AddControlParameter( $"pose:{blend.BlendParameter}", GraphBuilder.NodeKind.Float,
					new() { DefaultFloat = 0, Min = blend.BlendPositions.Min(), Max = blend.BlendPositions.Max() } ) );

		bool HasGrid( SourceModelSequenceData sequence ) => sequence.BlendAxes.Length is 1 or 2
			&& sequence.BlendGrid.Length == sequence.BlendAxes.Aggregate( 1, ( n, a ) => n * a.Positions.Length )
			&& sequence.BlendGrid.All( HasClip );

		// The builder takes every control parameter before the first node, so the grids' axes, the layer
		// weights and the gesture selection are declared here, ahead of the clips that use them.
		var gridded = available.Select( x => _sequences.Get( x.Name ) )
			.Where( s => UseBlendGrids && s is { Delta: false } && !staticBlends.ContainsKey( s.Name ) && HasGrid( s ) );
		var clipLayers = available.Select( x => _sequences.Get( x.Name ) )
			.Where( s => UseBlendGrids && s is { Delta: false, AdditiveLayers.Length: > 0 } )
			.ToDictionary( s => s.Name, s => s.AdditiveLayers.Select( _sequences.Get ).Where( layer => layer is { Delta: true } && HasGrid( layer ) ).ToArray(), StringComparer.OrdinalIgnoreCase );
		foreach ( var axis in gridded.Concat( clipLayers.Values.SelectMany( layers => layers ).Distinct() ).SelectMany( s => s.BlendAxes ) )
			Parameter( axis );
		_gestures = Gestures.Where( x => _sequences.Get( x ) is { Delta: true } && HasClip( x ) ).Distinct().ToArray();
		var gestureKeys = SlotKeys( _gestures );
		var gestureId = _gestures.Length > 0 ? builder.IdParameter( "gesture", gestureKeys ) : null;
		var gestureWeight = _gestures.Length > 0 ? builder.AddControlParameter( "gesture_weight", GraphBuilder.NodeKind.Float, new() { DefaultFloat = 0, Min = 0, Max = 1 } ) : null;
		var overlayParameters = new List<(string[] Keys, GraphBuilder.Node Id, GraphBuilder.Node Weight, GraphBuilder.Node[] Rates, Dictionary<string, SourceModelSequenceData[]> Companions)>();
		foreach ( var (name, list) in OverlayLayers )
		{
			var playable = list.Where( x => _sequences.Get( x ) is { Delta: false } && HasClip( x ) ).Distinct().ToArray();
			if ( playable.Length == 0 )
				continue;

			var overlay = new Overlay
			{
				Clips = playable,
				IdKey = $"overlay:{name}",
				WeightKey = $"overlay_weight:{name}",
				RateKeys = [$"overlay_rate0:{name}", $"overlay_rate1:{name}"]
			};
			_overlays[name] = overlay;
			var keys = SlotKeys( playable );
			var companions = playable.ToDictionary( x => x, x => _sequences.Get( x ).AdditiveLayers.Select( _sequences.Get )
				.Where( a => a is { Delta: true } && (HasGrid( a ) || HasClip( a.Name )) ).ToArray() );
			foreach ( var axis in companions.Values.SelectMany( x => x ).Where( HasGrid ).SelectMany( x => x.BlendAxes ) )
				Parameter( axis );
			overlayParameters.Add( (keys, builder.IdParameter( overlay.IdKey, keys ),
				builder.AddControlParameter( overlay.WeightKey, GraphBuilder.NodeKind.Float, new() { DefaultFloat = 0, Min = 0, Max = 1 } ),
				overlay.RateKeys.Select( key => builder.AddControlParameter( key, GraphBuilder.NodeKind.Float, new() { DefaultFloat = 1, Min = 0, Max = 4 } ) ).ToArray(),
				companions) );
		}

		var locks = BoneLocks.Where( x => _model.Bones.GetBone( x.Effector ) is not null && _model.Bones.GetBone( x.Target ) is not null ).ToArray();
		var lockWeight = locks.Length > 0 ? builder.AddControlParameter( $"layer:{BoneLockLayer}", GraphBuilder.NodeKind.Float, new() { DefaultFloat = 0, Min = 0, Max = 1 } ) : null;

		GraphBuilder.Node Parameter( SourceModelSequenceData.BlendAxis axis )
		{
			_axes.TryAdd( axis.Parameter, axis );
			if ( poseParameters.TryGetValue( axis.Parameter, out var existing ) )
				return existing;
			var node = builder.AddControlParameter( $"pose:{axis.Parameter}", GraphBuilder.NodeKind.Float, new() { DefaultFloat = 0, Min = axis.Min, Max = axis.Max } );
			poseParameters.Add( axis.Parameter, node );
			return node;
		}

		GraphBuilder.Node Cell( string clip, bool loop )
		{
			var animation = ResolveClip( clip );
			return animation.FrameCount <= 1
				? builder.Pose( animation, new GraphBuilder.PoseSettings() )
				: builder.Clip( animation, new() { Looping = loop, SampleRootMotion = false } );
		}

		// Blend along the first axis per row, then across rows.
		GraphBuilder.Node Grid( SourceModelSequenceData sequence )
		{
			var x = sequence.BlendAxes[0];
			GraphBuilder.Node Row( int row )
			{
				var blend = builder.BlendSpace( Parameter( x ), looping: sequence.Looping );
				for ( var i = 0; i < x.Positions.Length; i++ )
					blend.Add( x.Positions[i], Cell( sequence.BlendGrid[i + row * x.Positions.Length], sequence.Looping ) );
				return blend;
			}
			if ( sequence.BlendAxes.Length == 1 )
				return Row( 0 );
			var y = sequence.BlendAxes[1];
			var rows = builder.BlendSpace( Parameter( y ), looping: sequence.Looping );
			for ( var j = 0; j < y.Positions.Length; j++ )
				rows.Add( y.Positions[j], Row( j ) );
			return rows;
		}

		GraphBuilder.Node BasePose( string name, bool loop )
		{
			// A clip left empty beside an absolute twin that carries its motion plays as the twin: Left 4 Dead 2's updated SPAS and
			// auto shotgun keep their whole reload in reload_layer, reload_loop_layer and reload_end_layer, the clips themselves still.
			if ( _sequences.Get( name ) is { Delta: false } && LayerTwins.TryGetValue( name, out var absoluteName )
				&& _sequences.Get( absoluteName ) is { Delta: false } absolute && HasClip( absolute.Name )
				&& Motionless( name ) && !Motionless( absolute.Name ) )
				return OwnPose( absolute.Name, loop );
			// A clip with a delta twin plays as the twin over the base: the twin is the clip less the model's idle_raw, so over
			// the idle it is the clip as authored, with the idle's own layers (look_poses) kept. The clip itself, often masked to
			// the bones it alone moves, would only show part of the motion. A delta clip's twin is the same motion again, and a
			// twin the clip already layers (the pistol's idle_layer) is in it.
			if ( _sequences.Get( name ) is not { Delta: false } own || !LayerTwins.TryGetValue( name, out var twinName )
				|| _sequences.Get( twinName ) is not { Delta: true } twin || !HasClip( twin.Name )
				|| own.AdditiveLayers.Contains( twin.Name, StringComparer.OrdinalIgnoreCase )
				|| string.IsNullOrEmpty( DeltaBase ) || string.Equals( DeltaBase, name, StringComparison.OrdinalIgnoreCase )
				|| !HasClip( DeltaBase ) || _sequences.Get( DeltaBase ) is { Delta: true } )
				return OwnPose( name, loop );
			var over = builder.Layers( Playback( DeltaBase, true ) );
			over.AddLayer( builder.Clip( ResolveClip( twin.Name ), new() { Looping = own.Looping, SampleRootMotion = false } ),
				new() { BlendMode = GraphBuilder.LayerBlendMode.Additive, IgnoreEvents = true } );
			return over;
		}

		GraphBuilder.Node OwnPose( string name, bool loop )
		{
			if ( staticBlends.TryGetValue( name, out var sequence ) )
			{
				var blend = builder.BlendSpace( poseParameters[sequence.BlendParameter], looping: false );
				for ( var i = 0; i < sequence.BlendClips.Length; i++ )
					blend.Add( sequence.BlendPositions[i], builder.Pose( ResolveClip( sequence.BlendClips[i] ), new GraphBuilder.PoseSettings() ) );
				return blend;
			}
			var metadata = _sequences.Get( name );
			if ( UseBlendGrids && metadata is { Delta: false } && HasGrid( metadata ) )
				return Grid( metadata );
			var played = builder.Clip( ResolveClip( name ), new() { Looping = metadata?.Looping ?? loop, SampleRootMotion = false } );
			// With a base to lay it over, a delta adds to the base, and a masked sequence (one whose weightlist covers only some
			// bones, such as Left 4 Dead's AK-47 reload) replaces the base on the bones it covers. Played on its own, a masked
			// clip leaves every other bone in the reference pose, which throws a viewmodel out of view.
			var masked = metadata is { Delta: false, BoneMask: { Length: > 0 } };
			if ( metadata is not ({ Delta: true } or { BoneMask.Length: > 0 }) || string.IsNullOrEmpty( DeltaBase ) || string.Equals( DeltaBase, name, StringComparison.OrdinalIgnoreCase )
				|| !HasClip( DeltaBase ) || _sequences.Get( DeltaBase ) is { Delta: true } )
				return played;
			var over = builder.Layers( Playback( DeltaBase, true ) );
			over.AddLayer( played, masked
				? new() { BlendMode = GraphBuilder.LayerBlendMode.Overlay, BoneMask = builder.BoneMask( metadata.BoneMask ) }
				: new() { BlendMode = GraphBuilder.LayerBlendMode.Additive } );
			return over;
		}

		// Aiming is authored per sequence. Layer its grids before the state machine blends
		// the pose, so a run, shot or reload each carries its own arm position.
		var poseGrids = new Dictionary<string, GraphBuilder.Node>( StringComparer.OrdinalIgnoreCase );
		GraphBuilder.Node Playback( string name, bool loop )
		{
			var pose = BasePose( name, loop );
			if ( !clipLayers.TryGetValue( name, out var companions ) || companions.Length == 0 )
				return pose;

			var layered = builder.Layers( pose );
			foreach ( var companion in companions )
			{
				if ( !poseGrids.TryGetValue( companion.Name, out var grid ) )
				{
					grid = Grid( companion );
					if ( companion.BlendGrid.All( cell => _model.AnimationClips()[cell].FrameCount <= 1 ) )
						poseGrids[companion.Name] = grid;
				}
				layered.AddLayer( grid, new() { BlendMode = GraphBuilder.LayerBlendMode.Additive, IgnoreEvents = true } );
			}
			return layered;
		}

		// One state per key, switched by an id parameter, with a transition from every state to every other.
		GraphBuilder.StateMachineBuilder Selector( GraphBuilder.Node id, IReadOnlyList<string> keys, Func<int, GraphBuilder.Node> state, Func<int, int, float> duration, GraphBuilder.Easing easing = GraphBuilder.Easing.Linear )
		{
			var machine = builder.StateMachine();
			var states = keys.Select( ( _, i ) => machine.AddState( state( i ) ) ).ToArray();
			for ( var to = 0; to < states.Length; to++ )
			{
				var condition = builder.IdCompare( id, keys[to] );
				for ( var from = 0; from < states.Length; from++ )
					if ( from != to )
						machine.AddTransition( states[from], states[to], condition,
							new GraphBuilder.TransitionSettings { Duration = duration( from, to ), BlendEasing = easing, ClampDuration = false, CanBeForced = true } );
			}
			return machine;
		}

		GraphBuilder.StateMachineBuilder SlotMachine()
		{
			var machine = builder.StateMachine();
			GraphBuilder.StateMachineBuilder.State State( int i ) => machine.AddState( builder.SpeedScale( builder.IdBasedSelector( slotIds[i],
				available.Select( x => (x.Name, Playback( x.Name, x.Loop )) ) ), speeds[i] ) );
			var first = State( 0 );
			var second = State( 1 );
			var transition = new GraphBuilder.TransitionSettings { DurationOverride = fade, BlendEasing = GraphBuilder.Easing.InOutSine, CanBeForced = true };
			machine.AddTransition( first, second, builder.IdCompare( selected, "second" ), transition );
			machine.AddTransition( second, first, builder.IdCompare( selected, "first" ), transition );
			return machine;
		}
		var main = _splitSlots ? SlotMachine() : Selector( selected, clips.Select( x => x.Key ).ToArray(), i => builder.SpeedScale( Playback( clips[i].Name, clips[i].Loop ), speeds[clips[i].Slot] ), ( from, to ) =>
			// A completed reload still needs its authored fade into idle; clamping to the outgoing clip's remaining time makes that fade zero.
			_sequences.Get( clips[from].Name ) is { } outgoing && _sequences.Get( clips[to].Name ) is { } incoming
				? incoming.Snap ? 0 : MathF.Min( outgoing.FadeOut, incoming.FadeIn )
				: 0.08f, GraphBuilder.Easing.InOutSine ); // Closest built-in curve to the Source sequence fade (smoothstep).
		var layers = builder.Layers( main.Build() );
		foreach ( var overlay in overlayParameters )
		{
			// A two-slot machine per overlay layer, masked per clip by its sequence's weightlist; looping in the graph either way,
			// as a one-shot fades out before its end and a caller may loop a non-looping clip.
			// The inactive state must share the clips' parent space; ZeroPose is additive.
			var machine = Selector( overlay.Id, overlay.Keys, i => i == 0 ? builder.ReferencePose()
				: builder.SpeedScale( builder.Clip( ResolveClip( ClipOf( overlay.Keys[i] ) ), new() { Looping = true, SampleRootMotion = false } ), overlay.Rates[SlotOf( overlay.Keys[i] )] ),
				( _, _ ) => 0.15f );
			layers.AddLayer( machine, new() { BlendMode = GraphBuilder.LayerBlendMode.Overlay, IgnoreEvents = true, Weight = overlay.Weight, BoneMask = OverlayMask( builder, overlay.Keys, overlay.Id ) } );

			// A masked clip's additive layers (the spine of an arm gesture, an aim matrix) play beside it, keyed by the overlay's selection
			// so they switch and restart with it, one layer per position in the clips' AdditiveLayers lists.
			var depth = overlay.Companions.Values.Max( x => x.Length );
			for ( var index = 0; index < depth; index++ )
			{
				var position = index;
				var companions = Selector( overlay.Id, overlay.Keys, i =>
				{
					var clip = i == 0 ? null : ClipOf( overlay.Keys[i] );
					if ( clip is null || overlay.Companions[clip].Length <= position )
						return builder.ZeroPose();
					var sequence = overlay.Companions[clip][position];
					var node = HasGrid( sequence ) ? Grid( sequence ) : Cell( sequence.Name, true );
					return builder.SpeedScale( node, overlay.Rates[SlotOf( overlay.Keys[i] )] );
				}, ( _, _ ) => 0.15f );
				layers.AddLayer( companions, new() { BlendMode = GraphBuilder.LayerBlendMode.Additive, IgnoreEvents = true, Weight = overlay.Weight } );
			}
		}
		foreach ( var pose in poseLayers )
		{
			var blend = builder.BlendSpace( poseParameters[pose.Parameter], looping: false );
			for ( var i = 0; i < pose.Clips.Length; i++ )
				blend.Add( pose.Positions[i], builder.Pose( ResolveClip( pose.Clips[i] ), new GraphBuilder.PoseSettings() ) );
			layers.AddLayer( blend, new() { BlendMode = GraphBuilder.LayerBlendMode.Additive, IgnoreEvents = true } );
		}
		if ( _gestures.Length > 0 )
		{
			// One-shot additive gestures, two slots each so a repeat restarts cleanly.
			var gestures = Selector( gestureId, gestureKeys, i => i == 0 ? builder.ZeroPose()
				: builder.Clip( ResolveClip( ClipOf( gestureKeys[i] ) ), new() { Looping = false, SampleRootMotion = false } ), ( _, _ ) => 0.1f );
			layers.AddLayer( gestures, new() { BlendMode = GraphBuilder.LayerBlendMode.Additive, IgnoreEvents = true, Weight = gestureWeight } );
		}
		GraphBuilder.Node root = layers;
		foreach ( var (effector, target) in locks )
			root = builder.TwoBoneIK( root, effector, builder.BoneTarget( target ), new() { WorldSpace = false, Weight = lockWeight, BlendTime = 0 } );
		return builder.Create( root, "Mounted animation" );
	}

	// Mounted clips decode on first lookup; a sequence that fails to decode is listed but has no clip.
	bool HasClip( string name ) => _model.AnimationClips().TryGetValue( name, out var clip ) && clip is not null;

	/// <summary>"none", then two slot keys per clip, such as reload:0 and reload:1.</summary>
	static string[] SlotKeys( IEnumerable<string> clips ) => clips.SelectMany( x => new[] { $"{x}:0", $"{x}:1" } ).Prepend( None ).ToArray();
	readonly Dictionary<string, bool> _motionless = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Whether a clip holds every bone still from start to end: an animation compiled with no frames of its own.</summary>
	bool Motionless( string name )
	{
		if ( _motionless.TryGetValue( name, out var known ) ) return known;
		var still = true;
		if ( _model?.AnimationClips().TryGetValue( name, out var clip ) == true && clip.FrameCount > 1 )
		{
			var bones = Math.Min( _model.Bones.AllBones.Count(), clip.TrackCount );
			for ( var bone = 0; bone < bones && still; bone++ )
			{
				var start = clip.GetLocalTransform( 0, bone );
				foreach ( var cycle in new[] { 0.33f, 0.66f, 0.99f } )
				{
					var at = clip.GetLocalTransform( cycle, bone );
					if ( at.Position.Distance( start.Position ) > 0.01f || at.Rotation.Distance( start.Rotation ) > 0.1f ) { still = false; break; }
				}
			}
		}
		return _motionless[name] = still;
	}

	static string ClipOf( string key ) => key[..key.LastIndexOf( ':' )];
	static int SlotOf( string key ) => key[^1] - '0';

	/// <summary>The overlay's bone mask, switched with its selection when its clips' weightlists differ.</summary>
	GraphBuilder.Node OverlayMask( GraphBuilder builder, string[] keys, GraphBuilder.Node id )
	{
		var masks = new Dictionary<string, GraphBuilder.Node>();
		GraphBuilder.Node Mask( string clip )
		{
			var name = _sequences.Get( clip ).BoneMask ?? "";
			if ( !masks.TryGetValue( name, out var mask ) )
				masks[name] = mask = name == "" ? builder.BoneMask( 1f ) : builder.BoneMask( name );
			return mask;
		}
		var options = keys.Skip( 1 ).Select( key => (key, Mask( ClipOf( key ) )) ).ToArray();
		return masks.Count == 1 ? masks.Values.First()
			: builder.BoneMaskSelector( id, builder.BoneMask( 0f ), options, new() { SwitchDynamically = true, BlendTime = 0.15f } );
	}

	/// <summary>
	/// Plays a clip from <see cref="OverlayLayers"/> on the named layer, fading in by the sequence's fadein; a one-shot fades out
	/// on its own at the end. <paramref name="loop"/> overrides the sequence's looping. Returns false when the layer cannot play it.
	/// </summary>
	public bool PlayOverlay( string layer, string clip, float rate = 1, bool restart = false, bool? loop = null )
	{
		if ( !_overlays.TryGetValue( layer ?? "", out var overlay ) || !overlay.Clips.Contains( clip ) )
			return false;

		if ( overlay.Clip != clip || restart || !overlay.Active && overlay.Weight <= 0 )
		{
			var sequence = _sequences.Get( clip );
			overlay.Clip = clip;
			overlay.Slot = 1 - overlay.Slot;
			overlay.Selection = $"{clip}:{overlay.Slot}";
			overlay.Started = 0;
			overlay.Looping = loop ?? sequence.Looping;
			overlay.Duration = _model.AnimationClips()[clip].Duration;
			overlay.FadeIn = MathF.Max( sequence.FadeIn, 0.05f );
			overlay.FadeOut = MathF.Max( sequence.FadeOut, 0.05f );
		}

		overlay.Active = true;
		overlay.Rate = Math.Clamp( rate, 0.01f, 4 );
		return true;
	}

	/// <summary>Fades the named overlay layer out.</summary>
	public void StopOverlay( string layer )
	{
		if ( _overlays.TryGetValue( layer ?? "", out var overlay ) )
			overlay.Active = false;
	}

	/// <summary>How far the named overlay layer has faded in.</summary>
	public float OverlayWeight( string layer ) => _overlays.TryGetValue( layer ?? "", out var overlay ) ? overlay.Weight : 0;

	/// <summary>The clip the named overlay layer is showing, until it has faded out.</summary>
	public string OverlayClip( string layer ) => _overlays.TryGetValue( layer ?? "", out var overlay ) && (overlay.Active || overlay.Weight > 0) ? overlay.Clip : null;

	/// <summary>Layers a one-shot additive gesture from <see cref="Gestures"/> over whatever is playing.</summary>
	public bool PlayGesture( string name )
	{
		if ( !_gestures.Contains( name ) || !_model.AnimationClips().TryGetValue( name, out var clip ) )
			return false;
		_gestureSlot = 1 - _gestureSlot;
		_gesture = $"{name}:{_gestureSlot}";
		_gestureEnd = clip.Duration;
		return true;
	}

	public void Play( string name, float rate = 1, bool restart = false )
	{
		if ( _model?.AnimationClips().ContainsKey( name ?? "" ) != true ) return;
		if ( Current != name || restart )
		{
			// Flush the last interval before changing clips, including cycle-one
			// events when the caller switches to idle on the finishing frame.
			if ( Current is not null ) DispatchEvents();
			_fade = _sequences.Get( Current ?? "" ) is { } outgoing && _sequences.Get( name ) is { } incoming
				? incoming.Snap ? 0 : MathF.Min( outgoing.FadeOut, incoming.FadeIn ) : 0.08f;
			Current = name;
			_elapsed = 0;
			_rateStarted = _clipOffset = 0;
			_eventTime = -0.0001f;
			_slot = 1 - _slot;
			_slotClips[_slot] = name;
			_selection = _splitSlots ? (_slot == 0 ? "first" : "second") : $"{name}:{_slot}";
		}
		rate = Math.Clamp( rate, 0.01f, 4 );
		if ( rate != _rate )
		{
			_clipOffset = ClipTime;
			_rateStarted = _elapsed;
			_rate = rate;
		}
		_rates[_slot] = _rate;
	}

	internal void ApplySequence( SkinnedModelRenderer renderer )
	{
		var parameters = renderer.Animation.Parameters;
		if ( _splitSlots )
		{
			parameters.TrySet( "clip0", _slotClips[0] ?? Current );
			parameters.TrySet( "clip1", _slotClips[1] ?? Current );
			parameters.TrySet( "sequenceFade", _fade );
		}
		parameters.TrySet( "sequence", _selection );
		parameters.TrySet( "rate0", _rates[0] );
		parameters.TrySet( "rate1", _rates[1] );
		foreach ( var pose in _poses.Values )
			parameters.TrySet( pose.Key, _axes.TryGetValue( pose.Name, out var axis ) ? Wrap( axis, pose.Value ) : pose.Value );
	}

	public void Tick()
	{
		if ( !IsReady ) return;
		ApplySequence( _renderer );
		var parameters = _renderer.Animation.Parameters;
		foreach ( var layer in _layerWeights.Values )
			parameters.TrySet( layer.Key, layer.Value );
		if ( _gestures.Length > 0 )
		{
			var active = _gesture is not null && _gestureEnd > 0;
			parameters.TrySet( "gesture", active ? _gesture : None );
			parameters.TrySet( "gesture_weight", active ? 1f : 0f );
		}
		foreach ( var overlay in _overlays.Values )
		{
			// A one-shot starts fading out so that it is gone as its last frame plays.
			var remaining = overlay.Looping ? float.MaxValue : (overlay.Duration - overlay.Started * overlay.Rate) / overlay.Rate;
			if ( remaining <= 0 )
				overlay.Active = false;
			var target = overlay.Active ? MathF.Min( 1, remaining / overlay.FadeOut ) : 0;
			var fade = target > overlay.Weight ? overlay.FadeIn : overlay.FadeOut;
			overlay.Weight = target > overlay.Weight ? MathF.Min( target, overlay.Weight + Time.Delta / fade ) : MathF.Max( target, overlay.Weight - Time.Delta / fade );
			parameters.TrySet( overlay.IdKey, overlay.Weight > 0 && overlay.Clip is not null ? overlay.Selection : None );
			parameters.TrySet( overlay.WeightKey, overlay.Weight );
			parameters.TrySet( overlay.RateKeys[overlay.Slot], overlay.Rate );
		}
		DispatchEvents();
	}

	/// <summary>A pose parameter in its axis range: wrapped for periodic axes such as move_yaw, clamped otherwise.</summary>
	static float Wrap( SourceModelSequenceData.BlendAxis axis, float value )
	{
		if ( axis.Loop > 0 )
			value = axis.Min + ((value - axis.Min) % axis.Loop + axis.Loop) % axis.Loop;
		return Math.Clamp( value, axis.Min, axis.Max );
	}

	SoundEvent EventSound( SourceModelSequenceData.Event evt )
	{
		if ( !Sounds.IsSoundEvent( evt ) || evt.Options is not { } name || !_eventSounds.TryGetValue( name, out var sound ) ) return null;
		return sound.IsValid() ? sound : _eventSounds[name] = Sounds.Refresh( sound );
	}

	internal bool PlaysSound( string clip, SoundEvent sound ) =>
		_sequences?.Get( clip )?.Events.Any( evt => EventSound( evt ) == sound ) == true
		|| LayerTwins.TryGetValue( clip ?? "", out var companion ) && _sequences?.Get( companion )?.Events.Any( evt => EventSound( evt ) == sound ) == true;

	void DispatchEvents()
	{
		if ( _sequences?.Get( Current ) is not { } sequence || Duration <= 0 ) return;
		var time = ClipTime;
		var end = sequence.Looping ? time : MathF.Min( time, Duration );
		var firstLoop = sequence.Looping ? Math.Max( 0, (int)(_eventTime / Duration) ) : 0;
		var lastLoop = sequence.Looping ? (int)(end / Duration) : 0;
		// A stalled tab must not release minutes of accumulated footsteps at once.
		firstLoop = Math.Max( firstLoop, lastLoop - 1 );
		var events = sequence.Events;
		if ( LayerTwins.TryGetValue( sequence.Name, out var companion ) && _sequences.Get( companion ) is { Events.Length: > 0 } layer )
			events = [.. events, .. layer.Events.Where( e => !sequence.Events.Any( own => own.Name == e.Name && own.Id == e.Id
				&& own.Options == e.Options && MathF.Abs( own.Cycle - e.Cycle ) < 0.01f ) )];
		for ( var loop = firstLoop; loop <= lastLoop; loop++ )
			foreach ( var evt in events )
			{
				var eventTime = (loop + evt.Cycle) * Duration;
				if ( eventTime > _eventTime && eventTime <= end )
				{
					if ( EventSound( evt ) is { } sound )
					{
						var handle = _renderer.GameObject.PlaySound( sound );
						if ( _stoppableSounds?.TryGetValue( evt.Options, out var previous ) == true )
						{
							previous?.Stop();
							_stoppableSounds[evt.Options] = handle;
						}
					}
					else if ( evt.Name == "AE_CL_STOPSOUND" && evt.Options is { } name )
						_stoppableSounds?.GetValueOrDefault( name )?.Stop();
					else
						_npcMount?.PlayNpcEvent( _npc, sequence, evt );
					EventFired?.Invoke( evt );
				}
			}
		_eventTime = end;
	}

	public void Dispose()
	{
		if ( _renderer.IsValid() && _renderer.Animation.Graph == _graph ) _renderer.Animation.Graph = null;
		if ( _stoppableSounds is not null )
		{
			foreach ( var handle in _stoppableSounds.Values ) handle?.Stop();
			_stoppableSounds = null;
		}
		if ( !_sharedGraph ) _graph?.Dispose();
		_graph = null;
		_model = null;
		Current = null;
	}
}
