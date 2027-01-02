using PngSharp.Api;
using PngSharp.Api.Exceptions;
using PngSharp.Spec;
using PngSharp.Spec.AdaptiveFilter;
using PngSharp.Spec.Chunks.IHDR;

namespace PngSharp.Decoder.States;

internal sealed class ReadIhdrChunkState : IDecoderState
{
    private readonly PngDecoder m_Decoder;
    private readonly ILogger m_Logger;
    
    public ReadIhdrChunkState(PngDecoder decoder, ILogger logger)
    {
        m_Decoder = decoder;
        m_Logger = logger;
    }
    
    public void Execute()
    {
        var decoder = m_Decoder;
        var reader = decoder.Reader;
        reader.ReadChunkHeader(out var header);
        if (header.Id != HeaderIds.IHDR)
            throw new PngFormatException("Expected IHDR chunk");
        var data = reader.ReadIhdrChunkData();
        reader.ReadAndValidateCrc(HeaderIds.IHDR);

        decoder.PixelDataLength = ValidateAndGetPixelDataLength(data);
        decoder.IhdrChunkData = data;
        decoder.State = decoder.ReadChunkState;
    }

    internal static int ValidateAndGetPixelDataLength(IhdrChunkData ihdr)
    {
        if (ihdr.Width is 0 or > int.MaxValue || ihdr.Height is 0 or > int.MaxValue)
            throw new PngFormatException($"Invalid IHDR dimensions: {ihdr.Width}x{ihdr.Height}.");
        if (!IhdrChunkData.GetAllowedBitDepths(ihdr.ColorType).Contains(ihdr.BitDepth))
            throw new PngFormatException($"Invalid IHDR color type {ihdr.ColorType} or bit depth {ihdr.BitDepth}.");
        if (ihdr.CompressionMethod != CompressionMethod.DeflateWithSlidingWindow)
            throw new PngFormatException($"Invalid IHDR compression method: {ihdr.CompressionMethod}.");
        if (ihdr.FilterMethod != FilterMethod.AdaptiveFiltering)
            throw new PngFormatException($"Invalid IHDR filter method: {ihdr.FilterMethod}.");
        if (ihdr.InterlaceMethod is not (InterlaceMethod.None or InterlaceMethod.Adam7))
            throw new PngFormatException($"Invalid IHDR interlace method: {ihdr.InterlaceMethod}.");

        // Packed samples expand to one byte each. Check before multiplying by bytes per pixel.
        var pixels = (long)ihdr.Width * ihdr.Height;
        var bytesPerPixel = ihdr.GetBytesPerPixel();
        if (pixels > Array.MaxLength / bytesPerPixel)
            throw new PngFormatException("Decoded pixel data exceeds the maximum array length.");

        var rowBytes = ihdr.InterlaceMethod == InterlaceMethod.Adam7
            ? Adam7.GetPassScanlineByteWidth(Adam7.GetMaxPassWidth((int)ihdr.Width, (int)ihdr.Height), ihdr.GetBitsPerPixel())
            : ihdr.GetScanlineByteWidth();
        if (PngAdaptiveFilter.GetBufferSize(rowBytes) > Array.MaxLength)
            throw new PngFormatException("Scanline filter buffer exceeds the maximum array length.");

        return (int)(pixels * bytesPerPixel);
    }
}