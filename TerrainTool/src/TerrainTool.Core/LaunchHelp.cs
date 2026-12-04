namespace TerrainTool.Core;

/// <summary>
/// Why Windows refused to start one of the Suite's programs, and what to do: the files still marked as downloaded from the
/// Internet, Smart App Control / an application control policy, or the antivirus. The programs are not signed yet, so a
/// reputation check can stop a new version.
/// </summary>
public static class LaunchHelp
{
    /// <summary>True if the file still has the "downloaded from the Internet" mark (Zone.Identifier stream).</summary>
    public static bool Downloaded(string exe)
    {
        try { return File.Exists(exe + ":Zone.Identifier"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return false; }
    }

    private static readonly HashSet<string> RunnableExtensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".bat", ".cmd", ".ps1" };

    /// <summary>
    /// Takes the "downloaded from the Internet" mark off the programs and libraries under <paramref name="folder"/>, as
    /// PowerShell's Unblock-File does, so a zip extracted without Unblock does not stop the Suite's programs. Other files
    /// keep their mark. Returns how many files were unblocked; files it cannot change are skipped.
    /// </summary>
    public static int Unblock(string folder)
    {
        if (!Directory.Exists(folder)) return 0;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(folder, "*", opts))
        {
            if (!RunnableExtensions.Contains(Path.GetExtension(f)) || !Downloaded(f)) continue;
            try { File.Delete(f + ":Zone.Identifier"); n++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { }
        }
        return n;
    }

    /// <summary>Advice for the Win32 error of a failed start; empty when the error is not one of the blocks above.</summary>
    public static string Explain(int nativeError, bool downloaded, string suiteFolder)
    {
        const string history = "Windows Security → Virus & threat protection → Protection history: if an entry names this program, choose Allow on device.";
        switch (nativeError)
        {
            case 5:      // ERROR_ACCESS_DENIED
            case 1260:   // ERROR_ACCESS_DISABLED_BY_POLICY
                return downloaded
                    ? "Windows still marks the Suite's files as downloaded from the Internet and blocks them.\n\n" +
                      "Close the BMS Suite, then unblock the folder: in PowerShell run\n" +
                      $"    Get-ChildItem -LiteralPath '{suiteFolder}' -Recurse | Unblock-File\n" +
                      "(or, next time, right-click the zip → Properties → Unblock before extracting it).\n\n" +
                      "If it still does not start: " + history
                    : "Windows or the antivirus refused to start it.\n\n" + history +
                      "\n\nAlso check Windows Security → App & browser control → Smart App Control.";
            case >= 4551 and <= 4559:   // ERROR_SYSTEM_INTEGRITY_* (code integrity / Smart App Control: policy, reputation)
                return "Smart App Control (or an application control policy) blocked it: the Suite's programs are not digitally signed yet.\n\n" +
                       "Windows Security → App & browser control → Smart App Control. " + history;
            case 225:    // ERROR_VIRUS_INFECTED
            case 226:    // ERROR_VIRUS_DELETED
                return "The antivirus blocked it.\n\n" + history;
            default:
                return "";
        }
    }
}
