using System;

namespace Source1;

internal sealed class SourceTexture : IDisposable
{
	private readonly VtfFile metadata;
	private readonly SourceGameMount.SourceFile file;
	private readonly string texturePath;
	private readonly object frameLock = new();
	private readonly Dictionary<int, VtfFile> decodedFrames = [];
	private bool disposed;
	private VtfSheet sheet;
	private bool sheetLoaded;
	private Texture linearSprite;
	private readonly Dictionary<(float, float), Texture> distanceSprites = [];

	internal VtfSheet Sheet
	{
		get
		{
			lock ( frameLock )
			{
				ObjectDisposedException.ThrowIf( disposed, this );
				if ( sheetLoaded ) return sheet;
				if ( metadata.SheetOffset is { } offset )
				{
					using var stream = file.Open();
					sheet = VtfSheet.Read( stream, offset );
				}
				sheetLoaded = true;
				return sheet;
			}
		}
	}

	internal SourceTexture( VtfFile metadata, SourceGameMount.SourceFile file, string texturePath )
	{
		this.metadata = metadata;
		this.file = file;
		this.texturePath = texturePath;
	}

	internal static SourceTexture Read( SourceGameMount.SourceFile file, string texturePath )
	{
		using var stream = file.Open();
		return new SourceTexture( new VtfFile( stream, onlyHeader: true ), file, texturePath );
	}

	public VtfHeader Header => metadata.Header;
	public int FrameCount => metadata.FrameCount;
	public int FaceCount => metadata.FaceCount;
	public int Depth => metadata.ZSliceCount;

	public Texture GetFrame( int frame )
	{
		ObjectDisposedException.ThrowIf( disposed, this );
		if ( (uint)frame >= FrameCount )
			throw new ArgumentOutOfRangeException( nameof( frame ), frame, $"VTF frame must be between 0 and {FrameCount - 1}." );
		return Texture.Load( frame == 0 ? texturePath : TextureLoader.FramePath( texturePath[..^5], frame ), false );
	}

	internal Texture GetLinearSprite()
	{
		lock ( frameLock )
		{
			ObjectDisposedException.ThrowIf( disposed, this );
			return linearSprite ??= TextureLoader.CreateTexture( ReadTexture( 0 ), texturePath + ".linear", 0, Sheet, linear: true );
		}
	}

	/// <summary>The texture as a $distancealpha sprite, its alpha cut at the shape's edge (see TextureLoader.CreateDistanceAlpha).</summary>
	internal Texture GetDistanceAlphaSprite( float start, float end )
	{
		lock ( frameLock )
		{
			ObjectDisposedException.ThrowIf( disposed, this );
			if ( distanceSprites.TryGetValue( (start, end), out var known ) ) return known;
			var texture = TextureLoader.CreateDistanceAlpha( ReadTexture( 0 ), $"{texturePath}.distance{start:0.###}_{end:0.###}", Sheet, start, end, linear: false );
			distanceSprites[(start, end)] = texture;
			return texture;
		}
	}

	public Texture GetAnimationFrames()
	{
		ObjectDisposedException.ThrowIf( disposed, this );
		if ( FaceCount > 1 )
			throw new NotSupportedException( $"Animated cubemap VTF textures are not supported: {texturePath}" );
		return FrameCount == 1 ? GetFrame( 0 ) : Texture.Load( TextureLoader.FramePath( texturePath[..^5], null ), false );
	}

	public VtfFile ReadFrame( int? frame = null )
	{
		lock ( frameLock )
		{
			ObjectDisposedException.ThrowIf( disposed, this );
			if ( frame.HasValue && (uint)frame.Value >= FrameCount )
				throw new ArgumentOutOfRangeException( nameof( frame ), frame, $"VTF frame must be between 0 and {FrameCount - 1}." );
			var key = frame ?? -1;
			if ( decodedFrames.TryGetValue( key, out var decoded ) ) return decoded;
			using var stream = file.Open();
			decoded = new VtfFile( stream, metadata, frame );
			decodedFrames.Add( key, decoded );
			return decoded;
		}
	}

	internal VtfFile ReadTexture( int? frame )
	{
		lock ( frameLock )
		{
			ObjectDisposedException.ThrowIf( disposed, this );
			if ( frame.HasValue && (uint)frame.Value >= FrameCount )
				throw new ArgumentOutOfRangeException( nameof( frame ), frame, $"VTF frame must be between 0 and {FrameCount - 1}." );
			if ( decodedFrames.TryGetValue( frame ?? -1, out var decoded ) )
				return decoded;
			using var stream = file.Open();
			return new VtfFile( stream, metadata, frame, textureData: true );
		}
	}

	public void Dispose()
	{
		lock ( frameLock )
		{
			disposed = true;
			decodedFrames.Clear();
			linearSprite = null;
			distanceSprites.Clear();
		}
	}
}
