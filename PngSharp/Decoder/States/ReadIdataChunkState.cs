using PngSharp.Spec;

namespace PngSharp.Decoder.States;

internal sealed class ReadIdataChunkState : IDecoderState
{
    private readonly ChunkHeader m_Header;
    private readonly PngDecoder m_Decoder;
    
    public ReadIdataChunkState(ChunkHeader header, PngDecoder decoder)
    {
        m_Header = header;
        m_Decoder = decoder;
    }
    
    public void Execute()
    {
        var decoder = m_Decoder;
        var header = m_Header;
        var reader = decoder.Reader;
        reader.ReadChunkData(header.ChunkSizeInBytes, decoder.CompressedPixelDataStream);
        reader.ReadAndValidateCrc(HeaderIds.IDAT);
        decoder.State = decoder.ReadChunkState;
    }
}