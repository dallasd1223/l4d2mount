using System;

namespace Source1;

internal sealed partial class TextureLoader( string filename, int? frame = 0 ) : ResourceLoader<SourceGameMount>
{
	internal static string FramePath( string filename, int? frame ) => frame switch
	{
		0 => $"{filename}.vtex",
		null => $"{filename}.animation.vtex",
		_ => $"{filename}.frame_{frame}.vtex"
	};

	protected override object Load()
	{
		var source = Host.GetSourceTexture( filename );
		var texture = CreateTexture( source.ReadTexture( frame ), Path, frame, source.Sheet );
		if ( texture is null || !texture.IsValid || texture.IsError )
			throw new InvalidDataException( $"Texture '{filename}' frame {frame} could not be loaded." );
		return texture;
	}

	internal static Texture CreateTexture( VtfFile vtf, string filename, int? frame, VtfSheet sheet = null, bool linear = false )
	{
		var width = vtf.Header.Width;
		var height = vtf.Header.Height;
		var srcFormat = vtf.Header.HiResFormat;
		if ( width > short.MaxValue || height > short.MaxValue )
			throw new InvalidDataException( $"VTF dimensions exceed the texture builder limits: {filename}" );
		if ( vtf.ZSliceCount != 1 )
		{
			Log.Trace( $"Volume VTF textures are not supported: {filename}" );
			return default;
		}
		var isCube = vtf.FaceCount > 1;
		var frameCount = frame.HasValue ? 1 : vtf.FrameCount;
		if ( !frame.HasValue && isCube )
			throw new NotSupportedException( $"Animated cubemap VTF textures are not supported: {filename}" );
		if ( frameCount > short.MaxValue )
			throw new InvalidDataException( $"VTF frame count exceeds the texture builder limits: {filename}" );
		if ( isCube && width != height )
			throw new InvalidDataException( $"VTF cubemap faces must be square: {filename}" );

		if ( frameCount == 1 && !isCube && Overflows( sheet ) && RepackSheet( vtf, filename, frame, sheet, linear ) is { } repacked )
			return repacked;

		var (format, data, mipCount) = ReadTextureData( vtf, frame, linear );
		if ( format == ImageFormat.None )
		{
			Log.Trace( $"Unsupported texture format {srcFormat} for {filename}" );
			return default;
		}

		if ( frameCount > 1 )
		{
			return new TextureArrayBuilder()
				.WithName( filename )
				.WithFormat( format )
				.WithSize( width, height )
				.WithCount( frameCount )
				.WithData( data )
				.WithMips( mipCount )
				.WithStaticUsage()
				.Finish();
		}

		if ( isCube )
		{
			return new TextureCubeBuilder()
				.WithName( filename )
				.WithFormat( format )
				.WithSize( width, height )
				.WithData( data )
				.WithMips( mipCount )
				.WithStaticUsage()
				.Finish();
		}

		var builder = new Texture2DBuilder().WithName( filename );
		foreach ( var sequence in sheet?.Sequences ?? [] )
		{
			// The engine wants frames within the atlas; Left 4 Dead 2's fire and smoke sheets reach a little past its edge.
			builder = builder.AddSequence( sequence.Frames.Select( frame =>
			{
				var min = Vector2.Min( Vector2.Max( frame.Min, Vector2.Zero ), new Vector2( 0.999f ) );
				var max = Vector2.Max( Vector2.Min( frame.Max, Vector2.One ), min + 0.001f );
				return new Rect( min, max - min );
			} ).ToArray(), sequence.FrameRate, sequence.Loop );
		}

		return builder
			.WithFormat( format )
			.WithSize( width, height )
			.WithData( data )
			.WithMips( mipCount )
			.WithStaticUsage()
			.Finish();
	}
}

internal sealed class PngTextureLoader( string fullPath ) : ResourceLoader<SourceGameMount>
{
	protected override object Load()
	{
		using var bitmap = Bitmap.CreateFromBytes( Host.GetFileBytes( fullPath ) );
		return bitmap.ToTexture();
	}
}
