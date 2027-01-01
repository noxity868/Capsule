using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DynamicIsland.Core;

/// <summary>Windows DPAPI (current user) protection for small local secrets.</summary>
internal static class Dpapi
{
    private const string Prefix = "dpapi:";

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr h);

    private const int UiForbidden = 0x1;

    public static bool IsProtected(string stored) => stored.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Protect(string plain)
    {
        if (plain.Length == 0) return "";
        var bytes = Encoding.UTF8.GetBytes(plain);
        var input = new Blob { Size = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
        try
        {
            Marshal.Copy(bytes, 0, input.Data, bytes.Length);
            if (!CryptProtectData(ref input, "Capsule", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var output))
                throw new InvalidOperationException("DPAPI protect failed");
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return Prefix + Convert.ToBase64String(result);
            }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    /// <summary>Returns the plaintext, or "" when the blob cannot be decrypted (e.g. copied from another user).</summary>
    public static string Unprotect(string stored)
    {
        if (!IsProtected(stored)) return stored;
        try
        {
            var bytes = Convert.FromBase64String(stored[Prefix.Length..]);
            var input = new Blob { Size = bytes.Length, Data = Marshal.AllocHGlobal(Math.Max(1, bytes.Length)) };
            try
            {
                Marshal.Copy(bytes, 0, input.Data, bytes.Length);
                if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var output)) return "";
                try
                {
                    var result = new byte[output.Size];
                    Marshal.Copy(output.Data, result, 0, output.Size);
                    return Encoding.UTF8.GetString(result);
                }
                finally { LocalFree(output.Data); }
            }
            finally { Marshal.FreeHGlobal(input.Data); }
        }
        catch { return ""; }
    }
}

/// <summary>Serialises a secret protected with DPAPI; reads both protected and legacy plaintext values.</summary>
internal sealed class DpapiConverter : JsonConverter<string>
{
    /// <summary>Set when a legacy plaintext secret was read, so it can be re-saved protected.</summary>
    public static bool LegacyPlaintextSeen;

    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var stored = reader.GetString() ?? "";
        if (stored.Length > 0 && !Dpapi.IsProtected(stored)) LegacyPlaintextSeen = true;
        return Dpapi.Unprotect(stored);
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        try { writer.WriteStringValue(Dpapi.Protect(value ?? "")); }
        catch (Exception ex) { Storage.Log(ex); writer.WriteStringValue(""); }
    }
}
