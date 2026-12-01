using System;

namespace Source1.L4d2;

/// <summary>
/// The wounds on an infected body, as Left 4 Dead 2 renders them (CModelRenderSystem::SetupInfectedWoundRenderData):
/// <list type="bullet">
/// <item>The infected shader cuts each wound's ellipsoids out of the body, staining the edge with blood
/// (SourceInfectedWound* attributes).</item>
/// <item>The wound's own model, the flesh and bone inside, is drawn in the gap, bone-merged to the body.</item>
/// <item>It opens with its blood effect (one of its ParticleEffect, by weight, held to its ParticleAttach) and a splat
/// (Blood.Splat; Melee.HitLimb for a blade, Blood.Spurt where a part comes off).</item>
/// <item>A Blood decal is thrown on whatever is behind the body along the blow, and its gibs are thrown free
/// (<see cref="InfectedGib"/>).</item>
/// </list>
/// The host picks wounds (<see cref="GoreRules"/>) and every client opens them. A corpse takes its body's wounds over
/// (<see cref="CarryTo"/>), and keeps them when it turns ragdoll.
/// </summary>
[Title( "L4D2 Infected Wounds" )]
[Category( "Left 4 Dead 2" )]
public sealed class InfectedWounds : Component
{
	const int MaxShapes = 4;
	/// <summary>The blood splats a body keeps, newest first out of the shader's room for them.</summary>
	const int MaxSplats = 16;
	/// <summary>How far behind the body a blow's blood reaches a wall or floor.</summary>
	const float BloodReach = 160;
	/// <summary>
	/// How fast a wound's blood carries on along the blow (its control point 1). Approximation: the game's value isn't recovered;
	/// this is about the speed of the effects' own sprays.
	/// </summary>
	const float BloodSpeed = 120;
	/// <summary>
	/// The longest a wound's blood streak is drawn. Deviation: Source draws a streak as long as its drop's speed times its trail
	/// time (gore_wound_brain_drops: 0.45 to 0.525 s under gravity 800), which outruns the drop's own fall; from a head lying on the
	/// ground the drops pour into the floor and leave their streaks standing up out of it, hundreds of units tall.
	/// </summary>
	const float MaxBloodStreak = 24;

	static void ShortenStreaks( GameObject effect )
	{
		if ( !effect.IsValid() ) return;
		foreach ( var streak in effect.Components.GetAll<ParticleSpriteRenderer>( FindMode.EverythingInSelfAndDescendants ).Where( x => x.VelocityStretch ) )
			streak.StretchLengthLimits = new Vector2( MathF.Min( streak.StretchLengthLimits.x, MaxBloodStreak ), MaxBloodStreak );
	}

	[Property] public SkinnedModelRenderer Body { get; set; }
	[Property] public string MountName { get; set; }

	readonly List<DamageCutout> _wounds = new();
	readonly List<GameObject> _woundModels = new();
	readonly List<(GameObject Effect, string Attachment)> _effects = new();
	readonly List<Splat> _splats = new();
	// The bones of the parts taken off: they fold into the stump.
	readonly HashSet<string> _severed = new( StringComparer.OrdinalIgnoreCase );

	public IReadOnlyList<DamageCutout> Wounds => _wounds;

	/// <summary>The renderer to cut: the body's, or once a corpse turns ragdoll, the ragdoll's own.</summary>
	SkinnedModelRenderer Target()
	{
		if ( !Body.IsValid() )
			Body = GameObject.Components.Get<SkinnedModelRenderer>();
		return Body;
	}

	/// <summary>
	/// Host: opens the wound a blow calls for, if any fits, on every client. Returns it, so the death can follow from it (a part
	/// taken off falls limp). <paramref name="blow"/> is all the blow did, a shotgun's pellets together; by default its own damage.
	/// </summary>
	public DamageCutout Inflict( in DamageInfo info, bool killing, float? blow = null )
	{
		if ( !Networking.IsHost || Target() is not { } body ) return null;
		var cutouts = DamageCutouts.For( body.Model );
		var hitbox = GoreRules.HitboxIndex( body, info );
		var distance = info.Origin.Distance( info.Position );
		var wound = GoreRules.Pick( cutouts, _wounds, hitbox, info.Tags, distance, killing, blow ?? info.Damage );
		if ( wound is null ) return null;
		var direction = (info.Position - info.Origin).Normal;
		Open( wound.Name, info.Position, direction, info.Tags.Contains( DamageTags.Melee ) );
		return wound;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Open( string cutout, Vector3 position, Vector3 direction, bool blade )
	{
		if ( Target() is not { } body || DamageCutouts.For( body.Model ).FirstOrDefault( c => c.Name == cutout ) is not { } wound ) return;
		if ( _wounds.Contains( wound ) ) return;
		Add( wound );
		if ( Application.IsDedicatedServer ) return;

		ShowModel( wound );
		var severing = wound.Gibs.Length > 0;
		var sound = blade ? "Melee.HitLimb" : severing ? "Blood.Spurt" : "Blood.Splat";
		if ( Sounds.Sound( sound, MountName ) is { } splat ) Sound.Play( splat, position );
		// A head coming apart crunches too (Flesh.Break).
		if ( wound.TakesHead && Sounds.Sound( "Flesh.Break", MountName ) is { } crunch ) Sound.Play( crunch, position );
		if ( Pick( wound.Particles ) is { } particle )
		{
			var effect = string.IsNullOrEmpty( wound.ParticleAttach ) || body.GetAttachment( wound.ParticleAttach ) is not { } at
				? MountedEffects.Spawn( particle, new Transform( position, Rotation.LookAt( -direction ) ), MountName )
				: MountedEffects.Spawn( particle, at, MountName );
			ShortenStreaks( effect );
			// Its sprays carry on along the blow, as the game sets control point 1 to it.
			MountedEffects.SetControlPoint( effect, 1, direction * BloodSpeed );
			if ( effect.IsValid() && !string.IsNullOrEmpty( wound.ParticleAttach ) ) _effects.Add( (effect, wound.ParticleAttach) );
		}

		// Through the body and onto what is behind it.
		var behind = Scene.Trace.Ray( position, position + direction * BloodReach )
			.WithoutTags( "trigger", "player", "npc", "ragdoll", "projectile", "debris" ).IgnoreGameObjectHierarchy( GameObject ).Run();
		if ( behind.Hit && behind.GameObject.IsValid() ) BloodDecal( behind.GameObject, behind.HitPosition, behind.Normal, MountName );

		// z_infected_gib_count: a limb comes off whole; of a shattered head, a piece or two fly.
		var gibs = wound.Gibs.Length <= 2 ? wound.Gibs : wound.Gibs.OrderBy( _ => Game.Random.Float() ).Take( Game.Random.Int( 1, 2 ) ).ToArray();
		foreach ( var gib in gibs ) InfectedGib.Throw( body, MountName, gib, direction );
	}

	void Add( DamageCutout wound )
	{
		_wounds.Add( wound );
		foreach ( var bone in SeveredBones( wound ) ) _severed.Add( bone );
	}

	/// <summary>
	/// The bones a wound takes off: those its limb gibs are built on (the forearm and hand for a forearm, the neck and head for a
	/// decapitation). Pieces of a head or a torso leave the body's bones as they are.
	/// </summary>
	IEnumerable<string> SeveredBones( DamageCutout wound )
	{
		foreach ( var gib in wound.Gibs )
		{
			if ( gib.Contains( "_head" ) && gib.EndsWith( "_gib" ) || gib.Contains( "torso" ) ) continue;
			var model = Model.Load( $"mount://{MountName}/models/infected/limbs/{gib}.mdl.vmdl" );
			if ( model?.Physics is not { } physics ) continue;
			foreach ( var part in physics.Parts )
				if ( !string.IsNullOrEmpty( part.BoneName ) ) yield return part.BoneName;
		}
	}

	/// <summary>A blood splat in the rest pose: where, which way the blow went in, the way across it, and which decal.</summary>
	readonly record struct Splat( Vector3 Center, Vector3 Into, Vector3 Across, int Decal );

	/// <summary>
	/// Host: a shot or a cut bloodies the body where it lands, with one of the game's flesh impact decals (Impact.Flesh,
	/// decals/flesh/blood*) as its model decals do, held to the bone it hit in the rest pose so it moves with the body.
	/// </summary>
	public void Splatter( in DamageInfo info )
	{
		if ( !Networking.IsHost || Target() is not { } body || body.Model is not { } model || DamageCutouts.BindPose( model ) is not { } rest ) return;
		var into = info.Position - info.Origin;
		if ( into.LengthSquared < 0.01f ) return;
		var hit = info.Position;
		var bone = info.Hitbox?.Bone?.Name;
		if ( bone is null || !rest.ContainsKey( bone ) )
			bone = model.Bones.AllBones.Where( b => rest.ContainsKey( b.Name ) && body.TryGetBoneTransform( b.Name, out _ ) )
				.OrderBy( b => body.TryGetBoneTransform( b.Name, out var t ) ? t.Position.DistanceSquared( hit ) : float.MaxValue )
				.Select( b => b.Name ).FirstOrDefault();
		if ( bone is null || !body.TryGetBoneTransform( bone, out var now ) || !rest.TryGetValue( bone, out var then ) ) return;
		var center = then.PointToWorld( now.PointToLocal( info.Position ) );
		var direction = then.Rotation * (now.Rotation.Inverse * into.Normal);
		var across = Vector3.Cross( direction, Vector3.Random ).Normal;
		if ( across.LengthSquared < 0.5f ) across = Vector3.Cross( direction, Vector3.Up ).Normal;
		AddSplat( center, direction, across, Game.Random.Int( 0, 1000 ) );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void AddSplat( Vector3 center, Vector3 into, Vector3 across, int decal )
	{
		if ( _splats.Count >= MaxSplats ) _splats.RemoveAt( 0 );
		_splats.Add( new Splat( center, into, across, decal ) );
	}

	/// <summary>The flesh impact decals of the mount: their textures and half their size.</summary>
	(Texture Texture, float Radius)[] _bloodDecals;
	(Texture Texture, float Radius)[] BloodDecals()
	{
		if ( _bloodDecals is not null ) return _bloodDecals;
		var prefab = GameObject.GetPrefab( $"mount://{MountName}/decals/{MountName}_impact.flesh.prefab" );
		var decals = prefab.IsValid() ? prefab.Components.Get<Decal>( true )?.Decals : null;
		return _bloodDecals = decals?.Where( d => d?.ColorTexture is { IsValid: true } ).Take( 5 )
			.Select( d => (d.ColorTexture, MathF.Max( d.Width, d.Height ) * 0.5f) ).ToArray() ?? [];
	}

	/// <summary>A Blood decal (decals_subrect.txt) on <paramref name="target"/> at a point of its surface facing <paramref name="normal"/>.</summary>
	public static void BloodDecal( GameObject target, Vector3 position, Vector3 normal, string mount )
	{
		if ( Application.IsDedicatedServer || !target.IsValid() || target.GetComponentInParent<Sandbox.Npcs.BaseNpc>() is not null ) return;
		var prefab = GameObject.GetPrefab( $"mount://{mount}/decals/{mount}_blood.prefab" );
		if ( prefab.IsValid() ) WeaponEffects.PlaceDecal( prefab, target, position, normal );
	}

	static string Pick( (string Name, float Weight)[] choices )
	{
		var total = choices.Sum( c => c.Weight );
		if ( total <= 0 ) return null;
		var roll = Game.Random.Float( 0, total );
		foreach ( var (name, weight) in choices )
			if ( (roll -= weight) <= 0 ) return name;
		return choices[^1].Name;
	}

	void ShowModel( DamageCutout wound )
	{
		if ( Target() is not { } body ) return;
		var model = Model.Load( $"mount://{MountName}/models/infected/{wound.Model}.mdl.vmdl" );
		if ( model is null || model.IsError ) return;
		var go = new GameObject( GameObject, true, $"Wound {wound.Model}" );
		go.NetworkMode = NetworkMode.Never;
		var renderer = go.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;
		renderer.BoneMergeTarget = body;
		// The wound wears the body's colours, as its flesh is skinned to it.
		if ( Body.GameObject.Components.Get<InfectedVariant>() is { } variant )
		{
			var colours = go.AddComponent<InfectedVariant>();
			colours.Renderer = renderer;
			colours.Variant = variant.Variant;
		}
		_woundModels.Add( go );
	}

	/// <summary>
	/// A corpse takes the body's wounds over: their cuts and models, and the blood still running from them, held to the corpse's
	/// own attachments as the game holds it to the falling body; never their sounds or gibs again.
	/// </summary>
	public void CarryTo( GameObject corpse, SkinnedModelRenderer renderer )
	{
		if ( _wounds.Count == 0 && _splats.Count == 0 && _effects.Count == 0 || !corpse.IsValid() ) return;
		var carried = corpse.AddComponent<InfectedWounds>();
		carried.Body = renderer;
		carried.MountName = MountName;
		foreach ( var wound in _wounds )
		{
			carried.Add( wound );
			if ( !Application.IsDedicatedServer ) carried.ShowModel( wound );
		}
		carried._splats.AddRange( _splats );
		carried._effects.AddRange( _effects.Where( x => x.Effect.IsValid() ) );
		_effects.Clear();
	}

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer || Target() is not { } body ) return;
		// The wound models follow a corpse onto the ragdoll that takes over from its animated body.
		foreach ( var go in _woundModels )
			if ( go.IsValid() && go.GetComponent<SkinnedModelRenderer>() is { } model && model.BoneMergeTarget != body )
				model.BoneMergeTarget = body;
		foreach ( var (effect, attachment) in _effects )
			if ( effect.IsValid() && body.GetAttachment( attachment ) is { } at )
				effect.WorldTransform = at;

		var count = 0;
		foreach ( var shape in _wounds.SelectMany( w => w.Shapes ) )
		{
			if ( count >= MaxShapes ) break;
			body.Attributes.Set( $"SourceInfectedWound{count}Center", shape.Center );
			body.Attributes.Set( $"SourceInfectedWound{count}X", shape.X );
			body.Attributes.Set( $"SourceInfectedWound{count}Y", shape.Y );
			body.Attributes.Set( $"SourceInfectedWound{count}Z", shape.Z );
			count++;
		}
		body.Attributes.Set( "SourceInfectedWounds", count );

		var decals = BloodDecals();
		var splats = 0;
		if ( decals.Length > 0 )
		{
			for ( var i = 0; i < decals.Length; i++ ) body.Attributes.Set( $"SourceInfectedBlood{i}", decals[i].Texture );
			foreach ( var splat in _splats )
			{
				var decal = splat.Decal % decals.Length;
				body.Attributes.Set( $"SourceInfectedSplat{splats}", new Vector4( splat.Center, decals[decal].Radius ) );
				body.Attributes.Set( $"SourceInfectedSplat{splats}Axis", new Vector4( splat.Across, decal ) );
				body.Attributes.Set( $"SourceInfectedSplat{splats}In", splat.Into );
				splats++;
			}
		}
		body.Attributes.Set( "SourceInfectedSplats", splats );
	}

	/// <summary>The severed parts fold into the stump: their bones, and all below them, shrunk to nothing where the cut is.</summary>
	protected override void OnPreRender()
	{
		if ( _severed.Count == 0 || Application.IsDedicatedServer || Target() is not { } body || body.Model is not { } model ) return;
		// Where each severed part joins the body: where its animation puts it, before it was shrunk last frame; then the part, in
		// model space, shrunk to it.
		var stumps = new Dictionary<BoneCollection.Bone, Transform>();
		foreach ( var bone in model.Bones.AllBones )
			if ( Severed( bone ) && (bone.Parent is null || !Severed( bone.Parent )) && body.TryGetBoneTransformAnimation( bone, out var joint ) )
				stumps[bone] = body.WorldTransform.ToLocal( joint ).WithScale( 0.001f );
		foreach ( var bone in model.Bones.AllBones )
		{
			if ( !Severed( bone ) ) continue;
			var root = bone;
			while ( root.Parent is { } parent && Severed( parent ) ) root = parent;
			if ( stumps.TryGetValue( root, out var stump ) ) body.SetBoneTransform( bone, stump );
		}
	}

	bool Severed( BoneCollection.Bone bone )
	{
		for ( var b = bone; b is not null; b = b.Parent )
			if ( _severed.Contains( b.Name ) ) return true;
		return false;
	}

	protected override void OnDestroy()
	{
		foreach ( var go in _woundModels ) if ( go.IsValid() ) go.Destroy();
		if ( Body.IsValid() ) Body.Attributes.Set( "SourceInfectedWounds", 0 );
		if ( Body.IsValid() ) Body.Attributes.Set( "SourceInfectedSplats", 0 );
	}
}
