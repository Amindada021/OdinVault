using Microsoft.Win32;

namespace OdinVault.WindowsShared;

internal static class DatabaseFavorites
{
    private const string Path = @"Software\OdinVault\FavoriteDatabases";

    public static HashSet<Guid> Load()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Path);
            return (key?.GetValueNames() ?? []).Where(x => Guid.TryParse(x, out _)).Select(Guid.Parse).ToHashSet();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException)
        {
            return [];
        }
    }

    public static bool Toggle(Guid id)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Path);
        var name = id.ToString("D");
        if (key.GetValue(name) is null)
        {
            key.SetValue(name, 1, RegistryValueKind.DWord);
            return true;
        }
        key.DeleteValue(name, false);
        return false;
    }
}
