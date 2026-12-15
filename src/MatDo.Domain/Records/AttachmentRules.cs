namespace MatDo.Domain.Records;

/// <summary>
/// The limits of attachments, the same for every kind of list (ThixDo docs/ATTACHMENTS.md › Limits): the size of a file, how many a task carries, how much one
/// person keeps on a MatDo server, and no programs or scripts – a task list shared with others should not hand programs from one computer to the next.
/// The apps say why in their own words; MatDo checks again.
/// </summary>
public static class AttachmentRules
{
    /// <summary>The largest file a task takes: 25 MB.</summary>
    public const long MaxBytes = 25L * 1024 * 1024;

    /// <summary>The most attachments of one task.</summary>
    public const int MaxPerTask = 50;

    /// <summary>The most a person keeps in attachments on a MatDo server: 1 GB.</summary>
    public const long MaxBytesPerPerson = 1024L * 1024 * 1024;

    /// <summary>The longest name of an attachment (characters).</summary>
    public const int MaxNameLength = 255;

    /// <summary>The extensions of programs and scripts (Windows, macOS, Linux, Java, Android): never attached, never opened.</summary>
    public static IReadOnlySet<string> ProgramExtensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".appx", ".bat", ".cmd", ".com", ".scr", ".pif", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta",
        ".cpl", ".msc", ".lnk", ".url", ".reg", ".dll", ".sys", ".jar", ".app", ".pkg", ".dmg", ".command", ".sh", ".appimage", ".apk",
    };

    /// <summary>True for a program or a script by its name (a dot or space at the end does not hide it).</summary>
    public static bool IsProgram(string name) => ProgramExtensions.Contains(Path.GetExtension(name.TrimEnd('.', ' ')));

    /// <summary>What is wrong with a file (null: it may be attached): <paramref name="attached"/> is how many the task carries already.</summary>
    public static AttachmentProblem? Check(string name, long size, int attached)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return AttachmentProblem.NoName;
        }

        if (IsProgram(name))
        {
            return AttachmentProblem.Program;
        }

        if (size > MaxBytes)
        {
            return AttachmentProblem.TooLarge;
        }

        return attached >= MaxPerTask ? AttachmentProblem.TooMany : null;
    }
}

/// <summary>Why a file cannot be attached (<see cref="AttachmentRules.Check"/>).</summary>
public enum AttachmentProblem
{
    NoName,
    Program,
    TooLarge,
    TooMany,
    Empty,
    Quota,
}
