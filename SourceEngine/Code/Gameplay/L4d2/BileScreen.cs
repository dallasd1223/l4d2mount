using System;
using Sandbox.Rendering;

namespace Source1.L4d2;

/// <summary>
/// Bile on the screen, as Left 4 Dead 2 draws it. The client renders boomer_vomit_screeneffect's screen-space particles
/// (particle/screenspaceboomervomit: VomitScreenSplash, a refraction map) into a buffer (RenderVomitScreenSpaceParticles), and
/// engine_post bends the frame by it ($vomitRefractScale 0.22) and tints it between $vomitColor1 and $vomitColor2 where it lies.
/// The splats follow the two systems' own operators: boomer_vomit_screeneffect streaks drips down from the top, 3 at once then
/// 3 a second for 11 seconds, slowing from 8 seconds on, each larger and fainter the later it comes; its child
/// boomer_vomit_screeneffect_b throws 12 blobs over the view that spread at once and slide slowly down.
/// The particles' space is the screen's own, 480 units high with the origin in the middle: the drips are born just under the top
/// edge and cross the screen in about their lifetime. Wider screens see more of it across.
/// </summary>
[Title( "L4D2 Bile Screen" )]
[Category( "Left 4 Dead 2" )]
public sealed class BileScreen : BasePostProcess<BileScreen>
{
	const int MaxSplats = 48;
	/// <summary>$vomitRefractScale.</summary>
	const float RefractScale = 0.22f;
	/// <summary>$vomitColor1 and $vomitColor2.</summary>
	static readonly Vector3 Color1 = new( 0.675f, 0.735f, 0 );
	static readonly Vector3 Color2 = new( 0.599f, 0.646f, 0 );
	/// <summary>Half the height of the particles' screen space.</summary>
	const float HalfHeight = 240;

	struct Splat
	{
		public Vector2 Position;
		public Vector2 Velocity;
		public float Radius;
		public float Alpha;
		public float Roll;
		public float RollSpeed;
		public bool Flip;
		public float Age;
		public float Lifetime;
		public bool Blob;
		public float FadeIn;
	}

	readonly List<Splat> _splats = new();
	Material _material;
	Texture _data;
	Texture _splash;
	TimeSince _age;
	float _emitted;
	string _mount;

	/// <summary>Bile hits the local view: starts the effect over, on the scene's camera.</summary>
	public static void Show( Scene scene, string mount )
	{
		var camera = scene?.Camera;
		if ( !camera.IsValid() ) return;
		var screen = camera.GetComponent<BileScreen>() ?? camera.AddComponent<BileScreen>();
		screen.Flags |= ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
		screen.Begin( mount );
	}

	void Begin( string mount )
	{
		_mount = mount;
		_splats.Clear();
		_age = 0;
		_emitted = 0;
		// boomer_vomit_screeneffect's instant three, and its child's twelve.
		for ( var i = 0; i < 3; i++ ) _splats.Add( Drip( 0 ) );
		for ( var i = 0; i < 12; i++ ) _splats.Add( Blob() );
	}

	/// <summary>boomer_vomit_screeneffect: a drip streaking down from above the view.</summary>
	static Splat Drip( float time )
	{
		var radius = Game.Random.Float( 100, 150 ) * SourceParticleMath.RemapClamped( time, 8, 11, 1, 2 );
		var alpha = Game.Random.Float( 180, 230 ) / 255 * SourceParticleMath.RemapClamped( time, 7, 11, 1, 0.4f );
		return new Splat
		{
			Position = new Vector2( Game.Random.Float( -120, 120 ), Game.Random.Float( 180, 200 ) ),
			Velocity = new Vector2( 0, -Game.Random.Float( 100, 200 ) ),
			Radius = radius,
			Alpha = alpha,
			Roll = Game.Random.Float( 0, 360 ),
			RollSpeed = Game.Random.Float( -1, 1 ) * SourceParticleMath.RemapClamped( time, 0, 11, 2, 0 ),
			Flip = Game.Random.Int( 0, 1 ) == 1,
			Lifetime = Game.Random.Float( 3, 4 ),
			FadeIn = 0.25f
		};
	}

	/// <summary>boomer_vomit_screeneffect_b: a blob thrown over the view that spreads at once and slides down.</summary>
	static Splat Blob() => new()
	{
		Position = new Vector2( Game.Random.Float( -110, 110 ), Game.Random.Float( -25, 90 ) ),
		Velocity = new Vector2( 0, Game.Random.Float( -20, 3 ) ),
		Radius = Game.Random.Float( 70, 100 ),
		Alpha = 225 / 255f,
		Roll = Game.Random.Float( 0, 360 ),
		Flip = Game.Random.Int( 0, 1 ) == 1,
		Lifetime = Game.Random.Float( 5, 6 ),
		Blob = true
	};

	protected override void OnUpdate()
	{
		base.OnUpdate();
		var dt = Time.Delta;
		float age = _age;
		// emit_continuously: 3 a second from 0.15 s for 11 s, its strength fading out from 8 to 11 s.
		if ( age >= 0.15f && age < 11.15f )
		{
			var time = age - 0.15f;
			var strength = time < 8 ? 1 : MathF.Max( 0, 1 - (time - 8) / 3 );
			_emitted += 3 * strength * dt;
			while ( _emitted >= 1 && _splats.Count < MaxSplats )
			{
				_emitted -= 1;
				_splats.Add( Drip( age ) );
			}
		}

		for ( var i = _splats.Count - 1; i >= 0; i-- )
		{
			var s = _splats[i];
			s.Age += dt;
			if ( s.Age >= s.Lifetime )
			{
				_splats.RemoveAt( i );
				continue;
			}
			if ( s.Blob )
				s.Velocity += new Vector2( 0, -22 ) * dt;
			else
				s.Velocity *= MathF.Pow( 1 - 0.005f, dt * 30 );
			s.Position += s.Velocity * dt;
			s.Roll += s.RollSpeed * dt;
			_splats[i] = s;
		}

		if ( _splats.Count == 0 && age > 1 ) Destroy();
	}

	public override void Render()
	{
		if ( _splats.Count == 0 ) return;
		_material ??= Material.FromShader( "shaders/source1/vomit_screen.shader" );
		_splash ??= MountedEffects.SpriteTexture( "particle/screenspaceboomervomit", _mount );
		_data ??= Texture.Create( MaxSplats, 2, ImageFormat.RGBA32323232F ).Finish();
		if ( _material is null || _splash is null || _data is null ) return;

		var halfWidth = HalfHeight * Screen.Width / MathF.Max( 1, Screen.Height );
		var rows = new Vector4[MaxSplats * 2];
		var count = Math.Min( _splats.Count, MaxSplats );
		for ( var i = 0; i < count; i++ )
		{
			var s = _splats[i];
			var life = s.Age / s.Lifetime;
			var size = s.Radius;
			if ( s.Blob )
				size *= 0.2f + 1.3f * SourceParticleMath.Bias( Math.Clamp( life / 0.025f, 0, 1 ), 0.75f );
			var alpha = s.Alpha * Fade( life, s.FadeIn );
			// Where it is on the screen, -1 to 1 each way, and its half size there across and up.
			var center = new Vector2( s.Position.x / halfWidth, s.Position.y / HalfHeight );
			rows[i] = new Vector4( center.x, center.y, size / halfWidth, size / HalfHeight );
			var roll = s.Roll.DegreeToRadian();
			rows[MaxSplats + i] = new Vector4( MathF.Cos( roll ), MathF.Sin( roll ), s.Flip ? -1 : 1, alpha );
		}
		_data.Update<Vector4>( rows, 0, 0, MaxSplats, 2 );

		_material.Set( "SplashTexture", _splash );
		_material.Set( "SplatData", _data );
		_material.Set( "SplatCount", count );
		_material.Set( "RefractScale", RefractScale );
		_material.Set( "VomitColor1", Color1 );
		_material.Set( "VomitColor2", Color2 );
		Blit( BlitMode.WithBackbuffer( _material, Stage.AfterPostProcess, 100 ), "L4D2 bile screen" );
	}

	/// <summary>Alpha Fade In Random (the first quarter, on the drips) and Alpha Fade Out Random (the last 0.75, bias 0.65).</summary>
	static float Fade( float life, float fadeIn )
	{
		var alpha = fadeIn > 0 ? Math.Clamp( life / fadeIn, 0, 1 ) : 1;
		const float fadeOut = 0.75f;
		if ( life > 1 - fadeOut )
			alpha *= 1 - SourceParticleMath.Bias( Math.Clamp( (life - (1 - fadeOut)) / fadeOut, 0, 1 ), 0.65f );
		return alpha;
	}
}
