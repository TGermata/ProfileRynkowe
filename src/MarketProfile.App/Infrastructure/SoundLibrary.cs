using System.IO;
using MarketProfile.Core;
using MarketProfile.DataFeed.Storage;

namespace MarketProfile.App.Infrastructure;

/// <summary>
/// Katalog dźwięków aplikacji: <c>data\sounds</c> obok bazy danych. Są w nim sygnały dołączone do aplikacji (pakiety
/// Kenney, CC0 – kopiowane przy kompilacji) i pliki dodane przez użytkownika („Plik…” kopiuje je tutaj).
/// W ustawieniach zapisywana jest sama nazwa pliku – działa także po przeniesieniu aplikacji.
/// </summary>
public static class SoundLibrary
{
    private static readonly string[] Extensions = [".wav", ".mp3"];

    /// <summary>Katalog dźwięków (tworzony, gdy go nie ma).</summary>
    public static string Directory
    {
        get
        {
            var path = Path.Combine(Path.GetDirectoryName(MarketDataStore.DefaultPath)!, "sounds");
            System.IO.Directory.CreateDirectory(path);
            return path;
        }
    }

    /// <summary>Nazwy plików dźwięków z katalogu (alfabetycznie, z rozszerzeniem).</summary>
    public static IReadOnlyList<string> Files()
    {
        try
        {
            return [.. System.IO.Directory.GetFiles(Directory)
                .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (IOException)
        {
            return [];
        }
    }

    /// <summary>
    /// Kopiuje plik do katalogu dźwięków (plik już w katalogu – bez kopii; zajęta nazwa – z numerem). Zwraca nazwę pliku.
    /// </summary>
    public static string Import(string path)
    {
        var full = Path.GetFullPath(path);
        if (string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(Directory), StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFileName(full);
        }

        var name = Path.GetFileNameWithoutExtension(full);
        var extension = Path.GetExtension(full);
        var target = Path.Combine(Directory, name + extension);
        for (var i = 2; File.Exists(target); i++)
        {
            target = Path.Combine(Directory, $"{name} ({i}){extension}");
        }

        File.Copy(full, target);
        return Path.GetFileName(target);
    }

    /// <summary>
    /// Pełna ścieżka dźwięku: nazwa systemowa – bez zmian; pełna ścieżka (starsze ustawienia) – bez zmian;
    /// sama nazwa pliku – plik z katalogu dźwięków.
    /// </summary>
    public static string Resolve(string sound)
    {
        if (string.IsNullOrWhiteSpace(sound) || PriceAlert.SystemSounds.Contains(sound, StringComparer.OrdinalIgnoreCase) ||
            Path.IsPathRooted(sound))
        {
            return sound;
        }

        return Path.Combine(Directory, sound);
    }

    /// <summary>Opis dźwięku na listach wyboru: „Windows: Asterisk” albo nazwa pliku bez rozszerzenia.</summary>
    public static string Label(string sound) =>
        PriceAlert.SystemSounds.Contains(sound, StringComparer.OrdinalIgnoreCase)
            ? $"Windows: {sound}"
            : Path.GetFileNameWithoutExtension(sound);

    /// <summary>Wszystkie dźwięki do wyboru: systemowe, potem pliki z katalogu.</summary>
    public static IReadOnlyList<string> All() => [.. PriceAlert.SystemSounds, .. Files()];
}
