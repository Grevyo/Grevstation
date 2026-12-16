using System.IO;
using System.Text;

namespace Grevstation.Store.SystemFiles;

/// <summary>Console system files an emulator needs and that the player must supply from hardware they own.</summary>
public enum SystemFileKind
{
    PlayStation2Bios,
    PlayStation3Firmware,
    VitaFirmware,
    VitaFontFirmware,
    XboxBootRom,
    XboxFlashRom,
    XboxHardDisk,
    WiiUKeys,
    Nintendo3DSKeys
}

/// <summary>
/// Recognises system files by name, size and content signature, never by trusting an extension
/// alone. Grevstation never downloads these; it only finds copies the player already has.
/// </summary>
public static class SystemFileIdentifier
{
    private const long MiB = 1024 * 1024;
    private static readonly byte[] PupMagic = "SCEUF"u8.ToArray();
    private static readonly byte[] Ps2Reset = "RESET\0"u8.ToArray();
    private static readonly byte[] Ps2RomVersion = "ROMVER"u8.ToArray();

    public static SystemFileKind? Identify(string path)
    {
        FileInfo file;
        try { file = new FileInfo(path); }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException) { return null; }
        if (!file.Exists) return null;
        var name = file.Name.ToLowerInvariant();
        var length = file.Length;

        try
        {
            switch (name)
            {
                case "ps3updat.pup": return HasPrefix(file, PupMagic) ? SystemFileKind.PlayStation3Firmware : null;
                case "psvupdat.pup": return HasPrefix(file, PupMagic) ? SystemFileKind.VitaFirmware : null;
                case "psp2updat.pup": return HasPrefix(file, PupMagic) ? SystemFileKind.VitaFontFirmware : null;
                case "keys.txt": return length is > 0 and < MiB && LooksLikeKeyList(file) ? SystemFileKind.WiiUKeys : null;
                case "aes_keys.txt": return length is > 0 and < MiB ? SystemFileKind.Nintendo3DSKeys : null;
            }

            var extension = file.Extension.ToLowerInvariant();
            if (extension == ".qcow2") return SystemFileKind.XboxHardDisk;
            if (length == 512 && name.Contains("mcpx")) return SystemFileKind.XboxBootRom;
            if (extension == ".bin" && length is 256 * 1024 or MiB &&
                (name.Contains("complex") || name.Contains("4627") || name.Contains("cerbios") || name.Contains("evox") ||
                 name.Contains("xbox") || name.Contains("flash")))
                return SystemFileKind.XboxFlashRom;
            if (length is >= 2 * MiB and <= 8 * MiB && extension is ".bin" or ".rom" or ".rom0" or ".ps2" && IsPlayStation2Bios(file))
                return SystemFileKind.PlayStation2Bios;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    /// <summary>A PS2 BIOS image starts its ROM directory with RESET and lists a ROMVER entry.</summary>
    private static bool IsPlayStation2Bios(FileInfo file)
    {
        using var stream = file.OpenRead();
        var buffer = new byte[(int)Math.Min(stream.Length, 64 * 1024)];
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var span = buffer.AsSpan(0, read);
        return span.IndexOf(Ps2Reset) >= 0 && span.IndexOf(Ps2RomVersion) >= 0;
    }

    private static bool HasPrefix(FileInfo file, byte[] prefix)
    {
        using var stream = file.OpenRead();
        Span<byte> buffer = stackalloc byte[8];
        var read = stream.ReadAtLeast(buffer, prefix.Length, throwOnEndOfStream: false);
        return read >= prefix.Length && buffer[..prefix.Length].SequenceEqual(prefix);
    }

    /// <summary>Cemu's keys.txt is lines of 32 hex characters (optionally with a comment).</summary>
    private static bool LooksLikeKeyList(FileInfo file)
    {
        foreach (var raw in File.ReadLines(file.FullName, Encoding.UTF8).Take(200))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var key = line.Split([' ', '\t', '#'], 2)[0];
            if (key.Length == 32 && key.All(Uri.IsHexDigit)) return true;
        }

        return false;
    }

    /// <summary>The file name an emulator expects, where it is fixed.</summary>
    public static string TargetFileName(SystemFileKind kind, string sourceName) => kind switch
    {
        SystemFileKind.PlayStation3Firmware => "PS3UPDAT.PUP",
        SystemFileKind.VitaFirmware => "PSVUPDAT.PUP",
        SystemFileKind.VitaFontFirmware => "PSP2UPDAT.PUP",
        SystemFileKind.WiiUKeys => "keys.txt",
        SystemFileKind.Nintendo3DSKeys => "aes_keys.txt",
        _ => sourceName
    };
}
