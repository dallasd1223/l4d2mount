namespace Source1.L4d2;

/// <summary>
/// An infected body's colours for the infected shader: quadrant sheet (0-3), skin palette row (0-7), clothing palette row
/// (8-15), with w = 1 once set. Kept on the body's own object, so its corpse keeps them.
/// </summary>
[Title( "L4D2 Infected Variant" )]
[Category( "Left 4 Dead 2" )]
public sealed class InfectedVariant : Component
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }
	[Property, Sync( SyncFlags.FromHost )] public Vector4 Variant { get; set; }

	/// <summary>Host: a random skin tone, clothing colour and grime sheet.</summary>
	public void Randomize() => Variant = new Vector4( Game.Random.Int( 0, 3 ), Game.Random.Int( 0, 7 ), Game.Random.Int( 8, 15 ), 1 );

	protected override void OnUpdate()
	{
		// Renderers are rebuilt when the body changes, and a corpse swaps its renderer for its ragdoll's, so the variant
		// is set on whichever is current.
		if ( !Renderer.IsValid() )
			Renderer = GetComponent<SkinnedModelRenderer>();
		if ( Renderer.IsValid() && Variant.w > 0 )
			Renderer.Attributes.Set( "SourceInfectedVariant", Variant );
	}
}
