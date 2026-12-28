using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MoBro.Plugin.Discord.Auth;

/// <summary>
/// Encrypts data for the current Windows user (DPAPI). Calls Windows directly instead of using the ProtectedData
/// package: that one ships a separate Windows assembly, which is easily lost when a plugin is packed.
/// </summary>
internal static unsafe partial class Dpapi
{
  private const int NoUi = 0x1;

  public static byte[] Protect(byte[] data, byte[] entropy) => Call(data, entropy, true);

  /// <exception cref="Win32Exception">The data is damaged or belongs to another Windows user.</exception>
  public static byte[] Unprotect(byte[] data, byte[] entropy) => Call(data, entropy, false);

  private static byte[] Call(byte[] data, byte[] entropy, bool protect)
  {
    fixed (byte* dataPointer = data)
    fixed (byte* entropyPointer = entropy)
    {
      var input = new Blob { Size = data.Length, Data = dataPointer };
      var salt = new Blob { Size = entropy.Length, Data = entropyPointer };
      Blob output;
      var ok = protect
        ? CryptProtectData(&input, null, &salt, 0, 0, NoUi, &output)
        : CryptUnprotectData(&input, null, &salt, 0, 0, NoUi, &output);
      if (!ok) throw new Win32Exception(Marshal.GetLastPInvokeError());

      try
      {
        return new ReadOnlySpan<byte>(output.Data, output.Size).ToArray();
      }
      finally
      {
        new Span<byte>(output.Data, output.Size).Clear();
        LocalFree((nint)output.Data);
      }
    }
  }

  [StructLayout(LayoutKind.Sequential)]
  private struct Blob
  {
    public int Size;
    public byte* Data;
  }

  [LibraryImport("crypt32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool CryptProtectData(Blob* input, char* description, Blob* entropy, nint reserved,
    nint prompt, int flags, Blob* output);

  [LibraryImport("crypt32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool CryptUnprotectData(Blob* input, char** description, Blob* entropy, nint reserved,
    nint prompt, int flags, Blob* output);

  [LibraryImport("kernel32.dll")]
  private static partial nint LocalFree(nint memory);
}
