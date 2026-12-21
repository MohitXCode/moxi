using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Moxi.Platform.Windows.Notes;

/// <summary>
/// Data-protection abstraction for encrypting local Quick Notes at rest.
/// Implementations must never silently fall back to plaintext on failure.
/// </summary>
public interface INoteProtector
{
    byte[] Protect(byte[] plaintext);

    byte[] Unprotect(byte[] ciphertext);
}

/// <summary>
/// Encrypts and decrypts note payloads using Windows DPAPI (<c>CurrentUser</c> scope).
/// Protects stored notes against casual inspection by other Windows accounts.
/// Does not protect against malware running as the same signed-in user.
/// </summary>
public sealed class DpapiNoteProtector : INoteProtector
{
    private const int CryptProtectUiForbidden = 0x1;

    public byte[] Protect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        return Transform(plaintext, protect: true);
    }

    public byte[] Unprotect(byte[] ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        return Transform(ciphertext, protect: false);
    }

    private static byte[] Transform(byte[] input, bool protect)
    {
        var inputBlob = default(DataBlob);
        var outputBlob = default(DataBlob);
        var inputHandle = GCHandle.Alloc(input, GCHandleType.Pinned);

        try
        {
            inputBlob.Size = input.Length;
            inputBlob.Data = inputHandle.AddrOfPinnedObject();

            var ok = protect
                ? CryptProtectData(ref inputBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outputBlob)
                : CryptUnprotectData(ref inputBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outputBlob);

            if (!ok)
            {
                throw new InvalidOperationException(
                    protect ? "Failed to encrypt notes with Windows DPAPI." : "Failed to decrypt notes with Windows DPAPI.",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }

            if (outputBlob.Data == IntPtr.Zero || outputBlob.Size < 0)
            {
                throw new InvalidOperationException("Windows DPAPI returned an invalid buffer.");
            }

            var result = new byte[outputBlob.Size];
            if (outputBlob.Size > 0)
            {
                Marshal.Copy(outputBlob.Data, result, 0, outputBlob.Size);
            }

            return result;
        }
        finally
        {
            inputHandle.Free();
            if (outputBlob.Data != IntPtr.Zero)
            {
                LocalFree(outputBlob.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string? description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
