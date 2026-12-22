using System.Security.Principal;
using Microsoft.Win32;
using Windows.System;

namespace Drop;

/// The account card at the top of the sidebar: the Windows user's name and picture, or a picture chosen in Grim.
public static class Profile
{
    private static string CustomFolder =>
        AppPaths.File("Avatar");

    private static string? CustomPicture =>
        Directory.Exists(CustomFolder) ? Directory.EnumerateFiles(CustomFolder).FirstOrDefault() : null;

    public static bool HasCustomPicture => CustomPicture is not null;

    /// The Windows display name ("RS"), or the account name.
    public static async Task<string> DisplayNameAsync()
    {
        try
        {
            var users = await User.FindAllAsync(UserType.LocalUser, UserAuthenticationStatus.LocallyAuthenticated);
            if (users.FirstOrDefault() is { } user
                && await user.GetPropertyAsync(KnownUserProperties.DisplayName) is string name
                && !string.IsNullOrWhiteSpace(name))
                return name;
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        return Environment.UserName;
    }

    /// data: URL of the picture: the one chosen in Grim, else the Windows account picture, else null (initials).
    public static async Task<string?> PictureAsync()
    {
        if (CustomPicture is { } custom) return await Thumbnails.ForFileAsync(custom, 96);
        if (WindowsPicturePath() is { } path) return await Thumbnails.ForFileAsync(path, 96);
        return null;
    }

    public static void SetCustomPicture(string source)
    {
        Directory.CreateDirectory(CustomFolder);
        foreach (var old in Directory.EnumerateFiles(CustomFolder)) File.Delete(old);
        File.Copy(source, Path.Combine(CustomFolder, "avatar" + Path.GetExtension(source).ToLowerInvariant()));
    }

    public static void ClearCustomPicture()
    {
        try { if (Directory.Exists(CustomFolder)) Directory.Delete(CustomFolder, recursive: true); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
    }

    /// Windows keeps the account picture in C:\Users\Public\AccountPictures\<SID>; the registry points at the files.
    private static string? WindowsPicturePath()
    {
        try
        {
            var sid = WindowsIdentity.GetCurrent().User?.Value;
            if (sid is null) return null;
            using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
            foreach (var size in new[] { "Image192", "Image96", "Image240", "Image448", "Image64" })
                if (key?.GetValue(size) is string path && File.Exists(path)) return path;
        }
        catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        return null;
    }
}
