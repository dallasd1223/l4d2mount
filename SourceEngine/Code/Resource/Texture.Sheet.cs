using System;

namespace Source1;

internal sealed partial class TextureLoader
{
	/// <summary>Pixels kept around each repacked frame, continued from the source as Source would sample them.</summary>
	const int Gutter = 2;
	const int MaxAtlasSize = 4096;

	/// <summary>Pixels over which a frame fades out at the edge of its own image.</summary>
	const float Feather = 6;

	/// <summary>
	/// Whether the sheet needs repacking: a frame reaching past the texture's edge (Source wraps it), or frames wider than the
	/// step between them, so each takes in part of its neighbours.
	/// </summary>
	static bool Overflows( VtfSheet sheet ) => sheet?.Sequences.Any( s => s.Frames.Any( f =>
		f.Min.x < 0 || f.Min.y < 0 || f.Max.x > 1 || f.Max.y > 1 ) || Overlapping( s.Frames ) ) == true;

	static bool Overlapping( VtfSheet.Frame[] frames ) => frames.Zip( frames.Skip( 1 ) ).Any( p =>
		MathF.Abs( p.First.Min.y - p.Second.Min.y ) < 0.001f && p.Second.Min.x > p.First.Min.x && p.Second.Min.x < p.First.Max.x - 0.001f );

	/// <summary>
	/// Left 4 Dead 2's fire and smoke sheets put frames partly past the texture's edge, and Source draws them wrapped around
	/// from the opposite side. The engine only takes frames inside the atlas, so each frame is copied, wrapped, into its own cell
	/// of a new RGBA atlas (mipmapped here), and the sequences point at the copies. Null when the texture can't be decoded.
	/// </summary>
	static Texture RepackSheet( VtfFile vtf, string filename, int? frame, VtfSheet sheet, bool linear, (float Start, float End)? distanceAlpha = null )
	{
		var width = vtf.Header.Width;
		var height = vtf.Header.Height;
		if ( DecodeTopMip( vtf, frame ) is not { } source ) return null;
		if ( distanceAlpha is { } edge ) CutDistanceAlpha( source, edge.Start, edge.End );

		var frames = sheet.Sequences.SelectMany( s => s.Frames ).Select( f => (f.Min, f.Max) ).Distinct().ToArray();
		(int X, int Y, int W, int H) Pixels( (Vector2 Min, Vector2 Max) f ) =>
			((int)MathF.Round( f.Min.x * width ), (int)MathF.Round( f.Min.y * height ),
			 Math.Max( 1, (int)MathF.Round( (f.Max.x - f.Min.x) * width ) ), Math.Max( 1, (int)MathF.Round( (f.Max.y - f.Min.y) * height ) ));
		var cellWidth = frames.Max( f => Pixels( f ).W ) + Gutter * 2;
		var cellHeight = frames.Max( f => Pixels( f ).H ) + Gutter * 2;
		var columns = Math.Max( 1, (int)MathF.Ceiling( MathF.Sqrt( frames.Length ) ) );
		var rows = (frames.Length + columns - 1) / columns;
		var atlasWidth = columns * cellWidth;
		var atlasHeight = rows * cellHeight;
		if ( atlasWidth > MaxAtlasSize || atlasHeight > MaxAtlasSize ) return null;

		var atlas = new byte[atlasWidth * atlasHeight * 4];
		// Each frame's own image runs halfway to the next frame along its row; the rest belongs to the neighbours.
		var centers = frames.Select( f => ((f.Min.x + f.Max.x) * 0.5f * width, (f.Min.y + f.Max.y) * 0.5f * height) ).Distinct().ToArray();
		var placed = new Dictionary<(Vector2, Vector2), Rect>();
		for ( var i = 0; i < frames.Length; i++ )
		{
			var (x0, y0, w, h) = Pixels( frames[i] );
			var (cx, cy) = ((frames[i].Min.x + frames[i].Max.x) * 0.5f * width, (frames[i].Min.y + frames[i].Max.y) * 0.5f * height);
			var row = centers.Where( c => MathF.Abs( c.Item2 - cy ) < h * 0.5f && MathF.Abs( c.Item1 - cx ) > 0.5f ).Select( c => c.Item1 ).ToArray();
			var left = row.Where( x => x < cx && x > cx - w ).DefaultIfEmpty( float.NegativeInfinity ).Max();
			var right = row.Where( x => x > cx && x < cx + w ).DefaultIfEmpty( float.PositiveInfinity ).Min();
			var leftEdge = (cx + left) * 0.5f;
			var rightEdge = (cx + right) * 0.5f;
			var cellX = i % columns * cellWidth;
			var cellY = i / columns * cellHeight;
			for ( var y = -Gutter; y < h + Gutter; y++ )
			{
				var sy = ((y0 + y) % height + height) % height;
				for ( var x = -Gutter; x < w + Gutter; x++ )
				{
					var sx = ((x0 + x) % width + width) % width;
					var target = ((cellY + Gutter + y) * atlasWidth + cellX + Gutter + x) * 4;
					Buffer.BlockCopy( source, (sy * width + sx) * 4, atlas, target, 4 );
					var u = x0 + x + 0.5f;
					var keep = Math.Clamp( MathF.Min( u - leftEdge, rightEdge - u ) / Feather, 0, 1 );
					// Colour too: $addself adds it without the alpha.
					if ( keep < 1 ) for ( var c = 0; c < 4; c++ ) atlas[target + c] = (byte)(atlas[target + c] * keep);
				}
			}
			placed[frames[i]] = new Rect( (cellX + Gutter) / (float)atlasWidth, (cellY + Gutter) / (float)atlasHeight, w / (float)atlasWidth, h / (float)atlasHeight );
		}

		var (data, mips) = BuildMips( atlas, atlasWidth, atlasHeight );
		var builder = new Texture2DBuilder().WithName( filename );
		foreach ( var sequence in sheet.Sequences )
			builder = builder.AddSequence( sequence.Frames.Select( f => placed[(f.Min, f.Max)] ).ToArray(), sequence.FrameRate, sequence.Loop );
		return builder
			.WithFormat( linear ? ImageFormat.RGBA8888_LINEAR : ImageFormat.RGBA8888 )
			.WithSize( atlasWidth, atlasHeight )
			.WithData( data )
			.WithMips( mips )
			.WithStaticUsage()
			.Finish();
	}

	/// <summary>
	/// A sprite texture for a $distancealpha material: its alpha holds a distance to the shape's edge, which Source cuts at the
	/// edge (0.5, softened from <paramref name="end"/> up to <paramref name="start"/>) instead of blending it, so a stretched drop
	/// keeps its crisp outline rather than smearing along its whole length. The cut is baked into the alpha, so the particle's
	/// own fades still blend. Null when the texture can't be decoded.
	/// </summary>
	internal static Texture CreateDistanceAlpha( VtfFile vtf, string filename, VtfSheet sheet, float start, float end, bool linear )
	{
		if ( Overflows( sheet ) ) return RepackSheet( vtf, filename, 0, sheet, linear, (start, end) );
		var width = vtf.Header.Width;
		var height = vtf.Header.Height;
		if ( vtf.ZSliceCount != 1 || vtf.FaceCount > 1 || DecodeTopMip( vtf, 0 ) is not { } pixels ) return null;
		CutDistanceAlpha( pixels, start, end );
		var (data, mips) = BuildMips( pixels, width, height );
		var builder = new Texture2DBuilder().WithName( filename );
		foreach ( var sequence in sheet?.Sequences ?? [] )
			builder = builder.AddSequence( sequence.Frames.Select( frame =>
			{
				var min = Vector2.Min( Vector2.Max( frame.Min, Vector2.Zero ), new Vector2( 0.999f ) );
				var max = Vector2.Max( Vector2.Min( frame.Max, Vector2.One ), min + 0.001f );
				return new Rect( min, max - min );
			} ).ToArray(), sequence.FrameRate, sequence.Loop );
		return builder
			.WithFormat( linear ? ImageFormat.RGBA8888_LINEAR : ImageFormat.RGBA8888 )
			.WithSize( width, height )
			.WithData( data )
			.WithMips( mips )
			.WithStaticUsage()
			.Finish();
	}

	/// <summary>Alpha through the distance cut: none below <paramref name="end"/>, all from <paramref name="start"/>.</summary>
	static void CutDistanceAlpha( byte[] rgba, float start, float end )
	{
		var span = MathF.Max( start - end, 1e-3f );
		for ( var i = 3; i < rgba.Length; i += 4 )
		{
			var t = Math.Clamp( (rgba[i] / 255f - end) / span, 0, 1 );
			rgba[i] = (byte)MathF.Round( t * t * (3 - 2 * t) * 255 );
		}
	}

	/// <summary>The top mip as RGBA8888, or null for formats this doesn't decode (floating point).</summary>
	static byte[] DecodeTopMip( VtfFile vtf, int? frame )
	{
		var width = vtf.Header.Width;
		var height = vtf.Header.Height;
		var format = vtf.Header.HiResFormat;
		var source = vtf.GetHiResPixelData( 0, frame: frame ?? 0 );
		var output = new byte[checked(width * height * 4)];
		switch ( format )
		{
			case VtfFormat.DXT1 or VtfFormat.DXT1_ONEBITALPHA or VtfFormat.DXT3 or VtfFormat.DXT5:
				VtfFile.DecompressDxt( source, output, format, width, height );
				return output;
			case VtfFormat.RGBA8888:
				source[..output.Length].CopyTo( output );
				return output;
			case VtfFormat.BGRA8888:
				for ( var i = 0; i < output.Length; i += 4 )
				{
					output[i] = source[i + 2];
					output[i + 1] = source[i + 1];
					output[i + 2] = source[i];
					output[i + 3] = source[i + 3];
				}
				return output;
			default:
				if ( GetImageFormat( format ) is not (ImageFormat.RGBA8888, true) ) return null;
				VtfFile.ConvertPixels( source, output, format );
				return output;
		}
	}

	/// <summary>A box-filtered mip chain, smallest first as the builder takes it.</summary>
	static (byte[] Data, int Mips) BuildMips( byte[] top, int width, int height )
	{
		var levels = new List<byte[]> { top };
		var (w, h) = (width, height);
		while ( w > 1 || h > 1 )
		{
			var nw = Math.Max( 1, w / 2 );
			var nh = Math.Max( 1, h / 2 );
			var previous = levels[^1];
			var next = new byte[nw * nh * 4];
			for ( var y = 0; y < nh; y++ )
				for ( var x = 0; x < nw; x++ )
					for ( var c = 0; c < 4; c++ )
					{
						var sum = 0;
						for ( var dy = 0; dy < 2; dy++ )
							for ( var dx = 0; dx < 2; dx++ )
								sum += previous[(Math.Min( h - 1, y * 2 + dy ) * w + Math.Min( w - 1, x * 2 + dx )) * 4 + c];
						next[(y * nw + x) * 4 + c] = (byte)(sum / 4);
					}
			levels.Add( next );
			(w, h) = (nw, nh);
		}
		var data = new byte[levels.Sum( l => l.Length )];
		var offset = 0;
		for ( var i = levels.Count - 1; i >= 0; i-- )
		{
			levels[i].CopyTo( data, offset );
			offset += levels[i].Length;
		}
		return (data, levels.Count);
	}
}
