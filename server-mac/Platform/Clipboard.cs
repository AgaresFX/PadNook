using System.Diagnostics;

namespace PadNook;

/// <summary>Text clipboard on macOS (pbcopy / pbpaste), with the API of the Windows Forms class the shared code uses.</summary>
internal static class Clipboard
{
    public static void SetText(string text)
    {
        var psi = new ProcessStartInfo("/usr/bin/pbcopy") { UseShellExecute = false, RedirectStandardInput = true };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("pbcopy");
        p.StandardInput.Write(text);
        p.StandardInput.Close();
        p.WaitForExit(2000);
    }

    public static string GetText() => Platform.Mac.Run("/usr/bin/pbpaste") ?? "";

    public static bool ContainsText() => true;
}
