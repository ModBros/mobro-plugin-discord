using System.Buffers.Binary;

namespace MoBro.Plugin.Discord.Rpc;

internal enum RpcOpcode
{
  Handshake = 0,
  Frame = 1,
  Close = 2,
  Ping = 3,
  Pong = 4
}

/// <summary>One message on the pipe: opcode and length as little-endian numbers, then JSON in UTF-8.</summary>
internal readonly record struct RpcFrame(RpcOpcode Opcode, byte[] Payload)
{
  private const int HeaderSize = 8;

  /// <summary>Far above every real message, so a broken length cannot use up the memory.</summary>
  private const int MaxPayload = 16 * 1024 * 1024;

  public static async Task WriteAsync(Stream stream, RpcOpcode opcode, ReadOnlyMemory<byte> payload,
    CancellationToken token)
  {
    // one write per message: Discord expects header and payload together
    var frame = new byte[HeaderSize + payload.Length];
    BinaryPrimitives.WriteInt32LittleEndian(frame, (int)opcode);
    BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), payload.Length);
    payload.CopyTo(frame.AsMemory(HeaderSize));
    await stream.WriteAsync(frame, token);
    await stream.FlushAsync(token);
  }

  /// <returns>Null if the stream ended.</returns>
  public static async Task<RpcFrame?> ReadAsync(Stream stream, CancellationToken token)
  {
    var header = new byte[HeaderSize];
    if (await stream.ReadAtLeastAsync(header, HeaderSize, false, token) < HeaderSize) return null;

    var opcode = BinaryPrimitives.ReadInt32LittleEndian(header);
    var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
    if (length is < 0 or > MaxPayload) throw new InvalidDataException($"Message with an invalid length: {length}");

    var payload = new byte[length];
    if (await stream.ReadAtLeastAsync(payload, length, false, token) < length) return null;
    return new RpcFrame((RpcOpcode)opcode, payload);
  }
}
