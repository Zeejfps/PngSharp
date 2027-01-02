using System.Buffers.Binary;
using PngSharp.Api;
using PngSharp.Api.Exceptions;
using PngSharp.Decoder.States;
using PngSharp.Spec;
using PngSharp.Spec.Chunks.IHDR;
using Xunit;

namespace PngSharp.Tests;

public class IhdrValidationTests
{
    private static byte[] Encode(InterlaceMethod interlace = InterlaceMethod.None, byte depth = 8)
    {
        var ihdr = PngTestHelpers.CreateIhdr(ColorType.Grayscale, depth) with
        {
            InterlaceMethod = interlace
        };
        return Png.EncodeToByteArray(Png.Builder().WithIhdr(ihdr).WithPixelData([0, 1, 1, 0]).Build());
    }

    private static void UpdateCrc(byte[] png)
    {
        var crc = new PngCrc32();
        crc.Reset();
        crc.Update(png.AsSpan(12, 17));
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), crc.Value);
    }

    private static void AssertRejectedAtHeader(byte[] png)
    {
        UpdateCrc(png);
        // Keep only IHDR and the next chunk header. Never decode a large image.
        using var stream = new MemoryStream(png[..41]);
        Assert.Throws<PngFormatException>(() => Png.DecodeFromStream(stream));
        Assert.Equal(33, stream.Position);
    }

    [Theory]
    [InlineData(24, 3)] // invalid grayscale depth
    [InlineData(25, 1)] // reserved color type
    [InlineData(25, 5)]
    [InlineData(26, 1)] // compression
    [InlineData(27, 1)] // filter
    [InlineData(28, 2)] // interlace
    public void InvalidHeaderField_FailsBeforeNextChunk(int offset, byte value)
    {
        var png = Encode();
        png[offset] = value;
        AssertRejectedAtHeader(png);
    }

    [Theory]
    [InlineData(ColorType.TrueColor, 4)]
    [InlineData(ColorType.IndexedColor, 16)]
    [InlineData(ColorType.GrayscaleWithAlpha, 2)]
    [InlineData(ColorType.TrueColorWithAlpha, 1)]
    public void InvalidDepthForColorType_FailsBeforeNextChunk(ColorType type, byte depth)
    {
        var png = Encode();
        png[24] = depth;
        png[25] = (byte)type;
        AssertRejectedAtHeader(png);
    }

    [Theory]
    [InlineData(0u, 1u)]
    [InlineData(1u, 0u)]
    [InlineData(0x80000000u, 1u)]
    [InlineData(1u, 0x80000000u)]
    [InlineData(65536u, 65536u)] // even packed samples need one output byte each
    [InlineData(2147483647u, 2147483647u)]
    public void InvalidDimensionsOrUnrepresentableOutput_FailsBeforeNextChunk(uint width, uint height)
    {
        foreach (var interlace in Enum.GetValues<InterlaceMethod>())
        {
            var png = Encode(interlace, 1);
            BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16), width);
            BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20), height);
            AssertRejectedAtHeader(png);
        }
    }

    [Theory]
    [InlineData(InterlaceMethod.None)]
    [InlineData(InterlaceMethod.Adam7)]
    public void ExtraDecompressedRows_AreRejected(InterlaceMethod interlace)
    {
        var png = Encode(interlace);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20), 1);
        UpdateCrc(png);
        Assert.Throws<PngFormatException>(() => Png.DecodeFromByteArray(png));
    }

    [Theory]
    [InlineData(InterlaceMethod.None)]
    [InlineData(InterlaceMethod.Adam7)]
    public void MissingDecompressedRows_AreRejected(InterlaceMethod interlace)
    {
        var png = Encode(interlace);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20), 3);
        UpdateCrc(png);
        Assert.Throws<PngFormatException>(() => Png.DecodeFromByteArray(png));
    }

    [Theory]
    [InlineData(InterlaceMethod.None, 1)]
    [InlineData(InterlaceMethod.Adam7, 1)]
    [InlineData(InterlaceMethod.None, 4)]
    [InlineData(InterlaceMethod.Adam7, 4)]
    public void PackedSamples_AreUnpacked(InterlaceMethod interlace, byte depth)
    {
        Assert.Equal(new byte[] { 0, 1, 1, 0 }, Png.DecodeFromByteArray(Encode(interlace, depth)).PixelData);
    }

    [Theory]
    [InlineData(InterlaceMethod.None)]
    [InlineData(InterlaceMethod.Adam7)]
    public void PixelBufferLimit_UsesUnpackedByteCount(InterlaceMethod interlace)
    {
        var ihdr = PngTestHelpers.CreateIhdr(ColorType.TrueColorWithAlpha, 16) with
        {
            Width = 1, Height = (uint)(Array.MaxLength / 8), InterlaceMethod = interlace
        };
        Assert.Equal(Array.MaxLength / 8 * 8, ReadIhdrChunkState.ValidateAndGetPixelDataLength(ihdr));
        Assert.Throws<PngFormatException>(() =>
            ReadIhdrChunkState.ValidateAndGetPixelDataLength(ihdr with { Height = ihdr.Height + 1 }));
        Assert.Throws<PngFormatException>(() =>
            ReadIhdrChunkState.ValidateAndGetPixelDataLength(ihdr with { Width = int.MaxValue, Height = int.MaxValue }));
    }

    [Theory]
    [InlineData(InterlaceMethod.None, 1)]
    [InlineData(InterlaceMethod.Adam7, 2)]
    public void FilterBufferLimit_UsesWidestNonEmptyPass(InterlaceMethod interlace, int divisor)
    {
        var width = (Array.MaxLength - 1) / 3 * divisor + (divisor - 1);
        var ihdr = PngTestHelpers.CreateIhdr(ColorType.Grayscale) with
        {
            Width = (uint)width, Height = 1, InterlaceMethod = interlace
        };
        Assert.Equal(width, ReadIhdrChunkState.ValidateAndGetPixelDataLength(ihdr));
        Assert.Throws<PngFormatException>(() =>
            ReadIhdrChunkState.ValidateAndGetPixelDataLength(ihdr with { Width = ihdr.Width + 1 }));
    }

    [Fact]
    public void MaxPassWidth_MatchesNonEmptyPasses()
    {
        for (var width = 1; width <= 32; width++)
        for (var height = 1; height <= 8; height++)
        {
            var expected = Enumerable.Range(0, Adam7.PassCount)
                .Where(pass => Adam7.GetPassHeight(height, pass) > 0)
                .Max(pass => Adam7.GetPassWidth(width, pass));
            Assert.Equal(expected, Adam7.GetMaxPassWidth(width, height));
        }
    }

    [Fact]
    public void WideScanlinesAndPasses_DoNotOverflowIntermediateCalculations()
    {
        var ihdr = PngTestHelpers.CreateIhdr(ColorType.TrueColorWithAlpha, 16) with { Width = 50_000_000 };
        Assert.Equal(400_000_000, ihdr.GetScanlineByteWidth());
        Assert.Equal(400_000_000, Adam7.GetPassScanlineByteWidth((int)ihdr.Width, 64));
        Assert.Equal(268_435_456, Adam7.GetPassWidth(int.MaxValue, 0));
        Assert.Equal(268_435_456, Adam7.GetPassHeight(int.MaxValue, 0));
    }
}
