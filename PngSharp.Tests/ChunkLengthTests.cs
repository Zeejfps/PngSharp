using System.Buffers.Binary;
using System.Text;
using PngSharp.Api;
using PngSharp.Api.Exceptions;
using PngSharp.Decoder;
using PngSharp.Spec.Chunks.eXIf;
using PngSharp.Spec.Chunks.IHDR;
using PngSharp.Spec.Chunks.PLTE;
using Xunit;

namespace PngSharp.Tests;

public class ChunkLengthTests
{
    private static byte[] Header(string id, uint length)
    {
        var header = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, length);
        Encoding.ASCII.GetBytes(id, header.AsSpan(4));
        return header;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TruncatedExif_DoesNotAllocateDeclaredSize(bool seekable)
    {
        const int length = 256 * 1024;
        using var stream = new ShortReadStream(Header("eXIf", length), seekable);
        var reader = new PngReader(stream);

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<PngFormatException>(() =>
        {
            reader.ReadChunkHeader(out var header);
            reader.ReadExifChunkData(header.ChunkSizeInBytes);
        });
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < length);
    }

    [Fact]
    public void ReadHeader_RequiresSpaceForCrc()
    {
        using var stream = new MemoryStream([.. Header("IDAT", 1), 0, 0, 0, 0]);
        var reader = new PngReader(stream);
        Assert.Throws<PngFormatException>(() => reader.ReadChunkHeader(out _));
    }

    [Fact]
    public void ReadHeader_RejectsLengthAbovePngMaximum()
    {
        using var stream = new ShortReadStream(Header("IDAT", 0x80000000), false);
        var reader = new PngReader(stream);
        Assert.Throws<PngFormatException>(() => reader.ReadChunkHeader(out _));
    }

    [Theory]
    [InlineData("IHDR", 12)]
    [InlineData("IEND", 1)]
    [InlineData("PLTE", 0)]
    [InlineData("PLTE", 767)]
    [InlineData("PLTE", 771)]
    [InlineData("tEXt", 1)]
    [InlineData("zTXt", 3)]
    [InlineData("iTXt", 5)]
    [InlineData("iCCP", 3)]
    [InlineData("eXIf", 3)]
    [InlineData("sBIT", 3)]
    [InlineData("bKGD", 5)]
    [InlineData("tRNS", 2)]
    [InlineData("gAMA", 5)]
    [InlineData("pHYs", 8)]
    [InlineData("cHRM", 31)]
    [InlineData("tIME", 8)]
    [InlineData("sRGB", 2)]
    public void InvalidLength_FailsBeforeReadingPayload(string id, int length)
    {
        var png = Png.EncodeToByteArray(Png.CreateRgba(1, 1, new byte[4]));
        var prefix = id == "IHDR" ? 8 : 33;
        using var stream = new ShortReadStream([.. png[..prefix], .. Header(id, (uint)length)], false);
        Assert.Throws<PngFormatException>(() => Png.DecodeFromStream(stream));
        Assert.False(stream.ReadPastEnd);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShortReads_PreserveMetadataAndCheckCrc(bool seekable)
    {
        var data = new byte[1025];
        data[0] = data[1] = 0x49;
        var png = Png.Builder()
            .WithIhdr(PngTestHelpers.CreateIhdr(ColorType.TrueColorWithAlpha))
            .WithExif(new ExifChunkData { Data = data })
            .WithPixelData(new byte[16]).Build();
        var bytes = Png.EncodeToByteArray(png);
        using var stream = new ShortReadStream(bytes, seekable);
        Assert.Equal(data, Png.DecodeFromStream(stream).Exif!.Value.Data);

        bytes[bytes.AsSpan().IndexOf("eXIf"u8) + 4] ^= 1;
        using var corrupt = new ShortReadStream(bytes, seekable);
        Assert.Throws<PngCorruptException>(() => Png.DecodeFromStream(corrupt));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(8, 256)]
    public void IndexedColor_EnforcesPaletteAndTransparencyBounds(byte depth, int entries)
    {
        var png = Png.Builder()
            .WithIhdr(PngTestHelpers.CreateIhdr(ColorType.IndexedColor, depth))
            .WithPlte(new PlteChunkData { Entries = new byte[entries * 3] })
            .WithPixelData(new byte[4]).Build();
        var bytes = Png.EncodeToByteArray(png);
        Assert.Equal(entries, Png.DecodeFromByteArray(bytes).Plte!.Value.EntryCount);

        var paletteStart = bytes.AsSpan().IndexOf("PLTE"u8) - 4;
        var paletteEnd = paletteStart + 12 + entries * 3;
        using var palette = new ShortReadStream(
            [.. bytes[..paletteStart], .. Header("PLTE", (uint)(entries + 1) * 3)], false);
        Assert.Throws<PngFormatException>(() => Png.DecodeFromStream(palette));
        Assert.False(palette.ReadPastEnd);

        using var transparency = new ShortReadStream(
            [.. bytes[..paletteEnd], .. Header("tRNS", (uint)entries + 1)], false);
        Assert.Throws<PngFormatException>(() => Png.DecodeFromStream(transparency));
        Assert.False(transparency.ReadPastEnd);
    }

    private sealed class ShortReadStream(byte[] data, bool seekable) : MemoryStream(data)
    {
        public override bool CanSeek => seekable;
        public override long Length => seekable ? base.Length : throw new NotSupportedException();
        public override long Position
        {
            get => seekable ? base.Position : throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public bool ReadPastEnd { get; private set; }

        public override int ReadByte()
        {
            ReadPastEnd |= base.Position == base.Length;
            return base.ReadByte();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadPastEnd |= base.Position == base.Length;
            return base.Read(buffer, offset, Math.Min(count, 3));
        }

        public override int Read(Span<byte> buffer)
        {
            ReadPastEnd |= base.Position == base.Length;
            return base.Read(buffer[..Math.Min(buffer.Length, 3)]);
        }
    }
}
