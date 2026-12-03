using System.IO;

namespace DinoTranslator.Desktop.Services.Plus;

/// <summary>
/// Marca um arquivo salvo do chat como vindo da internet (a "marca da web" que os navegadores
/// usam): o Windows e o Office avisam antes de abrir um programa ou documento com macros.
/// </summary>
public static class DownloadMark
{
    public const string Content = "[ZoneTransfer]\r\nZoneId=3\r\n";

    public static bool Apply(string path)
    {
        try
        {
            File.WriteAllText(path + ":Zone.Identifier", Content);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Disco sem NTFS (pendrive em FAT): fica sem a marca.
            return false;
        }
    }
}
