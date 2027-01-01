using System.Text;
using PngSharp.Api.Exceptions;
using PngSharp.Spec;
using PngSharp.Spec.Chunks.IHDR;
using PngSharp.Spec.Chunks.pHYS;
using PngSharp.Spec.Chunks.PLTE;
using PngSharp.Spec.Chunks.sGAMA;
using PngSharp.Spec.Chunks.sRGB;
using PngSharp.Spec.Chunks.Text;
using PngSharp.Spec.Chunks.bKGD;
using PngSharp.Spec.Chunks.cHRM;
using PngSharp.Spec.Chunks.tIME;
using PngSharp.Spec.Chunks.tRNS;
using PngSharp.Spec.Chunks.sBIT;
using PngSharp.Spec.Chunks.iCCP;
using PngSharp.Spec.Chunks.eXIf;

namespace PngSharp.Decoder;

internal sealed class PngReader
{
    private readonly Stream m_Stream;
    private readonly byte[] m_Buffer;
    private readonly PngCrc32 m_Crc32;

    public PngReader(Stream stream)
    {
        m_Stream = stream;
        m_Buffer = new byte[512];
        m_Crc32 = new PngCrc32();
    }

    public uint CurrentCrcValue => m_Crc32.Value;

    public ReadOnlySpan<byte> ReadSignature()
    {
        var buffer = m_Buffer.AsSpan(0, 8);
        ReadBytes(buffer);
        return buffer;
    }

    public IhdrChunkData ReadIhdrChunkData()
    {
        var width = ReadUInt32();
        var height = ReadUInt32();
        var bitDepth = ReadByte();
        var colorType = ReadByte();
        var compressionMethod = ReadByte();
        var filterMethod = ReadByte();
        var interlaceMethod = ReadByte();
        
        return new IhdrChunkData
        {
            Width = width,
            Height = height,
            BitDepth = bitDepth,
            ColorType = (ColorType)colorType,
            CompressionMethod = (CompressionMethod)compressionMethod,
            FilterMethod = (FilterMethod)filterMethod,
            InterlaceMethod = (InterlaceMethod)interlaceMethod
        };
    }

    private byte ReadByte()
    {
        var value = m_Stream.ReadByte();
        if (value < 0)
            throw UnexpectedEndOfStream();
        var b = (byte)value;
        m_Crc32.Update(b);
        return b;
    }

    public void ReadChunkHeader(out ChunkHeader header)
    {
        var chunkSize = ReadUInt32();
        m_Crc32.Reset();
        var chunkName = ReadChunkHeaderId();
        if (chunkSize > int.MaxValue)
            throw new PngFormatException($"Invalid {chunkName} chunk length: {chunkSize}.");
        if (m_Stream.CanSeek && m_Stream.Length - m_Stream.Position < (long)chunkSize + sizeof(uint))
            throw UnexpectedEndOfStream();

        header = new ChunkHeader
        {
            ChunkSizeInBytes = (int)chunkSize,
            Id = chunkName
        };
    }

    public PlteChunkData ReadPlteChunkData(int chunkSize)
    {
        if (chunkSize is 0 or > 768 || chunkSize % 3 != 0)
            throw new PngFormatException($"PLTE chunk data length {chunkSize} must be a positive multiple of 3 up to 768.");

        var entries = new byte[chunkSize];
        ReadBytes(entries);
        return new PlteChunkData { Entries = entries };
    }

    public TrnsChunkData ReadTrnsChunkData(int chunkSize)
    {
        var data = ReadChunkBytes(chunkSize);
        return new TrnsChunkData { Data = data };
    }

    public TextChunk ReadTxtChunkData(int chunkSize)
    {
        var data = ReadChunkBytes(chunkSize);

        var nullIndex = Array.IndexOf(data, (byte)0);
        var keyword = Encoding.Latin1.GetString(data, 0, nullIndex);
        var text = nullIndex + 1 < data.Length
            ? Encoding.Latin1.GetString(data, nullIndex + 1, data.Length - nullIndex - 1)
            : "";

        return new TextChunk { Keyword = keyword, Text = text };
    }

    public ZTextChunk ReadZtxtChunkData(int chunkSize)
    {
        var data = ReadChunkBytes(chunkSize);

        var nullIndex = Array.IndexOf(data, (byte)0);
        var keyword = Encoding.Latin1.GetString(data, 0, nullIndex);
        // byte after null is compression method (must be 0 = deflate), then compressed data
        var compressedStart = nullIndex + 2;
        var compressedData = data[compressedStart..];

        return new ZTextChunk { Keyword = keyword, CompressedData = compressedData };
    }

    public ITextChunk ReadItxtChunkData(int chunkSize)
    {
        var data = ReadChunkBytes(chunkSize);

        // keyword \0 compressionFlag compressionMethod languageTag \0 translatedKeyword \0 text/compressedText
        var nullIndex = Array.IndexOf(data, (byte)0);
        var keyword = Encoding.Latin1.GetString(data, 0, nullIndex);
        var compressionFlag = data[nullIndex + 1];
        var pos = nullIndex + 3;

        var langEnd = Array.IndexOf(data, (byte)0, pos);
        var languageTag = Encoding.ASCII.GetString(data, pos, langEnd - pos);
        pos = langEnd + 1;

        var transEnd = Array.IndexOf(data, (byte)0, pos);
        var translatedKeyword = Encoding.UTF8.GetString(data, pos, transEnd - pos);
        pos = transEnd + 1;

        var textData = pos < data.Length ? data[pos..] : [];

        return new ITextChunk
        {
            Keyword = keyword,
            LanguageTag = languageTag,
            TranslatedKeyword = translatedKeyword,
            IsCompressed = compressionFlag == 1,
            Data = textData,
        };
    }

    public SrgbChunkData ReadSrgbChunkData()
    {
        var renderingIntent = ReadByte();
        return new SrgbChunkData
        {
            RenderingIntent = (RenderingIntent)renderingIntent
        };
    }

    public uint ReadCrc()
    {
        return ReadUInt32();
    }

    public void ReadAndValidateCrc(string chunkId)
    {
        var computed = CurrentCrcValue;
        var expected = ReadCrc();
        if (computed != expected)
            throw new PngCorruptException(chunkId, computed, expected);
    }

    private UInt16 ReadUInt16()
    {
        Span<byte> buffer = stackalloc byte[sizeof(ushort)];
        ReadBytes(buffer);
        if (BitConverter.IsLittleEndian)
            buffer.Reverse();
        return BitConverter.ToUInt16(buffer);
    }

    private UInt32 ReadUInt32()
    {
        Span<byte> buffer = stackalloc byte[sizeof(uint)];
        ReadBytes(buffer);
        if (BitConverter.IsLittleEndian)
            buffer.Reverse();
        return BitConverter.ToUInt32(buffer);
    }

    private string ReadChunkHeaderId()
    {
        Span<byte> buffer = stackalloc byte[4];
        ReadBytes(buffer);
        return Encoding.ASCII.GetString(buffer);
    }

    public void ReadBytes(Span<byte> buffer)
    {
        try
        {
            m_Stream.ReadExactly(buffer);
        }
        catch (EndOfStreamException)
        {
            throw UnexpectedEndOfStream();
        }
        m_Crc32.Update(buffer);
    }

    private byte[] ReadChunkBytes(int chunkSize)
    {
        if (chunkSize > Array.MaxLength)
            throw new PngFormatException("Chunk data exceeds the maximum array length.");

        // Without a known remaining length, grow only as bytes actually arrive.
        if (!m_Stream.CanSeek && chunkSize > m_Buffer.Length)
        {
            using var data = new MemoryStream();
            ReadChunkData(chunkSize, data);
            return data.ToArray();
        }

        var bytes = new byte[chunkSize];
        ReadBytes(bytes);
        return bytes;
    }

    public void ReadChunkData(int remainingBytesToRead, Stream? stream = null)
    {
        while (remainingBytesToRead > 0)
        {
            var bytesToRead = m_Buffer.Length < remainingBytesToRead ? m_Buffer.Length : remainingBytesToRead;
            var bytesRead = m_Stream.Read(m_Buffer, 0, bytesToRead);
            // Stream.Read returns 0 at the end of the stream; without this check the loop never ends
            if (bytesRead == 0)
                throw UnexpectedEndOfStream();
            m_Crc32.Update(m_Buffer.AsSpan(0, bytesRead));
            stream?.Write(m_Buffer, 0, bytesRead);
            remainingBytesToRead -= bytesRead;
        }
    }

    private static PngFormatException UnexpectedEndOfStream()
    {
        return new PngFormatException("Unexpected end of stream: the PNG data is truncated.");
    }

    public GammaChunkData ReadGamaChunkData()
    {
        var value = ReadUInt32();
        return new GammaChunkData
        {
            Value = value
        };
    }

    public ChrmChunkData ReadChrmChunkData()
    {
        return new ChrmChunkData
        {
            WhitePointX = ReadUInt32(),
            WhitePointY = ReadUInt32(),
            RedX = ReadUInt32(),
            RedY = ReadUInt32(),
            GreenX = ReadUInt32(),
            GreenY = ReadUInt32(),
            BlueX = ReadUInt32(),
            BlueY = ReadUInt32(),
        };
    }

    public TimeChunkData ReadTimeChunkData()
    {
        return new TimeChunkData
        {
            Year = ReadUInt16(),
            Month = ReadByte(),
            Day = ReadByte(),
            Hour = ReadByte(),
            Minute = ReadByte(),
            Second = ReadByte(),
        };
    }

    public BkgdChunkData ReadBkgdChunkData(int chunkSize)
    {
        var data = ReadChunkBytes(chunkSize);
        return new BkgdChunkData { Data = data };
    }

    public SbitChunkData ReadSbitChunkData(int chunkSize)
    {
        var data = ReadChunkBytes(chunkSize);
        return new SbitChunkData { Data = data };
    }

    public IccpChunkData ReadIccpChunkData(int chunkSize)
    {
        var data = ReadChunkBytes(chunkSize);

        var nullIndex = Array.IndexOf(data, (byte)0);
        var profileName = Encoding.Latin1.GetString(data, 0, nullIndex);
        // byte after null is compression method (must be 0 = deflate), then compressed data
        var compressedStart = nullIndex + 2;
        var compressedData = data[compressedStart..];

        return new IccpChunkData { ProfileName = profileName, CompressedProfile = compressedData };
    }

    public ExifChunkData ReadExifChunkData(int chunkSize)
    {
        var data = ReadChunkBytes(chunkSize);
        return new ExifChunkData { Data = data };
    }

    public PhysChunkData ReadPhysChunkData()
    {
        var xAxisPpu = ReadUInt32();
        var yAxisPpu = ReadUInt32();
        var unitSpecifier = ReadByte();
        return new PhysChunkData
        {
            XAxisPPU = xAxisPpu,
            YAxisPPU = yAxisPpu,
            UnitSpecifier = (UnitSpecifier)unitSpecifier
        };
    }
}
